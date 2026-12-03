using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Phiếu thu của khách hàng còn số tiền chưa cấn trừ vào hóa đơn (khách hàng trả trước). Số tiền tính theo loại tiền của phiếu (ngoại tệ: nguyên tệ)</summary>
public record UnappliedReceipt(CashVoucher Voucher, decimal Applied, SalesOrder? Order = null)
{
    public decimal Total => Voucher.IsForeign ? Voucher.FcAmount : Voucher.Amount;
    public decimal Unapplied => Total - Applied;
    /// <summary>Giá trị VND của phần còn lại (theo tỷ giá phiếu thu)</summary>
    public decimal UnappliedVnd => Voucher.IsForeign ? Math.Round(Unapplied * Voucher.ExchangeRate, 0) : Unapplied;
}

/// <summary>Đặt cọc theo đơn bán: số đã nhận, đã cấn trừ và còn lại (quy VND)</summary>
public record OrderDeposit(SalesOrder Order, decimal Received, decimal Applied)
{
    public decimal Remaining => Received - Applied;
}

/// <summary>Nghiệp vụ công nợ phải thu: tăng / giảm công nợ, khách hàng trả trước, cấn trừ tiền trả trước vào hóa đơn</summary>
public class ReceivableService
{
    private readonly ErpDbContext _db; private readonly AccountingService _acc; private readonly CurrentUser _user;
    public ReceivableService(ErpDbContext db, AccountingService acc, CurrentUser user) { _db = db; _acc = acc; _user = user; }

    // ------------------------------------------------------------------ tăng / giảm công nợ
    public async Task<ReceivableAdjustment> AdjustAsync(AdjustmentForm f)
    {
        var partner = await _db.Partners.FirstOrDefaultAsync(p => p.Id == f.PartnerId && p.IsCustomer) ?? throw new BusinessException("Chọn khách hàng.");
        var amount = Math.Round(f.Amount, 0);
        if (f.Amount <= 0) throw new BusinessException("Số tiền phải lớn hơn 0.");
        if (string.IsNullOrWhiteSpace(f.Reason)) throw new BusinessException("Nhập lý do điều chỉnh.");
        var counter = await _db.Accounts.FirstOrDefaultAsync(a => a.Id == f.CounterAccountId) ?? throw new BusinessException("Chọn tài khoản đối ứng.");
        if (!counter.IsPostable || !counter.IsActive) throw new BusinessException($"TK {counter.Code} là tài khoản tổng hợp hoặc ngưng sử dụng.");
        if (counter.Code.StartsWith("131") || counter.Code.StartsWith("111") || counter.Code.StartsWith("112"))
            throw new BusinessException("Tài khoản đối ứng không được là công nợ phải thu hoặc tiền – dùng phiếu thu hoặc điều chỉnh khác.");
        var date = f.Date.Date; await _acc.EnsurePeriodOpenAsync(date);
        Invoice? inv = null; decimal fc = 0;
        if (f.InvoiceId != null)
        {
            if (f.Kind != AdjustmentKind.Decrease) throw new BusinessException("Chỉ giảm công nợ mới gắn với hóa đơn cụ thể.");
            inv = await _db.Invoices.FirstOrDefaultAsync(i => i.Id == f.InvoiceId) ?? throw new BusinessException("Không tìm thấy hóa đơn.");
            if (inv.Direction != InvoiceDirection.Sales || inv.Status != InvoiceStatus.Issued || inv.PartnerId != partner.Id) throw new BusinessException("Hóa đơn phải là hóa đơn bán đã phát hành của khách hàng này.");
            if (inv.IsForeign)
            {
                // hóa đơn ngoại tệ: số tiền nhập theo nguyên tệ, quy đổi theo tỷ giá của hóa đơn → không phát sinh chênh lệch tỷ giá
                fc = Math.Round(f.Amount, 2); var fcOpen = inv.FcTotal - inv.FcPaid;
                if (fc <= 0) throw new BusinessException("Số tiền phải lớn hơn 0.");
                if (fc > fcOpen) throw new BusinessException($"Số giảm ({fc:N2} {inv.CurrencyCode}) vượt số còn nợ của hóa đơn ({fcOpen:N2} {inv.CurrencyCode}).");
                amount = fc == fcOpen ? inv.Total - inv.PaidAmount : Math.Min(inv.Total - inv.PaidAmount, Math.Round(fc * inv.ExchangeRate, 0));
                if (amount <= 0) throw new BusinessException("Số tiền quy đổi bằng 0 – nhập số lớn hơn.");
            }
            else if (amount > inv.Total - inv.PaidAmount) throw new BusinessException($"Số giảm ({amount.ToMoney()}) vượt số còn nợ của hóa đơn ({(inv.Total - inv.PaidAmount).ToMoney()}).");
        }
        else if (amount <= 0) throw new BusinessException("Số tiền phải lớn hơn 0.");
        var adj = new ReceivableAdjustment
        {
            CurrencyCode = inv?.IsForeign == true ? inv.CurrencyCode : "VND", ExchangeRate = inv?.IsForeign == true ? inv.ExchangeRate : 1, FcAmount = fc,
            Date = date, PartnerId = partner.Id, Kind = f.Kind, Amount = amount, CounterAccountId = counter.Id, InvoiceId = inv?.Id, Reason = f.Reason.Trim(), CreatedById = _user.Id, Status = DocStatus.Posted,
            Number = await DocNumbers.NextAsync(_db.ReceivableAdjustments.Select(x => x.Number), f.Kind == AdjustmentKind.Increase ? "TCN" : "GCN", date)
        };
        _db.ReceivableAdjustments.Add(adj); await _db.SaveChangesAsync();
        using (_acc.Context(null, null, partner.Id))
        {
            var ar = await _acc.IdAsync(AccountingService.Receivable); var desc = $"{f.Kind.GetDisplayName()} {adj.Number} – {partner.Name}: {adj.Reason}";
            var lines = f.Kind == AdjustmentKind.Increase
                ? new[] { new JLine(ar, amount, 0, partner.Id, desc), new JLine(counter.Id, 0, amount, null, desc) }
                : new[] { new JLine(counter.Id, amount, 0, null, desc), new JLine(ar, 0, amount, partner.Id, desc) };
            var je = await _acc.PostAsync(date, desc, JournalSource.Receivable, adj.Number, adj.Id, lines);
            adj.JournalEntryId = je.Id;
        }
        if (inv != null) { inv.PaidAmount += amount; inv.FcPaid += fc; }
        await _db.SaveChangesAsync();
        return adj;
    }

    public async Task CancelAsync(ReceivableAdjustment adj, string reason)
    {
        if (adj.Status != DocStatus.Posted) throw new BusinessException("Chứng từ đã hủy.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do hủy.");
        await _acc.ReverseAsync(adj.JournalEntryId, DateTime.Today, $"Hủy {adj.Number}: {reason}");
        if (adj.InvoiceId != null) { var inv = await _db.Invoices.FindAsync(adj.InvoiceId); if (inv != null) { inv.PaidAmount -= adj.Amount; inv.FcPaid -= adj.FcAmount; } }
        adj.Status = DocStatus.Cancelled; adj.Reason += $" [Hủy: {reason}]";
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ khách hàng trả trước và cấn trừ
    /// <summary>Phiếu thu tiền khách hàng (mọi loại tiền) còn số tiền chưa cấn trừ vào hóa đơn nào</summary>
    public async Task<List<UnappliedReceipt>> UnappliedAsync(int? partnerId = null)
    {
        var q = _db.CashVouchers.AsNoTracking().Include(v => v.Partner).Include(v => v.CashAccount).Include(v => v.Allocations)
            .Where(v => v.Type == CashVoucherType.Receipt && v.Purpose == CashPurpose.CustomerReceipt && v.Status == DocStatus.Posted);
        if (partnerId != null) q = q.Where(v => v.PartnerId == partnerId);
        var list = await q.OrderByDescending(v => v.Date).ThenByDescending(v => v.Id).ToListAsync();
        var soIds = list.Where(v => v.SalesOrderId != null).Select(v => v.SalesOrderId!.Value).Distinct().ToList();
        var orders = (await _db.SalesOrders.AsNoTracking().Where(o => soIds.Contains(o.Id)).ToListAsync()).ToDictionary(o => o.Id);
        return list.Select(v => new UnappliedReceipt(v, v.IsForeign ? v.Allocations.Sum(a => a.FcAmount) : v.Allocations.Sum(a => a.Amount), v.SalesOrderId != null ? orders.GetValueOrDefault(v.SalesOrderId.Value) : null))
            .Where(x => x.Unapplied > 0).ToList();
    }

    /// <summary>Đặt cọc theo đơn bán: tiền đã nhận, đã cấn trừ và còn lại của từng đơn (quy VND)</summary>
    public async Task<List<OrderDeposit>> DepositsAsync(int? partnerId = null, int? salesOrderId = null)
    {
        var q = _db.CashVouchers.AsNoTracking().Include(v => v.Allocations)
            .Where(v => v.SalesOrderId != null && v.Type == CashVoucherType.Receipt && v.Status == DocStatus.Posted);
        if (partnerId != null) q = q.Where(v => v.PartnerId == partnerId);
        if (salesOrderId != null) q = q.Where(v => v.SalesOrderId == salesOrderId);
        var vouchers = await q.ToListAsync();
        var ids = vouchers.Select(v => v.SalesOrderId!.Value).Distinct().ToList();
        var orders = await _db.SalesOrders.AsNoTracking().Include(o => o.Customer).Where(o => ids.Contains(o.Id)).OrderByDescending(o => o.Date).ToListAsync();
        return orders.Select(o =>
        {
            var vs = vouchers.Where(v => v.SalesOrderId == o.Id).ToList();
            var received = vs.Sum(v => v.Amount);
            var applied = vs.Sum(v => v.IsForeign ? Math.Round(v.Allocations.Sum(a => a.FcAmount) * v.ExchangeRate, 0) : v.Allocations.Sum(a => a.Amount));
            return new OrderDeposit(o, received, applied);
        }).ToList();
    }

    /// <summary>
    /// Cấn trừ tiền khách hàng đã trả trước vào các hóa đơn bán còn nợ – số tiền tính theo loại tiền của phiếu thu.
    /// VND: không phát sinh bút toán, chỉ ghép tiền với hóa đơn. Ngoại tệ: hóa đơn giảm theo tỷ giá hóa đơn, phần chênh lệch với tỷ giá phiếu thu
    /// ghi nhận thành lãi / lỗ tỷ giá đã thực hiện (Nợ 131 / Có 515 hoặc Nợ 635 / Có 131).
    /// </summary>
    public async Task<decimal> ApplyAsync(int voucherId, IDictionary<int, decimal> amounts, DateTime? date = null)
    {
        var v = await _db.CashVouchers.Include(x => x.Allocations).FirstOrDefaultAsync(x => x.Id == voucherId) ?? throw new BusinessException("Không tìm thấy phiếu thu.");
        if (v.Type != CashVoucherType.Receipt || v.Purpose != CashPurpose.CustomerReceipt || v.Status != DocStatus.Posted || v.PartnerId == null) throw new BusinessException("Chỉ cấn trừ từ phiếu thu tiền khách hàng đã ghi sổ.");
        var fx = v.IsForeign; var cur = v.CurrencyCode; int dec = fx ? 2 : 0;
        var appliedSoFar = fx ? v.Allocations.Sum(a => a.FcAmount) : v.Allocations.Sum(a => a.Amount);
        var avail = (fx ? v.FcAmount : v.Amount) - appliedSoFar;
        var chosen = amounts.Where(a => a.Value > 0).ToDictionary(a => a.Key, a => Math.Round(a.Value, dec));
        var total = chosen.Values.Sum();
        if (total <= 0) throw new BusinessException("Nhập số tiền cấn trừ cho ít nhất một hóa đơn.");
        string Money(decimal x) => fx ? $"{x:N2} {cur}" : x.ToMoney();
        if (total > avail) throw new BusinessException($"Tổng cấn trừ ({Money(total)}) vượt số tiền trả trước còn lại ({Money(avail)}).");
        var invs = await _db.Invoices.Where(i => chosen.Keys.Contains(i.Id)).ToListAsync();
        if (invs.Count != chosen.Count) throw new BusinessException("Có hóa đơn không tồn tại.");
        var applyDate = (date ?? DateTime.Today).Date;
        if (fx) await _acc.EnsurePeriodOpenAsync(applyDate);

        // giá trị VND của phần tiền thu được dùng: dùng hết số còn lại thì lấy đúng phần còn lại của phiếu, ngược lại theo tỷ giá phiếu
        var payTotal = !fx ? total : total == avail ? v.Amount - Math.Round(appliedSoFar * v.ExchangeRate, 0) : Math.Round(total * v.ExchangeRate, 0);
        decimal paySoFar = 0, netFx = 0; var added = new List<PaymentAllocation>(); var last = invs.OrderBy(i => i.Id).Last().Id;
        foreach (var inv in invs.OrderBy(i => i.Id))
        {
            if (inv.Direction != InvoiceDirection.Sales || inv.Status != InvoiceStatus.Issued || inv.PartnerId != v.PartnerId || inv.CurrencyCode != v.CurrencyCode)
                throw new BusinessException($"Hóa đơn {inv.InvoiceNo ?? inv.Number} không hợp lệ để cấn trừ (phải là hóa đơn bán {cur} đã phát hành của cùng khách hàng).");
            var amt = chosen[inv.Id];
            if (!fx)
            {
                var outstanding = inv.Total - inv.PaidAmount;
                if (amt > outstanding) throw new BusinessException($"Hóa đơn {inv.InvoiceNo ?? inv.Number}: cấn trừ {amt.ToMoney()} vượt số còn nợ {outstanding.ToMoney()}.");
                inv.PaidAmount += amt; var al = new PaymentAllocation { CashVoucherId = v.Id, InvoiceId = inv.Id, Amount = amt }; v.Allocations.Add(al); added.Add(al);
                continue;
            }
            var fcOpen = inv.FcTotal - inv.FcPaid;
            if (amt > fcOpen) throw new BusinessException($"Hóa đơn {inv.InvoiceNo ?? inv.Number}: cấn trừ {Money(amt)} vượt số còn nợ {Money(fcOpen)}.");
            var book = amt == fcOpen ? inv.Total - inv.PaidAmount : Math.Min(inv.Total - inv.PaidAmount, Math.Round(amt * inv.ExchangeRate, 0));
            var pay = inv.Id == last ? payTotal - paySoFar : Math.Round(amt * v.ExchangeRate, 0);
            paySoFar += pay; netFx += pay - book;
            inv.PaidAmount += book; inv.FcPaid += amt;
            var a2 = new PaymentAllocation { CashVoucherId = v.Id, InvoiceId = inv.Id, Amount = book, FcAmount = amt, FxDifference = pay - book }; v.Allocations.Add(a2); added.Add(a2);
        }
        await _db.SaveChangesAsync();
        if (fx && netFx != 0)
        {
            using (_acc.Context(v.BranchId, null, v.PartnerId))
            {
                var ar = await _acc.IdAsync(AccountingService.Receivable); var desc = $"{(netFx > 0 ? "Lãi" : "Lỗ")} chênh lệch tỷ giá đã thực hiện khi cấn trừ tiền trả trước {v.Number}";
                var lines = netFx > 0
                    ? new[] { new JLine(ar, netFx, 0, v.PartnerId, desc), new JLine(await _acc.RuleAsync(PostingCatalog.FxGain), 0, netFx, null, desc) }
                    : new[] { new JLine(await _acc.RuleAsync(PostingCatalog.FxLoss), -netFx, 0, null, desc), new JLine(ar, 0, -netFx, v.PartnerId, desc) };
                var je = await _acc.PostAsync(applyDate, desc, JournalSource.Cash, v.Number, v.Id, lines);
                foreach (var al in added) al.FxJournalEntryId = je.Id;
                v.FxDifference += netFx;
            }
            await _db.SaveChangesAsync();
        }
        return total;
    }
}
