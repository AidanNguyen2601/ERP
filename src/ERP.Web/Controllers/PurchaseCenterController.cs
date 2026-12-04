using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>Mua hàng: nhập hàng về kho, báo cáo mua hàng, lịch sử giá, cấu hình quy trình mua hàng</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Purchasing + "," + AppRoles.Warehouse)]
public class PurchaseCenterController : ErpControllerBase
{
    private readonly PurchaseReportService _rpt; private readonly SettingsService _set;
    public PurchaseCenterController(ErpDbContext db, PurchaseReportService rpt, SettingsService set) : base(db) { _rpt = rpt; _set = set; }
    private string Company => HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.CompanyName;

    private IActionResult Show(ReportTable t, bool export)
    {
        t.Nav = "_PurchNav";
        if (!export) return View("~/Views/AssetReports/Table.cshtml", t);
        var sub = new List<string> { Company }; sub.AddRange(t.Sub);
        return File(ReportExport.Xlsx(t.ExportName, t.Title, sub, t.Cols.Select(c => new ReportExport.Col(c.Header, c.Kind)).ToList(), t.Rows, t.Totals),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{t.ExportName}_{DateTime.Now:yyyyMMdd}.xlsx");
    }

    private static AssetQuery Q(DateTime? from, DateTime? to, int? year, DateTime? at, string? type, int? warehouseId, string? item, int? vendorId, string? department = null) =>
        AssetQuery.Create(from ?? new DateTime((to ?? DateTime.Today).Year, (to ?? DateTime.Today).Month, 1), to, year, null, at, null, department, type, null, warehouseId, item, vendorId);

    // ------------------------------------------------------------------ báo cáo
    public async Task<IActionResult> Requisitions(DateTime? from, DateTime? to, string? type, string? item, string? department, bool export = false) => Show(await _rpt.RequisitionsAsync(Q(from, to, null, null, type, null, item, null, department)), export);
    public async Task<IActionResult> Journal(DateTime? from, DateTime? to, int? vendorId, bool export = false) => Show(await _rpt.JournalAsync(Q(from, to, null, null, null, null, null, vendorId)), export);
    public async Task<IActionResult> ReceiptReport(DateTime? from, DateTime? to, int? warehouseId, int? vendorId, string? item, bool export = false) => Show(await _rpt.ReceiptsAsync(Q(from, to, null, null, null, warehouseId, item, vendorId)), export);
    public async Task<IActionResult> Execution(DateTime? from, DateTime? to, int? vendorId, string? type, bool export = false) => Show(await _rpt.ExecutionAsync(Q(from ?? DateTime.Today.AddMonths(-3), to, null, null, type, null, null, vendorId)), export);
    public async Task<IActionResult> PayableDetail(DateTime? at, int? vendorId, bool export = false) => Show(await _rpt.PayableDetailAsync(Q(null, null, null, at, null, null, null, vendorId)), export);
    public async Task<IActionResult> Ledger(DateTime? from, DateTime? to, int? vendorId, string? item, bool export = false) => Show(await _rpt.LedgerAsync(Q(from, to, null, null, null, null, item, vendorId)), export);
    public async Task<IActionResult> ByItemVendor(DateTime? from, DateTime? to, int? vendorId, string? item, bool export = false) => Show(await _rpt.ByItemVendorAsync(Q(from, to, null, null, null, null, item, vendorId)), export);
    public async Task<IActionResult> Statistics(int? year, int? vendorId, bool export = false) => Show(await _rpt.StatisticsAsync(Q(null, null, year, null, null, null, null, vendorId)), export);
    public async Task<IActionResult> PriceHistory(DateTime? from, DateTime? to, int? vendorId, string? item, bool export = false) => Show(await _rpt.PriceHistoryAsync(Q(from ?? DateTime.Today.AddYears(-1), to, null, null, null, null, item, vendorId)), export);
    public async Task<IActionResult> Variance(DateTime? from, DateTime? to, int? vendorId, string? item, bool export = false) => Show(await _rpt.VarianceAsync(Q(from ?? DateTime.Today.AddMonths(-3), to, null, null, null, null, item, vendorId)), export);

    // ------------------------------------------------------------------ nhập hàng về kho
    public async Task<IActionResult> GoodsReceipts(DateTime? from, DateTime? to, int? vendorId, int? warehouseId)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-1)).Date;
        var docs = Db.InventoryDocs.AsNoTracking().Include(d => d.Warehouse).Include(d => d.Partner).Include(d => d.Lines).Where(d => d.Type == InvDocType.Receipt && d.Origin == DocOrigin.Purchase && d.Date >= f && d.Date <= t);
        if (vendorId != null) docs = docs.Where(d => d.PartnerId == vendorId);
        if (warehouseId != null) docs = docs.Where(d => d.WarehouseId == warehouseId);
        ViewBag.From = f; ViewBag.To = t; ViewBag.VendorId = vendorId; ViewBag.WarehouseId = warehouseId; ViewBag.Vendors = await VendorsAsync(vendorId); ViewBag.Whs = await WarehousesAsync(warehouseId);
        ViewBag.CanReceive = User.InAny(AppRoles.PurchaseTeam + "," + AppRoles.Warehouse);
        // đơn mua đã duyệt đang chờ nhập kho
        ViewBag.Pending = await Db.PurchaseOrders.AsNoTracking().Include(p => p.Vendor).Include(p => p.Lines).Where(p => p.Status == PoStatus.Approved || p.Status == PoStatus.PartiallyReceived).OrderBy(p => p.ExpectedDate).Take(50).ToListAsync();
        return View(await docs.OrderByDescending(d => d.Date).ThenByDescending(d => d.Id).Take(300).ToListAsync());
    }

    // ------------------------------------------------------------------ cấu hình
    public record CfgField(string Key, string Label, string Kind, string Default, string? Hint = null);

    private static readonly Dictionary<string, (string Title, string Intro, CfgField[] Fields)> Pages = new()
    {
        ["Process"] = ("Cấu hình quy trình mua hàng", "Quy trình: Đề nghị mua hàng → (báo giá RFQ) → Đơn mua → Duyệt → Nhập kho → Hóa đơn mua → Thanh toán. Luồng duyệt nhiều cấp theo giá trị khai báo ở Quy tắc phê duyệt.", new CfgField[]
        {
            new("Purchase.RequireRequisition", "Đơn mua bắt buộc lập từ đề nghị mua hàng đã duyệt", "bool", "false", "Bật: không cho lập đơn mua thủ công; chỉ tạo đơn từ đề nghị mua hàng (hoặc RFQ)"),
            new("Purchase.ApproveAllOrders", "Mọi đơn mua đều phải duyệt trước khi nhập hàng", "bool", "false", "Bật: kể cả đơn dưới ngưỡng duyệt cũng phải Ban Giám đốc / luồng duyệt xác nhận"),
        }),
        ["AutoReceive"] = ("Cấu hình luồng nhập kho tự động (GR)", "Khi đơn mua được duyệt, hệ thống có thể tự lập phiếu nhập kho (Nợ 15x / Có 331) cho toàn bộ phần hàng tồn kho còn lại và tạo luôn hóa đơn mua nháp. Dùng cho nhà cung cấp giao hàng đầy đủ, đúng hạn.", new CfgField[]
        {
            new("Purchase.AutoReceiveOnApprove", "Tự động nhập kho khi đơn mua được duyệt", "bool", "false", "Phiếu nhập ghi sổ ngay theo số lượng đặt, vào kho nhận hàng của đơn, ngày hôm nay"),
            new("Purchase.AutoInvoiceDraft", "Tự động lập hóa đơn mua nháp sau khi nhập kho", "bool", "false", "Hóa đơn ở trạng thái nháp, kế toán bổ sung số hóa đơn rồi ghi sổ"),
        }),
        ["PriceVariance"] = ("Cấu hình tham số chênh lệch giá PR/PO", "Kiểm soát đơn giá đơn mua so với giá dự kiến trên đề nghị mua hàng (PR) và so với bảng giá mua. Khi gửi duyệt đơn mua mà đơn giá vượt dung sai: “Phải duyệt” chuyển đơn sang chờ Ban Giám đốc duyệt; “Chặn” không cho gửi duyệt.", new CfgField[]
        {
            new("Purchase.PriceVarianceAction", "Đơn giá PO vượt giá dự kiến PR", "action", "off"),
            new("Purchase.PriceVarianceTolerancePct", "Dung sai chênh lệch PR / PO (%)", "number", "10", "Đơn giá PO cao hơn giá dự kiến PR quá tỷ lệ này mới bị xử lý"),
            new("Purchase.PriceListAction", "Đơn giá PO vượt bảng giá mua", "action", "off"),
            new("Purchase.PriceListTolerancePct", "Dung sai so với bảng giá mua (%)", "number", "5"),
        }),
    };

    public async Task<IActionResult> Process() => await CfgAsync("Process");
    public async Task<IActionResult> AutoReceive() => await CfgAsync("AutoReceive");
    public async Task<IActionResult> PriceVariance() => await CfgAsync("PriceVariance");

    private async Task<IActionResult> CfgAsync(string page)
    {
        var p = Pages[page]; var vals = new Dictionary<string, string>(); foreach (var f in p.Fields) vals[f.Key] = await _set.GetAsync(f.Key, f.Default);
        ViewBag.Page = page; ViewBag.Title2 = p.Title; ViewBag.Intro = p.Intro; ViewBag.Fields = p.Fields; ViewBag.Values = vals; ViewBag.CanEdit = User.InAny(AppRoles.Admin + "," + AppRoles.Accountant + "," + AppRoles.Purchasing);
        return View("Config");
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant + "," + AppRoles.Purchasing)]
    public async Task<IActionResult> SaveConfig(string page, IFormCollection form)
    {
        if (!Pages.TryGetValue(page, out var p)) return NotFound();
        foreach (var f in p.Fields)
        {
            var v = f.Kind == "bool" ? (form[f.Key].Contains("true") ? "true" : "false") : form[f.Key].ToString().Trim();
            if (f.Kind == "number" && (!decimal.TryParse(v, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var n) || n < 0 || n > 1000)) { Error($"{f.Label}: nhập số từ 0 đến 1000."); return RedirectToAction(page); }
            if (f.Kind == "action" && v is not ("off" or "approve" or "block")) v = "off";
            await _set.SetAsync(f.Key, v);
        }
        Success("Đã lưu cấu hình."); return RedirectToAction(page);
    }
}
