using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

public class DispatchLogicTests
{
    private static readonly List<DispatchService.ShiftDef> Shifts = DispatchService.DefaultShifts.ToList();

    [Fact]
    public void ShiftOf_DayShifts()
    {
        var (s, d) = DispatchService.ShiftOf(new DateTime(2030, 1, 7, 10, 0, 0), Shifts);
        Assert.Equal("Ca 1", s.Name); Assert.Equal(new DateTime(2030, 1, 7), d);
        Assert.Equal("Ca 2", DispatchService.ShiftOf(new DateTime(2030, 1, 7, 14, 0, 0), Shifts).Shift.Name);
    }

    [Fact]
    public void ShiftOf_NightShiftCrossingMidnight_BelongsToStartDay()
    {
        var (late, d1) = DispatchService.ShiftOf(new DateTime(2030, 1, 7, 23, 30, 0), Shifts);
        Assert.Equal("Ca 3", late.Name); Assert.Equal(new DateTime(2030, 1, 7), d1);
        var (early, d2) = DispatchService.ShiftOf(new DateTime(2030, 1, 8, 2, 0, 0), Shifts);
        Assert.Equal("Ca 3", early.Name); Assert.Equal(new DateTime(2030, 1, 7), d2);
        Assert.Equal(new DateTime(2030, 1, 8, 6, 0, 0), early.EndOn(d2));
    }

    [Fact]
    public void ShiftOf_OutsideAnyShift_TakesNextShift()
    {
        var gap = new List<DispatchService.ShiftDef> { new("Hành chính", 8 * 60, 17 * 60) };
        var (s, d) = DispatchService.ShiftOf(new DateTime(2030, 1, 7, 19, 0, 0), gap);
        Assert.Equal("Hành chính", s.Name); Assert.Equal(new DateTime(2030, 1, 8), d);
    }

    [Fact]
    public void IsLate_DispatchedAfterGrace_AndInProgressPastEnd()
    {
        var plan = new DateTime(2030, 1, 7, 8, 0, 0);
        var job = new WorkJob { Status = WorkJobStatus.Dispatched, PlannedStart = plan, PlannedEnd = plan.AddHours(2), PlannedQty = 10 };
        Assert.Null(ProgressCore.IsLate(job, plan.AddMinutes(DispatchService.StartGraceMinutes)));
        Assert.Equal("Chưa bắt đầu", ProgressCore.IsLate(job, plan.AddMinutes(DispatchService.StartGraceMinutes + 1)));
        job.Status = WorkJobStatus.InProgress; job.GoodQty = 4;
        Assert.Null(ProgressCore.IsLate(job, plan.AddHours(1)));
        Assert.Equal("Quá giờ kế hoạch", ProgressCore.IsLate(job, plan.AddHours(3)));
        job.GoodQty = 10;
        Assert.Null(ProgressCore.IsLate(job, plan.AddHours(3)));   // đã đủ số lượng thì không trễ
        job.Status = WorkJobStatus.Done;
        Assert.Null(ProgressCore.IsLate(job, plan.AddDays(3)));
    }
}

[Collection("erp")]
public class DispatchIntegrationTests
{
    private readonly ErpFixture _f;
    public DispatchIntegrationTests(ErpFixture f) => _f = f;

    private sealed class Scratch
    {
        public WorkCenter Shop = null!, Line1 = null!, Line2 = null!; public Item Item = null!; public int BomId, WarehouseId; public List<int> Orders = new();
    }

    private async Task<Scratch> SetupAsync(string tag)
    {
        return await _f.WithDbAsync(async db =>
        {
            var s = new Scratch { WarehouseId = await db.Warehouses.Select(w => w.Id).FirstAsync() };
            s.Item = new Item { Code = "DP" + tag, Name = "SP điều độ " + tag, Type = ItemType.FinishedGood };
            db.Items.Add(s.Item);
            s.Shop = new WorkCenter { Code = "DX" + tag, Name = "Workshop " + tag, Kind = ResourceKind.Workshop };
            db.WorkCenters.Add(s.Shop); await db.SaveChangesAsync();
            s.Line1 = new WorkCenter { Code = "D1" + tag, Name = "Chuyền 1", Kind = ResourceKind.Line, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 10, ParentId = s.Shop.Id };
            s.Line2 = new WorkCenter { Code = "D2" + tag, Name = "Chuyền 2", Kind = ResourceKind.Line, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 10, ParentId = s.Shop.Id };
            db.WorkCenters.AddRange(s.Line1, s.Line2);
            var b = new Bom { Code = "B-" + s.Item.Code, FinishedItem = s.Item }; db.Boms.Add(b);
            await db.SaveChangesAsync(); s.BomId = b.Id;
            return s;
        });
    }

    private Task<int> AddOrderAsync(Scratch s, string number, decimal qty, ProductionStatus status = ProductionStatus.Released, DateTime? planStart = null, DateTime? planEnd = null, int dueDays = 10) =>
        _f.WithDbAsync(async db =>
        {
            var po = new ProductionOrder { Number = number, ItemId = s.Item.Id, BomId = s.BomId, Quantity = qty, Status = status, StartDate = DateTime.Today, DueDate = DateTime.Today.AddDays(dueDays), MaterialWarehouseId = s.WarehouseId, FinishedWarehouseId = s.WarehouseId };
            po.Operations.Add(new ProductionOperation { Seq = 1, Name = "Cắt " + number, WorkCenterId = s.Line1.Id, PlannedMinutes = 600, PlannedStart = planStart, PlannedEnd = planEnd });
            po.Operations.Add(new ProductionOperation { Seq = 2, Name = "Lắp " + number, WorkCenterId = s.Line2.Id, PlannedMinutes = 300, PlannedStart = planStart, PlannedEnd = planEnd });
            db.ProductionOrders.Add(po); await db.SaveChangesAsync(); s.Orders.Add(po.Id); return po.Id;
        });

    private Task CleanAsync(Scratch s) => _f.WithDbAsync(async db =>
    {
        var ids = s.Orders;
        await db.WorkJobs.Where(j => ids.Contains(j.ProductionOrderId)).ExecuteDeleteAsync();
        await db.ProductionOutputs.Where(o => ids.Contains(o.ProductionOrderId)).ExecuteDeleteAsync();
        await db.ProductionOperations.Where(o => ids.Contains(o.ProductionOrderId)).ExecuteDeleteAsync();
        await db.ProductionOrderLines.Where(l => ids.Contains(l.ProductionOrderId)).ExecuteDeleteAsync();
        await db.ProductionOrders.Where(o => ids.Contains(o.Id)).ExecuteDeleteAsync();
        await db.ResourceStatusLogs.Where(l => l.WorkCenterId == s.Line1.Id || l.WorkCenterId == s.Line2.Id).ExecuteDeleteAsync();
        await db.WorkCenters.Where(w => w.Id == s.Line1.Id || w.Id == s.Line2.Id).ExecuteDeleteAsync();
        await db.WorkCenters.Where(w => w.Id == s.Shop.Id).ExecuteDeleteAsync();
        await db.Boms.Where(b => b.Id == s.BomId).ExecuteDeleteAsync();
        await db.Items.Where(i => i.Id == s.Item.Id).ExecuteDeleteAsync();
        return 0;
    });

    private async Task<T> WithSvcAsync<T>(Func<DispatchService, ErpDbContext, Task<T>> act)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await act(scope.ServiceProvider.GetRequiredService<DispatchService>(), scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    private static Task<ProductionOrder> LoadAsync(ErpDbContext db, int id) =>
        db.ProductionOrders.Include(p => p.Operations).Include(p => p.Lines).Include(p => p.Outputs).AsSplitQuery().FirstAsync(p => p.Id == id);

    [Fact]
    public async Task Dispatch_SplitsIntoBatches_PerOperation_WithWorkshopAndUniqueLots()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D1");
        try
        {
            var id = await AddOrderAsync(s, "T-D1", 100);
            var plan = await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(30, false)));
            Assert.Equal(8, plan.Jobs.Count);                                                          // 2 công đoạn × (30 + 30 + 30 + 10)
            var jobs = await _f.WithDbAsync(db => db.WorkJobs.Where(j => j.ProductionOrderId == id).Include(j => j.Operation).ToListAsync());
            foreach (var g in jobs.GroupBy(j => j.ProductionOperationId))
            {
                Assert.Equal(100m, g.Sum(j => j.PlannedQty));
                Assert.Equal(new decimal[] { 30, 30, 30, 10 }, g.OrderBy(j => j.BatchNo).Select(j => j.PlannedQty).ToArray());
                Assert.Equal(g.Count(), g.Select(j => j.LotNo).Distinct().Count());
                var ord = g.OrderBy(j => j.BatchNo).ToList();
                for (var i = 1; i < ord.Count; i++) Assert.True(ord[i].PlannedStart >= ord[i - 1].PlannedEnd.AddSeconds(-1), "Các mẻ nối tiếp, không chồng nhau");
            }
            Assert.All(jobs, j => { Assert.Equal(s.Shop.Id, j.WorkshopId); Assert.Equal(WorkJobStatus.Dispatched, j.Status); Assert.False(string.IsNullOrEmpty(j.Shift)); });
            Assert.Equal(jobs.Count, jobs.Select(j => j.Number).Distinct().Count());
            // phát lần hai: đã đủ số lượng
            await Assert.ThrowsAsync<BusinessException>(() => WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(30, false))));
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Dispatch_ByShift_RespectsShiftCapacity_AndCoversWholeQuantity()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D2");
        try
        {
            var id = await AddOrderAsync(s, "T-D2", 300);
            var start = new DateTime(2030, 1, 7, 0, 0, 0);
            var (plan, shifts) = await WithSvcAsync(async (svc, db) => (await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(0, true, start), new[] { (await LoadAsync(db, id)).Operations.First(o => o.Seq == 1).Id }), await svc.ShiftsAsync()));
            Assert.Equal(300m, plan.Jobs.Sum(j => j.PlannedQty));
            Assert.True(plan.Jobs.Count >= 2, "300 sản phẩm không vừa một ca với 10 SP/giờ");
            foreach (var j in plan.Jobs)
            {
                var sh = shifts.First(x => x.Name == j.Shift);
                var cap = (decimal)(sh.EndOn(j.PlannedDate) - sh.StartOn(j.PlannedDate)).TotalHours * 10m;
                Assert.True(j.PlannedQty <= cap + 0.001m, $"Ca {j.Shift} vượt năng lực: {j.PlannedQty} > {cap}");
                Assert.True(j.PlannedStart >= sh.StartOn(j.PlannedDate) && j.PlannedEnd <= sh.EndOn(j.PlannedDate).AddMinutes(1), "Lệnh việc nằm trong ca");
            }
            var ord = plan.Jobs.OrderBy(j => j.PlannedStart).ToList();
            for (var i = 1; i < ord.Count; i++) Assert.True(ord[i].PlannedStart >= ord[i - 1].PlannedEnd.AddSeconds(-1), "Các ca nối tiếp, không chồng nhau");
            Assert.Equal(1, plan.Jobs.Select(j => j.ProductionOperationId).Distinct().Count());   // chỉ phát công đoạn 1
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Dispatch_RejectsDraftOrders_AndWarnsWhenNoRate()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D3");
        try
        {
            var draft = await AddOrderAsync(s, "T-D3-DRAFT", 10, ProductionStatus.Draft);
            var ex = await Assert.ThrowsAsync<BusinessException>(() => WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, draft), new DispatchOptions())));
            Assert.Contains("đã phát", ex.Message);
            await _f.WithDbAsync(async db => { await db.WorkCenters.Where(w => w.Id == s.Line1.Id).ExecuteUpdateAsync(x => x.SetProperty(w => w.UnitsPerHour, 0m)); return 0; });
            await _f.WithDbAsync(async db => { await db.ProductionOperations.Where(o => o.ProductionOrderId == draft).ExecuteUpdateAsync(x => x.SetProperty(o => o.PlannedMinutes, 0m)); return 0; });
            var rel = await AddOrderAsync(s, "T-D3-REL", 10);
            await _f.WithDbAsync(async db => { await db.ProductionOperations.Where(o => o.ProductionOrderId == rel).ExecuteUpdateAsync(x => x.SetProperty(o => o.PlannedMinutes, 0m)); return 0; });
            var plan = await WithSvcAsync(async (svc, db) => await svc.PlanAsync(await LoadAsync(db, rel), new DispatchOptions(0, true)));
            Assert.Contains(plan.Warnings, w => w.Contains("năng suất"));
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Execution_StartReportFinish_UpdatesOperationOutputAndBlocksParallelJobsOnLine()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D4");
        try
        {
            var id = await AddOrderAsync(s, "T-D4", 20);
            await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(10, false), new[] { (await LoadAsync(db, id)).Operations.First(o => o.Seq == 1).Id }));
            var jobs = await _f.WithDbAsync(db => db.WorkJobs.Where(j => j.ProductionOrderId == id).OrderBy(j => j.BatchNo).ToListAsync());
            Assert.Equal(2, jobs.Count);
            await WithSvcAsync(async (svc, _) => { await svc.StartAsync(jobs[0].Id); return 0; });
            var busy = await Assert.ThrowsAsync<BusinessException>(() => WithSvcAsync(async (svc, _) => { await svc.StartAsync(jobs[1].Id); return 0; }));
            Assert.Contains("đang chạy", busy.Message);
            await WithSvcAsync(async (svc, _) => { await svc.ReportAsync(jobs[0].Id, 6, 1, 45, 2, false, "đợt 1"); return 0; });
            await WithSvcAsync(async (svc, _) => { await svc.ReportAsync(jobs[0].Id, 4, 0, 30, 2, true, null); return 0; });
            await Assert.ThrowsAsync<BusinessException>(() => WithSvcAsync(async (svc, _) => { await svc.ReportAsync(jobs[0].Id, 1, 0, 1, 1, false, null); return 0; }));   // đã hoàn thành
            var (j0, po, op, outs) = await _f.WithDbAsync(async db => (await db.WorkJobs.FindAsync(jobs[0].Id), await db.ProductionOrders.FindAsync(id),
                await db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == id && o.Seq == 1), await db.ProductionOutputs.Where(o => o.ProductionOrderId == id).ToListAsync()));
            Assert.Equal(WorkJobStatus.Done, j0!.Status); Assert.Equal(10m, j0.GoodQty); Assert.Equal(1m, j0.ScrapQty); Assert.Equal(75m, j0.Minutes); Assert.NotNull(j0.FinishedAt);
            Assert.Equal(ProductionStatus.InProgress, po!.Status);
            Assert.Equal(10m, op.GoodQty); Assert.Equal(OperationStatus.InProgress, op.Status);   // mới đạt 10/20
            Assert.Equal(2, outs.Count); Assert.All(outs, o => { Assert.Equal("Điều độ", o.Source); Assert.Equal(s.Line1.Id, o.WorkCenterId); });
            // chuyền rảnh: lệnh việc kế tiếp chạy được, đủ số lượng thì công đoạn hoàn thành
            await WithSvcAsync(async (svc, _) => { await svc.ReportAsync(jobs[1].Id, 10, 0, 60, 2, true, null); return 0; });
            var op2 = await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == id && o.Seq == 1));
            Assert.Equal(OperationStatus.Done, op2.Status);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Start_IsBlocked_WhenResourceDown()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D5");
        try
        {
            var id = await AddOrderAsync(s, "T-D5", 10);
            await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(0, false), new[] { (await LoadAsync(db, id)).Operations.First(o => o.Seq == 1).Id }));
            await _f.WithDbAsync(async db => { db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = s.Line1.Id, State = ResourceState.Down, Reason = "Hỏng", StartedAt = DateTime.Now.AddMinutes(-5) }); await db.SaveChangesAsync(); return 0; });
            var job = await _f.WithDbAsync(db => db.WorkJobs.FirstAsync(j => j.ProductionOrderId == id));
            var ex = await Assert.ThrowsAsync<BusinessException>(() => WithSvcAsync(async (svc, _) => { await svc.StartAsync(job.Id); return 0; }));
            Assert.Contains("dừng", ex.Message);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Recall_CancelsOnlyUnstartedJobs_AndAllowsRedispatch()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D6");
        try
        {
            var id = await AddOrderAsync(s, "T-D6", 20);
            var op1 = (await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == id && o.Seq == 1))).Id;
            await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(10, false), new[] { op1 }));
            var jobs = await _f.WithDbAsync(db => db.WorkJobs.Where(j => j.ProductionOrderId == id).OrderBy(j => j.BatchNo).ToListAsync());
            await WithSvcAsync(async (svc, _) => { await svc.StartAsync(jobs[0].Id); return 0; });
            Assert.Equal(1, await WithSvcAsync(async (svc, _) => await svc.RecallAsync(id)));                  // chỉ lệnh việc chưa chạy
            Assert.Equal(WorkJobStatus.InProgress, (await _f.WithDbAsync(db => db.WorkJobs.FindAsync(jobs[0].Id).AsTask()))!.Status);
            var plan = await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(10, false), new[] { op1 }));
            Assert.Equal(10m, plan.Jobs.Sum(j => j.PlannedQty));                                                // phát lại phần còn thiếu
            Assert.Equal(3, plan.Jobs.Single().BatchNo);                                                          // mẻ đánh số tiếp, không trùng lô cũ
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Progress_FlagsLateOrder_LateJobs_AndRaisesAlert()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D7");
        try
        {
            var plannedStart = DateTime.Now.AddDays(-3); var plannedEnd = DateTime.Now.AddDays(-1);
            var late = await AddOrderAsync(s, "T-D7-LATE", 50, planStart: plannedStart, planEnd: plannedEnd, dueDays: -1);
            var fine = await AddOrderAsync(s, "T-D7-OK", 50, planStart: DateTime.Now.AddHours(1), planEnd: DateTime.Now.AddDays(2), dueDays: 5);
            await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, late), new DispatchOptions(25, false), new[] { (await LoadAsync(db, late)).Operations.First(o => o.Seq == 1).Id }));
            var progress = await WithSvcAsync(async (svc, _) => await svc.ProgressAsync());
            var pl = progress.Single(p => p.Order.Number == "T-D7-LATE"); var pk = progress.Single(p => p.Order.Number == "T-D7-OK");
            Assert.Equal("late", pl.Health); Assert.Contains("Quá", pl.Reason); Assert.Equal(0m, pl.ActualPct); Assert.Equal(1m, pl.PlannedPct); Assert.Equal(2, pl.JobsLate);
            Assert.Equal("ok", pk.Health); Assert.Equal(0m, pk.PlannedPct);
            var lateJobs = await WithSvcAsync(async (svc, _) => await svc.LateJobsAsync());
            Assert.Equal(2, lateJobs.Count(l => l.Job.ProductionOrderId == late)); Assert.DoesNotContain(lateJobs, l => l.Job.ProductionOrderId == fine);
            // cảnh báo
            var items = await WithSvcAsync(async (_, db) =>
            {
                using var scope = _f.Factory!.Services.CreateScope();
                var alerts = scope.ServiceProvider.GetRequiredService<AlertService>();
                await alerts.EnsureRulesAsync();
                return await alerts.ComputeAsync(null, true);
            });
            Assert.Contains(items, a => a.RuleKey == "mes-delay" && a.Detail.Contains("T-D7-LATE"));
            Assert.DoesNotContain(items, a => a.RuleKey == "mes-delay" && a.Detail.Contains("T-D7-OK"));
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Progress_BehindPlan_UsesTolerance_AndEtaPastDueIsLate()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D8");
        try
        {
            var now = DateTime.Now;
            var behind = await AddOrderAsync(s, "T-D8-BEHIND", 100, planStart: now.AddHours(-20), planEnd: now.AddHours(20), dueDays: 30);   // kế hoạch ~50%
            await _f.WithDbAsync(async db =>
            {
                var op = await db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == behind && o.Seq == 2); op.GoodQty = 30; op.Status = OperationStatus.InProgress;
                var op1 = await db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == behind && o.Seq == 1); op1.GoodQty = 30; op1.Status = OperationStatus.InProgress;
                await db.SaveChangesAsync(); return 0;
            });
            var p = (await ProgressCoreAsync(10)).Single(x => x.Order.Number == "T-D8-BEHIND");
            Assert.Equal("behind", p.Health); Assert.Equal(0.3m, p.ActualPct); Assert.InRange(p.PlannedPct, 0.45m, 0.55m); Assert.NotNull(p.Eta);
            Assert.Equal("ok", (await ProgressCoreAsync(40)).Single(x => x.Order.Number == "T-D8-BEHIND").Health);   // nới ngưỡng thì không còn chậm
            // dự kiến xong sau hạn => trễ dù chưa quá lịch
            await _f.WithDbAsync(async db => { var po = await db.ProductionOrders.FindAsync(behind); po!.DueDate = DateTime.Today; await db.SaveChangesAsync(); return 0; });
            var late = (await ProgressCoreAsync(40)).Single(x => x.Order.Number == "T-D8-BEHIND");
            Assert.Equal("late", late.Health); Assert.Contains("trễ hạn", late.Reason);
        }
        finally { await CleanAsync(s); }
    }

    private async Task<List<OrderProgress>> ProgressCoreAsync(decimal tol) => await WithSvcAsync(async (svc, _) => await svc.ProgressAsync(tol));

    [Fact]
    public async Task Close_RequiresChecks_AndOpenJobsBlockClosing()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("D9");
        try
        {
            var id = await AddOrderAsync(s, "T-D9", 10);
            var op1 = (await _f.WithDbAsync(db => db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == id && o.Seq == 1))).Id;
            await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(0, false), new[] { op1 }));
            // lệnh chưa hoàn thành: không đóng được
            var ex0 = await Assert.ThrowsAsync<BusinessException>(() => WithSvcAsync(async (svc, db) => { await svc.CloseAsync(await LoadAsync(db, id)); return 0; }));
            Assert.Contains("hoàn thành", ex0.Message);
            // đánh dấu hoàn thành nhưng còn lệnh việc mở
            await _f.WithDbAsync(async db =>
            {
                var po = await db.ProductionOrders.FindAsync(id); po!.Status = ProductionStatus.Completed; po.CompletedQty = 10; po.CompletedDate = DateTime.Today;
                foreach (var o in await db.ProductionOperations.Where(o => o.ProductionOrderId == id).ToListAsync()) { o.Status = OperationStatus.Done; o.GoodQty = 10; }
                await db.SaveChangesAsync(); return 0;
            });
            var checks = await WithSvcAsync(async (svc, db) => await svc.CloseChecksAsync(await LoadAsync(db, id)));
            Assert.Contains(checks, c => !c.Ok && c.Blocking && c.Text.Contains("lệnh việc"));
            Assert.All(checks.Where(c => !c.Text.Contains("lệnh việc")), c => Assert.True(c.Ok, c.Text));
            var ex = await Assert.ThrowsAsync<BusinessException>(() => WithSvcAsync(async (svc, db) => { await svc.CloseAsync(await LoadAsync(db, id)); return 0; }));
            Assert.Contains("lệnh việc", ex.Message);
            // đường đóng lệnh cũ cũng bị chặn
            await Assert.ThrowsAsync<BusinessException>(() => WithSvcAsync(async (_, db) => { using var sc = _f.Factory!.Services.CreateScope(); await sc.ServiceProvider.GetRequiredService<ManufacturingService>().CloseAsync(await LoadAsync(db, id)); return 0; }));
            // thu hồi lệnh việc rồi đóng
            await WithSvcAsync(async (svc, _) => await svc.RecallAsync(id));
            await WithSvcAsync(async (svc, db) => { await svc.CloseAsync(await LoadAsync(db, id)); return 0; });
            var closed = await _f.WithDbAsync(db => db.ProductionOrders.FindAsync(id).AsTask());
            Assert.Equal(ProductionStatus.Closed, closed!.Status); Assert.NotNull(closed.ClosedDate);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Close_ShortfallAndUnissuedMaterial_AreReported()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("DA");
        try
        {
            var id = await AddOrderAsync(s, "T-DA", 100);
            await _f.WithDbAsync(async db =>
            {
                var po = await db.ProductionOrders.FindAsync(id); po!.Status = ProductionStatus.Completed; po.CompletedQty = 50;
                db.ProductionOrderLines.Add(new ProductionOrderLine { ProductionOrderId = id, ItemId = s.Item.Id, RequiredQty = 10, IssuedQty = 4 });
                foreach (var o in await db.ProductionOperations.Where(o => o.ProductionOrderId == id).ToListAsync()) { o.Status = OperationStatus.Done; o.GoodQty = 50; }
                await db.SaveChangesAsync(); return 0;
            });
            var checks = await WithSvcAsync(async (svc, db) => await svc.CloseChecksAsync(await LoadAsync(db, id)));
            Assert.Contains(checks, c => !c.Ok && c.Blocking && c.Text.Contains("nguyên vật liệu"));
            Assert.Contains(checks, c => !c.Ok && !c.Blocking && c.Text.Contains("50%"));   // thiếu sản lượng chỉ cảnh báo, không chặn
        }
        finally { await _f.WithDbAsync(async db => { await db.ProductionOrderLines.Where(l => l.ItemId == s.Item.Id).ExecuteDeleteAsync(); return 0; }); await CleanAsync(s); }
    }

    [Fact]
    public async Task Pages_Render_ForProductionUser_AndQueueShowsDispatchedJobs()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("DB");
        try
        {
            var id = await AddOrderAsync(s, "T-DB", 10);
            await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(0, false), new[] { (await LoadAsync(db, id)).Operations.First(o => o.Seq == 1).Id }));
            var c = await _f.LoginAsync("sanxuat");
            await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/"));
            foreach (var url in new[] { "/Dispatch", $"/Dispatch?id={id}&batchSize=4&byShift=false", $"/Dispatch/Queue?all=true", "/Dispatch/Progress", "/Dispatch/Close", $"/Dispatch/Close?id={id}", $"/Production/Details/{id}" })
            {
                var r = await c.GetAsync(url);
                Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
            }
            var queue = WebUtility.HtmlDecode(await c.GetStringAsync("/Dispatch/Queue?all=true"));
            Assert.Contains("T-DB", queue); Assert.Contains("Bắt đầu", queue);
            var details = await c.GetStringAsync($"/Production/Details/{id}");
            Assert.Contains("Điều độ xuống xưởng", details);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Pages_AreTranslatedToEnglish()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("DC");
        try
        {
            var id = await AddOrderAsync(s, "T-DC", 10);
            await WithSvcAsync(async (svc, db) => await svc.DispatchAsync(await LoadAsync(db, id), new DispatchOptions(0, false), new[] { (await LoadAsync(db, id)).Operations.First(o => o.Seq == 1).Id }));
            var c = await _f.LoginAsync("sanxuat");
            await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
            var bad = new List<string>();
            foreach (var page in new[] { "/Dispatch", $"/Dispatch?id={id}", "/Dispatch/Queue?all=true", "/Dispatch/Progress", $"/Dispatch/Close?id={id}" })
            {
                var html = WebUtility.HtmlDecode(await c.GetStringAsync(page));
                var text = Regex.Replace(Regex.Replace(html, @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.Singleline), "<[^>]+>", " ");
                foreach (var w in new[] { "lệnh việc", "xuống xưởng", "tại xưởng", "công đoạn", "tiến độ", "đóng lệnh", "kế hoạch", "trạng thái", "sản xuất" })
                {
                    var at = text.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                    if (at >= 0) bad.Add($"{page}: …{Regex.Replace(text.Substring(Math.Max(0, at - 50), Math.Min(110, text.Length - Math.Max(0, at - 50))), @"\s+", " ")}…");
                }
            }
            await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/"));
            Assert.True(bad.Count == 0, "Còn tiếng Việt chưa dịch:" + Environment.NewLine + string.Join(Environment.NewLine, bad));
        }
        finally { await CleanAsync(s); }
    }
}
