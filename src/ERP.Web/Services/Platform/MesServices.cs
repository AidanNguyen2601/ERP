using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Trạng thái hiện tại của một nguồn lực (xưởng / chuyền / máy / khuôn / công cụ)</summary>
public record ResourceStatus(WorkCenter Center, ResourceState State, string Detail, string Source, DateTime? Since, DateTime? ExpectedBack,
    ProductionOperation? Op, int ProgressPct, decimal TodayGood, int Crew, decimal DownMinutesToday)
{
    public int Minutes => Since == null ? 0 : (int)Math.Max(0, (DateTime.Now - Since.Value).TotalMinutes);
}

/// <summary>
/// Trạng thái nguồn lực theo thời gian thực. Thứ tự ưu tiên: (1) trạng thái đặt tay còn hiệu lực (dừng / chờ / bảo trì kèm lý do),
/// (2) thiết bị gắn với nguồn lực đang hỏng / đang bảo trì (từ phân hệ bảo dưỡng), (3) có công đoạn đang làm → Chạy,
/// (4) có công đoạn đến giờ nhưng chưa bắt đầu → Chờ, (5) rảnh → Chờ việc.
/// </summary>
public class ResourceStateService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user;
    public ResourceStateService(ErpDbContext db, CurrentUser user) { _db = db; _user = user; }

    public async Task<List<ResourceStatus>> SnapshotAsync(DateTime? now = null)
    {
        var t = now ?? DateTime.Now; var today = t.Date;
        var centers = await _db.WorkCenters.Where(w => w.IsActive).OrderBy(w => w.Code).ToListAsync();
        var logs = await _db.ResourceStatusLogs.Where(l => l.EndedAt == null || l.StartedAt >= today).ToListAsync();
        var equipment = await _db.Equipments.Where(e => e.WorkCenterId != null && (e.Status == EquipmentStatus.Down || e.Status == EquipmentStatus.UnderMaintenance)).ToListAsync();
        var ops = await _db.ProductionOperations.Include(o => o.ProductionOrder).ThenInclude(p => p!.Item)
            .Where(o => o.Status != OperationStatus.Done && (o.ProductionOrder!.Status == ProductionStatus.Released || o.ProductionOrder.Status == ProductionStatus.InProgress)).ToListAsync();
        var crew = (await _db.OperationCrews.Select(c => c.ProductionOperationId).ToListAsync()).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var outputs = await _db.ProductionOutputs.Where(o => o.Date == today && o.WorkCenterId != null).GroupBy(o => o.WorkCenterId!.Value).Select(g => new { g.Key, Q = g.Sum(o => o.GoodQty) }).ToDictionaryAsync(x => x.Key, x => x.Q);
        var shortage = await new AllocationService(_db).ShortageAsync();
        var list = new List<ResourceStatus>();
        foreach (var c in centers)
        {
            var open = logs.Where(l => l.WorkCenterId == c.Id && l.EndedAt == null).OrderByDescending(l => l.StartedAt).FirstOrDefault();
            var down = logs.Where(l => l.WorkCenterId == c.Id && l.State is ResourceState.Down or ResourceState.Maintenance).Sum(l => (decimal)((l.EndedAt ?? t) - (l.StartedAt < today ? today : l.StartedAt)).TotalMinutes);
            var mine = ops.Where(o => o.WorkCenterId == c.Id || o.ToolId == c.Id).ToList();
            var running = mine.Where(o => o.Status == OperationStatus.InProgress).OrderBy(o => o.StartedAt).FirstOrDefault();
            int Pct(ProductionOperation o) => o.ProductionOrder!.Quantity <= 0 ? 0 : (int)Math.Min(100, o.GoodQty * 100 / o.ProductionOrder.Quantity);
            int Crw(ProductionOperation? o) => o == null ? 0 : crew.GetValueOrDefault(o.Id);
            decimal good = outputs.GetValueOrDefault(c.Id);
            ResourceStatus St(ResourceState s, string detail, string src, DateTime? since, DateTime? back = null, ProductionOperation? op = null) =>
                new(c, s, detail, src, since, back, op, op == null ? 0 : Pct(op), good, Crw(op), Math.Round(down, 0));
            if (open != null)
                list.Add(St(open.State, open.Reason ?? "", "Đặt tay", open.StartedAt, open.ExpectedBack, running));
            else if (equipment.FirstOrDefault(e => e.WorkCenterId == c.Id) is { } eq)
                list.Add(St(eq.Status == EquipmentStatus.Down ? ResourceState.Down : ResourceState.Maintenance, $"{eq.Code} {eq.Name}" + (eq.Status == EquipmentStatus.Down ? " đang hỏng" : " đang bảo dưỡng"), "Bảo dưỡng thiết bị", null));
            else if (running != null)
                list.Add(St(ResourceState.Running, $"{running.ProductionOrder!.Number} · {running.ProductionOrder.Item?.Name} · {running.Name}", "Công đoạn đang làm", running.StartedAt, null, running));
            else
            {
                var due = mine.Where(o => o.Status == OperationStatus.Pending && o.ProductionOrder!.Status != ProductionStatus.Draft && (o.PlannedStart == null || o.PlannedStart <= t.AddHours(2))).OrderBy(o => o.PlannedStart).FirstOrDefault();
                if (due != null)
                    list.Add(St(ResourceState.Waiting, shortage.ContainsKey(due.ProductionOrderId) ? $"Chờ nguyên vật liệu – {due.ProductionOrder!.Number}" : $"Chờ bắt đầu {due.ProductionOrder!.Number} · {due.Name}", "Kế hoạch", due.PlannedStart, null, due));
                else list.Add(St(ResourceState.Waiting, "Chưa có việc", "Rảnh", null));
            }
        }
        return list;
    }

    /// <summary>Đặt tay trạng thái nguồn lực: Dừng / Chờ / Bảo trì kèm lý do; Chạy = kết thúc trạng thái đặt tay (quay lại tự động)</summary>
    public async Task SetStateAsync(int workCenterId, ResourceState state, string? reason, DateTime? expectedBack, int? reasonId = null, DateTime? at = null, string source = "Nhập tay")
    {
        var wc = await _db.WorkCenters.FindAsync(workCenterId) ?? throw new BusinessException("Không tìm thấy nguồn lực.");
        var now = at ?? DateTime.Now;
        if (reasonId != null)
        {
            var dr = await _db.DowntimeReasons.FindAsync(reasonId.Value) ?? throw new BusinessException("Không tìm thấy nguyên nhân dừng.");
            if (string.IsNullOrWhiteSpace(reason)) reason = dr.Name;
        }
        foreach (var o in await _db.ResourceStatusLogs.Where(l => l.WorkCenterId == workCenterId && l.EndedAt == null).ToListAsync())
        {
            o.EndedAt = now < o.StartedAt ? o.StartedAt : now;
            var mo = await _db.MaintenanceOrders.FirstOrDefaultAsync(m => m.ResourceStatusLogId == o.Id && m.Status != MaintenanceStatus.Accepted && m.Status != MaintenanceStatus.Cancelled);
            if (mo != null) mo.DowntimeHours = Math.Round(o.Minutes / 60m, 2);   // phiếu sửa chữa sinh từ sự cố nhận thời gian dừng máy thực tế
        }
        if (state != ResourceState.Running)
        {
            if (state == ResourceState.Down && string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do dừng.");
            _db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = workCenterId, State = state, Reason = reason, DowntimeReasonId = reasonId, Source = source, StartedAt = now, ExpectedBack = expectedBack, UserId = _user.Id, UserName = _user.Name });
        }
        await _db.SaveChangesAsync();
    }

    /// <summary>Bắt đầu công đoạn: chuyển trạng thái Đang làm và phát lệnh sản xuất sang Đang sản xuất</summary>
    public async Task StartOperationAsync(int operationId)
    {
        var op = await _db.ProductionOperations.Include(o => o.ProductionOrder).FirstOrDefaultAsync(o => o.Id == operationId) ?? throw new BusinessException("Không tìm thấy công đoạn.");
        var po = op.ProductionOrder!;
        if (po.Status is not (ProductionStatus.Released or ProductionStatus.InProgress)) throw new BusinessException("Lệnh sản xuất chưa được phát hoặc đã kết thúc.");
        if (op.Status == OperationStatus.Done) throw new BusinessException("Công đoạn đã hoàn thành.");
        if (op.WorkCenterId != null && await _db.ProductionOperations.AnyAsync(o => o.Id != op.Id && o.WorkCenterId == op.WorkCenterId && o.Status == OperationStatus.InProgress))
            throw new BusinessException("Nguồn lực đang chạy một công đoạn khác – hoàn thành hoặc dừng công đoạn đó trước.");
        if (op.WorkCenterId != null && await _db.ResourceStatusLogs.AnyAsync(l => l.WorkCenterId == op.WorkCenterId && l.EndedAt == null && (l.State == ResourceState.Down || l.State == ResourceState.Maintenance)))
            throw new BusinessException("Nguồn lực đang dừng / bảo trì – chọn \"Chạy\" trước khi bắt đầu công đoạn.");
        op.Status = OperationStatus.InProgress; op.StartedAt ??= DateTime.Now;
        if (po.Status == ProductionStatus.Released) po.Status = ProductionStatus.InProgress;
        await _db.SaveChangesAsync();
    }

    /// <summary>Tạm dừng công đoạn (về lại Chưa làm nhưng giữ số đã làm) – nguồn lực chuyển Chờ</summary>
    public async Task PauseOperationAsync(int operationId)
    {
        var op = await _db.ProductionOperations.FindAsync(operationId) ?? throw new BusinessException("Không tìm thấy công đoạn.");
        if (op.Status != OperationStatus.InProgress) throw new BusinessException("Công đoạn không ở trạng thái đang làm.");
        op.Status = OperationStatus.Pending;
        await _db.SaveChangesAsync();
    }
}

public record ConflictItem(string Level, string Kind, string Message, int? OrderId = null, int? OperationId = null);

/// <summary>Phân bổ nguồn lực cho công đoạn (máy / chuyền, khuôn, nhân sự) và phát hiện xung đột nguồn lực</summary>
public class AllocationService
{
    private readonly ErpDbContext _db;
    public AllocationService(ErpDbContext db) => _db = db;

    public static readonly ProductionStatus[] OpenStatuses = { ProductionStatus.Draft, ProductionStatus.Approved, ProductionStatus.Released, ProductionStatus.InProgress };

    /// <summary>Lệnh thiếu nguyên vật liệu: phần còn cần xuất lớn hơn tồn trong kho NVL của lệnh</summary>
    public async Task<Dictionary<int, List<string>>> ShortageAsync()
    {
        var lines = await _db.ProductionOrderLines.Include(l => l.Item).Include(l => l.ProductionOrder)
            .Where(l => OpenStatuses.Contains(l.ProductionOrder!.Status) && l.RequiredQty > l.IssuedQty).ToListAsync();
        if (lines.Count == 0) return new();
        var stock = await _db.StockLevels.GroupBy(s => new { s.ItemId, s.WarehouseId }).Select(g => new { g.Key.ItemId, g.Key.WarehouseId, Q = g.Sum(s => s.Quantity) }).ToListAsync();
        var res = new Dictionary<int, List<string>>();
        foreach (var l in lines)
        {
            var have = stock.Where(s => s.ItemId == l.ItemId && s.WarehouseId == l.ProductionOrder!.MaterialWarehouseId).Sum(s => s.Q);
            var need = l.RequiredQty - l.IssuedQty;
            if (need > have + 0.0005m) { if (!res.TryGetValue(l.ProductionOrderId, out var list)) res[l.ProductionOrderId] = list = new(); list.Add($"{l.Item?.Code} thiếu {(need - have):0.###}"); }
        }
        return res;
    }

    private static bool Overlap(DateTime? a1, DateTime? a2, DateTime? b1, DateTime? b2) => a1 != null && a2 != null && b1 != null && b2 != null && a1 < b2 && b1 < a2;

    /// <summary>Quy định định biên áp dụng: định mức riêng cho sản phẩm, rồi định mức chung của nguồn lực, rồi số công nhân khai báo ở nguồn lực</summary>
    public static int RequiredCrew(WorkCenter wc, int itemId, IEnumerable<ResourceStandard> stds) =>
        stds.Where(s => s.WorkCenterId == wc.Id && s.ItemId == itemId).Select(s => s.Crew).FirstOrDefault() is > 0 and var c ? c
        : stds.Where(s => s.WorkCenterId == wc.Id && s.ItemId == null).Select(s => s.Crew).FirstOrDefault() is > 0 and var c2 ? c2 : wc.Workers;

    /// <summary>Xung đột nguồn lực trong lịch hiện tại (hoặc chỉ của một lệnh / công đoạn)</summary>
    public async Task<List<ConflictItem>> ConflictsAsync(int? orderId = null, int? operationId = null, DateTime? now = null)
    {
        var t = now ?? DateTime.Now;
        var ops = await _db.ProductionOperations.Include(o => o.ProductionOrder).ThenInclude(p => p!.Item).Include(o => o.WorkCenter).Include(o => o.Tool).Include(o => o.Crew).ThenInclude(c => c.Employee)
            .Where(o => OpenStatuses.Contains(o.ProductionOrder!.Status) && o.Status != OperationStatus.Done && o.PlannedStart != null).ToListAsync();
        var stds = await _db.ResourceStandards.ToListAsync();
        var leaves = await _db.LeaveRequests.Include(l => l.Employee).Where(l => l.Status == LeaveStatus.Approved && l.ToDate >= t.Date).ToListAsync();
        var down = await _db.ResourceStatusLogs.Where(l => l.EndedAt == null && (l.State == ResourceState.Down || l.State == ResourceState.Maintenance)).ToListAsync();
        var eqDown = await _db.Equipments.Where(e => e.WorkCenterId != null && (e.Status == EquipmentStatus.Down || e.Status == EquipmentStatus.UnderMaintenance)).Select(e => e.WorkCenterId!.Value).ToListAsync();
        var res = new List<ConflictItem>();
        bool Mine(ProductionOperation o) => (orderId == null || o.ProductionOrderId == orderId) && (operationId == null || o.Id == operationId);
        string Name(ProductionOperation o) => $"{o.ProductionOrder!.Number} – {o.Name}";
        foreach (var a in ops.Where(Mine))
        {
            // 1. trùng lịch trên cùng máy / chuyền
            foreach (var b in ops.Where(b => b.Id != a.Id && b.WorkCenterId == a.WorkCenterId && a.WorkCenterId != null && Overlap(a.PlannedStart, a.PlannedEnd, b.PlannedStart, b.PlannedEnd)))
                if (a.Id < b.Id || !Mine(b)) res.Add(new("error", "Trùng lịch nguồn lực", $"{a.WorkCenter?.Code}: {Name(a)} ({a.PlannedStart:dd/MM HH:mm}–{a.PlannedEnd:HH:mm}) trùng {Name(b)} ({b.PlannedStart:dd/MM HH:mm}–{b.PlannedEnd:HH:mm})", a.ProductionOrderId, a.Id));
            // 2. trùng khuôn / công cụ
            if (a.ToolId != null)
                foreach (var b in ops.Where(b => b.Id != a.Id && b.ToolId == a.ToolId && Overlap(a.PlannedStart, a.PlannedEnd, b.PlannedStart, b.PlannedEnd)))
                    if (a.Id < b.Id || !Mine(b)) res.Add(new("error", "Trùng khuôn / công cụ", $"{a.Tool?.Code} {a.Tool?.Name} dùng cho cả {Name(a)} và {Name(b)} cùng lúc", a.ProductionOrderId, a.Id));
            // 3. nhân sự bị gán trùng giờ hoặc nghỉ phép
            foreach (var cr in a.Crew)
            {
                foreach (var b in ops.Where(b => b.Id != a.Id && b.Crew.Any(x => x.EmployeeId == cr.EmployeeId) && Overlap(a.PlannedStart, a.PlannedEnd, b.PlannedStart, b.PlannedEnd)))
                    if (a.Id < b.Id || !Mine(b)) res.Add(new("error", "Trùng nhân sự", $"{cr.Employee?.FullName} được gán cho {Name(a)} và {Name(b)} cùng lúc", a.ProductionOrderId, a.Id));
                foreach (var lv in leaves.Where(l => l.EmployeeId == cr.EmployeeId && l.FromDate <= a.PlannedEnd!.Value.Date && l.ToDate >= a.PlannedStart!.Value.Date))
                    res.Add(new("error", "Nhân sự nghỉ phép", $"{cr.Employee?.FullName} nghỉ {lv.FromDate:dd/MM}–{lv.ToDate:dd/MM} nhưng được gán cho {Name(a)}", a.ProductionOrderId, a.Id));
            }
            // 4. thiếu định biên
            if (a.WorkCenter != null && a.Crew.Count > 0 && a.ProductionOrder?.ItemId is int item)
            {
                var need = RequiredCrew(a.WorkCenter, item, stds);
                if (a.Crew.Count < need) res.Add(new("warning", "Thiếu định biên", $"{Name(a)}: gán {a.Crew.Count}/{need} người theo định biên của {a.WorkCenter.Code}", a.ProductionOrderId, a.Id));
            }
            // 5. nguồn lực đang dừng / hỏng trong thời gian dự kiến làm
            if (a.WorkCenterId != null)
            {
                var lg = down.FirstOrDefault(d => d.WorkCenterId == a.WorkCenterId);
                var inDown = eqDown.Contains(a.WorkCenterId.Value) || lg != null;
                var back = lg?.ExpectedBack ?? (inDown ? t.AddHours(24) : (DateTime?)null);
                if (inDown && a.PlannedStart < back)
                    res.Add(new("error", "Nguồn lực không sẵn sàng", $"{a.WorkCenter?.Code} đang dừng / hỏng" + (lg?.ExpectedBack != null ? $" đến {lg.ExpectedBack:dd/MM HH:mm}" : "") + $" nhưng {Name(a)} dự kiến bắt đầu {a.PlannedStart:dd/MM HH:mm}", a.ProductionOrderId, a.Id));
            }
            // 6. công đoạn sau bắt đầu trước khi công đoạn trước kết thúc
            var prev = ops.Where(p => p.ProductionOrderId == a.ProductionOrderId && p.Seq < a.Seq && p.PlannedEnd != null).OrderByDescending(p => p.Seq).FirstOrDefault();
            if (prev != null && a.PlannedStart < prev.PlannedEnd) res.Add(new("warning", "Sai thứ tự công đoạn", $"{Name(a)} bắt đầu {a.PlannedStart:dd/MM HH:mm} trước khi công đoạn \"{prev.Name}\" kết thúc ({prev.PlannedEnd:dd/MM HH:mm})", a.ProductionOrderId, a.Id));
        }
        return res.GroupBy(c => (c.Kind, c.Message)).Select(g => g.First()).OrderBy(c => c.Level == "error" ? 0 : 1).ThenBy(c => c.Kind).ToList();
    }

    /// <summary>Nhân sự rảnh trong khoảng thời gian (không bị gán trùng giờ, không nghỉ phép đã duyệt)</summary>
    public async Task<Dictionary<int, string?>> AvailabilityAsync(DateTime from, DateTime to, int? exceptOperationId)
    {
        var busy = await _db.OperationCrews.Include(c => c.Operation).ThenInclude(o => o!.ProductionOrder)
            .Where(c => c.ProductionOperationId != exceptOperationId && c.Operation!.PlannedStart < to && c.Operation.PlannedEnd > from && c.Operation.Status != OperationStatus.Done)
            .Select(c => new { c.EmployeeId, c.Operation!.ProductionOrder!.Number }).ToListAsync();
        var leave = await _db.LeaveRequests.Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= to.Date && l.ToDate >= from.Date).Select(l => l.EmployeeId).ToListAsync();
        var res = new Dictionary<int, string?>();
        foreach (var e in await _db.Employees.Where(e => e.IsActive).Select(e => e.Id).ToListAsync())
            res[e] = leave.Contains(e) ? "Nghỉ phép" : busy.FirstOrDefault(b => b.EmployeeId == e) is { } b ? "Đang làm " + b.Number : null;
        return res;
    }

    /// <summary>Gán nguồn lực cho công đoạn; trả về các xung đột phát sinh (không chặn – người lập kế hoạch quyết định)</summary>
    public async Task<List<ConflictItem>> AssignAsync(int operationId, int? workCenterId, int? toolId, IEnumerable<int> employeeIds)
    {
        var op = await _db.ProductionOperations.Include(o => o.Crew).FirstOrDefaultAsync(o => o.Id == operationId) ?? throw new BusinessException("Không tìm thấy công đoạn.");
        if (op.Status == OperationStatus.Done) throw new BusinessException("Công đoạn đã hoàn thành.");
        if (workCenterId != null)
        {
            var wc = await _db.WorkCenters.FindAsync(workCenterId) ?? throw new BusinessException("Không tìm thấy nguồn lực.");
            if (!wc.Schedulable) throw new BusinessException("Chỉ gán được chuyền hoặc máy cho công đoạn.");
            op.WorkCenterId = wc.Id;
        }
        if (toolId != null)
        {
            var tool = await _db.WorkCenters.FindAsync(toolId) ?? throw new BusinessException("Không tìm thấy khuôn / công cụ.");
            if (tool.Kind is not (ResourceKind.Tool or ResourceKind.Mold)) throw new BusinessException("Chọn nguồn lực loại Khuôn hoặc Công cụ.");
        }
        op.ToolId = toolId;
        var want = employeeIds.Distinct().ToHashSet();
        foreach (var c in op.Crew.Where(c => !want.Contains(c.EmployeeId)).ToList()) _db.OperationCrews.Remove(c);
        foreach (var e in want.Where(e => op.Crew.All(c => c.EmployeeId != e))) _db.OperationCrews.Add(new OperationCrew { ProductionOperationId = op.Id, EmployeeId = e });
        await _db.SaveChangesAsync();
        return await ConflictsAsync(operationId: op.Id);
    }
}

/// <summary>Báo cáo năng suất thực tế so với định biên và năng suất định mức theo nguồn lực × sản phẩm</summary>
public record ProductivityRow(WorkCenter Center, Item? Item, decimal Good, decimal Scrap, decimal Minutes, decimal AvgCrew, int StdCrew, decimal StdUph, decimal ActualUph, decimal LaborUph)
{
    public decimal Efficiency => StdUph <= 0 ? 0 : Math.Round(ActualUph * 100 / StdUph, 1);
    public decimal ScrapPct => Good + Scrap == 0 ? 0 : Math.Round(Scrap * 100 / (Good + Scrap), 1);
}

public class ProductivityService
{
    private readonly ErpDbContext _db;
    public ProductivityService(ErpDbContext db) => _db = db;

    public async Task<List<ProductivityRow>> ReportAsync(DateTime from, DateTime to)
    {
        var outs = await _db.ProductionOutputs.Include(o => o.ProductionOrder).Where(o => o.Date >= from && o.Date <= to && o.WorkCenterId != null).ToListAsync();
        var centers = await _db.WorkCenters.ToDictionaryAsync(w => w.Id);
        var items = await _db.Items.Where(i => outs.Select(o => o.ProductionOrder!.ItemId).Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        var stds = await _db.ResourceStandards.ToListAsync();
        var rows = new List<ProductivityRow>();
        foreach (var g in outs.GroupBy(o => (Wc: o.WorkCenterId!.Value, Item: o.ProductionOrder!.ItemId)))
        {
            var wc = centers[g.Key.Wc];
            var good = g.Sum(o => o.GoodQty); var minutes = g.Sum(o => o.Minutes);
            var std = stds.FirstOrDefault(s => s.WorkCenterId == wc.Id && s.ItemId == g.Key.Item) ?? stds.FirstOrDefault(s => s.WorkCenterId == wc.Id && s.ItemId == null);
            var stdUph = std?.UnitsPerHour > 0 ? std.UnitsPerHour : wc.UnitsPerHour;
            var crew = std?.Crew ?? wc.Workers;
            var wMinutes = g.Sum(o => o.Minutes * o.Workers);
            rows.Add(new ProductivityRow(wc, items.GetValueOrDefault(g.Key.Item), good, g.Sum(o => o.ScrapQty), minutes, minutes == 0 ? 0 : Math.Round(wMinutes / minutes, 1), crew, stdUph,
                minutes == 0 ? 0 : Math.Round(good / (minutes / 60m), 2), wMinutes == 0 ? 0 : Math.Round(good / (wMinutes / 60m), 2)));
        }
        return rows.OrderBy(r => r.Center.Code).ThenBy(r => r.Item?.Code).ToList();
    }
}

/// <summary>Thông báo cho bộ phận kế hoạch khi có sự kiện cần lập lại lịch (máy hỏng, thiếu NVL, đơn gấp)</summary>
public class MesEvents
{
    private readonly ErpDbContext _db; private readonly NotificationService _notify;
    public MesEvents(ErpDbContext db, NotificationService notify) { _db = db; _notify = notify; }

    public async Task ResourceDownAsync(int workCenterId, string reason)
    {
        var wc = await _db.WorkCenters.FindAsync(workCenterId);
        if (wc == null) return;
        var affected = await _db.ProductionOperations.CountAsync(o => o.WorkCenterId == workCenterId && o.Status != OperationStatus.Done && AllocationService.OpenStatuses.Contains(o.ProductionOrder!.Status) && (o.PlannedEnd == null || o.PlannedEnd >= DateTime.Now));
        await _notify.NotifyAsync(new[] { AppRoles.Production, AppRoles.Admin }, null, $"{wc.Code} {wc.Name} dừng: {reason}", $"{affected} công đoạn đang xếp lịch trên nguồn lực này – xem xét lập lại lịch.", "/Mes/Reschedule", "danger", "MES");
    }

    public async Task UrgentOrderAsync(ProductionOrder po)
    {
        await _notify.NotifyAsync(new[] { AppRoles.Production, AppRoles.Admin }, null, $"Lệnh {po.Number} được đặt mức ưu tiên {po.Priority.GetDisplayName()}", $"Hạn hoàn thành {po.DueDate:dd/MM/yyyy} – xem xét lập lại lịch để chen lệnh.", "/Mes/Reschedule", po.Priority == OrderPriority.Urgent ? "danger" : "warning", "MES");
    }
}
