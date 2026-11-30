using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>MES: trạng thái nguồn lực thời gian thực, phân bổ và xung đột nguồn lực, định biên – năng suất, đổi mã – vệ sinh, lập lại lịch</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance)]
public class MesController : ErpControllerBase
{
    private readonly ResourceStateService _state; private readonly AllocationService _alloc; private readonly CapacityScheduler _sched;
    private readonly ProductivityService _prod; private readonly MesEvents _events;
    public MesController(ErpDbContext db, ResourceStateService state, AllocationService alloc, CapacityScheduler sched, ProductivityService prod, MesEvents events) : base(db)
    { _state = state; _alloc = alloc; _sched = sched; _prod = prod; _events = events; }
    private bool CanEdit => User.InAny(AppRoles.ProductionTeam);

    // ------------------------------------------------------------------ trạng thái nguồn lực
    public async Task<IActionResult> Status()
    {
        ViewBag.CanEdit = CanEdit;
        return View(await _state.SnapshotAsync());
    }

    [HttpGet]
    public async Task<IActionResult> StatusData()
    {
        var list = await _state.SnapshotAsync();
        return Json(new
        {
            at = DateTime.Now.ToString("HH:mm:ss"),
            counts = new { running = list.Count(s => s.State == ResourceState.Running), down = list.Count(s => s.State == ResourceState.Down), waiting = list.Count(s => s.State == ResourceState.Waiting), maintenance = list.Count(s => s.State == ResourceState.Maintenance) },
            items = list.Select(s => new
            {
                id = s.Center.Id, code = s.Center.Code, name = s.Center.Name, kind = (int)s.Center.Kind, kindName = Lang.T(HttpContext, s.Center.Kind.GetDisplayName()), parent = s.Center.ParentId, dept = s.Center.Department,
                state = (int)s.State, stateName = Lang.T(HttpContext, s.State.GetDisplayName()), detail = Lang.T(HttpContext, s.Detail), source = Lang.T(HttpContext, s.Source), manual = s.Source == "Đặt tay", minutes = s.Minutes, back = s.ExpectedBack?.ToString("dd/MM HH:mm"), op = s.Op?.Id,
                progress = s.ProgressPct, today = s.TodayGood, crew = s.Crew, downToday = s.DownMinutesToday, stdUph = s.Center.UnitsPerHour
            })
        });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SetState(int id, ResourceState state, string? reason, DateTime? expectedBack)
    {
        var dr = string.IsNullOrWhiteSpace(reason) ? null : await Db.DowntimeReasons.FirstOrDefaultAsync(r => r.Code == reason.Trim() || r.Name == reason.Trim());   // lý do trùng danh mục thì gắn vào danh mục để thống kê
        await _state.SetStateAsync(id, state, reason, expectedBack, dr?.Id);
        if (state is ResourceState.Down or ResourceState.Maintenance) await _events.ResourceDownAsync(id, string.IsNullOrWhiteSpace(reason) ? state.GetDisplayName() : reason);
        Success(state == ResourceState.Running ? "Đã chuyển nguồn lực về chạy." : $"Đã đặt trạng thái \"{state.GetDisplayName()}\".");
        return RedirectToAction(nameof(Status));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> StartOp(int id) { await _state.StartOperationAsync(id); Success("Đã bắt đầu công đoạn."); return RedirectToAction(nameof(Status)); }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> PauseOp(int id) { await _state.PauseOperationAsync(id); Success("Đã tạm dừng công đoạn."); return RedirectToAction(nameof(Status)); }

    /// <summary>Công đoạn có thể bắt đầu tại một nguồn lực (cho nút "Bắt đầu" trên thẻ trạng thái)</summary>
    [HttpGet]
    public async Task<IActionResult> NextOps(int id) => Json((await Db.ProductionOperations.Include(o => o.ProductionOrder).ThenInclude(p => p!.Item)
        .Where(o => o.WorkCenterId == id && o.Status == OperationStatus.Pending && (o.ProductionOrder!.Status == ProductionStatus.Released || o.ProductionOrder.Status == ProductionStatus.InProgress))
        .OrderBy(o => o.PlannedStart).Take(8).ToListAsync()).Select(o => new { o.Id, text = $"{o.ProductionOrder!.Number} · {o.ProductionOrder.Item?.Name} · {o.Seq}. {o.Name}" }));

    /// <summary>Lịch sử dừng máy / chờ / bảo trì (thời gian dừng theo lý do)</summary>
    public async Task<IActionResult> Downtime(DateTime? from, DateTime? to)
    {
        var f = (from ?? DateTime.Today.AddDays(-30)).Date; var t = (to ?? DateTime.Today).Date.AddDays(1);
        ViewBag.From = f; ViewBag.To = t.AddDays(-1);
        var logs = await Db.ResourceStatusLogs.Include(l => l.WorkCenter).Where(l => l.StartedAt < t && (l.EndedAt == null || l.EndedAt >= f)).OrderByDescending(l => l.StartedAt).ToListAsync();
        return View(logs);
    }

    // ------------------------------------------------------------------ phân bổ nguồn lực & xung đột
    public async Task<IActionResult> Allocation(int? orderId)
    {
        ViewBag.CanEdit = CanEdit; ViewBag.OrderId = orderId;
        var ops = await Db.ProductionOperations.Include(o => o.ProductionOrder).ThenInclude(p => p!.Item).Include(o => o.WorkCenter).Include(o => o.Tool).Include(o => o.Crew).ThenInclude(c => c.Employee)
            .Where(o => AllocationService.OpenStatuses.Contains(o.ProductionOrder!.Status) && o.Status != OperationStatus.Done && (orderId == null || o.ProductionOrderId == orderId))
            .OrderBy(o => o.PlannedStart == null).ThenBy(o => o.PlannedStart).ThenBy(o => o.ProductionOrderId).ThenBy(o => o.Seq).Take(300).ToListAsync();
        ViewBag.Conflicts = await _alloc.ConflictsAsync(orderId);
        ViewBag.Centers = await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).ToListAsync();
        ViewBag.Tools = await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Tool || w.Kind == ResourceKind.Mold)).OrderBy(w => w.Code).ToListAsync();
        ViewBag.Employees = await Db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).ToListAsync();
        ViewBag.Stds = await Db.ResourceStandards.ToListAsync();
        ViewBag.Shortage = await _alloc.ShortageAsync();
        return View(ops);
    }

    [HttpGet]
    public async Task<IActionResult> Availability(int opId)
    {
        var op = await Db.ProductionOperations.FindAsync(opId);
        if (op == null) return NotFound();
        var from = op.PlannedStart ?? DateTime.Now; var to = op.PlannedEnd ?? from.AddHours(8);
        return Json((await _alloc.AvailabilityAsync(from, to, opId)).Select(x => new { id = x.Key, note = x.Value }));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Assign(int id, int? workCenterId, int? toolId, List<int>? employeeIds)
    {
        var conflicts = await _alloc.AssignAsync(id, workCenterId, toolId, employeeIds ?? new());
        var op = await Db.ProductionOperations.FindAsync(id);
        if (conflicts.Any(c => c.Level == "error")) Error("Đã lưu phân bổ nhưng còn xung đột: " + string.Join("; ", conflicts.Where(c => c.Level == "error").Select(c => c.Message).Take(3)));
        else Success(conflicts.Count > 0 ? "Đã lưu phân bổ – có cảnh báo, xem bên dưới." : "Đã lưu phân bổ nguồn lực.");
        return RedirectToAction(nameof(Allocation), new { orderId = op?.ProductionOrderId });
    }

    // ------------------------------------------------------------------ định biên và năng suất định mức
    public async Task<IActionResult> Standards()
    {
        ViewBag.CanEdit = CanEdit;
        ViewBag.Centers = new SelectList(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, Name = w.Code + " – " + w.Name }).ToListAsync(), "Id", "Name");
        ViewBag.Items = new SelectList(await Db.Items.Where(i => i.IsActive && (i.Type == ItemType.FinishedGood || i.Type == ItemType.SemiFinished)).OrderBy(i => i.Code).Select(i => new { i.Id, Name = i.Code + " – " + i.Name }).ToListAsync(), "Id", "Name");
        return View(await Db.ResourceStandards.Include(s => s.WorkCenter).Include(s => s.Item).OrderBy(s => s.WorkCenter!.Code).ThenBy(s => s.Item!.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveStandard(int workCenterId, int? itemId, int crew, decimal unitsPerHour, string? note)
    {
        if (crew < 1) throw new BusinessException("Định biên tối thiểu 1 người.");
        if (unitsPerHour < 0) throw new BusinessException("Năng suất không âm.");
        var s = await Db.ResourceStandards.FirstOrDefaultAsync(x => x.WorkCenterId == workCenterId && x.ItemId == itemId);
        if (s == null) Db.ResourceStandards.Add(s = new ResourceStandard { WorkCenterId = workCenterId, ItemId = itemId });
        s.Crew = crew; s.UnitsPerHour = unitsPerHour; s.Note = note;
        await Db.SaveChangesAsync();
        Success("Đã lưu định biên và năng suất định mức.");
        return RedirectToAction(nameof(Standards));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> DeleteStandard(int id)
    {
        var s = await Db.ResourceStandards.FindAsync(id);
        if (s != null) { Db.ResourceStandards.Remove(s); await Db.SaveChangesAsync(); }
        return RedirectToAction(nameof(Standards));
    }

    public async Task<IActionResult> Productivity(DateTime? from, DateTime? to, bool excel = false)
    {
        var f = (from ?? DateTime.Today.AddDays(-30)).Date; var t = (to ?? DateTime.Today).Date;
        var rows = await _prod.ReportAsync(f, t);
        if (excel)
            return File(ReportExport.Xlsx("NangSuat", "NĂNG SUẤT THỰC TẾ SO VỚI ĐỊNH MỨC", new[] { $"Từ {f:dd/MM/yyyy} đến {t:dd/MM/yyyy}" },
                new List<ReportExport.Col> { new("Nguồn lực", FieldKind.Text), new("Sản phẩm", FieldKind.Text), new("SL đạt", FieldKind.Qty), new("SL lỗi", FieldKind.Qty), new("Giờ máy", FieldKind.Qty), new("Định biên", FieldKind.Number), new("Bình quân thực tế", FieldKind.Qty),
                    new("NS định mức (SP/giờ)", FieldKind.Qty), new("NS thực tế (SP/giờ)", FieldKind.Qty), new("NS lao động (SP/người-giờ)", FieldKind.Qty), new("Đạt định mức (%)", FieldKind.Percent) },
                rows.Select(r => new object?[] { r.Center.Code + " " + r.Center.Name, r.Item?.Name, r.Good, r.Scrap, Math.Round(r.Minutes / 60m, 1), (decimal)r.StdCrew, r.AvgCrew, r.StdUph, r.ActualUph, r.LaborUph, r.Efficiency }), null),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"NangSuat_{f:yyyyMMdd}_{t:yyyyMMdd}.xlsx");
        ViewBag.From = f; ViewBag.To = t;
        return View(rows);
    }

    // ------------------------------------------------------------------ thời gian đổi mã hàng, vệ sinh
    public async Task<IActionResult> Changeover()
    {
        ViewBag.CanEdit = CanEdit;
        ViewBag.Centers = new SelectList(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, Name = w.Code + " – " + w.Name }).ToListAsync(), "Id", "Name");
        ViewBag.Groups = new SelectList(await Db.ItemGroups.OrderBy(g => g.Code).Select(g => new { g.Id, Name = g.Code + " – " + g.Name }).ToListAsync(), "Id", "Name");
        ViewBag.Defaults = await Db.WorkCenters.Where(w => w.IsActive && (w.SetupMinutes > 0 || w.CleaningMinutes > 0)).OrderBy(w => w.Code).ToListAsync();
        return View(await Db.ChangeoverRules.Include(r => r.WorkCenter).Include(r => r.FromGroup).Include(r => r.ToGroup).OrderBy(r => r.WorkCenter!.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveChangeover(int? workCenterId, int? fromGroupId, int? toGroupId, decimal setupMinutes, decimal cleaningMinutes, string? note)
    {
        if (setupMinutes < 0 || cleaningMinutes < 0) throw new BusinessException("Số phút không âm.");
        var r = await Db.ChangeoverRules.FirstOrDefaultAsync(x => x.WorkCenterId == workCenterId && x.FromGroupId == fromGroupId && x.ToGroupId == toGroupId);
        if (r == null) Db.ChangeoverRules.Add(r = new ChangeoverRule { WorkCenterId = workCenterId, FromGroupId = fromGroupId, ToGroupId = toGroupId });
        r.SetupMinutes = setupMinutes; r.CleaningMinutes = cleaningMinutes; r.Note = note;
        await Db.SaveChangesAsync();
        Success("Đã lưu quy tắc đổi mã / vệ sinh.");
        return RedirectToAction(nameof(Changeover));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> DeleteChangeover(int id)
    {
        var r = await Db.ChangeoverRules.FindAsync(id);
        if (r != null) { Db.ChangeoverRules.Remove(r); await Db.SaveChangesAsync(); }
        return RedirectToAction(nameof(Changeover));
    }

    // ------------------------------------------------------------------ lập lại lịch khi có thay đổi
    public record Trigger(ScheduleTrigger Kind, string Title, string Detail);

    public async Task<IActionResult> Reschedule(bool minimize = false, bool alternates = true, bool respectLocked = true, ScheduleTrigger? reason = null)
    {
        ViewBag.CanEdit = CanEdit; ViewBag.Minimize = minimize; ViewBag.Alternates = alternates; ViewBag.RespectLocked = respectLocked;
        var triggers = new List<Trigger>();
        var snap = await _state.SnapshotAsync();
        var plannedOps = await Db.ProductionOperations.Include(o => o.ProductionOrder).Where(o => AllocationService.OpenStatuses.Contains(o.ProductionOrder!.Status) && o.Status != OperationStatus.Done && o.WorkCenterId != null).ToListAsync();
        foreach (var s in snap.Where(s => s.State is ResourceState.Down or ResourceState.Maintenance && s.Center.Schedulable))
        {
            var n = plannedOps.Count(o => o.WorkCenterId == s.Center.Id);
            if (n > 0)
            {
                string T(string vi) => Lang.T(HttpContext, vi);
                var detail = T($"{n} công đoạn đang xếp lịch trên nguồn lực này")
                    + (s.ExpectedBack != null ? "; " + T($"dự kiến hoạt động lại {s.ExpectedBack:dd/MM HH:mm}") : "")
                    + "; " + (string.IsNullOrEmpty(s.Center.AltGroup) ? T("không có nguồn lực thay thế (nhóm tương đương)") : T($"có thể chuyển sang nhóm {s.Center.AltGroup}"));
                triggers.Add(new(ScheduleTrigger.ResourceDown, T($"{s.Center.Code} {s.Center.Name} đang {s.State.GetDisplayName().ToLower()}"), detail));
            }
        }
        var shortage = await _alloc.ShortageAsync();
        if (shortage.Count > 0)
        {
            var nums = await Db.ProductionOrders.Where(p => shortage.Keys.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Number);
            triggers.Add(new(ScheduleTrigger.MaterialShortage, $"{shortage.Count} lệnh thiếu nguyên vật liệu", string.Join("; ", shortage.Take(5).Select(x => $"{nums.GetValueOrDefault(x.Key)}: {string.Join(", ", x.Value.Take(2))}"))));
        }
        var urgent = await Db.ProductionOrders.Where(p => AllocationService.OpenStatuses.Contains(p.Status) && p.Priority >= OrderPriority.High).ToListAsync();
        if (urgent.Count > 0) triggers.Add(new(ScheduleTrigger.UrgentOrder, $"{urgent.Count} lệnh có mức ưu tiên cao / khẩn cấp", string.Join(", ", urgent.OrderByDescending(p => p.Priority).Take(6).Select(p => $"{p.Number} ({p.Priority.GetDisplayName()}, hạn {p.DueDate:dd/MM})"))));
        ViewBag.Triggers = triggers;
        ViewBag.Reason = reason ?? triggers.FirstOrDefault()?.Kind ?? ScheduleTrigger.Manual;
        var plan = await _sched.PlanAsync(DateTime.Now, new SchedOptions(minimize, alternates, respectLocked));
        ViewBag.Diffs = CapacityScheduler.Compare(plan);
        ViewBag.Late = plan.Count(s => s.Late);
        ViewBag.Runs = await Db.ScheduleRuns.OrderByDescending(r => r.At).Take(10).ToListAsync();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> RescheduleApply(ScheduleTrigger reason, bool minimize, bool alternates, bool respectLocked, string? note)
    {
        var plan = await _sched.PlanAsync(DateTime.Now, new SchedOptions(minimize, alternates, respectLocked));
        var run = await _sched.ApplyAsync(plan, reason, note);
        Success($"Đã lập lại lịch: {run.Moved} công đoạn thay đổi, {run.Late} công đoạn dự kiến trễ hạn.");
        return RedirectToAction(nameof(History), new { id = run.Id });
    }

    public async Task<IActionResult> History(int? id)
    {
        var runs = await Db.ScheduleRuns.OrderByDescending(r => r.At).Take(40).ToListAsync();
        var sel = id == null ? runs.FirstOrDefault() : runs.FirstOrDefault(r => r.Id == id);
        ViewBag.Run = sel;
        ViewBag.Changes = sel == null ? new List<ScheduleChange>() : await Db.ScheduleChanges.Include(c => c.Operation).ThenInclude(o => o!.ProductionOrder).Where(c => c.ScheduleRunId == sel.Id).OrderBy(c => c.NewStart).ToListAsync();
        ViewBag.Centers = await Db.WorkCenters.ToDictionaryAsync(w => w.Id, w => w.Code);
        return View(runs);
    }
}
