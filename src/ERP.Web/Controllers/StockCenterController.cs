using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>Quản lý kho: báo cáo nhập xuất tồn, lịch sử vị trí, hàng theo serial, bàn giao ca, giá trung bình tháng, tham số phân hệ kho</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales + "," + AppRoles.Purchasing + "," + AppRoles.Warehouse + "," + AppRoles.Production)]
public class StockCenterController : ErpControllerBase
{
    private readonly StockReportTables _rpt; private readonly StockCenterService _svc; private readonly SettingsService _set;
    public StockCenterController(ErpDbContext db, StockReportTables rpt, StockCenterService svc, SettingsService set) : base(db) { _rpt = rpt; _svc = svc; _set = set; }
    private bool CanWrite => User.InAny(AppRoles.WarehouseTeam + "," + AppRoles.Accountant);
    private string Company => HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.CompanyName;

    private IActionResult Show(ReportTable t, bool export)
    {
        t.Nav = "_StockNav";
        if (!export) return View("~/Views/AssetReports/Table.cshtml", t);
        var sub = new List<string> { Company }; sub.AddRange(t.Sub);
        return File(ReportExport.Xlsx(t.ExportName, t.Title, sub, t.Cols.Select(c => new ReportExport.Col(c.Header, c.Kind)).ToList(), t.Rows, t.Totals),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{t.ExportName}_{DateTime.Now:yyyyMMdd}.xlsx");
    }

    private static AssetQuery Q(DateTime? from, DateTime? to, int? year, int? month, DateTime? at, string? type, int? warehouseId, string? item) =>
        AssetQuery.Create(from ?? new DateTime((to ?? DateTime.Today).Year, (to ?? DateTime.Today).Month, 1), to, year, month, at, null, null, type, null, warehouseId, item);

    // ------------------------------------------------------------------ báo cáo
    public async Task<IActionResult> Monthly(int? year, int? month, int? warehouseId, string? item, bool export = false) => Show(await _rpt.SummaryAsync(Q(null, null, year, month, null, null, warehouseId, item), "Monthly", "BÁO CÁO TỔNG HỢP TỒN KHO THEO THÁNG", "Tong_hop_ton_kho_theo_thang", true), export);
    public async Task<IActionResult> Total(DateTime? from, DateTime? to, int? warehouseId, string? item, bool export = false) => Show(await _rpt.SummaryAsync(Q(from, to, null, null, null, null, warehouseId, item), "Total", "BÁO CÁO TỔNG HỢP NHẬP XUẤT TỒN THEO TỔNG KHO", "Tong_hop_NXT_tong_kho", false), export);
    public async Task<IActionResult> Matrix(DateTime? from, DateTime? to, int? warehouseId, string? item, bool export = false) => Show(await _rpt.MatrixAsync(Q(from, to, null, null, null, null, warehouseId, item)), export);
    public async Task<IActionResult> Area(DateTime? from, DateTime? to, int? warehouseId, bool export = false) => Show(await _rpt.AreaAsync(Q(from, to, null, null, null, null, warehouseId, null)), export);
    public async Task<IActionResult> Value(DateTime? at, int? warehouseId, string? item, bool export = false) => Show(await _rpt.ValueAsync(Q(null, null, null, null, at, null, warehouseId, item)), export);
    public async Task<IActionResult> History(DateTime? from, DateTime? to, int? warehouseId, string? item, string? type, bool export = false) => Show(await _rpt.HistoryAsync(Q(from, to, null, null, null, type, warehouseId, item)), export);
    public async Task<IActionResult> MultiCard(DateTime? from, DateTime? to, int? warehouseId, string? item, bool export = false) => Show(await _rpt.MultiCardAsync(Q(from, to, null, null, null, null, warehouseId, item)), export);
    public async Task<IActionResult> Receipts(DateTime? from, DateTime? to, int? warehouseId, string? item, bool export = false) => Show(await _rpt.DocListAsync(Q(from, to, null, null, null, null, warehouseId, item), InvDocType.Receipt), export);
    public async Task<IActionResult> Issues(DateTime? from, DateTime? to, int? warehouseId, string? item, bool export = false) => Show(await _rpt.DocListAsync(Q(from, to, null, null, null, null, warehouseId, item), InvDocType.Issue), export);
    public async Task<IActionResult> Slow(DateTime? at, int? warehouseId, string? item, string? days, bool export = false) => Show(await _rpt.SlowAsync(Q(null, null, null, null, at, days, warehouseId, item)), export);

    // ------------------------------------------------------------------ lịch sử vị trí hàng hóa
    public async Task<IActionResult> BinHistory(DateTime? from, DateTime? to, int? warehouseId, string? item, bool export = false)
    {
        var q = Q(from ?? DateTime.Today.AddMonths(-1), to, null, null, null, null, warehouseId, item);
        var t = new ReportTable { Action = "BinHistory", Title = "QUẢN LÝ LỊCH SỬ VỊ TRÍ HÀNG HÓA", ExportName = "Lich_su_vi_tri_hang_hoa", Query = q, Filters = TFilter.Range | TFilter.Warehouse | TFilter.ItemSearch, Nav = "_StockNav" };
        t.Warehouses = (await Db.Warehouses.OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync()).Select(w => (w.Id.ToString(), $"{w.Code} – {w.Name}")).ToList();
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}");
        t.Cols = new() { new("Thời gian", FieldKind.Text), new("Kho", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("Số lô", FieldKind.Text), new("Từ vị trí", FieldKind.Text), new("Đến vị trí", FieldKind.Text), new("Số lượng", FieldKind.Qty), new("Nguồn phát sinh", FieldKind.Text), new("Người thực hiện", FieldKind.Text) };
        var logs = Db.BinMoveLogs.AsNoTracking().Include(l => l.Item).Include(l => l.Warehouse).Include(l => l.FromBin).Include(l => l.ToBin).Where(l => l.Date >= q.From && l.Date < q.To.AddDays(1));
        if (warehouseId != null) logs = logs.Where(l => l.WarehouseId == warehouseId);
        var tk = (q.ItemQuery ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        decimal tot = 0;
        foreach (var l in (await logs.OrderByDescending(l => l.Date).ThenByDescending(l => l.Id).Take(2000).ToListAsync()).Where(l => tk.Length == 0 || tk.Any(x => l.Item!.Code.Contains(x, StringComparison.OrdinalIgnoreCase) || l.Item.Name.Contains(x, StringComparison.OrdinalIgnoreCase))))
        { tot += l.Quantity; t.Add(new object?[] { l.Date.ToString("dd/MM/yyyy HH:mm"), l.Warehouse?.Code, l.Item?.Code, l.Item?.Name, l.LotNo, l.FromBin?.Code ?? "(chưa gán / bên ngoài)", l.ToBin?.Code ?? "(xuất khỏi vị trí)", l.Quantity, l.Source, l.CreatedBy }); }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, tot, null, null };
        t.Note = "Ghi nhận từ: chuyển vị trí, công việc cất hàng, phiếu nhập / xuất / chuyển kho có chỉ định vị trí.";
        return Show(t, export);
    }

    // ------------------------------------------------------------------ hàng hóa theo serial
    public async Task<IActionResult> Serials(string? serial, int? warehouseId, bool all = false, bool export = false)
    {
        var q = Q(null, null, null, null, null, null, warehouseId, null);
        var t = new ReportTable { Action = "Serials", Title = "QUẢN LÝ HÀNG HÓA THEO SERIAL", ExportName = "Hang_hoa_theo_serial", Query = q, Filters = TFilter.Warehouse, Nav = "_StockNav" };
        t.Warehouses = (await Db.Warehouses.OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync()).Select(w => (w.Id.ToString(), $"{w.Code} – {w.Name}")).ToList();
        t.Cols = new() { new("Số serial", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("Kho", FieldKind.Text), new("Ngày nhập", FieldKind.Date), new("Số lượng", FieldKind.Qty), new("Giá trị", FieldKind.Money), new("Chứng từ nhập", FieldKind.Text), new("Hết bảo hành", FieldKind.Date), new("Tình trạng", FieldKind.Text) };
        var lots = Db.StockLots.AsNoTracking().Include(l => l.Item).Include(l => l.Warehouse).Where(l => l.Item!.TrackMode == TrackMode.Serial);
        if (warehouseId != null) lots = lots.Where(l => l.WarehouseId == warehouseId);
        if (!all) lots = lots.Where(l => l.Quantity > 0);
        if (!string.IsNullOrWhiteSpace(serial)) lots = lots.Where(l => l.LotNo.Contains(serial) || l.Item!.Code.Contains(serial));
        t.Sub.Add(all ? "Gồm cả serial đã xuất" : "Serial còn trong kho");
        t.Selects.Add(new FilterSelect("all", "Hiển thị", new() { ("false", "Còn tồn"), ("true", "Cả đã xuất") }, all ? "true" : "false"));
        decimal tq = 0, tv = 0;
        foreach (var l in await lots.OrderBy(l => l.Item!.Code).ThenBy(l => l.LotNo).Take(2000).ToListAsync())
        {
            var warranty = l.Item!.WarrantyMonths > 0 ? (DateTime?)l.ReceivedDate.AddMonths(l.Item.WarrantyMonths) : null;
            tq += l.Quantity; tv += l.Quantity * l.UnitCost;
            t.Add(new object?[] { l.LotNo, l.Item.Code, l.Item.Name, l.Warehouse?.Code, l.ReceivedDate, l.Quantity, l.Quantity * l.UnitCost, l.SourceDoc, warranty, l.Quantity > 0 ? "Trong kho" : "Đã xuất" }, $"/Stock/Trace?lot={Uri.EscapeDataString(l.LotNo)}&itemId={l.ItemId}");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, tq, tv, null, null, null };
        t.Note = "Hàng theo dõi theo serial: mỗi số serial là một lô số lượng 1. Khai báo cách theo dõi ở danh mục hàng hóa.";
        return Show(t, export);
    }

    // ------------------------------------------------------------------ bàn giao ca
    public async Task<IActionResult> Handovers(DateTime? from, DateTime? to, int? warehouseId)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-1)).Date;
        var q = Db.ShiftHandovers.Include(h => h.Warehouse).Where(h => h.Date >= f && h.Date <= t);
        if (warehouseId != null) q = q.Where(h => h.WarehouseId == warehouseId);
        ViewBag.From = f; ViewBag.To = t; ViewBag.WarehouseId = warehouseId; ViewBag.Whs = await WarehousesAsync(warehouseId); ViewBag.CanWrite = CanWrite;
        ViewBag.Users = await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => u.FullName).ToListAsync();
        return View(await q.OrderByDescending(h => h.HandedAt).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> HandoverCreate(int warehouseId, string shift, string toUser, string? note, bool includeStock = true)
    {
        if (!CanWrite) return Denied();
        try { var h = await _svc.CreateHandoverAsync(warehouseId, shift, toUser, note, includeStock); Success($"Đã lập biên bản bàn giao ca {h.Number}."); return RedirectToAction(nameof(HandoverDetails), new { id = h.Id }); }
        catch (BusinessException ex) { Error(ex.Message); return RedirectToAction(nameof(Handovers)); }
    }

    public async Task<IActionResult> HandoverDetails(int id)
    {
        var h = await Db.ShiftHandovers.Include(x => x.Warehouse).Include(x => x.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(x => x.Id == id);
        if (h == null) return NotFound();
        ViewBag.CanWrite = CanWrite; ViewBag.Company = Company;
        return View(h);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> HandoverReceive(int id, [Bind(Prefix = "counted")] Dictionary<int, decimal?>? counted, string? note)
    {
        if (!CanWrite) return Denied();
        try { await _svc.ReceiveHandoverAsync(id, counted ?? new(), note); Success("Đã xác nhận nhận ca."); } catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(HandoverDetails), new { id });
    }

    // ------------------------------------------------------------------ job chạy giá trung bình tháng
    public async Task<IActionResult> AvgCostJob(int? runId, bool export = false)
    {
        if (runId != null) return Show(await _rpt.AvgCostAsync(runId.Value), export);
        ViewBag.CanWrite = CanWrite; var last = DateTime.Today.AddMonths(-1);
        ViewBag.Year = last.Year; ViewBag.Month = last.Month;
        return View("AvgCostJobList", await Db.AvgCostRuns.OrderByDescending(r => r.Year).ThenByDescending(r => r.Month).ThenByDescending(r => r.Id).Take(60).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RunAvgCost(int year, int month)
    {
        if (!CanWrite) return Denied();
        try { var r = await _svc.RunAvgCostJobAsync(year, month); Success($"Đã tính giá trung bình tháng {month:00}/{year}: {r.ItemCount} mặt hàng."); return RedirectToAction(nameof(AvgCostJob), new { runId = r.Id }); }
        catch (BusinessException ex) { Error(ex.Message); return RedirectToAction(nameof(AvgCostJob)); }
    }

    // ------------------------------------------------------------------ tham số phân hệ kho
    public static readonly (string Key, string Label, string Kind, string? Hint)[] SettingFields =
    {
        ("Inventory.RequestApproval", "Yêu cầu kho phải được duyệt trước khi thực hiện", "bool", "Tắt: yêu cầu tự động ở trạng thái đã duyệt ngay khi gửi"),
        ("Inventory.PickStrategy", "Nguyên tắc gợi ý lô khi lấy hàng", "pick", "FEFO: hết hạn trước xuất trước · FIFO: nhập trước xuất trước"),
        ("Inventory.SlowMovingDays", "Số ngày không xuất để coi là chậm luân chuyển", "number", "Mặc định của báo cáo hàng chậm luân chuyển (mặc định 90)"),
    };

    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant + "," + AppRoles.Warehouse + "," + AppRoles.Director)]
    public async Task<IActionResult> Settings()
    {
        var vals = new Dictionary<string, string>(); foreach (var f in SettingFields) vals[f.Key] = await _set.GetAsync(f.Key, f.Key == "Inventory.RequestApproval" ? "true" : f.Key == "Inventory.PickStrategy" ? "fefo" : "90");
        ViewBag.Values = vals; ViewBag.CanEdit = User.InAny(AppRoles.Admin + "," + AppRoles.Accountant + "," + AppRoles.Warehouse);
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant + "," + AppRoles.Warehouse)]
    public async Task<IActionResult> SaveSettings(IFormCollection form)
    {
        foreach (var f in SettingFields)
        {
            var v = f.Kind == "bool" ? (form[f.Key].Contains("true") ? "true" : "false") : form[f.Key].ToString().Trim();
            if (f.Kind == "number" && (!int.TryParse(v, out var n) || n < 1 || n > 3650)) { Error($"{f.Label}: nhập số ngày từ 1 đến 3650."); return RedirectToAction(nameof(Settings)); }
            if (f.Kind == "pick" && v != "fefo" && v != "fifo") v = "fefo";
            await _set.SetAsync(f.Key, v);
        }
        Success("Đã lưu tham số phân hệ kho."); return RedirectToAction(nameof(Settings));
    }
}
