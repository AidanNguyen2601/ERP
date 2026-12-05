using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

public class MesLogicTests
{
    private static readonly WorkCenter Wc = new() { Id = 1, Code = "W", Name = "W", SetupMinutes = 30, CleaningMinutes = 60 };
    private static Item I(int id, int? group) => new() { Id = id, Code = "I" + id, Name = "I" + id, GroupId = group };

    [Fact] public void Changeover_SameItem_IsZero() => Assert.Equal(0, CapacityScheduler.Changeover(Wc, I(1, 1), I(1, 1), new List<ChangeoverRule>()));
    [Fact] public void Changeover_NoPrevious_IsZero() => Assert.Equal(0, CapacityScheduler.Changeover(Wc, null, I(1, 1), new List<ChangeoverRule>()));
    [Fact] public void Changeover_SameGroup_SetupOnly() => Assert.Equal(30, CapacityScheduler.Changeover(Wc, I(1, 1), I(2, 1), new List<ChangeoverRule>()));
    [Fact] public void Changeover_DifferentGroup_SetupPlusCleaning() => Assert.Equal(90, CapacityScheduler.Changeover(Wc, I(1, 1), I(2, 2), new List<ChangeoverRule>()));

    [Fact]
    public void Changeover_MostSpecificRuleWins()
    {
        var rules = new List<ChangeoverRule>
        {
            new() { SetupMinutes = 5, CleaningMinutes = 5 },                                                  // chung
            new() { ToGroupId = 2, SetupMinutes = 20, CleaningMinutes = 0 },                                   // theo nhóm đến
            new() { WorkCenterId = 1, FromGroupId = 1, ToGroupId = 2, SetupMinutes = 40, CleaningMinutes = 15 }, // cụ thể nhất
            new() { WorkCenterId = 99, SetupMinutes = 999 },                                                    // nguồn lực khác: bỏ qua
        };
        Assert.Equal(55, CapacityScheduler.Changeover(Wc, I(1, 1), I(2, 2), rules));
        Assert.Equal(20, CapacityScheduler.Changeover(Wc, I(1, 3), I(2, 2), rules));
        Assert.Equal(10, CapacityScheduler.Changeover(Wc, I(1, 3), I(2, 4), rules));
    }

    [Fact]
    public void RequiredCrew_PrefersItemStandard_ThenGeneral_ThenCenterWorkers()
    {
        var wc = new WorkCenter { Id = 7, Workers = 2 };
        var stds = new List<ResourceStandard> { new() { WorkCenterId = 7, ItemId = null, Crew = 3 }, new() { WorkCenterId = 7, ItemId = 10, Crew = 5 } };
        Assert.Equal(5, AllocationService.RequiredCrew(wc, 10, stds));
        Assert.Equal(3, AllocationService.RequiredCrew(wc, 11, stds));
        Assert.Equal(2, AllocationService.RequiredCrew(wc, 11, new List<ResourceStandard>()));
    }

    [Fact]
    public void ResourceKind_Schedulable_OnlyLinesAndMachines()
    {
        Assert.True(new WorkCenter { Kind = ResourceKind.Line }.Schedulable); Assert.True(new WorkCenter { Kind = ResourceKind.Machine }.Schedulable);
        Assert.False(new WorkCenter { Kind = ResourceKind.Mold }.Schedulable); Assert.False(new WorkCenter { Kind = ResourceKind.Workshop }.Schedulable);
    }

    [Fact]
    public void ProductivityRow_Efficiency()
    {
        var r = new ProductivityRow(new WorkCenter(), null, 90, 10, 600, 3, 4, 10, 9, 3);
        Assert.Equal(90, r.Efficiency); Assert.Equal(10, r.ScrapPct);
    }
}

[Collection("erp")]
public class MesIntegrationTests
{
    private readonly ErpFixture _f;
    public MesIntegrationTests(ErpFixture f) => _f = f;

    private sealed class Scratch
    {
        public WorkCenter A = null!, B = null!; public Item Item1 = null!, Item2 = null!; public Dictionary<int, int> Boms = new(); public List<int> Orders = new(); public int WarehouseId;
    }

    /// <summary>Dữ liệu tạm cho một kịch bản: hai chuyền cùng nhóm tương đương, hai sản phẩm khác nhóm hàng; xóa hết khi dọn</summary>
    private async Task<Scratch> SetupAsync(string tag, decimal setup = 30, decimal clean = 60)
    {
        return await _f.WithDbAsync(async db =>
        {
            var s = new Scratch { WarehouseId = await db.Warehouses.Select(w => w.Id).FirstAsync() };
            var g1 = new ItemGroup { Code = "G1" + tag, Name = "Nhóm 1" }; var g2 = new ItemGroup { Code = "G2" + tag, Name = "Nhóm 2" };
            db.ItemGroups.AddRange(g1, g2); await db.SaveChangesAsync();
            s.Item1 = new Item { Code = "TA" + tag, Name = "SP A " + tag, Type = ItemType.FinishedGood, GroupId = g1.Id };
            s.Item2 = new Item { Code = "TB" + tag, Name = "SP B " + tag, Type = ItemType.FinishedGood, GroupId = g2.Id };
            db.Items.AddRange(s.Item1, s.Item2);
            s.A = new WorkCenter { Code = "TA" + tag, Name = "Chuyền A", Kind = ResourceKind.Line, HoursPerDay = 8, Efficiency = 100, Workers = 2, SetupMinutes = setup, CleaningMinutes = clean, AltGroup = "ALT" + tag };
            s.B = new WorkCenter { Code = "TB" + tag, Name = "Chuyền B", Kind = ResourceKind.Line, HoursPerDay = 8, Efficiency = 100, Workers = 2, SetupMinutes = setup, CleaningMinutes = clean, AltGroup = "ALT" + tag };
            db.WorkCenters.AddRange(s.A, s.B);
            await db.SaveChangesAsync();
            foreach (var it in new[] { s.Item1, s.Item2 }) { var b = new Bom { Code = "B-" + it.Code, FinishedItemId = it.Id }; db.Boms.Add(b); await db.SaveChangesAsync(); s.Boms[it.Id] = b.Id; }
            return s;
        });
    }

    private Task<int> AddOrderAsync(Scratch s, string number, Item item, WorkCenter wc, decimal minutes, OrderPriority prio = OrderPriority.Normal, int dueDays = 10, decimal qty = 10, bool shortage = false) =>
        _f.WithDbAsync(async db =>
        {
            var po = new ProductionOrder { Number = number, ItemId = item.Id, BomId = s.Boms[item.Id], Quantity = qty, Status = ProductionStatus.Released, Priority = prio, StartDate = DateTime.Today, DueDate = DateTime.Today.AddDays(dueDays),
                MaterialWarehouseId = s.WarehouseId, FinishedWarehouseId = s.WarehouseId };
            po.Operations.Add(new ProductionOperation { Seq = 1, Name = "Gia công " + number, WorkCenterId = wc.Id, PlannedMinutes = minutes });
            if (shortage) po.Lines.Add(new ProductionOrderLine { ItemId = item.Id, RequiredQty = 1_000_000, IssuedQty = 0 });
            db.ProductionOrders.Add(po); await db.SaveChangesAsync(); s.Orders.Add(po.Id); return po.Id;
        });

    private Task CleanAsync(Scratch s) => _f.WithDbAsync(async db =>
    {
        var ids = s.Orders;
        var ops = await db.ProductionOperations.Where(o => ids.Contains(o.ProductionOrderId)).Select(o => o.Id).ToListAsync();
        await db.ScheduleChanges.Where(c => ops.Contains(c.ProductionOperationId)).ExecuteDeleteAsync();
        await db.OperationCrews.Where(c => ops.Contains(c.ProductionOperationId)).ExecuteDeleteAsync();
        await db.ProductionOutputs.Where(o => ids.Contains(o.ProductionOrderId)).ExecuteDeleteAsync();
        await db.ProductionOperations.Where(o => ids.Contains(o.ProductionOrderId)).ExecuteDeleteAsync();
        await db.ProductionOrderLines.Where(l => ids.Contains(l.ProductionOrderId)).ExecuteDeleteAsync();
        await db.ProductionOrders.Where(o => ids.Contains(o.Id)).ExecuteDeleteAsync();
        await db.ResourceStatusLogs.Where(l => l.WorkCenterId == s.A.Id || l.WorkCenterId == s.B.Id).ExecuteDeleteAsync();
        await db.ResourceStandards.Where(x => x.WorkCenterId == s.A.Id || x.WorkCenterId == s.B.Id).ExecuteDeleteAsync();
        await db.WorkCenters.Where(w => w.Id == s.A.Id || w.Id == s.B.Id).ExecuteDeleteAsync();
        await db.Boms.Where(b => b.FinishedItemId == s.Item1.Id || b.FinishedItemId == s.Item2.Id).ExecuteDeleteAsync();
        await db.Items.Where(i => i.Id == s.Item1.Id || i.Id == s.Item2.Id).ExecuteDeleteAsync();
        await db.ItemGroups.Where(g => g.Id == s.Item1.GroupId || g.Id == s.Item2.GroupId).ExecuteDeleteAsync();
        return 0;
    });

    private async Task<List<ScheduleSlot>> PlanAsync(SchedOptions? opt = null, DateTime? start = null)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CapacityScheduler>().PlanAsync(start ?? new DateTime(2030, 1, 7, 8, 0, 0), opt);   // thứ Hai
    }

    private static ScheduleSlot Slot(List<ScheduleSlot> plan, string number) => plan.First(s => s.Order.Number == number);

    [Fact]
    public async Task Scheduler_PriorityBeatsDueDate_AndChangeoverIsInserted()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("P1");
        try
        {
            await AddOrderAsync(s, "T-P1-NORMAL", s.Item1, s.A, 120, OrderPriority.Normal, dueDays: 2);
            await AddOrderAsync(s, "T-P1-URGENT", s.Item2, s.A, 120, OrderPriority.Urgent, dueDays: 20);
            var plan = await PlanAsync(new SchedOptions(false, false));
            var urgent = Slot(plan, "T-P1-URGENT"); var normal = Slot(plan, "T-P1-NORMAL");
            Assert.True(urgent.Start < normal.Start, "Lệnh khẩn phải được xếp trước dù hạn xa hơn");
            Assert.Equal(new DateTime(2030, 1, 7, 8, 0, 0), urgent.Start);
            Assert.Equal(0, urgent.ChangeoverMinutes);
            Assert.Equal(90, normal.ChangeoverMinutes);                       // khác nhóm hàng: đổi mã 30 + vệ sinh 60
            Assert.Equal(urgent.End, normal.Start);                           // nối tiếp nhau, thời gian đổi mã nằm trong khối
            Assert.Equal(urgent.End.AddMinutes(90 + 120), normal.End);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Scheduler_MinimizeChangeover_GroupsSameProducts()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("P2");
        try
        {
            await AddOrderAsync(s, "T-P2-A1", s.Item1, s.A, 60); await AddOrderAsync(s, "T-P2-B1", s.Item2, s.A, 60); await AddOrderAsync(s, "T-P2-A2", s.Item1, s.A, 60);
            var plain = (await PlanAsync(new SchedOptions(false, false))).Where(x => x.Center.Id == s.A.Id).OrderBy(x => x.Start).ToList();
            var grouped = (await PlanAsync(new SchedOptions(true, false))).Where(x => x.Center.Id == s.A.Id).OrderBy(x => x.Start).ToList();
            Assert.Equal(2, plain.Count(x => x.ChangeoverMinutes > 0));       // A → B → A: hai lần đổi mã
            Assert.Equal(1, grouped.Count(x => x.ChangeoverMinutes > 0));     // A → A → B: một lần
            Assert.True(grouped.Last().End < plain.Last().End, "Gom nhóm phải kết thúc sớm hơn");
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Scheduler_RespectsLockedOperations_NoOverlap()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("P3", 0, 0);
        try
        {
            await AddOrderAsync(s, "T-P3-FIX", s.Item1, s.A, 240); await AddOrderAsync(s, "T-P3-OTHER", s.Item1, s.A, 120);
            var fixedStart = new DateTime(2030, 1, 7, 9, 0, 0);
            await _f.WithDbAsync(async db => { var op = await db.ProductionOperations.FirstAsync(o => o.ProductionOrder!.Number == "T-P3-FIX"); op.Locked = true; op.PlannedStart = fixedStart; op.PlannedEnd = fixedStart.AddHours(4); await db.SaveChangesAsync(); return 0; });
            var plan = (await PlanAsync(new SchedOptions(false, false))).Where(x => x.Center.Id == s.A.Id).ToList();
            var fix = Slot(plan, "T-P3-FIX"); var other = Slot(plan, "T-P3-OTHER");
            Assert.True(fix.Locked); Assert.Equal(fixedStart, fix.Start); Assert.Equal(fixedStart.AddHours(4), fix.End);
            Assert.False(other.Start < fix.End && fix.Start < other.End, "Công đoạn khác không được chồng lên công đoạn đã khóa");
            // sau khi mở khóa, lệnh thứ nhất được xếp lại từ đầu ngày
            using var scope = _f.Factory!.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<CapacityScheduler>().UnlockAsync(null);
            var again = Slot(await PlanAsync(new SchedOptions(false, false)), "T-P3-FIX");
            Assert.False(again.Locked); Assert.Equal(new DateTime(2030, 1, 7, 8, 0, 0), again.Start);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Scheduler_DownResource_WaitsForRecovery_OrMovesToEquivalentResource()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("P4", 0, 0);
        try
        {
            await AddOrderAsync(s, "T-P4-X", s.Item1, s.A, 120);
            var mon = DateTime.Today; while (mon.DayOfWeek != DayOfWeek.Monday || mon <= DateTime.Today.AddDays(1)) mon = mon.AddDays(1);   // cố định vào đầu tuần làm việc để kết quả không phụ thuộc ngày chạy test (lịch bỏ Chủ nhật)
            var now = mon.AddHours(8.5); var back = now.AddHours(30);
            await _f.WithDbAsync(async db => { db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = s.A.Id, State = ResourceState.Down, Reason = "Hỏng", StartedAt = now.AddHours(-1), ExpectedBack = back }); await db.SaveChangesAsync(); return 0; });
            var wait = Slot(await PlanAsync(new SchedOptions(false, false), now), "T-P4-X");
            Assert.Equal(s.A.Id, wait.Center.Id); Assert.True(wait.Start >= back, "Không xếp việc cho nguồn lực đang dừng trước khi nó chạy lại");
            var alt = Slot(await PlanAsync(new SchedOptions(false, true), now), "T-P4-X");
            Assert.Equal(s.B.Id, alt.Center.Id); Assert.Equal(s.A.Id, alt.MovedFrom?.Id); Assert.True(alt.Start < back, "Chuyển sang chuyền thay thế phải làm được ngay, không chờ chuyền hỏng");
            Assert.Contains("Chuyển từ", alt.Note);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Scheduler_ShortageOrdersGoAfterOthers_AndAreFlagged()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("P5", 0, 0);
        try
        {
            await AddOrderAsync(s, "T-P5-SHORT", s.Item1, s.A, 60, dueDays: 1, shortage: true); await AddOrderAsync(s, "T-P5-OK", s.Item1, s.A, 60, dueDays: 5);
            var plan = await PlanAsync(new SchedOptions(false, false));
            Assert.True(Slot(plan, "T-P5-SHORT").Shortage); Assert.False(Slot(plan, "T-P5-OK").Shortage);
            Assert.True(Slot(plan, "T-P5-OK").Start < Slot(plan, "T-P5-SHORT").Start);
            using var scope = _f.Factory!.Services.CreateScope();
            var sh = await scope.ServiceProvider.GetRequiredService<AllocationService>().ShortageAsync();
            Assert.Contains(sh, x => x.Value.Any(v => v.Contains("thiếu")));
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Scheduler_UsesStandardRate_ForRunTime()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("P6", 0, 0);
        try
        {
            await AddOrderAsync(s, "T-P6", s.Item1, s.A, 999, qty: 20);            // phút kế hoạch 999 bị bỏ qua khi có năng suất định mức
            await _f.WithDbAsync(async db => { db.ResourceStandards.Add(new ResourceStandard { WorkCenterId = s.A.Id, ItemId = s.Item1.Id, Crew = 2, UnitsPerHour = 5 }); await db.SaveChangesAsync(); return 0; });
            var slot = Slot(await PlanAsync(new SchedOptions(false, false)), "T-P6");
            Assert.Equal(4, Math.Round((slot.End - slot.Start).TotalHours, 2));    // 20 SP ÷ 5 SP/giờ
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Conflicts_DetectOverlapToolCrewLeaveShortCrewAndDown()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C1", 0, 0);
        try
        {
            var o1 = await AddOrderAsync(s, "T-C1-1", s.Item1, s.A, 120); var o2 = await AddOrderAsync(s, "T-C1-2", s.Item2, s.A, 120);
            var t0 = DateTime.Now.Date.AddDays(3).AddHours(9);
            var emp = await _f.WithDbAsync(db => db.Employees.Where(e => e.IsActive).OrderBy(e => e.Id).Skip(1).FirstAsync());
            var mold = await _f.WithDbAsync(async db => { var m = new WorkCenter { Code = "TM-C1", Name = "Khuôn thử", Kind = ResourceKind.Mold, HoursPerDay = 8, Efficiency = 100 }; db.WorkCenters.Add(m); await db.SaveChangesAsync(); return m; });
            await _f.WithDbAsync(async db =>
            {
                foreach (var op in await db.ProductionOperations.Where(o => o.ProductionOrderId == o1 || o.ProductionOrderId == o2).ToListAsync())
                { op.PlannedStart = t0; op.PlannedEnd = t0.AddHours(2); op.ToolId = mold.Id; db.OperationCrews.Add(new OperationCrew { ProductionOperationId = op.Id, EmployeeId = emp.Id }); }
                db.LeaveRequests.Add(new LeaveRequest { EmployeeId = emp.Id, LeaveTypeId = await db.LeaveTypes.Select(l => l.Id).FirstAsync(), FromDate = t0.Date, ToDate = t0.Date, Days = 1, Status = LeaveStatus.Approved });
                db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = s.A.Id, State = ResourceState.Down, Reason = "Hỏng", StartedAt = DateTime.Now, ExpectedBack = t0.AddDays(2) });
                await db.SaveChangesAsync(); return 0;
            });
            try
            {
                using var scope = _f.Factory!.Services.CreateScope();
                var list = await scope.ServiceProvider.GetRequiredService<AllocationService>().ConflictsAsync();
                var kinds = list.Select(c => c.Kind).ToHashSet();
                Assert.Contains("Trùng lịch nguồn lực", kinds); Assert.Contains("Trùng khuôn / công cụ", kinds); Assert.Contains("Trùng nhân sự", kinds);
                Assert.Contains("Nhân sự nghỉ phép", kinds); Assert.Contains("Nguồn lực không sẵn sàng", kinds); Assert.Contains("Thiếu định biên", kinds);
                Assert.All(list.Where(c => c.Kind == "Thiếu định biên"), c => Assert.Equal("warning", c.Level));
                // trang phân bổ hiển thị xung đột
                var c = await _f.LoginAsync("sanxuat");
                var html = WebUtility.HtmlDecode(await c.GetStringAsync("/Mes/Allocation"));
                Assert.Contains("Trùng nhân sự", html); Assert.Contains("Xung đột nguồn lực", html);
            }
            finally
            {
                await _f.WithDbAsync(async db => { await db.LeaveRequests.Where(l => l.EmployeeId == emp.Id && l.FromDate == t0.Date && l.Days == 1).ExecuteDeleteAsync(); await db.ProductionOperations.Where(o => o.ToolId == mold.Id).ExecuteUpdateAsync(x => x.SetProperty(o => o.ToolId, (int?)null)); await db.WorkCenters.Where(w => w.Id == mold.Id).ExecuteDeleteAsync(); return 0; });
            }
        }
        finally
        {
            await _f.WithDbAsync(async db => { await db.ProductionOperations.Where(o => o.ToolId != null && o.ProductionOrder!.Number.StartsWith("T-C1")).ExecuteUpdateAsync(x => x.SetProperty(o => o.ToolId, (int?)null)); return 0; });
            await CleanAsync(s);
        }
    }

    [Fact]
    public async Task ResourceStatus_ManualDown_Resume_AndOperationStartPause()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("S1", 0, 0);
        try
        {
            var oid = await AddOrderAsync(s, "T-S1", s.Item1, s.A, 60);
            var c = await _f.LoginAsync("sanxuat");
            async Task<JsonElement> StateOf()
            {
                var doc = JsonDocument.Parse(await c.GetStringAsync("/Mes/StatusData"));
                return doc.RootElement.GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetInt32() == s.A.Id).Clone();
            }
            Assert.Equal(3, (await StateOf()).GetProperty("state").GetInt32());                       // có việc chờ bắt đầu → Chờ
            var op = await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == oid));
            await _f.PostAsync(c, "/Mes/Status", "/Mes/StartOp", ("id", op.Id.ToString()));
            var run = await StateOf();
            Assert.Equal(1, run.GetProperty("state").GetInt32()); Assert.Contains("T-S1", run.GetProperty("detail").GetString());
            Assert.Equal(ProductionStatus.InProgress, (await _f.WithDbAsync(db => db.ProductionOrders.FirstAsync(p => p.Id == oid))).Status);
            await _f.PostAsync(c, "/Mes/Status", "/Mes/PauseOp", ("id", op.Id.ToString()));
            Assert.NotEqual(1, (await StateOf()).GetProperty("state").GetInt32());
            // dừng đặt tay phải có lý do; có lý do thì ghi log + thông báo kế hoạch; không cho bắt đầu công đoạn khi đang dừng
            await _f.PostAsync(c, "/Mes/Status", "/Mes/SetState", ("id", s.A.Id.ToString()), ("state", ((int)ResourceState.Down).ToString()), ("reason", ""));
            Assert.Equal(0, await _f.WithDbAsync(db => db.ResourceStatusLogs.CountAsync(l => l.WorkCenterId == s.A.Id)));
            var before = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES"));
            await _f.PostAsync(c, "/Mes/Status", "/Mes/SetState", ("id", s.A.Id.ToString()), ("state", ((int)ResourceState.Down).ToString()), ("reason", "Hỏng motor"), ("expectedBack", DateTime.Now.AddHours(5).ToString("yyyy-MM-ddTHH:mm")));
            var down = await StateOf();
            Assert.Equal(2, down.GetProperty("state").GetInt32()); Assert.Equal("Hỏng motor", down.GetProperty("detail").GetString());
            Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES")) > before, "Bộ phận kế hoạch phải được báo khi nguồn lực dừng");
            await _f.PostAsync(c, "/Mes/Status", "/Mes/StartOp", ("id", op.Id.ToString()));
            Assert.Equal(OperationStatus.Pending, (await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.Id == op.Id))).Status);
            await _f.PostAsync(c, "/Mes/Status", "/Mes/SetState", ("id", s.A.Id.ToString()), ("state", ((int)ResourceState.Running).ToString()));
            Assert.NotEqual(2, (await StateOf()).GetProperty("state").GetInt32());
            Assert.NotNull((await _f.WithDbAsync(db => db.ResourceStatusLogs.FirstAsync(l => l.WorkCenterId == s.A.Id))).EndedAt);
            Assert.Contains("Thời gian dừng", WebUtility.HtmlDecode(await c.GetStringAsync("/Mes/Downtime")));
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task EquipmentBreakdown_MakesLinkedResourceDown()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("S2", 0, 0);
        try
        {
            await _f.WithDbAsync(async db => { db.Equipments.Add(new Equipment { Code = "TB-S2", Name = "Máy thử", WorkCenterId = s.A.Id, Status = EquipmentStatus.Down }); await db.SaveChangesAsync(); return 0; });
            var c = await _f.LoginAsync("admin");
            var doc = JsonDocument.Parse(await c.GetStringAsync("/Mes/StatusData"));
            var it = doc.RootElement.GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetInt32() == s.A.Id);
            Assert.Equal(2, it.GetProperty("state").GetInt32()); Assert.Equal("Bảo dưỡng thiết bị", it.GetProperty("source").GetString());
        }
        finally { await _f.WithDbAsync(async db => { await db.Equipments.Where(e => e.Code == "TB-S2").ExecuteDeleteAsync(); return 0; }); await CleanAsync(s); }
    }

    [Fact]
    public async Task DragMove_LocksOperation_WarnsOnConflict_AndLogsRun()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D1", 0, 0);
        try
        {
            var o1 = await AddOrderAsync(s, "T-D1-1", s.Item1, s.A, 120); var o2 = await AddOrderAsync(s, "T-D1-2", s.Item1, s.A, 120);
            var t0 = DateTime.Now.Date.AddDays(5).AddHours(8); while (t0.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) t0 = t0.AddDays(1);
            var ops = await _f.WithDbAsync(db => db.ProductionOperations.Where(o => o.ProductionOrderId == o1 || o.ProductionOrderId == o2).OrderBy(o => o.ProductionOrderId).ToListAsync());
            var c = await _f.LoginAsync("sanxuat");
            string Iso(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm");
            // kéo công đoạn 1 tới t0 (trống) → được, khóa lại
            var r1 = JsonDocument.Parse(await (await _f.PostAsync(c, "/Planning/Schedule", "/Planning/MoveOp", ("id", ops[0].Id.ToString()), ("start", Iso(t0)), ("centerId", s.A.Id.ToString()), ("force", "false"))).Content.ReadAsStringAsync());
            Assert.True(r1.RootElement.GetProperty("ok").GetBoolean(), r1.RootElement.ToString());
            var m1 = await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.Id == ops[0].Id));
            Assert.True(m1.Locked); Assert.Equal(t0, m1.PlannedStart); Assert.Equal(t0.AddHours(2), m1.PlannedEnd);
            // kéo công đoạn 2 chồng lên công đoạn 1 → bị chặn, không lưu; ép (force) thì lưu
            var r2 = JsonDocument.Parse(await (await _f.PostAsync(c, "/Planning/Schedule", "/Planning/MoveOp", ("id", ops[1].Id.ToString()), ("start", Iso(t0.AddHours(1))), ("centerId", s.A.Id.ToString()), ("force", "false"))).Content.ReadAsStringAsync());
            Assert.False(r2.RootElement.GetProperty("ok").GetBoolean()); Assert.Contains("trùng", r2.RootElement.GetProperty("conflicts")[0].GetString());
            Assert.Null((await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.Id == ops[1].Id))).PlannedStart);
            var r3 = JsonDocument.Parse(await (await _f.PostAsync(c, "/Planning/Schedule", "/Planning/MoveOp", ("id", ops[1].Id.ToString()), ("start", Iso(t0.AddHours(1))), ("centerId", s.A.Id.ToString()), ("force", "true"))).Content.ReadAsStringAsync());
            Assert.True(r3.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(2, await _f.WithDbAsync(db => db.ScheduleRuns.CountAsync(r => r.Trigger == ScheduleTrigger.Drag && (r.Note!.StartsWith("T-D1-1") || r.Note.StartsWith("T-D1-2")))));
            // chuyển sang chuyền khác
            var r4 = JsonDocument.Parse(await (await _f.PostAsync(c, "/Planning/Schedule", "/Planning/MoveOp", ("id", ops[1].Id.ToString()), ("start", Iso(t0)), ("centerId", s.B.Id.ToString()), ("force", "false"))).Content.ReadAsStringAsync());
            Assert.True(r4.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(s.B.Id, (await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.Id == ops[1].Id))).WorkCenterId);
            // vai trò không có quyền không kéo thả được
            var other = await _f.LoginAsync("thukho");
            var denied = await _f.PostAsync(other, "/Notifications", "/Planning/MoveOp", ("id", ops[0].Id.ToString()), ("start", Iso(t0)), ("centerId", s.A.Id.ToString()), ("force", "false"));
            Assert.True(denied.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Forbidden);
            await _f.PostAsync(c, "/Planning/Schedule", "/Planning/Unlock");
            Assert.DoesNotContain(true, await _f.WithDbAsync(db => db.ProductionOperations.Where(o => o.ProductionOrderId == o1 || o.ProductionOrderId == o2).Select(o => o.Locked).ToListAsync()));
        }
        finally { await _f.WithDbAsync(async db => { await db.ScheduleChanges.Where(x => x.Run!.Trigger == ScheduleTrigger.Drag && x.Run.Note!.StartsWith("T-D1")).ExecuteDeleteAsync(); await db.ScheduleRuns.Where(r => r.Trigger == ScheduleTrigger.Drag && r.Note!.StartsWith("T-D1")).ExecuteDeleteAsync(); return 0; }); await CleanAsync(s); }
    }

    [Fact]
    public async Task Reschedule_ShowsTriggers_AppliesAndLogs_ThenNotifies()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("R1", 0, 0);
        try
        {
            await AddOrderAsync(s, "T-R1", s.Item1, s.A, 120, OrderPriority.Urgent);
            await _f.WithDbAsync(async db => { db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = s.A.Id, State = ResourceState.Down, Reason = "Hỏng", StartedAt = DateTime.Now, ExpectedBack = DateTime.Now.AddDays(2) }); await db.SaveChangesAsync(); return 0; });
            var c = await _f.LoginAsync("sanxuat");
            var html = WebUtility.HtmlDecode(await c.GetStringAsync("/Mes/Reschedule"));
            Assert.Contains("Máy hỏng / nguồn lực dừng", html); Assert.Contains("ưu tiên cao / khẩn cấp", html);
            var notes = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES"));
            var r = await _f.PostAsync(c, "/Mes/Reschedule", "/Mes/RescheduleApply", ("reason", ((int)ScheduleTrigger.ResourceDown).ToString()), ("minimize", "false"), ("alternates", "true"), ("respectLocked", "true"), ("note", "Hỏng chuyền A"));
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            var run = await _f.WithDbAsync(db => db.ScheduleRuns.Include(x => x.Changes).OrderByDescending(x => x.Id).FirstAsync());
            Assert.Equal(ScheduleTrigger.ResourceDown, run.Trigger); Assert.Equal("Hỏng chuyền A", run.Note);
            var ch = run.Changes.FirstOrDefault(x => x.NewWorkCenterId == s.B.Id);
            Assert.NotNull(ch);                                                 // chuyền A hỏng → chuyển sang chuyền B cùng nhóm tương đương
            Assert.Equal(s.A.Id, ch!.OldWorkCenterId);
            Assert.Equal(s.B.Id, (await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.ProductionOrder!.Number == "T-R1"))).WorkCenterId);
            Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES")) > notes, "Lập lại lịch do sự kiện phải thông báo");
            Assert.Contains("T-R1", WebUtility.HtmlDecode(await c.GetStringAsync($"/Mes/History?id={run.Id}")));
        }
        finally { await _f.WithDbAsync(async db => { await db.ScheduleChanges.Where(x => x.Run!.Note == "Hỏng chuyền A").ExecuteDeleteAsync(); await db.ScheduleRuns.Where(r => r.Note == "Hỏng chuyền A").ExecuteDeleteAsync(); return 0; }); await CleanAsync(s); }
    }

    [Fact]
    public async Task Priority_Change_NotifiesPlanners()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("Y1", 0, 0);
        try
        {
            var oid = await AddOrderAsync(s, "T-Y1", s.Item1, s.A, 60);
            var c = await _f.LoginAsync("sanxuat");
            var before = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES"));
            await _f.PostAsync(c, $"/Production/Details/{oid}", $"/Production/SetPriority/{oid}", ("priority", ((int)OrderPriority.Urgent).ToString()));
            Assert.Equal(OrderPriority.Urgent, (await _f.WithDbAsync(db => db.ProductionOrders.FirstAsync(p => p.Id == oid))).Priority);
            Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES")) > before);
            Assert.Contains("Khẩn cấp", WebUtility.HtmlDecode(await c.GetStringAsync("/Production")));
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Assign_SavesCrewToolAndResource_AndWarnsShortCrew()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("A1", 0, 0);
        try
        {
            var oid = await AddOrderAsync(s, "T-A1", s.Item1, s.A, 60);
            var opId = (await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == oid))).Id;
            await _f.WithDbAsync(async db => { var op = await db.ProductionOperations.FirstAsync(o => o.Id == opId); op.PlannedStart = DateTime.Now.Date.AddDays(8).AddHours(8); op.PlannedEnd = op.PlannedStart.Value.AddHours(1); await db.SaveChangesAsync(); return 0; });
            var emps = await _f.WithDbAsync(db => db.Employees.Where(e => e.IsActive).OrderBy(e => e.Id).Take(1).Select(e => e.Id).ToListAsync());
            var c = await _f.LoginAsync("sanxuat");
            await _f.PostAsync(c, "/Mes/Allocation", $"/Mes/Assign/{opId}", ("workCenterId", s.B.Id.ToString()), ("employeeIds", emps[0].ToString()));
            var op2 = await _f.WithDbAsync(db => db.ProductionOperations.Include(o => o.Crew).FirstAsync(o => o.Id == opId));
            Assert.Equal(s.B.Id, op2.WorkCenterId); Assert.Single(op2.Crew);
            var html = WebUtility.HtmlDecode(await c.GetStringAsync($"/Mes/Allocation?orderId={oid}"));
            Assert.Contains("Thiếu định biên", html);                            // gán 1/2 người theo số công nhân khai báo
            // chỉ gán được chuyền / máy; khuôn phải đúng loại
            var bad = await _f.WithDbAsync(db => db.WorkCenters.Where(w => w.Kind == ResourceKind.Workshop).Select(w => w.Id).FirstOrDefaultAsync());
            if (bad > 0)
            {
                await _f.PostAsync(c, "/Mes/Allocation", $"/Mes/Assign/{opId}", ("workCenterId", bad.ToString()));
                Assert.Equal(s.B.Id, (await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.Id == opId))).WorkCenterId);
            }
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Productivity_ComparesActualWithStandard_AndExports()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("Q1", 0, 0);
        try
        {
            var oid = await AddOrderAsync(s, "T-Q1", s.Item1, s.A, 60);
            await _f.WithDbAsync(async db =>
            {
                db.ResourceStandards.Add(new ResourceStandard { WorkCenterId = s.A.Id, ItemId = s.Item1.Id, Crew = 2, UnitsPerHour = 10 });
                db.ProductionOutputs.Add(new ProductionOutput { ProductionOrderId = oid, WorkCenterId = s.A.Id, Date = DateTime.Today, GoodQty = 80, ScrapQty = 5, Minutes = 600, Workers = 3 });
                await db.SaveChangesAsync(); return 0;
            });
            using var scope = _f.Factory!.Services.CreateScope();
            var row = (await scope.ServiceProvider.GetRequiredService<ProductivityService>().ReportAsync(DateTime.Today.AddDays(-1), DateTime.Today)).First(r => r.Center.Id == s.A.Id);
            Assert.Equal(8, row.ActualUph); Assert.Equal(80, row.Efficiency); Assert.Equal(2.67m, row.LaborUph); Assert.Equal(3, row.AvgCrew); Assert.Equal(2, row.StdCrew); Assert.Equal(5.9m, row.ScrapPct);
            var c = await _f.LoginAsync("sanxuat");
            Assert.Contains("80", WebUtility.HtmlDecode(await c.GetStringAsync("/Mes/Productivity")));
            var x = await c.GetAsync("/Mes/Productivity?excel=true");
            Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", x.Content.Headers.ContentType!.MediaType);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task MesPages_OpenForProductionRole_AndStandardsAndChangeoverCrud()
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync("sanxuat");
        foreach (var p in new[] { "/Mes/Status", "/Mes/StatusData", "/Mes/Allocation", "/Mes/Standards", "/Mes/Changeover", "/Mes/Productivity", "/Mes/Downtime", "/Mes/Reschedule", "/Mes/History", "/Planning/Schedule", "/WorkCenters" })
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        var kd = await _f.LoginAsync("kinhdoanh");
        Assert.True((await kd.GetAsync("/Mes/Status")).StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Forbidden);
        var wc = await _f.WithDbAsync(db => db.WorkCenters.Where(w => w.Kind == ResourceKind.Line).Select(w => w.Id).FirstAsync());
        await _f.PostAsync(c, "/Mes/Standards", "/Mes/SaveStandard", ("workCenterId", wc.ToString()), ("crew", "7"), ("unitsPerHour", "12.5"), ("note", "thử"));
        var std = await _f.WithDbAsync(db => db.ResourceStandards.FirstAsync(x => x.WorkCenterId == wc && x.ItemId == null && x.Crew == 7));
        Assert.Equal(12.5m, std.UnitsPerHour);
        await _f.PostAsync(c, "/Mes/Standards", "/Mes/DeleteStandard", ("id", std.Id.ToString()));
        Assert.False(await _f.WithDbAsync(db => db.ResourceStandards.AnyAsync(x => x.Id == std.Id)));
        await _f.PostAsync(c, "/Mes/Changeover", "/Mes/SaveChangeover", ("workCenterId", wc.ToString()), ("setupMinutes", "11"), ("cleaningMinutes", "22"), ("note", "thử"));
        var rule = await _f.WithDbAsync(db => db.ChangeoverRules.FirstAsync(x => x.WorkCenterId == wc && x.SetupMinutes == 11 && x.CleaningMinutes == 22));
        await _f.PostAsync(c, "/Mes/Changeover", "/Mes/DeleteChangeover", ("id", rule.Id.ToString()));
        Assert.False(await _f.WithDbAsync(db => db.ChangeoverRules.AnyAsync(x => x.Id == rule.Id)));
        // danh mục nguồn lực: lưu loại, cấp cha, đổi mã, nhóm tương đương
        await _f.PostAsync(c, "/WorkCenters", "/WorkCenters/Save", ("Code", "TKIND1"), ("Name", "Khuôn thử loại"), ("Kind", ((int)ResourceKind.Mold).ToString()), ("ParentId", wc.ToString()), ("HoursPerDay", "8"), ("Efficiency", "100"), ("Workers", "1"),
            ("SetupMinutes", "5"), ("CleaningMinutes", "7"), ("AltGroup", "nhom1"), ("IsActive", "true"));
        var saved = await _f.WithDbAsync(db => db.WorkCenters.FirstAsync(w => w.Code == "TKIND1"));
        Assert.Equal(ResourceKind.Mold, saved.Kind); Assert.Equal(wc, saved.ParentId); Assert.Equal("NHOM1", saved.AltGroup); Assert.Equal(7, saved.CleaningMinutes);
        await _f.WithDbAsync(async db => { await db.WorkCenters.Where(w => w.Code == "TKIND1").ExecuteDeleteAsync(); return 0; });
    }

    [Fact]
    public async Task SeededMesData_IsConsistent()
    {
        if (!_f.Enabled) return;
        var (kinds, std, rules, planned, logs) = await _f.WithDbAsync(async db => (await db.WorkCenters.Select(w => w.Kind).Distinct().CountAsync(), await db.ResourceStandards.CountAsync(), await db.ChangeoverRules.CountAsync(),
            await db.ProductionOperations.CountAsync(o => o.PlannedStart != null), await db.ResourceStatusLogs.CountAsync()));
        Assert.True(kinds >= 4 && std > 0 && rules > 0 && logs > 0);
        if (planned == 0) return;
        using var scope = _f.Factory!.Services.CreateScope();
        var conflicts = await scope.ServiceProvider.GetRequiredService<AllocationService>().ConflictsAsync();
        Assert.DoesNotContain(conflicts, x => x.Kind == "Trùng lịch nguồn lực");
    }
}

[Collection("erp")]
public class MesEnglishTests
{
    private readonly ErpFixture _f;
    public MesEnglishTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task StatusAndGantt_AreTranslatedToEnglish()
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync("sanxuat");
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
        var json = JsonDocument.Parse(await c.GetStringAsync("/Mes/StatusData"));
        var names = json.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("stateName").GetString()).ToHashSet();
        Assert.All(names, n => Assert.Contains(n, new[] { "Running", "Down", "Waiting", "Maintenance" }));
        var bad = new List<string>();
        foreach (var page in new[] { "/Mes/Status", "/Mes/Allocation", "/Mes/Standards", "/Mes/Changeover", "/Mes/Reschedule", "/Mes/Productivity", "/Planning/Schedule" })
        {
            var html = WebUtility.HtmlDecode(await c.GetStringAsync(page));
            var text = Regex.Replace(Regex.Replace(html, @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.Singleline), "<[^>]+>", " ");
            var vn = Regex.Matches(text, @"\S*[àáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđ]\S*", RegexOptions.IgnoreCase).Select(m => m.Value).Distinct().ToList();
            // cho phép tên / dữ liệu mẫu tiếng Việt (tên nhân viên, sản phẩm...) nhưng nhãn giao diện phải được dịch
            foreach (var w in new[] { "công đoạn", "nguồn lực", "lịch", "chuyền", "thời gian", "trạng thái" })
            {
                var at = text.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                if (at >= 0) bad.Add($"{page}: …{Regex.Replace(text.Substring(Math.Max(0, at - 50), Math.Min(110, text.Length - Math.Max(0, at - 50))), @"\s+", " ")}…");
            }
        }
        Assert.True(bad.Count == 0, "Còn tiếng Việt chưa dịch:" + Environment.NewLine + string.Join(Environment.NewLine, bad));
    }
}
