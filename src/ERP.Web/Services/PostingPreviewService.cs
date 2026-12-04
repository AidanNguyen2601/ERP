using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record PreviewLine(string AccountCode, string AccountName, decimal Debit, decimal Credit, string? Description, string? Partner);
public record PreviewEntry(string Description, DateTime Date, string Source, List<PreviewLine> Lines)
{
    public decimal TotalDebit => Lines.Sum(l => l.Debit);
    public decimal TotalCredit => Lines.Sum(l => l.Credit);
}
/// <summary>Kết quả xem trước: các bút toán sẽ sinh ra khi ghi sổ, hoặc lý do chưa ghi sổ được. Posted = chứng từ đã ghi sổ, đây là bút toán thực tế.</summary>
public record PreviewResult(string Title, List<PreviewEntry> Entries, string? Error, string? Note, bool Posted);

/// <summary>
/// Xem trước bút toán của một chứng từ trước khi ghi sổ: chạy đúng nghiệp vụ ghi sổ thật trong một giao dịch cơ sở dữ liệu rồi hoàn tác toàn bộ,
/// nên bút toán, tài khoản, kiểm tra kỳ khóa / ngân sách / tồn kho hiển thị đúng như khi ghi sổ. Không có dữ liệu nào được lưu và không gửi email / hóa đơn điện tử.
/// </summary>
public class PostingPreviewService
{
    public static readonly string[] Types = { "invoice", "sales-delivery", "purchase-receipt", "inventory", "payroll" };

    private readonly ErpDbContext _db; private readonly AccountingService _acc; private readonly InvoiceService _invoices; private readonly SalesService _sales;
    private readonly PurchaseService _purchase; private readonly InventoryService _inv; private readonly PayrollService _payroll;
    private readonly AssetService _assets; private readonly PeriodService _periods; private readonly ToolService _tools; private readonly CostingService _costing; private readonly RecurringService _recurring; private readonly FxService _fx;
    public PostingPreviewService(ErpDbContext db, AccountingService acc, InvoiceService invoices, SalesService sales, PurchaseService purchase, InventoryService inv, PayrollService payroll,
        AssetService assets, PeriodService periods, ToolService tools, CostingService costing, RecurringService recurring, FxService fx)
    { _db = db; _acc = acc; _invoices = invoices; _sales = sales; _purchase = purchase; _inv = inv; _payroll = payroll; _assets = assets; _periods = periods; _tools = tools; _costing = costing; _recurring = recurring; _fx = fx; }

    /// <summary>Các nghiệp vụ cuối kỳ xem trước theo kỳ / ngày (không gắn với một chứng từ)</summary>
    public static readonly (string Key, string Title, string Kind)[] PeriodTypes =
    {
        ("depreciation", "Trích khấu hao TSCĐ", "month"), ("period-close", "Kết chuyển xác định kết quả kinh doanh", "month"), ("overhead", "Phân bổ chi phí sản xuất chung vào lệnh sản xuất", "month"),
        ("tools", "Phân bổ công cụ dụng cụ", "month"), ("recurring", "Bút toán định kỳ / phân bổ đến hạn", "date"), ("fx-revaluation", "Đánh giá lại tỷ giá số dư ngoại tệ", "date")
    };

    /// <summary>Xem trước bút toán cuối kỳ: khấu hao, kết chuyển, phân bổ chi phí, bút toán định kỳ, đánh giá lại tỷ giá (chạy thật rồi hoàn tác)</summary>
    public async Task<PreviewResult> PreviewPeriodAsync(string type, int year, int month, DateTime date, string basis, decimal? amount)
    {
        var title = PeriodTypes.FirstOrDefault(t => t.Key == type).Title ?? throw new BusinessException("Loại nghiệp vụ chưa hỗ trợ xem trước.");
        if (month is < 1 or > 12 || year is < 2000 or > 2100) throw new BusinessException("Kỳ không hợp lệ.");
        var period = $"tháng {month:00}/{year}"; var note = "";
        switch (type)
        {
            case "depreciation": return await RunAsync($"{title} {period}", () => _assets.RunDepreciationAsync(year, month), "Khấu hao các tài sản đang sử dụng trong tháng, tài khoản theo nhóm tài sản (hoặc điều kiện theo bộ phận / chi nhánh).");
            case "period-close":
                {
                    var res = await RunAsync($"{title} {period}", async () => { if (await _periods.CloseEntriesAsync(year, month) == null) throw new BusinessException("Không có doanh thu / chi phí để kết chuyển trong tháng."); }, "Kết chuyển doanh thu, chi phí (đầu 5–8) sang TK xác định kết quả và kết quả sang lợi nhuận chưa phân phối.");
                    return res;
                }
            case "overhead": return await RunAsync($"{title} {period}", () => _costing.AllocateOverheadAsync(year, month, basis is "qty" or "coef" ? basis : "material", amount is > 0 ? amount : null), "Nợ chi phí sản xuất dở dang / Có chi phí sản xuất chung, theo tiêu thức " + (basis == "qty" ? "số lượng sản phẩm." : "chi phí nguyên vật liệu trực tiếp."));
            case "tools": return await RunAsync($"{title} {period}", () => _tools.RunAsync(year, month), "Phân bổ chi phí công cụ dụng cụ đang sử dụng trong tháng.");
            case "recurring":
                {
                    List<string> log = new();
                    var res = await RunAsync($"{title} đến {date:dd/MM/yyyy}", async () => { log = await _recurring.GenerateDueAsync(date.Date); }, "Các bút toán định kỳ / phân bổ đã đến hạn tính đến ngày chọn.");
                    return log.Count == 0 ? res : res with { Note = (res.Note ?? "") + " Nhật ký: " + string.Join("; ", log.Take(10)) };
                }
            case "fx-revaluation": return await RunAsync($"{title} tại {date:dd/MM/yyyy}", () => _fx.RevalueAsync(date.Date), "Đánh giá lại phải thu, phải trả, tiền ngoại tệ theo tỷ giá ngày chọn; hệ thống lập thêm bút toán đảo ngày đầu kỳ sau.");
        }
        return new PreviewResult(title, new(), note, null, false);
    }

    public async Task<PreviewResult> PreviewAsync(string type, int id)
    {
        switch (type)
        {
            case "invoice":
                {
                    var inv = await _db.Invoices.Include(x => x.Partner).Include(x => x.Lines).ThenInclude(l => l.Item).Include(x => x.Lines).ThenInclude(l => l.Account).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy hóa đơn.");
                    var title = $"Hóa đơn {(inv.Direction == InvoiceDirection.Sales ? "bán" : "mua")} {inv.Number}";
                    if (inv.Status != InvoiceStatus.Draft) return await ExistingAsync(title, inv.JournalEntryId);
                    return await RunAsync(title, () => _invoices.IssueAsync(inv), "Hóa đơn đang ở trạng thái Nháp – đây là bút toán sẽ sinh ra khi bấm Phát hành / Ghi sổ.");
                }
            case "sales-delivery":
                {
                    var so = await _db.SalesOrders.Include(s => s.Customer).Include(s => s.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(s => s.Id == id) ?? throw new BusinessException("Không tìm thấy đơn bán.");
                    var title = $"Giao hàng đơn bán {so.Number} (số lượng còn lại)";
                    if (so.Status is not (SoStatus.Confirmed or SoStatus.PartiallyDelivered)) return new PreviewResult(title, new(), "Đơn chưa xác nhận hoặc đã giao đủ – không còn gì để giao.", null, false);
                    var qty = so.Lines.ToDictionary(l => l.Id, l => Math.Max(0, l.Quantity - l.DeliveredQty));
                    return await RunAsync(title, () => _sales.DeliverAsync(so, DateTime.Today, qty), "Xem trước giao toàn bộ số lượng còn lại của đơn, ghi sổ ngày hôm nay. Bút toán doanh thu sinh ra khi lập hóa đơn.");
                }
            case "purchase-receipt":
                {
                    var po = await _db.PurchaseOrders.Include(p => p.Vendor).Include(p => p.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(p => p.Id == id) ?? throw new BusinessException("Không tìm thấy đơn mua.");
                    var title = $"Nhận hàng đơn mua {po.Number} (số lượng còn lại)";
                    if (po.Status is not (PoStatus.Approved or PoStatus.PartiallyReceived)) return new PreviewResult(title, new(), "Đơn chưa được duyệt hoặc đã nhận đủ – không còn gì để nhận.", null, false);
                    var qty = po.Lines.ToDictionary(l => l.Id, l => Math.Max(0, l.Quantity - l.ReceivedQty));
                    return await RunAsync(title, () => _purchase.ReceiveAsync(po, DateTime.Today, qty), "Xem trước nhận toàn bộ số lượng còn lại của đơn, ghi sổ ngày hôm nay.");
                }
            case "inventory":
                {
                    var doc = await _db.InventoryDocs.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id) ?? throw new BusinessException("Không tìm thấy phiếu kho.");
                    var title = $"Phiếu kho {doc.Number}";
                    if (doc.Status != DocStatus.Draft) return await ExistingAsync(title, doc.JournalEntryId);
                    return await RunAsync(title, () => _inv.PostAsync(doc), "Phiếu đang ở trạng thái Nháp – đây là bút toán sẽ sinh ra khi ghi sổ.");
                }
            case "payroll":
                {
                    var run = await _db.PayrollRuns.Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == id) ?? throw new BusinessException("Không tìm thấy bảng lương.");
                    var title = $"Bảng lương tháng {run.Month:00}/{run.Year}";
                    if (run.Status != DocStatus.Draft) return await ExistingAsync(title, run.JournalEntryId);
                    return await RunAsync(title, () => _payroll.PostAsync(run), "Bảng lương đang ở trạng thái Nháp – đây là bút toán sẽ sinh ra khi hạch toán.");
                }
            default: throw new BusinessException("Loại chứng từ chưa hỗ trợ xem trước bút toán.");
        }
    }

    /// <summary>Chạy nghiệp vụ ghi sổ trong giao dịch rồi hoàn tác; gom các bút toán sinh ra</summary>
    private async Task<PreviewResult> RunAsync(string title, Func<Task> action, string note)
    {
        string? error = null; List<JournalEntry> captured;
        await using var tx = await _db.Database.BeginTransactionAsync();
        PreviewScope.Active = true; _acc.Capture = new List<JournalEntry>();
        try { await action(); }
        catch (BusinessException ex) { error = ex.Message; }
        catch (DbUpdateException ex) { error = "Không ghi sổ được: " + (ex.GetBaseException().Message); }
        finally
        {
            PreviewScope.Active = false; captured = _acc.Capture ?? new(); _acc.Capture = null;
            await tx.RollbackAsync(); _db.ChangeTracker.Clear(); _acc.ResetRuleCache();
        }
        var entries = await ToPreviewAsync(captured.Select(e => (e.Description, e.Date, e.Source, e.Lines.Select(l => (l.AccountId, l.Debit, l.Credit, l.Description, l.PartnerId)).ToList())).ToList());
        return new PreviewResult(title, entries, error, error == null && entries.Count == 0 ? "Giao dịch này không phát sinh bút toán." : note, false);
    }

    private async Task<PreviewResult> ExistingAsync(string title, int? journalId)
    {
        if (journalId == null) return new PreviewResult(title, new(), null, "Chứng từ đã xử lý nhưng không có bút toán liên kết.", true);
        var je = await _db.JournalEntries.AsNoTracking().Include(j => j.Lines).FirstOrDefaultAsync(j => j.Id == journalId);
        if (je == null) return new PreviewResult(title, new(), null, "Không tìm thấy bút toán liên kết.", true);
        var entries = await ToPreviewAsync(new() { (je.Description + $" ({je.Number})", je.Date, je.Source, je.Lines.Select(l => (l.AccountId, l.Debit, l.Credit, l.Description, l.PartnerId)).ToList()) });
        return new PreviewResult(title, entries, null, "Chứng từ đã ghi sổ – đây là bút toán thực tế.", true);
    }

    private async Task<List<PreviewEntry>> ToPreviewAsync(List<(string Desc, DateTime Date, JournalSource Source, List<(int AccountId, decimal Debit, decimal Credit, string? Desc, int? PartnerId)> Lines)> raw)
    {
        var accIds = raw.SelectMany(r => r.Lines.Select(l => l.AccountId)).Distinct().ToList();
        var partnerIds = raw.SelectMany(r => r.Lines.Where(l => l.PartnerId != null).Select(l => l.PartnerId!.Value)).Distinct().ToList();
        var accounts = await _db.Accounts.AsNoTracking().Where(a => accIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id);
        var partners = await _db.Partners.IgnoreQueryFilters().AsNoTracking().Where(p => partnerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name);
        return raw.Select(r => new PreviewEntry(r.Desc, r.Date, r.Source.GetDisplayName(), r.Lines.OrderByDescending(l => l.Debit > 0).ThenBy(l => accounts.GetValueOrDefault(l.AccountId)?.Code)
            .Select(l => new PreviewLine(accounts.GetValueOrDefault(l.AccountId)?.Code ?? "?", accounts.GetValueOrDefault(l.AccountId)?.Name ?? "", l.Debit, l.Credit, l.Desc, l.PartnerId != null ? partners.GetValueOrDefault(l.PartnerId.Value) : null)).ToList())).ToList();
    }
}
