using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>MES – điều độ sản xuất: phát lệnh xuống xưởng, chia mẻ / lô / ca, hàng đợi tại chuyền, theo dõi tiến độ và cảnh báo trễ, đóng lệnh</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance)]
public class DispatchController : ErpControllerBase
{
    private readonly DispatchService _svc; private readonly WorkshopScope _scope;
    public DispatchController(ErpDbContext db, DispatchService svc, WorkshopScope scope) : base(db) { _svc = svc; _scope = scope; }
    private bool CanEdit => User.InAny(AppRoles.ProductionTeam);

    private Task<ProductionOrder?> LoadAsync(int id) => Db.ProductionOrders.Include(p => p.Item).Include(p => p.Lines).Include(p => p.Outputs)
        .Include(p => p.Operations).ThenInclude(o => o.WorkCenter).AsSplitQuery().FirstOrDefaultAsync(p => p.Id == id);

    // ------------------------------------------------------------------ 9, 10. Phát lệnh xuống xưởng, chia mẻ / lô / ca
    public async Task<IActionResult> Index(int? id, decimal batchSize = 0, bool byShift = false)
    {
        ViewBag.CanEdit = CanEdit;
        var open = new[] { ProductionStatus.Released, ProductionStatus.InProgress };
        var orders = await Db.ProductionOrders.Include(p => p.Item).Include(p => p.Operations).Where(p => open.Contains(p.Status)).OrderByDescending(p => p.Priority).ThenBy(p => p.DueDate).ToListAsync();
        var ready = await Db.ProductionOrders.Include(p => p.Item).Where(p => p.Status == ProductionStatus.Approved || p.Status == ProductionStatus.Draft).OrderBy(p => p.DueDate).Take(15).ToListAsync();
        var counts = (await Db.WorkJobs.Where(j => j.Status != WorkJobStatus.Cancelled).GroupBy(j => j.ProductionOrderId).Select(g => new { g.Key, N = g.Count(), Done = g.Count(j => j.Status == WorkJobStatus.Done), Qty = g.Sum(j => j.PlannedQty) }).ToListAsync())
            .ToDictionary(x => x.Key, x => (x.N, x.Done, x.Qty));
        ViewBag.Counts = counts; ViewBag.Ready = ready; ViewBag.BatchSize = batchSize; ViewBag.ByShift = byShift;
        ViewBag.Shifts = await _svc.ShiftsAsync();
        ViewBag.ShopNames = await Db.WorkCenters.Where(w => w.Kind == ResourceKind.Workshop).ToDictionaryAsync(w => w.Id, w => w.Code + " " + w.Name);
        if (id != null)
        {
            var po = await LoadAsync(id.Value);
            if (po == null) return NotFound();
            ViewBag.Order = po;
            if (po.Status is ProductionStatus.Released or ProductionStatus.InProgress)
            {
                try { ViewBag.Plan = await _svc.PlanAsync(po, new DispatchOptions(batchSize, byShift)); }
                catch (BusinessException ex) { Error(ex.Message); }
            }
            ViewBag.Jobs = await Db.WorkJobs.Include(j => j.Operation).Include(j => j.WorkCenter).Include(j => j.Workshop)
                .Where(j => j.ProductionOrderId == id).OrderBy(j => j.Operation!.Seq).ThenBy(j => j.PlannedStart).ToListAsync();
        }
        return View(orders);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Send(int id, decimal batchSize, bool byShift)
    {
        var po = await LoadAsync(id) ?? throw new BusinessException("Không tìm thấy lệnh sản xuất.");
        var plan = await _svc.DispatchAsync(po, new DispatchOptions(batchSize, byShift));
        Success($"Đã phát {plan.Jobs.Count} lệnh việc của {po.Number} xuống xưởng." + (plan.Warnings.Count > 0 ? " Lưu ý: " + string.Join("; ", plan.Warnings) : ""));
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Recall(int id)
    {
        var n = await _svc.RecallAsync(id);
        Success(n == 0 ? "Không có lệnh việc nào chưa chạy để thu hồi." : $"Đã thu hồi {n} lệnh việc chưa chạy.");
        return RedirectToAction(nameof(Index), new { id });
    }

    // ------------------------------------------------------------------ hàng đợi tại xưởng / chuyền
    public async Task<IActionResult> Queue(int? workCenterId, int? workshopId, DateTime? date, bool all = false)
    {
        ViewBag.CanEdit = CanEdit;
        var day = (date ?? DateTime.Today).Date;
        var q = Db.WorkJobs.Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Include(j => j.Operation).Include(j => j.WorkCenter).Include(j => j.Workshop).AsQueryable();
        q = all ? q.Where(j => j.Status == WorkJobStatus.Dispatched || j.Status == WorkJobStatus.InProgress) : q.Where(j => j.PlannedStart < day.AddDays(1) && (j.PlannedEnd >= day || j.Status == WorkJobStatus.Dispatched || j.Status == WorkJobStatus.InProgress) && j.Status != WorkJobStatus.Cancelled);
        if (await _scope.AllowedCentersAsync() is { } al) q = q.Where(j => j.WorkCenterId != null && al.Contains(j.WorkCenterId.Value));
        if (workCenterId != null) q = q.Where(j => j.WorkCenterId == workCenterId);
        if (workshopId != null) q = q.Where(j => j.WorkshopId == workshopId);
        ViewBag.Day = day; ViewBag.All = all; ViewBag.WorkCenterId = workCenterId; ViewBag.WorkshopId = workshopId;
        ViewBag.Centers = await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).ToListAsync();
        ViewBag.Workshops = await Db.WorkCenters.Where(w => w.IsActive && w.Kind == ResourceKind.Workshop).OrderBy(w => w.Code).ToListAsync();
        if (await _scope.AllowedCentersAsync() is { } al2) { ViewBag.Centers = ((List<WorkCenter>)ViewBag.Centers).Where(w => al2.Contains(w.Id)).ToList(); ViewBag.Workshops = ((List<WorkCenter>)ViewBag.Workshops).Where(w => al2.Contains(w.Id)).ToList(); }
        return View(await q.OrderBy(j => j.WorkCenter!.Code).ThenBy(j => j.PlannedStart).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Start(int id, string? returnUrl)
    {
        await _svc.StartAsync(id);
        Success("Đã bắt đầu lệnh việc.");
        return Back(returnUrl);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Report(int id, decimal good, decimal scrap, decimal minutes, int workers, bool finish, string? note, string? returnUrl)
    {
        await _svc.ReportAsync(id, good, scrap, minutes, workers < 1 ? 1 : workers, finish, note);
        Success(finish ? "Đã ghi sản lượng và hoàn thành lệnh việc." : "Đã ghi sản lượng.");
        return Back(returnUrl);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> CancelJob(int id, string? returnUrl)
    {
        await _svc.CancelAsync(id);
        Success("Đã hủy lệnh việc.");
        return Back(returnUrl);
    }

    private IActionResult Back(string? returnUrl) => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Queue));

    // ------------------------------------------------------------------ 11. Tiến độ & cảnh báo trễ
    public async Task<IActionResult> Progress()
    {
        var tol = (await Db.AlertRules.Where(r => r.Key == "mes-delay").Select(r => (decimal?)r.Threshold).FirstOrDefaultAsync()) ?? DispatchService.DefaultTolerancePct;
        ViewBag.Tolerance = tol;
        ViewBag.LateJobs = await _svc.LateJobsAsync();
        return View(await _svc.ProgressAsync(tol));
    }

    // ------------------------------------------------------------------ 12. Hoàn thành & đóng lệnh
    public async Task<IActionResult> Close(int? id)
    {
        ViewBag.CanEdit = CanEdit;
        var done = new[] { ProductionStatus.Completed, ProductionStatus.InProgress };
        ViewBag.Orders = await Db.ProductionOrders.Include(p => p.Item).Where(p => done.Contains(p.Status)).OrderBy(p => p.DueDate).ToListAsync();
        if (id != null)
        {
            var po = await LoadAsync(id.Value);
            if (po == null) return NotFound();
            ViewBag.Order = po;
            ViewBag.Checks = await _svc.CloseChecksAsync(po);
            ViewBag.Jobs = await Db.WorkJobs.Include(j => j.Operation).Include(j => j.WorkCenter).Where(j => j.ProductionOrderId == id && j.Status != WorkJobStatus.Cancelled).OrderBy(j => j.Operation!.Seq).ThenBy(j => j.PlannedStart).ToListAsync();
        }
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> CloseOrder(int id)
    {
        var po = await LoadAsync(id) ?? throw new BusinessException("Không tìm thấy lệnh sản xuất.");
        await _svc.CloseAsync(po);
        Success($"Đã đóng lệnh {po.Number}.");
        return RedirectToAction(nameof(Close), new { id });
    }
}
