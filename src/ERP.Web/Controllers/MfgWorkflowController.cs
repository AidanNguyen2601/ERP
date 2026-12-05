using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>Quản lý sản xuất: yêu cầu sản xuất, xác nhận sản lượng, lệnh kế hoạch (MRP), liên nhà máy, chốt WIP; báo cáo sản xuất, điều độ và giá thành</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Production + "," + AppRoles.Sales)]
public class MfgWorkflowController : ErpControllerBase
{
    private readonly MfgCenterService _svc; private readonly MfgReportService _rpt;
    public MfgWorkflowController(ErpDbContext db, MfgCenterService svc, MfgReportService rpt) : base(db) { _svc = svc; _rpt = rpt; }
    private bool CanProduce => User.InAny(AppRoles.ProductionTeam);
    private bool CanDecide => User.InAny(AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Production);
    private string Company => HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.CompanyName;

    private IActionResult Show(ReportTable t, bool export)
    {
        t.Nav = "_MfgCenterNav";
        if (!export) return View("~/Views/AssetReports/Table.cshtml", t);
        var sub = new List<string> { Company }; sub.AddRange(t.Sub);
        return File(ReportExport.Xlsx(t.ExportName, t.Title, sub, t.Cols.Select(c => new ReportExport.Col(c.Header, c.Kind)).ToList(), t.Rows, t.Totals), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{t.ExportName}_{DateTime.Now:yyyyMMdd}.xlsx");
    }

    private static AssetQuery Q(DateTime? from, DateTime? to, int? year, int? month, DateTime? at, string? type, string? item) =>
        AssetQuery.Create(from ?? new DateTime((to ?? DateTime.Today).Year, (to ?? DateTime.Today).Month, 1), to, year, month, at, null, null, type, null, null, item);

    // ------------------------------------------------------------------ báo cáo
    public async Task<IActionResult> Production(DateTime? from, DateTime? to, string? type, string? item, bool export = false) => Show(await _rpt.ProductionAsync(Q(from, to, null, null, null, type, item)), export);
    public async Task<IActionResult> PlanVsActual(DateTime? from, DateTime? to, bool export = false) => Show(await _rpt.PlanVsActualAsync(Q(from, to, null, null, null, null, null)), export);
    public async Task<IActionResult> OutsourceRecon(DateTime? from, DateTime? to, int? vendorId, bool export = false) => Show(await _rpt.OutsourceReconAsync(AssetQuery.Create(from ?? DateTime.Today.AddMonths(-3), to, null, null, null, null, null, null, null, null, null, vendorId)), export);
    public async Task<IActionResult> QuoteActual(DateTime? from, DateTime? to, bool export = false) => Show(await _rpt.QuoteActualAsync(AssetQuery.Create(from ?? DateTime.Today.AddMonths(-3), to, null, null, null, null, null, null, null, null, null)), export);
    public async Task<IActionResult> QuoteActualByCustomer(DateTime? from, DateTime? to, bool export = false) => Show(await _rpt.QuoteActualByCustomerAsync(AssetQuery.Create(from ?? DateTime.Today.AddMonths(-3), to, null, null, null, null, null, null, null, null, null)), export);
    public async Task<IActionResult> RollPlan(bool export = false) => Show(await _rpt.RollPlanAsync(AssetQuery.Create(DateTime.Today, null, null, null, null, null, null, null, null, null, null)), export);
    public async Task<IActionResult> Complaints(DateTime? from, DateTime? to, bool export = false) => Show(await _rpt.ComplaintsAsync(AssetQuery.Create(from ?? DateTime.Today.AddMonths(-6), to, null, null, null, null, null, null, null, null, null)), export);
    public async Task<IActionResult> ComplaintLots(DateTime? from, DateTime? to, bool export = false) => Show(await _rpt.ComplaintLotsAsync(AssetQuery.Create(from ?? DateTime.Today.AddMonths(-6), to, null, null, null, null, null, null, null, null, null)), export);
    public async Task<IActionResult> Alerts(bool export = false) => Show(await _rpt.AlertsAsync(Q(null, null, null, null, null, null, null)), export);
    public async Task<IActionResult> CapacityCalendar(DateTime? from, DateTime? to, bool export = false) => Show(await _rpt.CapacityCalendarAsync(Q(from, to ?? (from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).AddMonths(1).AddDays(-1), null, null, null, null, null)), export);
    public async Task<IActionResult> CapacityLoad(DateTime? from, DateTime? to, bool export = false) => Show(await _rpt.CapacityLoadAsync(Q(from, to ?? (from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).AddMonths(1).AddDays(-1), null, null, null, null, null)), export);
    public async Task<IActionResult> OrderCheck(string? type, bool export = false) => Show(await _rpt.OrderCheckAsync(Q(null, null, null, null, null, type, null)), export);
    public async Task<IActionResult> PlannedCost(string? item, bool export = false) => Show(await _rpt.PlannedCostAsync(Q(null, null, null, null, null, null, item)), export);
    public async Task<IActionResult> Wip(int? year, int? month, bool export = false) => Show(await _rpt.WipAsync(Q(null, null, year ?? DateTime.Today.AddMonths(-1).Year, month ?? DateTime.Today.AddMonths(-1).Month, null, null, null)), export);

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant + "," + AppRoles.Production)]
    public async Task<IActionResult> RunWip(int year, int month)
    {
        try { var (n, total, gl) = await _svc.RunWipAsync(year, month); Success($"Đã chốt WIP tháng {month:00}/{year}: {n} lệnh, tổng {total.ToMoney()} đ (TK 154 trên sổ cái {gl.ToMoney()} đ)."); }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Wip), new { year, month });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant)]
    public async Task<IActionResult> CarryOverWip(int year, int month)
    {
        try { var d = await _svc.CarryOverWipAsync(year, month); Success($"Đã kết chuyển WIP tháng {month:00}/{year}: chênh lệch {d.ToMoney()} đ giữa TK 154 và WIP theo lệnh."); }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Wip), new { year, month });
    }

    // ------------------------------------------------------------------ yêu cầu sản xuất
    public async Task<IActionResult> Requests(ProdRequestStatus? status, DateTime? from, DateTime? to)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-3)).Date;
        var q = Db.ProductionRequests.AsNoTracking().Include(r => r.Item).Where(r => r.Date >= f && r.Date <= t); if (status != null) q = q.Where(r => r.Status == status);
        ViewBag.From = f; ViewBag.To = t; ViewBag.Status = status; ViewBag.CanDecide = CanDecide; ViewBag.CanProduce = CanProduce;
        ViewBag.Items = (await Db.Items.Where(i => i.IsActive && (i.Type == ItemType.FinishedGood || i.Type == ItemType.SemiFinished)).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync()).Select(i => (i.Id, $"{i.Code} – {i.Name}")).ToList();
        ViewBag.Types = (await Db.MfgOrderTypes.Where(x => x.IsActive).OrderBy(x => x.Code).Select(x => new { x.Id, x.Code, x.Name }).ToListAsync()).Select(x => (x.Id, $"{x.Code} – {x.Name}")).ToList();
        ViewBag.Sos = (await Db.SalesOrders.Include(o => o.Customer).Where(o => o.Status == SoStatus.Confirmed || o.Status == SoStatus.PartiallyDelivered || o.Status == SoStatus.Draft).OrderByDescending(o => o.Date).Take(150).ToListAsync()).Select(o => (o.Id, $"{o.Number} – {o.Customer?.Name}")).ToList();
        ViewBag.Orders = await Db.ProductionOrders.AsNoTracking().Where(p => p.Note != null && p.Note.StartsWith("Theo yêu cầu sản xuất")).ToDictionaryAsync(p => p.Id, p => p.Number);
        return View(await q.OrderByDescending(r => r.Date).ThenByDescending(r => r.Id).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestSave(ProductionRequest m)
    {
        try { var r = await _svc.CreateRequestAsync(new ProductionRequest { Date = m.Date, ItemId = m.ItemId, Quantity = m.Quantity, RequiredDate = m.RequiredDate, SalesOrderId = m.SalesOrderId, MfgOrderTypeId = m.MfgOrderTypeId, Priority = m.Priority, Reason = m.Reason }); Success($"Đã gửi yêu cầu sản xuất {r.Number}, chờ duyệt."); }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Requests));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestDecide(int id, bool approve, string? note)
    {
        if (!CanDecide) return Denied();
        try { await _svc.DecideRequestAsync(id, approve, note); Success(approve ? "Đã duyệt yêu cầu sản xuất." : "Đã từ chối yêu cầu."); } catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Requests));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestConvert(int id)
    {
        if (!CanProduce) return Denied();
        try { var po = await _svc.ConvertRequestAsync(id); Success($"Đã lập lệnh sản xuất {po.Number} từ yêu cầu."); return RedirectToAction("Details", "Production", new { id = po.Id }); }
        catch (BusinessException ex) { Error(ex.Message); return RedirectToAction(nameof(Requests)); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestCancel(int id)
    {
        try { await _svc.CancelRequestAsync(id); Success("Đã hủy yêu cầu."); } catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Requests));
    }

    // ------------------------------------------------------------------ xác nhận sản xuất
    public async Task<IActionResult> Confirmations(DateTime? from, DateTime? to, bool all = false)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddDays(-14)).Date;
        var q = Db.ProductionOutputs.AsNoTracking().Include(o => o.ProductionOrder).ThenInclude(p => p!.Item).Include(o => o.WorkCenter).Include(o => o.Operation).Where(o => o.Date >= f && o.Date <= t); if (!all) q = q.Where(o => !o.Confirmed);
        ViewBag.From = f; ViewBag.To = t; ViewBag.All = all; ViewBag.CanProduce = CanProduce;
        return View(await q.OrderBy(o => o.Date).ThenBy(o => o.Id).Take(500).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(int[] id)
    {
        if (!CanProduce) return Denied();
        var n = await _svc.ConfirmOutputsAsync(id); if (n > 0) Success($"Đã xác nhận {n} dòng sản lượng."); else Error("Chọn dòng sản lượng cần xác nhận.");
        return RedirectToAction(nameof(Confirmations));
    }

    // ------------------------------------------------------------------ lệnh kế hoạch
    public async Task<IActionResult> PlannedOrders(PlannedOrderStatus? status)
    {
        var q = Db.PlannedOrders.AsNoTracking().Include(p => p.Item).AsQueryable(); if (status != null) q = q.Where(p => p.Status == status); else q = q.Where(p => p.Status != PlannedOrderStatus.Cancelled);
        ViewBag.Status = status; ViewBag.CanProduce = CanProduce;
        return View(await q.OrderBy(p => p.Status).ThenBy(p => p.StartDate).ThenBy(p => p.Number).Take(500).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> GeneratePlanned()
    {
        if (!CanProduce) return Denied();
        var n = await _svc.GeneratePlannedOrdersAsync(); if (n > 0) Success($"Đã sinh {n} lệnh kế hoạch từ hoạch định NVL."); else Success("Không có nhu cầu mới: tồn kho, hàng đang về và lệnh kế hoạch hiện có đã đáp ứng.");
        return RedirectToAction(nameof(PlannedOrders));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PlannedAction(int id, string act)
    {
        if (!CanProduce) return Denied();
        try
        {
            if (act == "firm") { await _svc.FirmPlannedAsync(id); Success("Đã chốt lệnh kế hoạch."); }
            else if (act == "cancel") { await _svc.CancelPlannedAsync(id); Success("Đã hủy lệnh kế hoạch."); }
            else if (act == "release") { var doc = await _svc.ReleasePlannedAsync(id); Success($"Đã phát lệnh kế hoạch thành {doc}."); }
        }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(PlannedOrders));
    }

    // ------------------------------------------------------------------ liên nhà máy
    public async Task<IActionResult> InterPlant()
    {
        ViewBag.CanProduce = CanProduce; ViewBag.Branches = await Db.Branches.AsNoTracking().OrderBy(b => b.Code).ToListAsync();
        var names = await Db.Branches.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name); ViewBag.Names = names;
        ViewBag.Log = await Db.InterPlantTransfers.AsNoTracking().Include(t => t.ProductionOrder).OrderByDescending(t => t.CreatedAt).Take(50).ToListAsync();
        var open = new[] { ProductionStatus.Draft, ProductionStatus.PendingApproval, ProductionStatus.Approved, ProductionStatus.Released, ProductionStatus.InProgress };
        return View(await Db.ProductionOrders.AsNoTracking().Include(p => p.Item).Where(p => open.Contains(p.Status)).OrderBy(p => p.BranchId).ThenBy(p => p.StartDate).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int id, int toBranchId, string? reason)
    {
        if (!CanProduce) return Denied();
        try { await _svc.TransferOrderAsync(id, toBranchId, reason); Success("Đã chuyển lệnh sản xuất sang nhà máy khác."); } catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(InterPlant));
    }
}
