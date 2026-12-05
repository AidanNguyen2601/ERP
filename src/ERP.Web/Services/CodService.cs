using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.ViewModels;

namespace ERP.Web.Services;

/// <summary>
/// Đối soát tiền thu hộ (COD) với đơn vị vận chuyển. Mỗi đợt, trong một giao dịch:
///  1. Mỗi vận đơn đã giao: phiếu thu từ khách hàng theo số đã thu, cấn trừ hóa đơn của đơn bán (Nợ tiền / Có 131).
///  2. Phí đơn vị vận chuyển trừ vào tiền COD: phiếu chi (Nợ 6417 / Có tiền).
///  3. Tiền thực nhận ít hơn dự kiến: phần thiếu chuyển sang 1388 (Nợ 1388 / Có tiền) để theo dõi và đòi lại.
/// Tiền trên tài khoản sau đợt đối soát đúng bằng số tiền thực nhận theo bảng kê.
/// </summary>
public class CodService
{
    private readonly ErpDbContext _db; private readonly CashService _cash;
    public CodService(ErpDbContext db, CashService cash) { _db = db; _cash = cash; }

    public const string FeeAccountCode = "6417", ShortageAccountCode = "1388";

    public async Task<string> NextNumberAsync(DateTime date) => await DocNumbers.NextAsync(_db.CodSettlements.Select(x => x.Number), "DSCOD", date);

    /// <summary>Vận đơn đã giao, có tiền thu hộ đã thu, chưa đối soát</summary>
    public IQueryable<Shipment> Pending(int? carrierId = null) =>
        _db.Shipments.Where(s => s.Status == ShipmentStatus.Delivered && s.CodCollected > 0 && s.CodSettlementId == null && (carrierId == null || s.CarrierPartnerId == carrierId));

    public record Preview(decimal Collected, decimal Fee, decimal ExpectedNet);

    public static Preview Compute(IEnumerable<Shipment> ships) { var c = ships.Sum(s => s.CodCollected); var f = ships.Sum(s => s.CodFee); return new Preview(c, f, c - f); }

    public async Task<CodSettlement> SettleAsync(int carrierId, int cashAccountId, DateTime date, IReadOnlyCollection<int> shipmentIds, decimal received, string? statementRef, string? note)
    {
        if (shipmentIds.Count == 0) throw new BusinessException("Chọn ít nhất một vận đơn để đối soát.");
        var carrier = await _db.Partners.FindAsync(carrierId) ?? throw new BusinessException("Chọn đơn vị vận chuyển.");
        var ships = await Pending(carrierId).Include(s => s.SalesOrder).Where(s => shipmentIds.Contains(s.Id)).ToListAsync();
        if (ships.Count != shipmentIds.Distinct().Count()) throw new BusinessException("Có vận đơn không hợp lệ: chưa giao, chưa thu COD, đã đối soát, hoặc của đơn vị vận chuyển khác.");
        if (received < 0) throw new BusinessException("Số tiền thực nhận không âm.");
        var p = Compute(ships);
        if (p.ExpectedNet < 0) throw new BusinessException("Phí lớn hơn tiền thu hộ, kiểm tra lại phí của các vận đơn.");
        if (received > p.ExpectedNet) throw new BusinessException($"Tiền thực nhận {received.ToMoney()} lớn hơn dự kiến {p.ExpectedNet.ToMoney()}: kiểm tra lại số thu và phí của từng vận đơn trước khi đối soát.");
        var feeAcc = await _db.Accounts.FirstOrDefaultAsync(a => a.Code == FeeAccountCode) ?? throw new BusinessException($"Chưa có tài khoản {FeeAccountCode} để ghi phí vận chuyển.");
        var shortAcc = await _db.Accounts.FirstOrDefaultAsync(a => a.Code == ShortageAccountCode) ?? throw new BusinessException($"Chưa có tài khoản {ShortageAccountCode} để theo dõi tiền thiếu.");

        var st = new CodSettlement { Number = await NextNumberAsync(date), Date = date.Date, CarrierId = carrierId, CashAccountId = cashAccountId, StatementRef = statementRef?.Trim(), Note = note?.Trim(),
            CollectedTotal = p.Collected, FeeTotal = p.Fee, ExpectedNet = p.ExpectedNet, ReceivedAmount = received, Shortage = p.ExpectedNet - received };
        _db.CodSettlements.Add(st); await _db.SaveChangesAsync();
        var vouchers = new List<string>();
        foreach (var s in ships)
        {
            var so = s.SalesOrder ?? throw new BusinessException($"Vận đơn {s.Number} không gắn đơn bán nên không biết khách hàng để ghi thu.");
            var invoice = await _db.Invoices.Where(i => i.SalesOrderId == so.Id && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total).OrderBy(i => i.Id).FirstOrDefaultAsync();
            var v = await _cash.CreateAsync(new CashVoucherForm
            {
                Type = CashVoucherType.Receipt, Date = date, CashAccountId = cashAccountId, Purpose = CashPurpose.CustomerReceipt, PartnerId = so.CustomerId, InvoiceId = invoice?.Id, Advance = invoice == null,
                Amount = s.CodCollected, Description = $"Thu hộ COD qua {carrier.Name} – vận đơn {s.Number} – đơn {so.Number}", PayerPayee = carrier.Name
            });
            vouchers.Add(v.Number); s.CodSettlementId = st.Id;
        }
        if (p.Fee > 0)
        {
            var v = await _cash.CreateAsync(new CashVoucherForm { Type = CashVoucherType.Payment, Date = date, CashAccountId = cashAccountId, Purpose = CashPurpose.Other, PartnerId = carrierId, CounterAccountId = feeAcc.Id,
                Amount = p.Fee, Description = $"Phí thu hộ và vận chuyển {st.Number} {carrier.Name}", PayerPayee = carrier.Name });
            vouchers.Add(v.Number);
        }
        if (st.Shortage > 0)
        {
            var v = await _cash.CreateAsync(new CashVoucherForm { Type = CashVoucherType.Payment, Date = date, CashAccountId = cashAccountId, Purpose = CashPurpose.Other, PartnerId = carrierId, CounterAccountId = shortAcc.Id,
                Amount = st.Shortage, Description = $"Tiền thu hộ {carrier.Name} còn thiếu theo đối soát {st.Number}, chờ đòi lại", PayerPayee = carrier.Name });
            vouchers.Add(v.Number);
        }
        st.VoucherNumbers = string.Join(", ", vouchers);
        await _db.SaveChangesAsync();
        return st;
    }

    /// <summary>Đơn vị vận chuyển chuyển bù phần còn thiếu: phiếu thu (Nợ tiền / Có 1388)</summary>
    public async Task RecoverShortageAsync(int settlementId, int cashAccountId, DateTime date, decimal amount)
    {
        var st = await _db.CodSettlements.Include(x => x.Carrier).FirstOrDefaultAsync(x => x.Id == settlementId) ?? throw new BusinessException("Không tìm thấy đợt đối soát.");
        if (amount <= 0 || amount > st.ShortageOpen) throw new BusinessException($"Số tiền nhận bù phải lớn hơn 0 và không quá số còn thiếu {st.ShortageOpen.ToMoney()}.");
        var acc = await _db.Accounts.FirstAsync(a => a.Code == ShortageAccountCode);
        var v = await _cash.CreateAsync(new CashVoucherForm { Type = CashVoucherType.Receipt, Date = date, CashAccountId = cashAccountId, Purpose = CashPurpose.Other, PartnerId = st.CarrierId, CounterAccountId = acc.Id,
            Amount = amount, Description = $"{st.Carrier?.Name} chuyển bù tiền thu hộ còn thiếu của {st.Number}", PayerPayee = st.Carrier?.Name });
        st.ShortageRecovered += amount; st.VoucherNumbers = (st.VoucherNumbers + ", " + v.Number).TrimStart(',', ' ');
        await _db.SaveChangesAsync();
    }
}
