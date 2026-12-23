using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Quyền xem các màn hình MES tổng hợp</summary>
public static class MesRoles
{
    public const string View = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance;
}

/// <summary>MES – bảo trì gắn với sản xuất: bảo dưỡng theo giờ chạy, sửa chữa đột xuất sinh từ sự cố dừng máy</summary>
[Authorize(Roles = MesRoles.View)]
public class MesMaintController : ErpControllerBase
{
    private readonly MesMaintenanceService _svc;
    public MesMaintController(ErpDbContext db, MesMaintenanceService svc) : base(db) => _svc = svc;
    private bool CanEdit => User.InAny(AppRoles.MaintenanceTeam);

    public async Task<IActionResult> HourPlans()
    {
        ViewBag.CanEdit = CanEdit;
        var eqs = await Db.Equipments.Include(e => e.WorkCenter).Where(e => e.Status != EquipmentStatus.Retired && e.WorkCenterId != null).OrderBy(e => e.Code).ToListAsync();
        ViewBag.Hours = await _svc.RunHoursAsync(eqs); ViewBag.Equipments = eqs;
        return View(await _svc.HourPlansAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.MaintenanceTeam)]
    public async Task<IActionResult> CreateOrder(int planId)
    {
        var o = await _svc.CreateFromPlanAsync(planId);
        Success($"Đã lập phiếu bảo dưỡng {o.Number}.");
        return RedirectToAction("Details", "MaintenanceOrders", new { id = o.Id });
    }

    public async Task<IActionResult> Breakdowns(DateTime? from, DateTime? to)
    {
        var f = from ?? DateTime.Today.AddDays(-30); var t = to ?? DateTime.Today;
        ViewBag.From = f; ViewBag.To = t; ViewBag.CanEdit = CanEdit;
        return View(await _svc.BreakdownsAsync(f, t));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.MaintenanceTeam)]
    public async Task<IActionResult> Repair(int logId)
    {
        var o = await _svc.RepairFromDowntimeAsync(logId);
        if (o == null) { Error("Chuyền / máy này chưa gắn thiết bị trong hồ sơ bảo trì: gắn thiết bị với chuyền ở Hồ sơ thiết bị rồi lập lại."); return RedirectToAction(nameof(Breakdowns)); }
        Success($"Đã lập yêu cầu sửa chữa {o.Number}.");
        return RedirectToAction("Details", "MaintenanceOrders", new { id = o.Id });
    }
}

/// <summary>MES – kiểm soát tài liệu: bản vẽ, SOP, công thức, tiêu chuẩn có phiên bản và phê duyệt</summary>
[Authorize(Roles = MesRoles.View)]
public class DocsController : ErpControllerBase
{
    private readonly DocControlService _svc;
    public DocsController(ErpDbContext db, DocControlService svc) : base(db) => _svc = svc;
    private bool CanAuthor => User.InAny(AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Quality);
    private bool CanApprove => User.InAny(AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Quality);

    public async Task<IActionResult> Index(ControlledDocKind? kind, ControlledDocStatus? status, string? q)
    {
        ViewBag.CanAuthor = CanAuthor; ViewBag.Kind = kind; ViewBag.Status = status; ViewBag.Q = q;
        var query = Db.ControlledDocs.Include(d => d.Item).AsQueryable();
        if (kind != null) query = query.Where(d => d.Kind == kind);
        if (status != null) query = query.Where(d => d.Status == status);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => d.Code.Contains(q) || d.Title.Contains(q));
        return View(await query.OrderBy(d => d.Code).ThenByDescending(d => d.Version).Take(400).ToListAsync());
    }

    private async Task FillAsync()
    {
        ViewBag.Items = new SelectList(await Db.Items.Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, N = i.Code + " – " + i.Name }).ToListAsync(), "Id", "N");
        ViewBag.Sops = new SelectList(await Db.Sops.OrderBy(s => s.Code).ThenBy(s => s.Version).Select(s => new { s.Id, N = s.Code + " v" + s.Version + " – " + s.Title }).ToListAsync(), "Id", "N");
        ViewBag.Boms = new SelectList(await Db.Boms.OrderBy(b => b.Code).Select(b => new { b.Id, N = b.Code + " (phiên bản " + b.VersionNo + ")" }).ToListAsync(), "Id", "N");
    }

    public async Task<IActionResult> Edit(int? id)
    {
        if (!CanAuthor) return Denied();
        var d = id == null ? new ControlledDoc() : await Db.ControlledDocs.FindAsync(id) ?? throw new BusinessException("Không tìm thấy tài liệu.");
        ViewBag.Id = id; await FillAsync();
        return View(d);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int? id, ControlledDoc model)
    {
        if (!CanAuthor) return Denied();
        var d = await _svc.SaveAsync(id, model);
        Success($"Đã lưu tài liệu {d.Code} phiên bản {d.Version}.");
        return RedirectToAction(nameof(Details), new { id = d.Id });
    }

    public async Task<IActionResult> Details(int id)
    {
        var d = await Db.ControlledDocs.Include(x => x.Item).Include(x => x.Sop).Include(x => x.Bom).FirstOrDefaultAsync(x => x.Id == id);
        if (d == null) return NotFound();
        ViewBag.CanAuthor = CanAuthor; ViewBag.CanApprove = CanApprove; ViewBag.Me = Me; ViewBag.IsAdmin = User.IsInRole(AppRoles.Admin);
        ViewBag.Versions = await Db.ControlledDocs.Where(x => x.Code == d.Code).OrderByDescending(x => x.Version).ToListAsync();
        return View(d);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> NewVersion(int id) { if (!CanAuthor) return Denied(); var n = await _svc.NewVersionAsync(id); Success($"Đã tạo phiên bản {n.Version} (soạn thảo)."); return RedirectToAction(nameof(Edit), new { id = n.Id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(int id) { if (!CanAuthor) return Denied(); await _svc.SubmitAsync(id); Success("Đã gửi duyệt."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, DateTime? effectiveFrom) { if (!CanApprove) return Denied(); await _svc.ApproveAsync(id, effectiveFrom); Success("Đã phê duyệt tài liệu."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string? reason) { if (!CanApprove) return Denied(); await _svc.RejectAsync(id, reason); Success("Đã từ chối tài liệu."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Obsolete(int id) { if (!CanApprove) return Denied(); await _svc.ObsoleteAsync(id); Success("Đã ngừng hiệu lực tài liệu."); return RedirectToAction(nameof(Details), new { id }); }
}

/// <summary>MES – hồ sơ lô điện tử (eBR) của lệnh sản xuất</summary>
[Authorize(Roles = MesRoles.View)]
public class EbrController : ErpControllerBase
{
    private readonly EbrService _svc;
    public EbrController(ErpDbContext db, EbrService svc) : base(db) => _svc = svc;
    private bool CanSign => User.InAny(AppRoles.Admin + "," + AppRoles.Quality);

    public async Task<IActionResult> Index(int? id, string? number)
    {
        ViewBag.CanSign = CanSign;
        ViewBag.Recent = await Db.ProductionOrders.Include(p => p.Item).Where(p => p.Status != ProductionStatus.Draft && p.Status != ProductionStatus.Cancelled).OrderByDescending(p => p.CreatedAt).Take(40).ToListAsync();
        if (id == null && !string.IsNullOrWhiteSpace(number)) id = await Db.ProductionOrders.Where(p => p.Number == number.Trim()).Select(p => (int?)p.Id).FirstOrDefaultAsync();
        return View(id == null ? null : await _svc.CompileAsync(id.Value));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Quality)]
    public async Task<IActionResult> Sign(int id, string? remarks)
    {
        await _svc.SignAsync(id, remarks);
        Success("Đã ký duyệt hồ sơ lô điện tử.");
        return RedirectToAction(nameof(Index), new { id });
    }
}

/// <summary>MES – phân tích hiệu suất: OEE, sản lượng so với kế hoạch, Pareto dừng máy, chất lượng</summary>
[Authorize(Roles = MesRoles.View)]
public class AnalyticsController : ErpControllerBase
{
    private readonly AnalyticsService _svc;
    public AnalyticsController(ErpDbContext db, AnalyticsService svc) : base(db) => _svc = svc;

    private void SetViewRange(DateTime? from, DateTime? to) { ViewBag.From = from ?? DateTime.Today.AddDays(-30); ViewBag.To = to ?? DateTime.Today; }

    public async Task<IActionResult> Oee(DateTime? from, DateTime? to, string basis = "active", int? workCenterId = null)
    {
        SetViewRange(from, to); ViewBag.Basis = basis; ViewBag.WorkCenterId = workCenterId;
        ViewBag.Centers = new SelectList(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, N = w.Code + " – " + w.Name }).ToListAsync(), "Id", "N", workCenterId);
        if (workCenterId != null) ViewBag.Trend = await _svc.OeeTrendAsync(workCenterId.Value, (DateTime)ViewBag.From, (DateTime)ViewBag.To);
        return View(await _svc.OeeAsync((DateTime)ViewBag.From, (DateTime)ViewBag.To, basis, workCenterId));
    }

    public async Task<IActionResult> Output(DateTime? from, DateTime? to, string dimension = "line")
    {
        SetViewRange(from, to); ViewBag.Dimension = dimension;
        return View(await _svc.OutputAsync((DateTime)ViewBag.From, (DateTime)ViewBag.To, dimension));
    }

    public async Task<IActionResult> Pareto(DateTime? from, DateTime? to, string by = "reason")
    {
        SetViewRange(from, to); ViewBag.By = by;
        return View(await _svc.ParetoAsync((DateTime)ViewBag.From, (DateTime)ViewBag.To, by));
    }

    public async Task<IActionResult> Quality(DateTime? from, DateTime? to)
    {
        SetViewRange(from, to);
        return View(await _svc.QualityAsync((DateTime)ViewBag.From, (DateTime)ViewBag.To));
    }
}

/// <summary>MES – bảng Andon: trạng thái chuyền theo thời gian thực và gọi hỗ trợ</summary>
[Authorize(Roles = MesRoles.View)]
public class AndonController : ErpControllerBase
{
    private readonly AndonService _svc; private readonly WorkshopScope _scope;
    public AndonController(ErpDbContext db, AndonService svc, WorkshopScope scope) : base(db) { _svc = svc; _scope = scope; }

    public IActionResult Index() { ViewBag.CanAct = User.InAny(AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Quality + "," + AppRoles.Warehouse); return View(); }

    [HttpGet]
    public async Task<IActionResult> Data()
    {
        var b = await _svc.BoardAsync(await _scope.AllowedCentersAsync());
        string T(string vi) => Lang.T(HttpContext, vi);
        return Json(new
        {
            at = b.At.ToString("HH:mm:ss"), running = b.Running, down = b.Down, waiting = b.Waiting, maintenance = b.Maintenance, calls = b.OpenCalls, late = b.LateOrders, ccp = b.OpenCcp, ipqc = b.OverdueIpqc, oee = b.Oee,
            lines = b.Lines.Select(l => new
            {
                id = l.Center.Id, code = l.Center.Code, name = l.Center.Name, state = (int)l.State, stateName = T(l.State.GetDisplayName()), detail = T(l.Detail), minutes = l.Minutes, job = l.Job, item = l.Item,
                good = l.Good, plan = l.Plan, todayGood = l.TodayGood, target = l.TodayTarget,
                calls = l.Calls.Select(c => new { id = c.Id, kind = T(c.Kind.GetDisplayName()), message = c.Message, minutes = (int)(DateTime.Now - c.RaisedAt).TotalMinutes, acked = c.AckedAt != null, by = c.AckedByName })
            })
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Raise(int workCenterId, AndonKind kind, string? message)
    {
        await _scope.EnsureAsync(workCenterId);
        await _svc.RaiseAsync(workCenterId, kind, message, null);
        Success("Đã gửi cuộc gọi hỗ trợ.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Ack(int id) { await _svc.AckAsync(id); return Json(new { ok = true }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Resolve(int id) { await _svc.ResolveAsync(id); return Json(new { ok = true }); }
}

/// <summary>MES – tích hợp ERP (ISA-95): luồng dữ liệu giữa MES và ERP, đối soát kết quả sản xuất</summary>
[Authorize(Roles = MesRoles.View)]
public class IntegrationController : ErpControllerBase
{
    private readonly IntegrationService _svc;
    public IntegrationController(ErpDbContext db, IntegrationService svc) : base(db) => _svc = svc;

    public async Task<IActionResult> Index(DateTime? from, DateTime? to)
    {
        var f = from ?? DateTime.Today.AddDays(-30); var t = to ?? DateTime.Today;
        ViewBag.From = f; ViewBag.To = t; ViewBag.Summary = await _svc.SummaryAsync(f, t);
        return View(await _svc.ReconcileAsync(f, t));
    }
}

/// <summary>MES – phân quyền theo xưởng (quản trị)</summary>
[Authorize(Roles = AppRoles.Admin)]
public class MesAdminController : ErpControllerBase
{
    private readonly WorkshopScope _scope;
    public MesAdminController(ErpDbContext db, WorkshopScope scope) : base(db) => _scope = scope;

    public async Task<IActionResult> Workshops()
    {
        ViewBag.Shops = await Db.WorkCenters.Where(w => w.Kind == ResourceKind.Workshop && w.IsActive).OrderBy(w => w.Code).ToListAsync();
        ViewBag.Access = (await Db.WorkshopAccesses.ToListAsync()).GroupBy(a => a.UserId).ToDictionary(g => g.Key, g => g.Select(a => a.WorkCenterId).ToHashSet());
        return View(await Db.Users.Where(u => u.IsActive && u.Role != AppRoles.Admin).OrderBy(u => u.Username).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveWorkshops(int userId, int[]? workshopIds)
    {
        await _scope.SaveAsync(userId, workshopIds ?? Array.Empty<int>());
        Success("Đã lưu quyền theo xưởng. Người dùng không được gán xưởng nào thì xem được mọi xưởng.");
        return RedirectToAction(nameof(Workshops));
    }
}
