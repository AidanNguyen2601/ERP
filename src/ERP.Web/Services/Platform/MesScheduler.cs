using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Một khối lịch: công đoạn của lệnh sản xuất trên một nguồn lực (kèm thời gian đổi mã đứng trước)</summary>
public record ScheduleSlot(ProductionOrder Order, ProductionOperation Op, WorkCenter Center, DateTime Start, DateTime End, bool Late,
    decimal ChangeoverMinutes = 0, bool Locked = false, bool Shortage = false, WorkCenter? MovedFrom = null, string? Note = null)
{
    /// <summary>Thời điểm bắt đầu chạy thật sau khi đổi mã / vệ sinh</summary>
    public DateTime RunStart => Start.AddMinutes((double)ChangeoverMinutes);
}

public record SchedOptions(bool MinimizeChangeover = false, bool AllowAlternates = true, bool RespectLocked = true, int DefaultDownHours = 24);

/// <summary>
/// Lập lịch sản xuất theo năng lực hữu hạn (MESA-2): xếp công đoạn của các lệnh đang mở theo mức ưu tiên rồi hạn hoàn thành;
/// mỗi máy / chuyền làm một việc một lúc theo lịch làm việc (giờ/ngày × hiệu suất, bắt đầu 8h, nghỉ Chủ nhật); công đoạn sau bắt đầu khi công đoạn trước xong;
/// thời gian chạy theo năng suất định mức (nếu có) hoặc phút kế hoạch; chen thời gian đổi mã / vệ sinh khi chuyển sản phẩm; tôn trọng lịch đã khóa (kéo thả);
/// không xếp việc cho nguồn lực đang dừng / hỏng đến khi hoạt động lại và có thể chuyển sang nguồn lực cùng nhóm tương đương.
/// </summary>
public class CapacityScheduler
{
    private readonly ErpDbContext _db; private readonly NotificationService? _notify; private readonly CurrentUser? _user;
    public CapacityScheduler(ErpDbContext db, NotificationService? notify = null, CurrentUser? user = null) { _db = db; _notify = notify; _user = user; }

    public static readonly ProductionStatus[] OpenStatuses = AllocationService.OpenStatuses;

    // ------------------------------------------------------------------ lịch làm việc
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
    private static decimal Hours(WorkCenter wc) => Math.Max(0.5m, wc.HoursPerDay * wc.Efficiency / 100m);
    private static DateTime DayStart(DateTime d) => d.Date.AddHours(8);

    private static DateTime NextWorking(DateTime t, WorkCenter wc)
    {
        if (t.DayOfWeek == DayOfWeek.Sunday) t = DayStart(t.AddDays(1));
        if (t < DayStart(t)) t = DayStart(t);
        var end = DayStart(t).AddHours((double)Hours(wc));
        if (t >= end) { t = DayStart(t.AddDays(1)); if (t.DayOfWeek == DayOfWeek.Sunday) t = t.AddDays(1); }
        return t;
    }

    /// <summary>Cộng số giờ làm việc theo lịch của nguồn lực</summary>
    public static DateTime Add(DateTime s, decimal hours, WorkCenter wc)
    {
        var t = NextWorking(s, wc);
        var left = hours;
        while (left > 0)
        {
            var dayEnd = DayStart(t).AddHours((double)Hours(wc));
            var avail = (decimal)(dayEnd - t).TotalHours;
            if (left <= avail) return t.AddHours((double)left);
            left -= avail;
            t = NextWorking(dayEnd, wc);
        }
        return t;
    }

    // ------------------------------------------------------------------ thời gian đổi mã / vệ sinh
    /// <summary>
    /// Thời gian đổi mã + vệ sinh khi chuyển từ sản phẩm trước sang sản phẩm sau trên một nguồn lực.
    /// Ưu tiên quy tắc cụ thể nhất (nguồn lực + nhóm đi + nhóm đến); không có quy tắc: cùng nhóm hàng chỉ đổi mã, khác nhóm đổi mã + vệ sinh theo khai báo của nguồn lực.
    /// </summary>
    public static decimal Changeover(WorkCenter wc, Item? from, Item? to, IReadOnlyList<ChangeoverRule> rules)
    {
        if (from == null || to == null || from.Id == to.Id) return 0;
        ChangeoverRule? best = null; var bestScore = -1;
        foreach (var r in rules)
        {
            if (r.WorkCenterId != null && r.WorkCenterId != wc.Id) continue;
            if (r.FromGroupId != null && r.FromGroupId != from.GroupId) continue;
            if (r.ToGroupId != null && r.ToGroupId != to.GroupId) continue;
            var score = (r.WorkCenterId != null ? 4 : 0) + (r.FromGroupId != null ? 2 : 0) + (r.ToGroupId != null ? 1 : 0);
            if (score > bestScore) { best = r; bestScore = score; }
        }
        if (best != null) return best.SetupMinutes + best.CleaningMinutes;
        return from.GroupId == to.GroupId ? wc.SetupMinutes : wc.SetupMinutes + wc.CleaningMinutes;
    }

    private record Busy(DateTime Start, DateTime End, Item? Item);

    // ------------------------------------------------------------------ lập kế hoạch
    public async Task<List<ScheduleSlot>> PlanAsync(DateTime start, SchedOptions? options = null)
    {
        var opt = options ?? new SchedOptions();
        var now = DateTime.Now;
        var orders = await _db.ProductionOrders.Include(o => o.Item).Include(o => o.Operations).ThenInclude(op => op.WorkCenter).Include(o => o.Operations).ThenInclude(op => op.Tool)
            .Where(o => OpenStatuses.Contains(o.Status)).ToListAsync();
        var centers = await _db.WorkCenters.Where(w => w.IsActive).ToListAsync();
        var rules = await _db.ChangeoverRules.ToListAsync();
        var stds = await _db.ResourceStandards.ToListAsync();
        var shortage = await new AllocationService(_db).ShortageAsync();

        // nguồn lực không sẵn sàng đến khi nào
        var unavailable = new Dictionary<int, DateTime>();
        foreach (var l in await _db.ResourceStatusLogs.Where(l => l.EndedAt == null && (l.State == ResourceState.Down || l.State == ResourceState.Maintenance)).ToListAsync())
            unavailable[l.WorkCenterId] = l.ExpectedBack ?? now.AddHours(opt.DefaultDownHours);
        foreach (var id in await _db.Equipments.Where(e => e.WorkCenterId != null && (e.Status == EquipmentStatus.Down || e.Status == EquipmentStatus.UnderMaintenance)).Select(e => e.WorkCenterId!.Value).ToListAsync())
            if (!unavailable.ContainsKey(id)) unavailable[id] = now.AddHours(opt.DefaultDownHours);

        var busy = centers.ToDictionary(c => c.Id, _ => new List<Busy>());
        var toolBusy = new Dictionary<int, List<Busy>>();
        var slots = new List<ScheduleSlot>();

        // lịch đã khóa: giữ nguyên và coi là thời gian bận
        if (opt.RespectLocked)
            foreach (var o in orders)
                foreach (var op in o.Operations.Where(x => x.Locked && x.PlannedStart != null && x.PlannedEnd != null && x.Status != OperationStatus.Done && x.WorkCenter != null))
                {
                    busy.GetValueOrDefault(op.WorkCenterId!.Value)?.Add(new Busy(op.PlannedStart!.Value, op.PlannedEnd!.Value, o.Item));
                    if (op.ToolId != null) { if (!toolBusy.TryGetValue(op.ToolId.Value, out var tl)) toolBusy[op.ToolId.Value] = tl = new(); tl.Add(new Busy(op.PlannedStart.Value, op.PlannedEnd.Value, o.Item)); }
                    slots.Add(new ScheduleSlot(o, op, op.WorkCenter!, op.PlannedStart.Value, op.PlannedEnd.Value, op.PlannedEnd.Value.Date > o.DueDate.Date, 0, true, shortage.ContainsKey(o.Id)));
                }

        decimal RunHours(ProductionOrder o, ProductionOperation op, WorkCenter wc)
        {
            var std = stds.FirstOrDefault(s => s.WorkCenterId == wc.Id && s.ItemId == o.ItemId && s.UnitsPerHour > 0) ?? stds.FirstOrDefault(s => s.WorkCenterId == wc.Id && s.ItemId == null && s.UnitsPerHour > 0);
            if (std != null) return Math.Max(0.25m, Math.Max(0, o.Quantity - op.GoodQty) / std.UnitsPerHour);
            var minutes = Math.Max(0, op.PlannedMinutes - op.ActualMinutes);
            if (minutes == 0 && wc.UnitsPerHour > 0) return Math.Max(0.25m, Math.Max(0, o.Quantity - op.GoodQty) / wc.UnitsPerHour);
            return Math.Max(0.25m, minutes / 60m);
        }

        (DateTime S, DateTime E, decimal Change) FindSlot(WorkCenter wc, DateTime earliest, decimal runHours, Item? item, int? toolId)
        {
            var s = Max(earliest, unavailable.GetValueOrDefault(wc.Id, DateTime.MinValue));
            for (var guard = 0; guard < 400; guard++)
            {
                s = NextWorking(s, wc);
                var prev = busy[wc.Id].Where(b => b.End <= s).OrderByDescending(b => b.End).FirstOrDefault();
                var change = Changeover(wc, prev?.Item, item, rules);
                var e = Add(s, change / 60m + runHours, wc);
                var clash = busy[wc.Id].Where(b => b.Start < e && b.End > s).Select(b => (DateTime?)b.End).Max();
                if (clash == null && toolId != null && toolBusy.TryGetValue(toolId.Value, out var tb)) clash = tb.Where(b => b.Start < e && b.End > s).Select(b => (DateTime?)b.End).Max();
                if (clash == null) return (s, e, change);
                s = clash.Value;
            }
            return (s, Add(s, runHours, wc), 0);
        }

        var sorted = orders.OrderByDescending(o => o.Priority).ThenBy(o => shortage.ContainsKey(o.Id) ? 1 : 0).ThenBy(o => o.DueDate)
            .ThenBy(o => opt.MinimizeChangeover ? o.Item?.GroupId ?? 0 : 0).ThenBy(o => opt.MinimizeChangeover ? o.ItemId : 0).ThenBy(o => o.StartDate).ThenBy(o => o.Id).ToList();
        foreach (var o in sorted)
        {
            var t = Max(start, o.StartDate.Date.AddHours(8));
            foreach (var op in o.Operations.Where(x => x.Status != OperationStatus.Done).OrderBy(x => x.Seq))
            {
                if (opt.RespectLocked && op.Locked && op.PlannedEnd != null) { t = Max(t, op.PlannedEnd.Value); continue; }
                var primary = op.WorkCenter;
                if (primary == null) continue;
                var cands = new List<WorkCenter> { primary };
                if (opt.AllowAlternates && !string.IsNullOrEmpty(primary.AltGroup))
                    cands.AddRange(centers.Where(c => c.Id != primary.Id && c.Schedulable && c.AltGroup == primary.AltGroup));
                var fits = cands.Select(c => (Wc: c, F: FindSlot(c, t, RunHours(o, op, c), o.Item, op.ToolId))).ToList();
                var primFit = fits.First(f => f.Wc.Id == primary.Id);
                // ưu tiên nguồn lực gốc; chỉ chuyển sang nguồn lực thay thế khi xong sớm hơn ít nhất 1 giờ
                var alt = fits.Where(f => f.Wc.Id != primary.Id && f.F.E <= primFit.F.E.AddHours(-1)).OrderBy(f => f.F.E).Cast<(WorkCenter Wc, (DateTime S, DateTime E, decimal Change) F)?>().FirstOrDefault();
                var chosen = alt ?? primFit;
                var pick = (Wc: chosen.Wc, S: chosen.F.S, E: chosen.F.E, Ch: chosen.F.Change);
                busy[pick.Wc.Id].Add(new Busy(pick.S, pick.E, o.Item));
                if (op.ToolId != null) { if (!toolBusy.TryGetValue(op.ToolId.Value, out var tl)) toolBusy[op.ToolId.Value] = tl = new(); tl.Add(new Busy(pick.S, pick.E, o.Item)); }
                var moved = pick.Wc.Id != primary.Id;
                slots.Add(new ScheduleSlot(o, op, pick.Wc, pick.S, pick.E, pick.E.Date > o.DueDate.Date, pick.Ch, false, shortage.ContainsKey(o.Id), moved ? primary : null,
                    moved ? $"Chuyển từ {primary.Code} (đang dừng / bận) sang {pick.Wc.Code}" : unavailable.ContainsKey(primary.Id) && pick.S >= unavailable[primary.Id] ? $"Chờ {primary.Code} hoạt động lại" : null));
                t = pick.E;
            }
        }
        return slots;
    }

    /// <summary>Tương thích cũ: lập lịch và (tùy chọn) ghi vào công đoạn</summary>
    public async Task<List<ScheduleSlot>> ScheduleAsync(DateTime start, bool save)
    {
        var plan = await PlanAsync(start);
        if (save) await ApplyAsync(plan, ScheduleTrigger.Manual, null);
        return plan;
    }

    public record Diff(ScheduleSlot Slot, DateTime? OldStart, DateTime? OldEnd, int? OldCenterId)
    {
        public bool Moved => OldStart == null || Math.Abs((Slot.Start - OldStart.Value).TotalMinutes) > 1 || Math.Abs((Slot.End - OldEnd!.Value).TotalMinutes) > 1 || OldCenterId != Slot.Center.Id;
    }

    /// <summary>So sánh lịch đề xuất với lịch đang lưu (để xem trước khi lập lại lịch)</summary>
    public static List<Diff> Compare(IEnumerable<ScheduleSlot> plan) =>
        plan.Where(s => !s.Locked).Select(s => new Diff(s, s.Op.PlannedStart, s.Op.PlannedEnd, s.Op.WorkCenterId)).ToList();

    /// <summary>Ghi lịch vào công đoạn, lưu lần lập lịch và các thay đổi; thông báo cho bộ phận kế hoạch khi lập lại do sự kiện</summary>
    public async Task<ScheduleRun> ApplyAsync(List<ScheduleSlot> plan, ScheduleTrigger trigger, string? note)
    {
        var run = new ScheduleRun { UserId = _user?.Id, UserName = _user?.Name, Trigger = trigger, Note = note, Operations = plan.Count, Late = plan.Count(s => s.Late) };
        foreach (var d in Compare(plan))
        {
            var op = d.Slot.Op;
            if (d.Moved)
                run.Changes.Add(new ScheduleChange { ProductionOperationId = op.Id, OldStart = d.OldStart, OldEnd = d.OldEnd, NewStart = d.Slot.Start, NewEnd = d.Slot.End, OldWorkCenterId = d.OldCenterId, NewWorkCenterId = d.Slot.Center.Id,
                    Why = d.Slot.Note ?? (d.OldStart == null ? "Lập lịch lần đầu" : "Xếp lại theo ưu tiên / năng lực") });
            op.PlannedStart = d.Slot.Start; op.PlannedEnd = d.Slot.End; op.WorkCenterId = d.Slot.Center.Id;
        }
        run.Moved = run.Changes.Count;
        _db.ScheduleRuns.Add(run);
        await _db.SaveChangesAsync();
        if (trigger != ScheduleTrigger.Manual && _notify != null)
            await _notify.NotifyAsync(new[] { AppRoles.Production, AppRoles.Admin }, null, $"Đã lập lại lịch sản xuất – {trigger.GetDisplayName()}", $"{run.Moved} công đoạn thay đổi, {run.Late} công đoạn dự kiến trễ hạn.", "/Mes/Reschedule", run.Late > 0 ? "warning" : "info", "MES");
        return run;
    }

    /// <summary>Kéo thả trên Gantt: đổi giờ bắt đầu và / hoặc nguồn lực của một công đoạn, khóa công đoạn lại để lần lập lịch tự động không xê dịch</summary>
    public async Task<ScheduleRun> MoveAsync(int operationId, DateTime newStart, int? newCenterId)
    {
        var op = await _db.ProductionOperations.Include(o => o.ProductionOrder).ThenInclude(p => p!.Item).Include(o => o.WorkCenter).FirstOrDefaultAsync(o => o.Id == operationId) ?? throw new BusinessException("Không tìm thấy công đoạn.");
        if (op.Status == OperationStatus.Done) throw new BusinessException("Công đoạn đã hoàn thành – không đổi lịch.");
        var wc = newCenterId == null || newCenterId == op.WorkCenterId ? op.WorkCenter : await _db.WorkCenters.FindAsync(newCenterId);
        if (wc == null || !wc.Schedulable) throw new BusinessException("Chỉ chuyển công đoạn sang chuyền hoặc máy.");
        var rules = await _db.ChangeoverRules.ToListAsync(); var stds = await _db.ResourceStandards.ToListAsync();
        var o = op.ProductionOrder!;
        var std = stds.FirstOrDefault(s => s.WorkCenterId == wc.Id && s.ItemId == o.ItemId && s.UnitsPerHour > 0) ?? stds.FirstOrDefault(s => s.WorkCenterId == wc.Id && s.ItemId == null && s.UnitsPerHour > 0);
        var hours = std != null ? Math.Max(0.25m, Math.Max(0, o.Quantity - op.GoodQty) / std.UnitsPerHour) : Math.Max(0.25m, Math.Max(0, op.PlannedMinutes - op.ActualMinutes) / 60m);
        var prev = await _db.ProductionOperations.Include(p => p.ProductionOrder).ThenInclude(po => po!.Item)
            .Where(p => p.Id != op.Id && p.WorkCenterId == wc.Id && p.PlannedEnd != null && p.PlannedEnd <= newStart).OrderByDescending(p => p.PlannedEnd).FirstOrDefaultAsync();
        var change = Changeover(wc, prev?.ProductionOrder?.Item, o.Item, rules);
        var s0 = NextWorking(newStart, wc);
        var e0 = Add(s0, change / 60m + hours, wc);
        var run = new ScheduleRun { UserId = _user?.Id, UserName = _user?.Name, Trigger = ScheduleTrigger.Drag, Operations = 1, Moved = 1, Late = e0.Date > o.DueDate.Date ? 1 : 0, Note = $"{o.Number} – {op.Name}" };
        run.Changes.Add(new ScheduleChange { ProductionOperationId = op.Id, OldStart = op.PlannedStart, OldEnd = op.PlannedEnd, NewStart = s0, NewEnd = e0, OldWorkCenterId = op.WorkCenterId, NewWorkCenterId = wc.Id, Why = "Người lập kế hoạch kéo thả" });
        op.PlannedStart = s0; op.PlannedEnd = e0; op.WorkCenterId = wc.Id; op.Locked = true;
        _db.ScheduleRuns.Add(run);
        await _db.SaveChangesAsync();
        return run;
    }

    public async Task UnlockAsync(int? operationId)
    {
        var q = _db.ProductionOperations.Where(o => o.Locked);
        if (operationId != null) q = q.Where(o => o.Id == operationId);
        foreach (var o in await q.ToListAsync()) o.Locked = false;
        await _db.SaveChangesAsync();
    }
}
