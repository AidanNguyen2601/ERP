using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record HourDue(MaintenancePlan Plan, decimal Hours, decimal SinceLast, decimal Remaining, string State, int? OpenOrderId);
public record BreakdownRow(ResourceStatusLog Log, Equipment? Equipment, MaintenanceOrder? Order);

/// <summary>Bảo trì gắn với sản xuất: giờ chạy thiết bị từ sản lượng, bảo dưỡng theo giờ chạy, phiếu sửa chữa sinh từ sự cố dừng máy ghi nhận tại xưởng</summary>
public class MesMaintenanceService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly MaintenanceService _maint; private readonly NotificationService _notify;
    public MesMaintenanceService(ErpDbContext db, CurrentUser user, MaintenanceService maint, NotificationService notify) { _db = db; _user = user; _maint = maint; _notify = notify; }

    /// <summary>Tổng giờ chạy của thiết bị = giờ chạy ban đầu + thời gian máy ghi nhận trong sản lượng của chuyền / máy gắn với thiết bị</summary>
    public async Task<Dictionary<int, decimal>> RunHoursAsync(IEnumerable<Equipment> equipments)
    {
        var eqs = equipments.ToList(); var res = new Dictionary<int, decimal>();
        var wcIds = eqs.Where(e => e.WorkCenterId != null).Select(e => e.WorkCenterId!.Value).Distinct().ToList();
        var minutes = wcIds.Count == 0 ? new Dictionary<int, decimal>() : (await _db.ProductionOutputs.Where(o => o.WorkCenterId != null && wcIds.Contains(o.WorkCenterId.Value)).GroupBy(o => o.WorkCenterId!.Value).Select(g => new { g.Key, M = g.Sum(o => o.Minutes) }).ToListAsync()).ToDictionary(x => x.Key, x => x.M);
        foreach (var e in eqs) res[e.Id] = Math.Round(e.InitialRunHours + (e.WorkCenterId != null ? minutes.GetValueOrDefault(e.WorkCenterId.Value) / 60m : 0), 1);
        return res;
    }

    public async Task<decimal> RunHoursAsync(Equipment e) => (await RunHoursAsync(new[] { e }))[e.Id];

    /// <summary>Kế hoạch bảo dưỡng theo giờ chạy: còn bao nhiêu giờ nữa đến hạn (âm = quá hạn)</summary>
    public async Task<List<HourDue>> HourPlansAsync()
    {
        var plans = await _db.MaintenancePlans.AsNoTracking().Include(p => p.Equipment).Where(p => p.Status == MaintenancePlanStatus.Active && p.IntervalHours > 0 && p.Equipment!.Status != EquipmentStatus.Retired).ToListAsync();
        if (plans.Count == 0) return new();
        var hours = await RunHoursAsync(plans.Select(p => p.Equipment!));
        var open = (await _db.MaintenanceOrders.AsNoTracking().Where(o => o.PlanId != null && o.Status != MaintenanceStatus.Accepted && o.Status != MaintenanceStatus.Cancelled).Select(o => new { o.PlanId, o.Id }).ToListAsync()).GroupBy(o => o.PlanId!.Value).ToDictionary(g => g.Key, g => g.First().Id);
        return plans.Select(p =>
        {
            var h = hours[p.EquipmentId!.Value]; var since = Math.Max(0, h - p.HoursAtLastDone); var rem = p.IntervalHours - since;
            var lead = Math.Max(1m, p.IntervalHours * 0.1m);
            return new HourDue(p, h, since, rem, rem < 0 ? "overdue" : rem <= lead ? "due" : "ok", open.TryGetValue(p.Id, out var oid) ? oid : null);
        }).OrderBy(d => d.State == "overdue" ? 0 : d.State == "due" ? 1 : 2).ThenBy(d => d.Remaining).ToList();
    }

    /// <summary>Lập phiếu bảo dưỡng cho kế hoạch theo giờ chạy (chép danh mục công việc); đã có phiếu đang mở thì từ chối</summary>
    public async Task<MaintenanceOrder> CreateFromPlanAsync(int planId)
    {
        var p = await _db.MaintenancePlans.Include(x => x.Equipment).FirstOrDefaultAsync(x => x.Id == planId) ?? throw new BusinessException("Không tìm thấy kế hoạch bảo dưỡng.");
        if (p.Status != MaintenancePlanStatus.Active) throw new BusinessException("Kế hoạch chưa được duyệt hoặc đã ngừng.");
        if (await _db.MaintenanceOrders.AnyAsync(o => o.PlanId == p.Id && o.Status != MaintenanceStatus.Accepted && o.Status != MaintenanceStatus.Cancelled)) throw new BusinessException("Kế hoạch đã có phiếu bảo dưỡng đang mở.");
        var o = new MaintenanceOrder
        {
            Kind = p.Kind, EquipmentId = p.EquipmentId, PlanId = p.Id, Title = p.Title, DueDate = DateTime.Today, Status = MaintenanceStatus.Approved, EstimatedCost = p.EstimatedCost,
            Technician = p.Responsible, RequestedBy = "Kế hoạch " + p.Code + " (giờ chạy)", Priority = MaintenancePriority.Normal, CreatedById = _user.Id, BranchId = p.BranchId, Number = await _maint.NextNumberAsync(p.Kind, DateTime.Today)
        };
        var seq = 0;
        foreach (var line in (p.Checklist ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0)) o.Tasks.Add(new MaintenanceTask { Seq = ++seq, Description = line });
        _db.MaintenanceOrders.Add(o);
        await _db.SaveChangesAsync();
        return o;
    }

    /// <summary>Sự cố dừng máy ghi nhận tại xưởng → phiếu sửa chữa đột xuất cho thiết bị của chuyền / máy; lập lại cho cùng sự cố trả về phiếu đã có</summary>
    public async Task<MaintenanceOrder?> RepairFromDowntimeAsync(int logId)
    {
        var log = await _db.ResourceStatusLogs.Include(l => l.WorkCenter).Include(l => l.DowntimeReason).FirstOrDefaultAsync(l => l.Id == logId) ?? throw new BusinessException("Không tìm thấy sự cố dừng máy.");
        var existing = await _db.MaintenanceOrders.FirstOrDefaultAsync(o => o.ResourceStatusLogId == logId);
        if (existing != null) return existing;
        if (log.State == ResourceState.Running || log.State == ResourceState.Waiting) throw new BusinessException("Chỉ lập phiếu sửa chữa cho sự cố dừng máy hoặc bảo trì.");
        var eq = await _db.Equipments.Where(e => e.WorkCenterId == log.WorkCenterId && e.Status != EquipmentStatus.Retired).OrderBy(e => e.Criticality).ThenBy(e => e.Code).FirstOrDefaultAsync();
        if (eq == null) return null;   // chuyền chưa gắn thiết bị trong hồ sơ bảo trì
        var reason = log.DowntimeReason?.Name ?? log.Reason ?? "Dừng máy";
        var o = new MaintenanceOrder
        {
            Kind = MaintenanceKind.Breakdown, EquipmentId = eq.Id, Title = $"Sửa chữa sự cố: {reason}", Symptom = $"{log.WorkCenter?.Code} dừng lúc {log.StartedAt:dd/MM HH:mm}: {reason}", Priority = MaintenancePriority.Urgent,
            DueDate = DateTime.Today, ReportedAt = log.StartedAt, RequestedBy = log.UserName ?? "Xưởng sản xuất", ResourceStatusLogId = log.Id, DowntimeHours = log.EndedAt == null ? 0 : Math.Round(log.Minutes / 60m, 2)
        };
        o = await _maint.CreateAsync(o);
        await _notify.NotifyAsync(new[] { AppRoles.Maintenance, AppRoles.Production, AppRoles.Admin }, null, $"Yêu cầu sửa chữa {o.Number}: {eq.Code} {eq.Name}", $"{reason} · báo từ xưởng lúc {log.StartedAt:HH:mm}", $"/MaintenanceOrders/Details/{o.Id}", "danger", "MES");
        return o;
    }

    public async Task<List<BreakdownRow>> BreakdownsAsync(DateTime from, DateTime to)
    {
        var end = to.Date.AddDays(1);
        var logs = await _db.ResourceStatusLogs.AsNoTracking().Include(l => l.WorkCenter).Include(l => l.DowntimeReason)
            .Where(l => l.StartedAt >= from.Date && l.StartedAt < end && l.State == ResourceState.Down && (l.DowntimeReasonId == null || l.DowntimeReason!.Category == DowntimeCategory.Breakdown)).OrderByDescending(l => l.StartedAt).ToListAsync();
        var ids = logs.Select(l => l.Id).ToList(); var wcIds = logs.Where(l => l.WorkCenterId != 0).Select(l => l.WorkCenterId).Distinct().ToList();
        var orders = (await _db.MaintenanceOrders.AsNoTracking().Where(o => o.ResourceStatusLogId != null && ids.Contains(o.ResourceStatusLogId.Value)).ToListAsync()).ToDictionary(o => o.ResourceStatusLogId!.Value);
        var eqs = (await _db.Equipments.AsNoTracking().Where(e => e.WorkCenterId != null && wcIds.Contains(e.WorkCenterId.Value) && e.Status != EquipmentStatus.Retired).ToListAsync()).GroupBy(e => e.WorkCenterId!.Value).ToDictionary(g => g.Key, g => g.First());
        return logs.Select(l => new BreakdownRow(l, eqs.GetValueOrDefault(l.WorkCenterId), orders.GetValueOrDefault(l.Id))).ToList();
    }
}
