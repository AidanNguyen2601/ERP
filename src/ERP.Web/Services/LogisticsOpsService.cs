using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.ViewModels;

namespace ERP.Web.Services;

public record PodInput(string Receiver, string? Note, decimal? Latitude, decimal? Longitude, decimal? CodCollected, byte[]? Photo, byte[]? Signature, string? Location = null);
public record CodGroup(string Collector, List<TransportOrder> Orders) { public decimal Total => Orders.Sum(o => o.CodCollected); }
public record CodDue(Partner Customer, List<TransportOrder> Orders, decimal UnpaidFreight) { public decimal Total => Orders.Sum(o => o.CodCollected); }
public record LotRow(ThirdPartyGoods Goods, string? LotNo, DateTime? Expiry, string? Bin, decimal Quantity);

/// <summary>
/// Logistics vận hành:
/// – xác nhận giao hàng điện tử: ảnh, chữ ký, tọa độ lúc giao; tiền thu hộ đã thu;
/// – thu hộ COD: tài xế nộp tiền (phiếu thu, Có 3388), trả chủ hàng (phiếu chi, Nợ 3388) có thể cấn trừ cước chưa thu (Nợ 3388 / Có 131);
/// – phụ phí theo đơn, nấc trọng lượng và phụ phí nhiên liệu theo giá dầu (tính cước ở LogisticsService);
/// – khoản thu / chi của lô giao nhận theo đối tác, nhiều loại tiền; hóa đơn mua theo nhà cung cấp;
/// – kho 3PL: lệnh nhập / xuất theo chủ hàng, quét mã, lô và hạn dùng (xuất hết hạn trước), vị trí, kiểm kê, dịch vụ cộng thêm.
/// </summary>
public class LogisticsOpsService
{
    public const int MaxFileBytes = 3 * 1024 * 1024;
    public const string CodAccountCode = "3388";
    private readonly ErpDbContext _db; private readonly LogisticsService _logi; private readonly CashService _cash; private readonly AccountingService _acc;
    private readonly InvoiceService _invoices; private readonly FxService _fx; private readonly SettingsService _set; private readonly CurrentUser _user;
    public LogisticsOpsService(ErpDbContext db, LogisticsService logi, CashService cash, AccountingService acc, InvoiceService invoices, FxService fx, SettingsService set, CurrentUser user)
    { _db = db; _logi = logi; _cash = cash; _acc = acc; _invoices = invoices; _fx = fx; _set = set; _user = user; }

    // ================================================================== xác nhận giao hàng điện tử
    /// <summary>Loại ảnh theo vài byte đầu (chỉ nhận JPEG / PNG)</summary>
    public static string? ImageType(byte[] data) =>
        data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF ? "image/jpeg"
        : data.Length > 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 ? "image/png" : null;

    private PodAttachment File(int orderId, PodKind kind, byte[] data, decimal? lat, decimal? lng)
    {
        if (data.Length == 0) throw new BusinessException("Tệp ảnh rỗng.");
        if (data.Length > MaxFileBytes) throw new BusinessException($"Ảnh quá lớn (tối đa {MaxFileBytes / 1024 / 1024} MB).");
        var type = ImageType(data) ?? throw new BusinessException("Chỉ nhận ảnh JPEG hoặc PNG.");
        return new PodAttachment { OrderId = orderId, Kind = kind, ContentType = type, Data = data, SizeBytes = data.Length, Latitude = lat, Longitude = lng, UserId = _user.Id };
    }

    /// <summary>Xác nhận giao: người nhận, ảnh, chữ ký, tọa độ, tiền thu hộ đã thu (bắt buộc nhập khi đơn có COD; thu lệch phải ghi lý do)</summary>
    public async Task<TransportOrder> ConfirmPodAsync(int orderId, PodInput p)
    {
        var o = await _db.TransportOrders.FirstOrDefaultAsync(x => x.Id == orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (p.Latitude is < -90 or > 90 || p.Longitude is < -180 or > 180) throw new BusinessException("Tọa độ không hợp lệ.");
        if (await _set.BoolAsync("Logistics.PodPhotoRequired", false) && (p.Photo == null || p.Photo.Length == 0)) throw new BusinessException("Chụp ảnh giao hàng trước khi xác nhận.");
        if (o.CodAmount > 0)
        {
            if (p.CodCollected == null) throw new BusinessException($"Đơn có thu hộ {o.CodAmount.ToMoney()} đ: nhập số tiền đã thu.");
            if (p.CodCollected < 0) throw new BusinessException("Tiền thu hộ không âm.");
            if (p.CodCollected != o.CodAmount && string.IsNullOrWhiteSpace(p.Note)) throw new BusinessException($"Thu {p.CodCollected.Value.ToMoney()} đ khác số phải thu {o.CodAmount.ToMoney()} đ: ghi lý do vào ghi chú.");
        }
        var files = new List<PodAttachment>();
        if (p.Photo is { Length: > 0 }) files.Add(File(orderId, PodKind.Photo, p.Photo, p.Latitude, p.Longitude));
        if (p.Signature is { Length: > 0 }) files.Add(File(orderId, PodKind.Signature, p.Signature, p.Latitude, p.Longitude));
        await _logi.ConfirmPodAsync(orderId, p.Receiver, p.Note, p.Location);
        o.PodLatitude = p.Latitude == null ? null : Math.Round(p.Latitude.Value, 6); o.PodLongitude = p.Longitude == null ? null : Math.Round(p.Longitude.Value, 6);
        if (o.CodAmount > 0) { o.CodCollected = Math.Round(p.CodCollected!.Value, 0); o.CodCollectedAt = DateTime.Now; }
        _db.PodAttachments.AddRange(files);
        await _db.SaveChangesAsync();
        return o;
    }

    /// <summary>Thêm ảnh sau khi đã xác nhận giao (bổ sung chứng từ)</summary>
    public async Task AddPodPhotoAsync(int orderId, byte[] data)
    {
        var o = await _db.TransportOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (o.Status != TransportStatus.Delivered) throw new BusinessException("Chỉ bổ sung ảnh cho đơn đã giao.");
        _db.PodAttachments.Add(File(orderId, PodKind.Photo, data, null, null)); await _db.SaveChangesAsync();
    }

    // ================================================================== thu hộ COD
    private async Task<int> CodAccountAsync() => await _db.Accounts.Where(a => a.Code == CodAccountCode && a.IsActive).Select(a => (int?)a.Id).FirstOrDefaultAsync()
        ?? throw new BusinessException($"Chưa có tài khoản {CodAccountCode} để theo dõi tiền thu hộ.");

    /// <summary>Tiền thu hộ tài xế / nhà xe đang giữ (đã thu, chưa nộp), theo người thu</summary>
    public async Task<List<CodGroup>> CodToRemitAsync()
    {
        var orders = await _db.TransportOrders.AsNoTracking().Include(o => o.Customer).Include(o => o.Carrier).Include(o => o.Trip).ThenInclude(t => t!.Vehicle)
            .Where(o => o.CodCollected > 0 && o.CodRemittanceId == null).OrderBy(o => o.CodCollectedAt).ToListAsync();
        return orders.GroupBy(o => o.Carrier?.Name ?? o.Trip?.Vehicle?.Driver ?? o.Trip?.Vehicle?.Plate ?? "(chưa rõ người thu)").Select(g => new CodGroup(g.Key, g.ToList())).OrderBy(g => g.Collector).ToList();
    }

    /// <summary>Người thu nộp tiền thu hộ về quỹ: phiếu thu Nợ 111 / Có 3388</summary>
    public async Task<CodRemittance> RemitAsync(IEnumerable<int> orderIds, int cashAccountId, string? collector)
    {
        var ids = orderIds.Distinct().ToList();
        var orders = await _db.TransportOrders.Where(o => ids.Contains(o.Id)).ToListAsync();
        if (orders.Count == 0) throw new BusinessException("Chọn đơn có tiền thu hộ để nộp.");
        if (orders.Any(o => o.CodCollected <= 0 || o.CodRemittanceId != null)) throw new BusinessException("Có đơn chưa thu tiền hoặc đã nộp tiền.");
        var total = orders.Sum(o => o.CodCollected);
        var date = DateTime.Today;
        var r = new CodRemittance { Number = await DocNumbers.NextAsync(_db.CodRemittances.Select(x => x.Number), "NTH", date), Date = date, Collector = string.IsNullOrWhiteSpace(collector) ? null : collector.Trim(), CashAccountId = cashAccountId, Amount = total, Orders = orders.Count };
        var v = await _cash.CreateAsync(new CashVoucherForm
        {
            Type = CashVoucherType.Receipt, Date = date, CashAccountId = cashAccountId, Purpose = CashPurpose.Other, CounterAccountId = await CodAccountAsync(), Amount = total,
            Description = $"Nộp tiền thu hộ {orders.Count} đơn ({string.Join(", ", orders.Select(o => o.Number).Take(10))}{(orders.Count > 10 ? "…" : "")})", PayerPayee = r.Collector
        });
        r.CashVoucherId = v.Id; _db.CodRemittances.Add(r); await _db.SaveChangesAsync();
        foreach (var o in orders) o.CodRemittanceId = r.Id;
        await _db.SaveChangesAsync(); return r;
    }

    /// <summary>Tiền thu hộ đã nộp về chưa trả chủ hàng, kèm cước chưa thu của chủ hàng (có thể cấn trừ)</summary>
    public async Task<List<CodDue>> CodPayableAsync()
    {
        var orders = await _db.TransportOrders.AsNoTracking().Include(o => o.Customer).Where(o => o.CodRemittanceId != null && o.CodPayoutId == null).OrderBy(o => o.PodAt).ToListAsync();
        var custIds = orders.Select(o => o.CustomerId!.Value).Distinct().ToList();
        var unpaid = (await _db.Invoices.AsNoTracking().Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PartnerId != null && custIds.Contains(i.PartnerId.Value) && i.PaidAmount < i.Total)
            .Select(i => new { i.PartnerId, Open = i.Total - i.PaidAmount }).ToListAsync()).GroupBy(x => x.PartnerId!.Value).ToDictionary(g => g.Key, g => g.Sum(x => x.Open));
        return orders.GroupBy(o => o.CustomerId!.Value).Select(g => new CodDue(g.First().Customer!, g.ToList(), unpaid.GetValueOrDefault(g.Key))).OrderBy(d => d.Customer.Name).ToList();
    }

    /// <summary>Trả tiền thu hộ cho chủ hàng: nếu cấn trừ thì trừ cước chưa thu trước (Nợ 3388 / Có 131, cấn vào các hóa đơn còn nợ cũ nhất), phần còn lại chi tiền (Nợ 3388 / Có 111, 112)</summary>
    public async Task<CodPayout> PayoutAsync(int customerId, int cashAccountId, bool offsetFreight)
    {
        var due = (await CodPayableAsync()).FirstOrDefault(d => d.Customer.Id == customerId) ?? throw new BusinessException("Chủ hàng không có tiền thu hộ chờ trả.");
        var date = DateTime.Today; var cod = await CodAccountAsync();
        var p = new CodPayout { Number = await DocNumbers.NextAsync(_db.CodPayouts.Select(x => x.Number), "TTH", date), CustomerId = customerId, Date = date, CodTotal = due.Total, Orders = due.Orders.Count, CashAccountId = cashAccountId };
        if (offsetFreight && due.UnpaidFreight > 0)
        {
            var invs = await _db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PartnerId == customerId && i.PaidAmount < i.Total && i.CurrencyCode == "VND").OrderBy(i => i.DueDate).ThenBy(i => i.Id).ToListAsync();
            var left = Math.Min(due.Total, invs.Sum(i => i.Total - i.PaidAmount)); var offset = left;
            if (offset > 0)
            {
                foreach (var i in invs) { if (left <= 0) break; var take = Math.Min(left, i.Total - i.PaidAmount); i.PaidAmount += take; left -= take; }
                var je = await _acc.PostAsync(date, $"Cấn trừ tiền thu hộ với cước chưa thu – {due.Customer.Name}", JournalSource.Offset, p.Number, null,
                    new[] { new JLine(cod, offset, 0, null, "Tiền thu hộ cấn trừ cước"), new JLine(await _acc.RuleAsync(PostingCatalog.SiReceivable), 0, offset, customerId, "Cấn trừ cước bằng tiền thu hộ") });
                p.FreightOffset = offset; p.OffsetJournalId = je.Id;
            }
        }
        p.Paid = p.CodTotal - p.FreightOffset;
        if (p.Paid > 0)
        {
            var v = await _cash.CreateAsync(new CashVoucherForm
            {
                Type = CashVoucherType.Payment, Date = date, CashAccountId = cashAccountId, Purpose = CashPurpose.Other, CounterAccountId = cod, Amount = p.Paid,
                Description = $"Trả tiền thu hộ {p.Orders} đơn cho {due.Customer.Name}" + (p.FreightOffset > 0 ? $" (đã cấn trừ cước {p.FreightOffset.ToMoney()} đ)" : ""), PayerPayee = due.Customer.Name
            });
            p.CashVoucherId = v.Id;
        }
        _db.CodPayouts.Add(p); await _db.SaveChangesAsync();
        var ids = due.Orders.Select(o => o.Id).ToList();
        foreach (var o in await _db.TransportOrders.Where(x => ids.Contains(x.Id)).ToListAsync()) o.CodPayoutId = p.Id;
        await _db.SaveChangesAsync(); return p;
    }

    // ================================================================== phụ phí và bảng cước
    public async Task<SurchargeType> SaveSurchargeTypeAsync(SurchargeType m)
    {
        m.Code = (m.Code ?? "").Trim().ToUpperInvariant(); m.Name = (m.Name ?? "").Trim();
        if (m.Code.Length == 0 || m.Name.Length == 0) throw new BusinessException("Nhập mã và tên phụ phí.");
        if (m.Rate < 0) throw new BusinessException("Đơn giá không âm.");
        if (m.Basis == SurchargeBasis.Percent && m.Rate > 100) throw new BusinessException("Phần trăm không quá 100.");
        if (await _db.SurchargeTypes.AnyAsync(s => s.Code == m.Code && s.Id != m.Id)) throw new BusinessException($"Mã phụ phí {m.Code} đã có.");
        if (m.Id == 0) _db.SurchargeTypes.Add(m);
        else { var e = await _db.SurchargeTypes.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy phụ phí."); e.Code = m.Code; e.Name = m.Name; e.Basis = m.Basis; e.Unit = m.Unit; e.Rate = m.Rate; e.IsActive = m.IsActive; m = e; }
        await _db.SaveChangesAsync(); return m;
    }

    private async Task RefreshChargesAsync(TransportOrder o) { await _db.SaveChangesAsync(); o.ChargesTotal = await _db.TransportCharges.Where(c => c.OrderId == o.Id).SumAsync(c => (decimal?)c.Amount) ?? 0; await _db.SaveChangesAsync(); }

    /// <summary>Thêm phụ phí cho đơn (trước khi lập hóa đơn): theo danh mục (cố định / theo số lượng / % cước) hoặc nhập tay</summary>
    public async Task<TransportCharge> AddChargeAsync(int orderId, int? typeId, string? description, decimal qty, decimal? unitPrice)
    {
        var o = await _db.TransportOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (o.Status == TransportStatus.Cancelled) throw new BusinessException("Đơn đã hủy.");
        if (o.InvoiceId != null) throw new BusinessException("Đơn đã lập hóa đơn: hủy / xóa hóa đơn trước khi thêm phụ phí.");
        if (qty <= 0) throw new BusinessException("Số lượng phải lớn hơn 0.");
        var c = new TransportCharge { OrderId = orderId, Quantity = qty };
        if (typeId != null)
        {
            var t = await _db.SurchargeTypes.FindAsync(typeId) ?? throw new BusinessException("Không tìm thấy phụ phí.");
            c.SurchargeTypeId = t.Id; c.Description = string.IsNullOrWhiteSpace(description) ? t.Name : description.Trim();
            c.UnitPrice = unitPrice ?? (t.Basis == SurchargeBasis.Percent ? Math.Round(o.Freight * t.Rate / 100m, 0) : t.Rate);
            if (t.Basis != SurchargeBasis.PerUnit) c.Quantity = 1;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(description)) throw new BusinessException("Nhập tên phụ phí.");
            c.Description = description.Trim(); c.UnitPrice = unitPrice ?? 0;
        }
        if (c.UnitPrice <= 0) throw new BusinessException("Đơn giá phụ phí phải lớn hơn 0.");
        c.Description = c.Description.Length > 200 ? c.Description[..200] : c.Description;
        c.Amount = Math.Round(c.Quantity * c.UnitPrice, 0);
        _db.TransportCharges.Add(c); await RefreshChargesAsync(o); return c;
    }

    public async Task RemoveChargeAsync(int chargeId)
    {
        var c = await _db.TransportCharges.FindAsync(chargeId) ?? throw new BusinessException("Không tìm thấy phụ phí.");
        var o = await _db.TransportOrders.FindAsync(c.OrderId) ?? throw new BusinessException("Không tìm thấy đơn.");
        if (o.InvoiceId != null) throw new BusinessException("Đơn đã lập hóa đơn.");
        _db.TransportCharges.Remove(c); await RefreshChargesAsync(o);
    }

    public async Task SaveBreaksAsync(int rateId, IEnumerable<(decimal FromKg, decimal PerKg)> breaks)
    {
        if (!await _db.FreightRates.AnyAsync(r => r.Id == rateId)) throw new BusinessException("Không tìm thấy bảng cước.");
        var list = breaks.Where(b => b.FromKg > 0 || b.PerKg > 0).ToList();
        if (list.Any(b => b.FromKg < 0 || b.PerKg < 0)) throw new BusinessException("Nấc trọng lượng và giá không âm.");
        if (list.GroupBy(b => b.FromKg).Any(g => g.Count() > 1)) throw new BusinessException("Trùng nấc trọng lượng.");
        _db.FreightRateBreaks.RemoveRange(await _db.FreightRateBreaks.Where(b => b.RateId == rateId).ToListAsync());
        foreach (var b in list) _db.FreightRateBreaks.Add(new FreightRateBreak { RateId = rateId, FromKg = b.FromKg, PerKg = b.PerKg });
        await _db.SaveChangesAsync();
    }

    public async Task<FuelSurcharge> SaveFuelAsync(FuelSurcharge m)
    {
        if (m.Pct < 0 || m.Pct > 100) throw new BusinessException("Phụ phí nhiên liệu từ 0 đến 100%.");
        if (await _db.FuelSurcharges.AnyAsync(f => f.FromDate == m.FromDate.Date && f.Id != m.Id)) throw new BusinessException("Đã có mức áp dụng từ ngày này.");
        m.FromDate = m.FromDate.Date;
        if (m.Id == 0) _db.FuelSurcharges.Add(m);
        else { var e = await _db.FuelSurcharges.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy."); e.FromDate = m.FromDate; e.DieselPrice = m.DieselPrice; e.Pct = m.Pct; e.Note = m.Note; m = e; }
        await _db.SaveChangesAsync(); return m;
    }

    // ================================================================== khoản thu / chi của lô giao nhận
    private async Task RefreshJobAsync(int jobId)
    {
        await _db.SaveChangesAsync();
        var j = await _db.ForwardingJobs.FindAsync(jobId);
        var all = await _db.JobCharges.Where(c => c.JobId == jobId).ToListAsync();
        if (j != null && all.Count > 0) { j.Revenue = all.Where(c => c.IsRevenue).Sum(c => c.Amount); j.Cost = all.Where(c => !c.IsRevenue).Sum(c => c.Amount); }
        await _db.SaveChangesAsync();
    }

    /// <summary>Thêm khoản thu (bán cho khách) / chi (mua của nhà cung cấp) của lô; ngoại tệ quy đổi theo tỷ giá nhập hoặc tỷ giá trong hệ thống</summary>
    public async Task<JobCharge> SaveJobChargeAsync(JobCharge m)
    {
        var j = await _db.ForwardingJobs.FindAsync(m.JobId) ?? throw new BusinessException("Không tìm thấy lô giao nhận.");
        if (j.Status == ForwardStatus.Cancelled) throw new BusinessException("Lô đã hủy.");
        m.Description = (m.Description ?? "").Trim(); m.Currency = (m.Currency ?? "VND").Trim().ToUpperInvariant();
        if (m.Description.Length == 0) throw new BusinessException("Nhập tên khoản.");
        if (m.FcAmount <= 0) throw new BusinessException("Số tiền phải lớn hơn 0.");
        if (m.Currency.Length != 3) throw new BusinessException("Loại tiền gồm 3 ký tự (VND, USD, EUR…).");
        if (m.IsRevenue) m.PartnerId ??= j.CustomerId;
        else if (m.PartnerId == null || !await _db.Partners.AnyAsync(p => p.Id == m.PartnerId && p.IsVendor)) throw new BusinessException("Khoản chi phải chọn nhà cung cấp (hãng tàu, nhà xe, đại lý…).");
        if (m.Currency == "VND") m.ExchangeRate = 1;
        else if (m.ExchangeRate <= 1) { m.ExchangeRate = await _fx.RateAsync(m.Currency, DateTime.Today); if (m.ExchangeRate <= 0) throw new BusinessException($"Chưa có tỷ giá {m.Currency}: nhập tỷ giá."); }
        m.Amount = Math.Round(m.FcAmount * m.ExchangeRate, 0); m.InvoiceId = null;
        if (m.Id == 0) _db.JobCharges.Add(m);
        else
        {
            var e = await _db.JobCharges.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy khoản.");
            if (e.InvoiceId != null) throw new BusinessException("Khoản đã lập hóa đơn, không sửa được.");
            e.IsRevenue = m.IsRevenue; e.Description = m.Description; e.PartnerId = m.PartnerId; e.Currency = m.Currency; e.FcAmount = m.FcAmount; e.ExchangeRate = m.ExchangeRate; e.Amount = m.Amount; e.VatRate = m.VatRate; m = e;
        }
        await RefreshJobAsync(m.JobId); return m;
    }

    public async Task DeleteJobChargeAsync(int id)
    {
        var c = await _db.JobCharges.FindAsync(id) ?? throw new BusinessException("Không tìm thấy khoản.");
        if (c.InvoiceId != null) throw new BusinessException("Khoản đã lập hóa đơn: xóa / hủy hóa đơn trước.");
        _db.JobCharges.Remove(c); await RefreshJobAsync(c.JobId);
    }

    /// <summary>Hóa đơn mua nháp cho các khoản chi của một nhà cung cấp trong lô (Nợ 632 / Có 331 khi phát hành)</summary>
    public async Task<Invoice> BillJobCostsAsync(int jobId, int vendorId)
    {
        var j = await _db.ForwardingJobs.FindAsync(jobId) ?? throw new BusinessException("Không tìm thấy lô giao nhận.");
        var charges = await _db.JobCharges.Where(c => c.JobId == jobId && !c.IsRevenue && c.PartnerId == vendorId && c.InvoiceId == null).OrderBy(c => c.Id).ToListAsync();
        if (charges.Count == 0) throw new BusinessException("Nhà cung cấp không còn khoản chi chưa lập hóa đơn trong lô.");
        var vendor = await _db.Partners.FindAsync(vendorId) ?? throw new BusinessException("Không tìm thấy nhà cung cấp.");
        var acc = await _db.Accounts.Where(a => a.Code == "632" && a.IsActive).Select(a => (int?)a.Id).FirstOrDefaultAsync();
        var date = DateTime.Today;
        var inv = new Invoice
        {
            Direction = InvoiceDirection.Purchase, Number = await _invoices.NextNumberAsync(InvoiceDirection.Purchase, date), Date = date, DueDate = date.AddDays(vendor.PaymentTermDays > 0 ? vendor.PaymentTermDays : 30),
            PartnerId = vendorId, CreatedById = _user.Id, Note = $"Chi phí lô giao nhận {j.Number}"
        };
        foreach (var c in charges) inv.Lines.Add(new InvoiceLine { Description = $"{c.Description} – lô {j.Number}" + (c.Currency == "VND" ? "" : $" ({c.Currency} {c.FcAmount:0.##} × {c.ExchangeRate:N0})"), Unit = "lô", Quantity = 1, UnitPrice = c.Amount, VatRate = c.VatRate, AccountId = acc });
        InvoiceService.Recalc(inv); _db.Invoices.Add(inv); await _db.SaveChangesAsync();
        foreach (var c in charges) c.InvoiceId = inv.Id;
        await _db.SaveChangesAsync(); return inv;
    }

    // ================================================================== kho 3PL chi tiết
    public async Task<ThirdPartyOrder> CreateTplOrderAsync(int ownerId, TplOrderKind kind, DateTime date, string? reference, string? note, IEnumerable<ThirdPartyOrderLine> lines)
    {
        if (!await _db.Partners.AnyAsync(p => p.Id == ownerId)) throw new BusinessException("Chọn chủ hàng.");
        var list = lines.Where(l => l.GoodsId > 0 && l.Quantity > 0).ToList();
        if (list.Count == 0) throw new BusinessException("Nhập ít nhất một dòng hàng.");
        var gids = list.Select(l => l.GoodsId).Distinct().ToList();
        var goods = await _db.ThirdPartyGoods.Where(g => gids.Contains(g.Id)).ToDictionaryAsync(g => g.Id);
        if (list.Any(l => !goods.TryGetValue(l.GoodsId, out var g) || g.OwnerId != ownerId)) throw new BusinessException("Có mã hàng không thuộc chủ hàng này.");
        if (list.Any(l => l.Pallets < 0)) throw new BusinessException("Số pallet không âm.");
        var o = new ThirdPartyOrder { Number = await DocNumbers.NextAsync(_db.ThirdPartyOrders.Select(x => x.Number), kind == TplOrderKind.In ? "NK3" : "XK3", date), OwnerId = ownerId, Kind = kind, Date = date.Date,
            Ref = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim(), Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim() };
        foreach (var l in list) o.Lines.Add(new ThirdPartyOrderLine { GoodsId = l.GoodsId, Quantity = l.Quantity, Pallets = l.Pallets, LotNo = string.IsNullOrWhiteSpace(l.LotNo) ? null : l.LotNo.Trim(), ExpiryDate = l.ExpiryDate?.Date, Bin = string.IsNullOrWhiteSpace(l.Bin) ? null : l.Bin.Trim() });
        _db.ThirdPartyOrders.Add(o); await _db.SaveChangesAsync(); return o;
    }

    /// <summary>Quét mã hàng (mã SKU hoặc mã vạch) khi thực hiện lệnh: cộng số đã quét vào dòng tương ứng</summary>
    public async Task<ThirdPartyOrderLine> ScanAsync(int orderId, string code, decimal qty)
    {
        var o = await _db.ThirdPartyOrders.Include(x => x.Lines).ThenInclude(l => l.Goods).FirstOrDefaultAsync(x => x.Id == orderId) ?? throw new BusinessException("Không tìm thấy lệnh kho.");
        if (o.Status != TplOrderStatus.Open) throw new BusinessException("Lệnh đã hoàn thành hoặc đã hủy.");
        if (qty <= 0) throw new BusinessException("Số lượng quét phải lớn hơn 0.");
        var c = (code ?? "").Trim();
        var line = o.Lines.Where(l => string.Equals(l.Goods!.Sku, c, StringComparison.OrdinalIgnoreCase) || string.Equals(l.Goods.Barcode, c, StringComparison.OrdinalIgnoreCase))
            .OrderBy(l => l.Scanned >= l.Quantity).ThenBy(l => l.Id).FirstOrDefault() ?? throw new BusinessException($"Mã {c} không có trong lệnh {o.Number}.");
        if (line.Scanned + qty > line.Quantity) throw new BusinessException($"{line.Goods!.Sku}: đã quét {line.Scanned:N0} / {line.Quantity:N0}, không quét thêm {qty:N0}.");
        line.Scanned += qty; await _db.SaveChangesAsync(); return line;
    }

    /// <summary>Hoàn thành lệnh: ghi nhập / xuất kho 3PL. Xuất không chỉ định lô thì lấy lô hết hạn trước. useScanned: dùng số đã quét thay cho số trên lệnh</summary>
    public async Task<ThirdPartyOrder> CompleteTplOrderAsync(int orderId, bool useScanned)
    {
        var o = await _db.ThirdPartyOrders.Include(x => x.Lines).ThenInclude(l => l.Goods).FirstOrDefaultAsync(x => x.Id == orderId) ?? throw new BusinessException("Không tìm thấy lệnh kho.");
        if (o.Status != TplOrderStatus.Open) throw new BusinessException("Lệnh đã hoàn thành hoặc đã hủy.");
        if (useScanned && o.Lines.All(l => l.Scanned == 0)) throw new BusinessException("Lệnh chưa quét mã hàng nào.");
        var date = DateTime.Today;
        foreach (var l in o.Lines)
        {
            var qty = useScanned ? l.Scanned : l.Quantity; if (qty <= 0) continue;
            var pallets = l.Quantity == 0 ? 0 : Math.Round(l.Pallets * qty / l.Quantity, 2);
            if (o.Kind == TplOrderKind.In) { await _logi.MoveAsync(l.GoodsId, StockMoveKind.In, date, qty, pallets, o.Number, o.Ref, l.LotNo, l.ExpiryDate, l.Bin ?? l.Goods!.Location, l.Id); continue; }
            if (l.LotNo != null) { await _logi.MoveAsync(l.GoodsId, StockMoveKind.Out, date, qty, pallets, o.Number, o.Ref, l.LotNo, null, l.Bin, l.Id); continue; }
            // không chỉ định lô: xuất lô hết hạn trước, rồi lô nhập trước
            var lots = (await LotsAsync(o.OwnerId)).Where(x => x.Goods.Id == l.GoodsId && x.Quantity > 0).OrderBy(x => x.Expiry ?? DateTime.MaxValue).ThenBy(x => x.LotNo).ToList();
            var left = qty; var first = true;
            foreach (var lot in lots)
            {
                if (left <= 0) break;
                var take = Math.Min(left, lot.Quantity); left -= take;
                await _logi.MoveAsync(l.GoodsId, StockMoveKind.Out, date, take, first ? pallets : 0, o.Number, o.Ref, lot.LotNo, null, lot.Bin, l.Id); first = false;
            }
            if (left > 0) throw new BusinessException($"{l.Goods!.Sku}: không đủ tồn để xuất {qty:N0}.");
        }
        o.Status = TplOrderStatus.Done; o.DoneAt = DateTime.Now; await _db.SaveChangesAsync(); return o;
    }

    public async Task CancelTplOrderAsync(int id)
    {
        var o = await _db.ThirdPartyOrders.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lệnh kho.");
        if (o.Status != TplOrderStatus.Open) throw new BusinessException("Chỉ hủy được lệnh chưa thực hiện.");
        o.Status = TplOrderStatus.Cancelled; await _db.SaveChangesAsync();
    }

    /// <summary>Tồn theo lô, hạn dùng và vị trí</summary>
    public async Task<List<LotRow>> LotsAsync(int? ownerId)
    {
        var moves = await _db.ThirdPartyMoves.AsNoTracking().Include(m => m.Goods).ThenInclude(g => g!.Owner).Where(m => ownerId == null || m.Goods!.OwnerId == ownerId).ToListAsync();
        return moves.GroupBy(m => (m.GoodsId, m.LotNo)).Select(g =>
        {
            var q = g.Sum(m => m.Kind == StockMoveKind.In ? m.Quantity : -m.Quantity);
            var lastIn = g.Where(m => m.Kind == StockMoveKind.In).OrderByDescending(m => m.Date).ThenByDescending(m => m.Id).FirstOrDefault();
            return new LotRow(g.First().Goods!, g.Key.LotNo, g.Where(m => m.ExpiryDate != null).Select(m => m.ExpiryDate).FirstOrDefault(), lastIn?.Bin ?? g.First().Goods!.Location, q);
        }).Where(r => r.Quantity != 0).OrderBy(r => r.Goods.Sku).ThenBy(r => r.Expiry ?? DateTime.MaxValue).ToList();
    }

    /// <summary>Kiểm kê một mã hàng / lô: ghi nhập hoặc xuất điều chỉnh phần chênh lệch</summary>
    public async Task<decimal> CountAsync(int goodsId, string? lotNo, decimal counted, string? note)
    {
        if (counted < 0) throw new BusinessException("Số kiểm đếm không âm.");
        var g = await _db.ThirdPartyGoods.FindAsync(goodsId) ?? throw new BusinessException("Không tìm thấy hàng.");
        lotNo = string.IsNullOrWhiteSpace(lotNo) ? null : lotNo.Trim();
        var book = await _db.ThirdPartyMoves.Where(m => m.GoodsId == goodsId && m.LotNo == lotNo).SumAsync(m => (decimal?)(m.Kind == StockMoveKind.In ? m.Quantity : -m.Quantity)) ?? 0;
        var diff = counted - book;
        if (diff != 0) await _logi.MoveAsync(goodsId, diff > 0 ? StockMoveKind.In : StockMoveKind.Out, DateTime.Today, Math.Abs(diff), 0, "KIEMKE", "Điều chỉnh kiểm kê" + (string.IsNullOrWhiteSpace(note) ? "" : ": " + note.Trim()), lotNo);
        return diff;
    }

    public async Task<ThirdPartyService> AddServiceAsync(ThirdPartyService m)
    {
        if (!await _db.Partners.AnyAsync(p => p.Id == m.OwnerId)) throw new BusinessException("Chọn chủ hàng.");
        m.Name = (m.Name ?? "").Trim(); if (m.Name.Length == 0) throw new BusinessException("Nhập tên dịch vụ.");
        if (m.Quantity <= 0 || m.UnitPrice <= 0) throw new BusinessException("Số lượng và đơn giá phải lớn hơn 0.");
        if (m.Date.Date > DateTime.Today) throw new BusinessException("Không ghi dịch vụ ở ngày tương lai.");
        var locked = await _db.StorageBills.Where(b => b.Contract!.CustomerId == m.OwnerId).MaxAsync(b => (DateTime?)b.ToDate);
        if (locked != null && m.Date.Date <= locked) throw new BusinessException($"Phí kho của chủ hàng đã tính đến {locked:dd/MM/yyyy}.");
        m.Date = m.Date.Date; m.StorageBillId = null; _db.ThirdPartyServices.Add(m); await _db.SaveChangesAsync(); return m;
    }
}
