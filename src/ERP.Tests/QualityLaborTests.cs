using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class QualityLaborTests
{
    private readonly ErpFixture _f;
    public QualityLaborTests(ErpFixture f) => _f = f;

    private sealed class S
    {
        public Item Fg = null!; public WorkCenter Shop = null!, Line = null!; public int WhId, CustomerId, BomId, OrderId, JobId; public string Tag = "", OrderNo = "", LotNo = "";
    }

    private async Task<T> With<T>(Func<IServiceProvider, ErpDbContext, Task<T>> act)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await act(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    /// <summary>Sản phẩm theo lô, chuyền thuộc xưởng, lệnh 100 SP một công đoạn; running = true thì phát và bắt đầu lệnh việc</summary>
    private async Task<S> SetupAsync(string tag, bool running = true, DateTime? startedAt = null)
    {
        var s = new S { Tag = tag, OrderNo = "Q-" + tag };
        await With(async (sp, db) =>
        {
            s.WhId = await db.Warehouses.Select(w => w.Id).FirstAsync(); s.CustomerId = (await db.Partners.FirstAsync(p => p.IsCustomer)).Id;
            s.Fg = new Item { Code = "QF" + tag, Name = "SP chat luong " + tag, Type = ItemType.FinishedGood, TrackMode = TrackMode.Lot };
            db.Items.Add(s.Fg);
            s.Shop = new WorkCenter { Code = "QS" + tag, Name = "Workshop " + tag, Kind = ResourceKind.Workshop }; db.WorkCenters.Add(s.Shop); await db.SaveChangesAsync();
            s.Line = new WorkCenter { Code = "QL" + tag, Name = "Line " + tag, Kind = ResourceKind.Line, ParentId = s.Shop.Id, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 20 }; db.WorkCenters.Add(s.Line);
            var b = new Bom { Code = "B-" + s.Fg.Code, FinishedItemId = s.Fg.Id }; db.Boms.Add(b); await db.SaveChangesAsync(); s.BomId = b.Id;
            var po = new ProductionOrder { Number = s.OrderNo, ItemId = s.Fg.Id, BomId = s.BomId, Quantity = 100, Status = ProductionStatus.Released, StartDate = DateTime.Today, DueDate = DateTime.Today.AddDays(5), MaterialWarehouseId = s.WhId, FinishedWarehouseId = s.WhId };
            po.Operations.Add(new ProductionOperation { Seq = 1, Name = "Son " + tag, WorkCenterId = s.Line.Id, PlannedMinutes = 100 });
            db.ProductionOrders.Add(po); await db.SaveChangesAsync(); s.OrderId = po.Id;
            var disp = sp.GetRequiredService<DispatchService>();
            await disp.DispatchAsync(await db.ProductionOrders.Include(p => p.Operations).Include(p => p.Lines).Include(p => p.Outputs).FirstAsync(p => p.Id == po.Id), new DispatchOptions(0, false));
            var job = await db.WorkJobs.FirstAsync(j => j.ProductionOrderId == po.Id); s.JobId = job.Id; s.LotNo = job.LotNo!;
            if (running)
            {
                await disp.StartAsync(job.Id);
                if (startedAt != null) { var j2 = await db.WorkJobs.FindAsync(job.Id); j2!.StartedAt = startedAt; await db.SaveChangesAsync(); }
            }
            return 0;
        });
        return s;
    }

    private Task<ProcessReading?> ParamAsync(S s, string name, decimal v, string? uid = null) => With((sp, _) => sp.GetRequiredService<ShopFloorService>().RecordParameterAsync(s.JobId, s.Line.Id, name, v, null, uid));

    // ------------------------------------------------------------------ giữ lô
    [Fact]
    public async Task LotHold_BlocksIssue_ByLotAndAutoPick_UntilReleased()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("H1", running: false);
        var item = await _f.WithDbAsync(async db => { var i = new Item { Code = "HM" + s.Tag, Name = "NVL giu lo", Type = ItemType.Material, TrackMode = TrackMode.Lot }; db.Items.Add(i); await db.SaveChangesAsync(); return i; });
        await With(async (sp, _) =>
        {
            var inv = sp.GetRequiredService<InventoryService>();
            foreach (var (lot, q) in new[] { ("HA", 30m), ("HB", 20m) })
                await inv.CreateAndPostAsync(InvDocType.Receipt, DateTime.Today, s.WhId, DocOrigin.Purchase, "PO-H", 0, s.CustomerId, "nhập", new[] { (item.Id, q, 100m) }, null, new Dictionary<int, (string? Lot, DateTime? Expiry)> { [item.Id] = (lot + s.Tag, null) });
            return 0;
        });
        Task Issue(decimal q, string? lot = null) => With(async (sp, _) =>
            { await sp.GetRequiredService<InventoryService>().CreateAndPostAsync(InvDocType.Issue, DateTime.Today, s.WhId, DocOrigin.Sales, "SO-H", 0, s.CustomerId, "xuất", new[] { (item.Id, q, 0m) }, null, lot == null ? null : new Dictionary<int, (string? Lot, DateTime? Expiry)> { [item.Id] = (lot, null) }); return 0; });
        var hold = await With((sp, _) => sp.GetRequiredService<LotHoldService>().HoldAsync(item.Id, "HA" + s.Tag, "chờ kiểm", LotHoldSource.Manual));
        var ex = await Assert.ThrowsAsync<BusinessException>(() => Issue(5, "HA" + s.Tag));
        Assert.Contains("đang bị giữ", ex.Message);
        await Issue(10);                                                                        // tự chọn: bỏ qua lô bị giữ, lấy lô HB
        var lots = await _f.WithDbAsync(db => db.StockLots.Where(l => l.ItemId == item.Id).ToListAsync());
        Assert.Equal(30m, lots.First(l => l.LotNo == "HA" + s.Tag).Quantity); Assert.Equal(10m, lots.First(l => l.LotNo == "HB" + s.Tag).Quantity);
        var short1 = await Assert.ThrowsAsync<BusinessException>(() => Issue(15));              // lô HB chỉ còn 10, 30 còn lại đang bị giữ
        Assert.Contains("đang bị giữ", short1.Message);
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<LotHoldService>().ReleaseAsync(hold.Id, " "); return 0; }));   // phải có lý do
        await With(async (sp, _) => { await sp.GetRequiredService<LotHoldService>().ReleaseAsync(hold.Id, "đạt kiểm tra"); return 0; });
        await Issue(15);                                                                        // đã giải phóng: xuất được
        Assert.Equal(25m, (await _f.WithDbAsync(db => db.StockLots.Where(l => l.ItemId == item.Id).SumAsync(l => l.Quantity))));
        var rel = await _f.WithDbAsync(db => db.LotHolds.FindAsync(hold.Id).AsTask()); Assert.False(rel!.Active); Assert.Equal("đạt kiểm tra", rel.ReleaseNote); Assert.NotNull(rel.ReleasedAt);
    }

    // ------------------------------------------------------------------ IPQC
    [Fact]
    public async Task Ipqc_SchedulesByFrequency_CreatesDraftWithHold_AndReleasesOnPass()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("I1", startedAt: DateTime.Now.AddHours(-3));
        var planId = await _f.WithDbAsync(async db =>
        {
            var p = new QcPlan { Code = "IP" + s.Tag, Name = "IPQC son", Stage = QcStage.InProcess, ItemId = s.Fg.Id, OperationName = "Son " + s.Tag, FrequencyMinutes = 60, HoldLot = true, SamplePct = 10 };
            p.Lines.Add(new QcPlanLine { Seq = 1, Name = "Độ phủ sơn", Type = QcCriterionType.PassFail, IsCritical = true });
            db.QcPlans.Add(p); await db.SaveChangesAsync(); return p.Id;
        });
        var due = (await With((sp, _) => sp.GetRequiredService<IpqcService>().DueAsync())).Where(t => t.Job.Id == s.JobId).ToList();
        var task = Assert.Single(due); Assert.Equal("overdue", task.State); Assert.Null(task.Last); Assert.True(task.LateMinutes >= 100);
        // lập phiếu: chép tiêu chí, gắn lô, giữ lô
        var insp = await With((sp, _) => sp.GetRequiredService<IpqcService>().CreateAsync(s.JobId, planId));
        Assert.StartsWith("KCS", insp.Number); Assert.Equal(QcStage.InProcess, insp.Stage); Assert.Equal(s.LotNo, insp.LotNo); Assert.Equal("Son " + s.Tag, insp.OperationName);
        var loaded = await _f.WithDbAsync(db => db.QcInspections.Include(i => i.Lines).FirstAsync(i => i.Id == insp.Id));
        Assert.Single(loaded.Lines); Assert.True(loaded.SampleQty > 0);
        var hold = await _f.WithDbAsync(db => db.LotHolds.FirstAsync(h => h.RefType == "QcInspection" && h.RefId == insp.Id)); Assert.True(hold.Active); Assert.Equal(s.LotNo, hold.LotNo); Assert.Equal(LotHoldSource.Qc, hold.Source);
        Assert.Equal(insp.Id, (await With((sp, _) => sp.GetRequiredService<IpqcService>().CreateAsync(s.JobId, planId))).Id);   // không tạo phiếu nháp thứ hai
        var again = (await With((sp, _) => sp.GetRequiredService<IpqcService>().DueAsync())).Single(t => t.Job.Id == s.JobId);
        Assert.Equal(insp.Id, again.OpenDraftId);
        // kết luận Đạt → giải phóng lô; vừa kiểm xong nên chưa đến hạn
        await With(async (sp, db) =>
        {
            var i = await db.QcInspections.Include(x => x.Lines).Include(x => x.QcPlan).FirstAsync(x => x.Id == insp.Id);
            foreach (var l in i.Lines) l.Passed = true;
            i.AcceptedQty = i.LotQty; i.RejectedQty = 0; i.Result = QcResult.Pass;
            await sp.GetRequiredService<QualityService>().CompleteAsync(i); return 0;
        });
        Assert.False((await _f.WithDbAsync(db => db.LotHolds.FindAsync(hold.Id).AsTask()))!.Active);
        var after = (await With((sp, _) => sp.GetRequiredService<IpqcService>().DueAsync())).Single(t => t.Job.Id == s.JobId);
        Assert.Equal("ok", after.State); Assert.NotNull(after.Last); Assert.Null(after.OpenDraftId);
        await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<IpqcService>().CreateAsync(s.JobId, 999999)));
    }

    [Fact]
    public async Task Ipqc_FailedInspection_KeepsLotHeld_AndNotifies()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("I2");
        var planId = await _f.WithDbAsync(async db =>
        {
            var p = new QcPlan { Code = "IP" + s.Tag, Name = "IPQC", Stage = QcStage.InProcess, ItemId = s.Fg.Id, FrequencyMinutes = 30, HoldLot = true, SamplePct = 10 };
            p.Lines.Add(new QcPlanLine { Seq = 1, Name = "Kích thước", Type = QcCriterionType.PassFail, IsCritical = true });
            db.QcPlans.Add(p); await db.SaveChangesAsync(); return p.Id;
        });
        var insp = await With((sp, _) => sp.GetRequiredService<IpqcService>().CreateAsync(s.JobId, planId));
        var before = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains(insp.Number)));
        await With(async (sp, db) =>
        {
            var i = await db.QcInspections.Include(x => x.Lines).Include(x => x.QcPlan).Include(x => x.Item).FirstAsync(x => x.Id == insp.Id);
            foreach (var l in i.Lines) l.Passed = false;
            i.RejectedQty = 5; i.AcceptedQty = i.LotQty - 5; i.Result = QcResult.Fail;
            await sp.GetRequiredService<QualityService>().CompleteAsync(i); return 0;
        });
        Assert.True((await _f.WithDbAsync(db => db.LotHolds.FirstAsync(h => h.RefId == insp.Id && h.RefType == "QcInspection"))).Active);   // không đạt thì lô vẫn bị giữ
        Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains(insp.Number))) > before);
    }

    // ------------------------------------------------------------------ CCP
    [Fact]
    public async Task Ccp_OutOfLimit_OpensDeviation_HoldsLot_AndRequiresActionToClose()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C1");
        await _f.WithDbAsync(async db => { db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Nhiệt độ tâm", Unit = "°C", MinValue = 70, MaxValue = 90, IsCcp = true, Hazard = "Vi sinh vật", CorrectiveAction = "Gia nhiệt lại", MonitorEveryMinutes = 30 }); await db.SaveChangesAsync(); return 0; });
        Assert.Empty(await _f.WithDbAsync(db => db.CcpDeviations.Where(d => d.WorkJobId == s.JobId).ToListAsync()));
        await ParamAsync(s, "Nhiệt độ tâm", 80, "cc-1");                                         // trong giới hạn: không sai lệch
        Assert.Empty(await _f.WithDbAsync(db => db.CcpDeviations.Where(d => d.WorkJobId == s.JobId).ToListAsync()));
        var before = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains("CCP vượt giới hạn")));
        await ParamAsync(s, "Nhiệt độ tâm", 95, "cc-2");
        var dev = Assert.Single(await _f.WithDbAsync(db => db.CcpDeviations.Where(d => d.WorkJobId == s.JobId).ToListAsync()));
        Assert.True(dev.Open); Assert.Equal(s.LotNo, dev.LotNo); Assert.Equal(95m, dev.Value); Assert.Equal("Vi sinh vật", dev.Hazard); Assert.NotNull(dev.LotHoldId);
        var hold = await _f.WithDbAsync(db => db.LotHolds.FindAsync(dev.LotHoldId).AsTask()); Assert.True(hold!.Active); Assert.Equal(LotHoldSource.Ccp, hold.Source); Assert.Equal(s.Fg.Id, hold.ItemId);
        Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains("CCP vượt giới hạn"))) > before);
        // phải ghi hành động khắc phục mới đóng được
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<CcpService>().CloseAsync(dev.Id, CcpDecision.Release, " "); return 0; }));
        await With(async (sp, _) => { await sp.GetRequiredService<CcpService>().CloseAsync(dev.Id, CcpDecision.Release, "Gia nhiệt lại 10 phút, đo lại đạt 82 °C"); return 0; });
        var closed = await _f.WithDbAsync(db => db.CcpDeviations.FindAsync(dev.Id).AsTask()); Assert.False(closed!.Open); Assert.Equal(CcpDecision.Release, closed.Decision); Assert.NotNull(closed.ClosedAt);
        Assert.False((await _f.WithDbAsync(db => db.LotHolds.FindAsync(dev.LotHoldId).AsTask()))!.Active);
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<CcpService>().CloseAsync(dev.Id, CcpDecision.Reject, "đóng lại"); return 0; }));
        // loại bỏ lô: lô tiếp tục bị giữ
        await ParamAsync(s, "Nhiệt độ tâm", 60, "cc-3");
        var dev2 = await _f.WithDbAsync(db => db.CcpDeviations.FirstAsync(d => d.WorkJobId == s.JobId && d.Open));
        await With(async (sp, _) => { await sp.GetRequiredService<CcpService>().CloseAsync(dev2.Id, CcpDecision.Reject, "Loại bỏ lô do không đạt nhiệt độ"); return 0; });
        Assert.True((await _f.WithDbAsync(db => db.LotHolds.FindAsync(dev2.LotHoldId).AsTask()))!.Active);
    }

    [Fact]
    public async Task Ccp_Monitoring_FlagsOverdueUntilMeasured()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C2", startedAt: DateTime.Now.AddHours(-2));
        await _f.WithDbAsync(async db => { db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "pH", MinValue = 6, MaxValue = 8, IsCcp = true, Hazard = "Hóa chất", MonitorEveryMinutes = 30 }); await db.SaveChangesAsync(); return 0; });
        var m1 = (await With((sp, _) => sp.GetRequiredService<CcpService>().MonitoringAsync())).Single(m => m.Center.Id == s.Line.Id);
        Assert.True(m1.Overdue); Assert.Null(m1.Last); Assert.True(m1.SinceMinutes >= 100);
        await ParamAsync(s, "pH", 7, "ph-1");
        var m2 = (await With((sp, _) => sp.GetRequiredService<CcpService>().MonitoringAsync())).Single(m => m.Center.Id == s.Line.Id);
        Assert.False(m2.Overdue); Assert.NotNull(m2.Last);
    }

    // ------------------------------------------------------------------ lệch tham số theo công thức
    [Fact]
    public async Task Parameter_SpecPerRecipe_Wins_AndAlertsAreThrottled()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("P1");
        await _f.WithDbAsync(async db =>
        {
            db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Tốc độ", MinValue = 10, MaxValue = 100 });
            db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Tốc độ", MinValue = 40, MaxValue = 60, Target = 50, BomId = s.BomId });
            var other = new Bom { Code = "B2-" + s.Tag, FinishedItemId = s.Fg.Id, VersionNo = 2 }; db.Boms.Add(other); await db.SaveChangesAsync();
            db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Áp lực", MinValue = 1, MaxValue = 2 });
            db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Áp lực", MinValue = 100, MaxValue = 200, BomId = other.Id });   // công thức khác: không áp dụng
            await db.SaveChangesAsync(); return 0;
        });
        var r1 = await ParamAsync(s, "Tốc độ", 70, "pp-1");
        Assert.True(r1!.OutOfSpec);                                                           // 70 nằm trong 10–100 nhưng vượt giới hạn của công thức đang chạy
        Assert.False((await ParamAsync(s, "Áp lực", 1.5m, "pp-2"))!.OutOfSpec);               // không lấy giới hạn của công thức khác
        var title = $"Thông số Tốc độ ngoài giới hạn tại QL{s.Tag}";
        var c1 = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title == title));
        Assert.True(c1 > 0);
        await ParamAsync(s, "Tốc độ", 75, "pp-3"); await ParamAsync(s, "Tốc độ", 80, "pp-4");
        Assert.Equal(c1, await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title == title)));   // đo liên tiếp chỉ báo một lần
    }

    // ------------------------------------------------------------------ SPC
    [Fact]
    public async Task Spc_ComputesLimitsCapability_AndDetectsSignals()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("S1");
        var start = DateTime.Now.AddHours(-12); var vals = new[] { 50m, 51, 49, 50, 52, 48, 50, 51, 49, 50, 80 };
        await _f.WithDbAsync(async db =>
        {
            db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "SPC-A" + s.Tag, Unit = "°C", MinValue = 40, MaxValue = 60, Target = 50 });
            for (var i = 0; i < vals.Length; i++) db.ProcessReadings.Add(new ProcessReading { WorkCenterId = s.Line.Id, Parameter = "SPC-A" + s.Tag, Value = vals[i], At = start.AddMinutes(i * 10), Unit = "°C", Source = "Test" });
            // chuỗi tăng dần 6 điểm
            for (var i = 0; i < 7; i++) db.ProcessReadings.Add(new ProcessReading { WorkCenterId = s.Line.Id, Parameter = "SPC-B" + s.Tag, Value = 10 + i, At = start.AddMinutes(i * 10), Source = "Test" });
            await db.SaveChangesAsync(); return 0;
        });
        var r = await With((sp, _) => sp.GetRequiredService<SpcService>().AnalyzeAsync("SPC-A" + s.Tag, "process", s.Line.Id, DateTime.Today.AddDays(-2), DateTime.Today));
        Assert.Equal(11, r.N); Assert.Equal(580m / 11, r.Mean, 3); Assert.Equal(80m, r.Max); Assert.Equal(48m, r.Min);
        var sd = (decimal)Math.Sqrt(vals.Sum(v => Math.Pow((double)(v - r.Mean), 2)) / 10);
        Assert.Equal(sd, r.Sd, 3); Assert.Equal(4.6m, r.MrBar, 3); Assert.Equal(r.Mean + 2.66m * 4.6m, r.Ucl, 3); Assert.Equal(r.Mean - 2.66m * 4.6m, r.Lcl, 3);
        Assert.Equal(60m, r.Usl); Assert.Equal(40m, r.Lsl); Assert.Equal(Math.Round(20m / (6 * sd), 2), r.Cp);
        Assert.Equal(Math.Round(Math.Min((60m - r.Mean) / (3 * sd), (r.Mean - 40m) / (3 * sd)), 2), r.Cpk);
        Assert.Equal(1, r.OutOfControl); Assert.Equal(1, r.OutOfSpec);
        var bad = Assert.Single(r.Points, p => p.Signal != null && p.Signal.Contains("Vượt giới hạn kiểm soát")); Assert.Equal(80m, bad.Value); Assert.Contains("Ngoài giới hạn kỹ thuật", bad.Signal);
        Assert.Contains(r.Signals, x => x.Contains("Cpk") && x.Contains("1,33"));
        var svg = SpcService.Svg(r); Assert.Contains("<polyline", svg); Assert.Contains("USL", svg); Assert.Contains("UCL", svg); Assert.Equal(11, Regex.Matches(svg, "<circle").Count);
        var t = await With((sp, _) => sp.GetRequiredService<SpcService>().AnalyzeAsync("SPC-B" + s.Tag, "process", null, DateTime.Today.AddDays(-2), DateTime.Today));
        Assert.Contains(t.Signals, x => x.Contains("6 điểm liên tiếp tăng")); Assert.Null(t.Cp);                 // không có giới hạn kỹ thuật thì không có Cp
        var none = await With((sp, _) => sp.GetRequiredService<SpcService>().AnalyzeAsync("KHONG-CO", "process", null, DateTime.Today.AddDays(-2), DateTime.Today)); Assert.Equal(0, none.N); Assert.Equal("", SpcService.Svg(none));
        Assert.Contains("SPC-A" + s.Tag, await With((sp, _) => sp.GetRequiredService<SpcService>().ParametersAsync()));
    }

    [Fact]
    public async Task Spc_SevenPointsOnOneSide_IsFlagged_AndQcSourceWorks()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("S2");
        var start = DateTime.Now.AddHours(-6);
        await _f.WithDbAsync(async db =>
        {
            foreach (var (v, i) in new[] { 55m, 56, 55.5m, 57, 56, 55.2m, 56.5m, 40, 41, 39 }.Select((v, i) => (v, i))) db.ProcessReadings.Add(new ProcessReading { WorkCenterId = s.Line.Id, Parameter = "SPC-C" + s.Tag, Value = v, At = start.AddMinutes(i * 5), Source = "Test" });
            var insp = new QcInspection { Number = "KCS-S2" + s.Tag, Stage = QcStage.InProcess, ItemId = s.Fg.Id, LotQty = 10, Status = QcStatus.Completed, Result = QcResult.Pass, Date = DateTime.Today, CompletedAt = DateTime.Now };
            insp.Lines.Add(new QcInspectionLine { Seq = 1, Name = "Độ dày " + s.Tag, Type = QcCriterionType.Measure, MinValue = 9, MaxValue = 11, MeasuredValue = 10.2m, Passed = true, Unit = "mm" });
            db.QcInspections.Add(insp);
            var insp2 = new QcInspection { Number = "KCS-S3" + s.Tag, Stage = QcStage.InProcess, ItemId = s.Fg.Id, LotQty = 10, Status = QcStatus.Completed, Result = QcResult.Pass, Date = DateTime.Today, CompletedAt = DateTime.Now };
            insp2.Lines.Add(new QcInspectionLine { Seq = 1, Name = "Độ dày " + s.Tag, Type = QcCriterionType.Measure, MinValue = 9, MaxValue = 11, MeasuredValue = 10.6m, Passed = true, Unit = "mm" });
            db.QcInspections.Add(insp2); await db.SaveChangesAsync(); return 0;
        });
        var r = await With((sp, _) => sp.GetRequiredService<SpcService>().AnalyzeAsync("SPC-C" + s.Tag, "process", s.Line.Id, DateTime.Today.AddDays(-1), DateTime.Today));
        Assert.Contains(r.Signals, x => x.Contains("7 điểm liên tiếp cùng phía trung bình"));
        var q = await With((sp, _) => sp.GetRequiredService<SpcService>().AnalyzeAsync("Độ dày " + s.Tag, "qc", null, DateTime.Today.AddDays(-1), DateTime.Today));
        Assert.Equal(2, q.N); Assert.Equal(10.4m, q.Mean, 3); Assert.Equal(9m, q.Lsl); Assert.Equal(11m, q.Usl); Assert.Equal("mm", q.Unit);
    }

    // ------------------------------------------------------------------ SOP
    [Fact]
    public async Task Sop_MostSpecificWins_VersionsAndDates_AndAckGatesStart()
    {
        if (!_f.Enabled) return;
        await _f.WithDbAsync(async db => { await db.Sops.ExecuteUpdateAsync(x => x.SetProperty(o => o.IsActive, false)); return 0; });   // bỏ SOP mẫu để kiểm tra riêng kịch bản
        var s = await SetupAsync("O1", running: false);
        var op = "Son " + s.Tag;
        var ids = await With(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<SopService>();
            var general = await svc.SaveAsync(null, new Sop { Code = "G" + s.Tag, Title = "Chung", Version = 1, EffectiveFrom = DateTime.Today.AddDays(-5) }, "Bước 1\nBước 2");
            var byOp = await svc.SaveAsync(null, new Sop { Code = "O" + s.Tag, Title = "Theo công đoạn", Version = 1, OperationName = op, EffectiveFrom = DateTime.Today.AddDays(-5), RequireAck = true }, "!Đeo găng tay\nPhun sơn\n\n  Kiểm tra  ");
            var byOpV2 = await svc.SaveAsync(null, new Sop { Code = "O" + s.Tag, Title = "Theo công đoạn v2", Version = 2, OperationName = op, EffectiveFrom = DateTime.Today.AddDays(-1), RequireAck = true }, "Bước mới");
            var future = await svc.SaveAsync(null, new Sop { Code = "F" + s.Tag, Title = "Chưa hiệu lực", Version = 1, ItemId = s.Fg.Id, OperationName = op, EffectiveFrom = DateTime.Today.AddDays(10) }, "x");
            return (general.Id, byOp.Id, byOpV2.Id, future.Id);
        });
        var steps = await _f.WithDbAsync(db => db.SopSteps.Where(x => x.SopId == ids.Item2).OrderBy(x => x.Seq).ToListAsync());
        Assert.Equal(3, steps.Count); Assert.True(steps[0].IsCritical); Assert.Equal("Đeo găng tay", steps[0].Text); Assert.Equal("Kiểm tra", steps[2].Text);
        var found = await With((sp, _) => sp.GetRequiredService<SopService>().FindAsync(s.Fg.Id, s.Line.Id, op));
        Assert.Equal(ids.Item3, found!.Id);                                                   // công đoạn khớp > chung; phiên bản mới nhất; SOP chưa hiệu lực bị bỏ qua
        Assert.Equal(ids.Item1, (await With((sp, _) => sp.GetRequiredService<SopService>().FindAsync(s.Fg.Id, s.Line.Id, "Công đoạn khác")))!.Id);
        // bắt buộc xác nhận đã đọc trước khi bắt đầu
        var ex = await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<DispatchService>().StartAsync(s.JobId); return 0; }));
        Assert.Contains("hướng dẫn công việc", ex.Message);
        var st = await With((sp, _) => sp.GetRequiredService<ShopFloorService>().StateAsync(s.Line.Id));
        var view = st.Sops[s.JobId]; Assert.False(view.Acked); Assert.True(view.RequireAck); Assert.Equal(1, view.Steps.Count);
        var res = await With((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[] { new ShopAction("sop-1", "sop", s.JobId, s.Line.Id, 0, 0, 0, 1, false, null, null, 0, null, 0, DateTime.Now, null, null, found.Id), new ShopAction("sop-1", "sop", s.JobId, s.Line.Id, 0, 0, 0, 1, false, null, null, 0, null, 0, DateTime.Now, null, null, found.Id) }));
        Assert.All(res, r => Assert.True(r.Ok, r.Message));
        Assert.Equal(1, await _f.WithDbAsync(db => db.SopAcks.CountAsync(a => a.WorkJobId == s.JobId)));   // gửi lại không ghi trùng
        await With(async (sp, _) => { await sp.GetRequiredService<DispatchService>().StartAsync(s.JobId); return 0; });
        Assert.Equal(WorkJobStatus.InProgress, (await _f.WithDbAsync(db => db.WorkJobs.FindAsync(s.JobId).AsTask()))!.Status);
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<SopService>().SaveAsync(null, new Sop { Code = "X" + s.Tag, Title = "t" }, "  \n "); return 0; }));   // phải có bước
    }

    // ------------------------------------------------------------------ kỹ năng, phân công
    private async Task<(Employee A, Employee B, Skill Sk)> PeopleAsync(S s)
    {
        return await _f.WithDbAsync(async db =>
        {
            var emps = await db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Skip(10).Take(2).ToListAsync();
            if (emps.Count < 2) emps = await db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Take(2).ToListAsync();
            var sk = new Skill { Code = "SK" + s.Tag, Name = "Skill " + s.Tag }; db.Skills.Add(sk); await db.SaveChangesAsync();
            db.SkillRequirements.Add(new SkillRequirement { SkillId = sk.Id, WorkCenterId = s.Line.Id, MinLevel = 2 });
            await db.SaveChangesAsync();
            return (emps[0], emps[1], sk);
        });
    }

    [Fact]
    public async Task Roster_ChecksSkillsLeaveAndShiftConflicts_AndCopiesDays()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("R1", running: false);
        var (a, b, sk) = await PeopleAsync(s);
        var day = DateTime.Today.AddDays(14);
        Task<ShiftAssignment> Assign(Employee e, DateTime d, string shift, bool force = false) => With((sp, _) => sp.GetRequiredService<RosterService>().AssignAsync(e.Id, s.Line.Id, d, shift, null, null, force));
        var ex = await Assert.ThrowsAsync<BusinessException>(() => Assign(a, day, "Ca 1"));
        Assert.Contains("Thiếu kỹ năng", ex.Message);
        // đủ kỹ năng cấp 3 → phân công được; cấp 1 → thiếu cấp
        await With(async (sp, _) => { var k = sp.GetRequiredService<SkillService>(); await k.SaveEmployeeSkillAsync(a.Id, sk.Id, 3, "CC-1", DateTime.Today.AddYears(-1), DateTime.Today.AddYears(1), null); await k.SaveEmployeeSkillAsync(b.Id, sk.Id, 1, null, null, null, null); return 0; });
        var ok = await Assign(a, day, "Ca 1"); Assert.False(ok.SkillOverride); Assert.Equal(s.Line.Id, ok.WorkCenterId);
        Assert.Contains("cấp 1, yêu cầu cấp 2", (await Assert.ThrowsAsync<BusinessException>(() => Assign(b, day, "Ca 1"))).Message);
        var forced = await Assign(b, day, "Ca 1", force: true); Assert.True(forced.SkillOverride);                        // người phân công xác nhận vẫn phân công
        Assert.Contains("đã được phân công", (await Assert.ThrowsAsync<BusinessException>(() => Assign(a, day, "Ca 1"))).Message);   // trùng ca
        await Assign(a, day, "Ca 2");                                                                                       // khác ca thì được
        // nghỉ phép đã duyệt
        await _f.WithDbAsync(async db =>
        {
            var lt = await db.LeaveTypes.FirstOrDefaultAsync() ?? db.LeaveTypes.Add(new LeaveType { Code = "NP", Name = "Phép" }).Entity; await db.SaveChangesAsync();
            db.LeaveRequests.Add(new LeaveRequest { EmployeeId = a.Id, LeaveTypeId = lt.Id, FromDate = day.AddDays(1), ToDate = day.AddDays(1), Status = LeaveStatus.Approved, Days = 1 }); await db.SaveChangesAsync(); return 0;
        });
        Assert.Contains("nghỉ phép", (await Assert.ThrowsAsync<BusinessException>(() => Assign(a, day.AddDays(1), "Ca 1"))).Message);
        // chứng chỉ hết hạn
        await With(async (sp, _) => { await sp.GetRequiredService<SkillService>().SaveEmployeeSkillAsync(a.Id, sk.Id, 3, "CC-1", DateTime.Today.AddYears(-2), DateTime.Today.AddDays(-1), null); return 0; });
        Assert.Contains("hết hạn", (await Assert.ThrowsAsync<BusinessException>(() => Assign(a, day.AddDays(2), "Ca 1"))).Message);
        await With(async (sp, _) => { await sp.GetRequiredService<SkillService>().SaveEmployeeSkillAsync(a.Id, sk.Id, 3, "CC-1", DateTime.Today.AddYears(-1), DateTime.Today.AddYears(1), null); return 0; });
        // sao chép ngày: người đủ điều kiện được chép, người bị nghỉ phép bị bỏ qua
        var (n, skipped) = await With((sp, _) => sp.GetRequiredService<RosterService>().CopyDayAsync(day, day.AddDays(1)));
        Assert.Equal(1, n); Assert.Equal(2, skipped.Count); Assert.All(skipped, x => Assert.Contains("nghỉ phép", x));   // chỉ người thiếu tay nghề nhưng đã được xác nhận trước đó (b) được chép; cả hai ca của a vướng nghỉ phép
        Assert.Equal(1, await _f.WithDbAsync(db => db.ShiftAssignments.CountAsync(x => x.Date == day.AddDays(1) && x.WorkCenterId == s.Line.Id)));
        await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<RosterService>().CopyDayAsync(day.AddDays(30), day.AddDays(31))));   // ngày nguồn trống
        await With(async (sp, _) => { await sp.GetRequiredService<RosterService>().RemoveAsync(ok.Id); return 0; });
        Assert.True((await With((sp, _) => sp.GetRequiredService<RosterService>().StandardCrewAsync())).ContainsKey(s.Line.Id));
    }

    // ------------------------------------------------------------------ công theo công việc, năng suất, lương sản phẩm
    [Fact]
    public async Task Labor_ClockInOut_AttributesOutput_AndComputesProductivity()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("L1");
        var (a, b, sk) = await PeopleAsync(s);
        await _f.WithDbAsync(async db => { await db.SkillRequirements.Where(r => r.WorkCenterId == s.Line.Id).ExecuteDeleteAsync(); return 0; });   // dòng này kiểm tra công, không kiểm tra tay nghề
        var t0 = DateTime.Now.AddMinutes(-90);
        await With(async (sp, _) => { var l = sp.GetRequiredService<LaborService>(); await l.ClockInAsync(a.Code, s.JobId, t0, "ci-a"); await l.ClockInAsync(b.Code, s.JobId, t0, "ci-b"); await l.ClockInAsync(a.Code, s.JobId, t0, "ci-a"); return 0; });
        Assert.Equal(2, await _f.WithDbAsync(db => db.WorkTimeEntries.CountAsync(w => w.WorkJobId == s.JobId)));            // vào việc lại cùng mã giao dịch không tạo thêm
        // báo 10 đạt + 2 lỗi: chia đều cho hai người; gửi lại cùng mã không cộng thêm
        var rep = new ShopAction("lr-1", "report", s.JobId, s.Line.Id, 10, 2, 60, 2, false, null, null, 0, null, 0, DateTime.Now, null);
        await With((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[] { rep, rep }));
        var es = await _f.WithDbAsync(db => db.WorkTimeEntries.Where(w => w.WorkJobId == s.JobId).ToListAsync());
        Assert.All(es, w => { Assert.Equal(5m, w.GoodQty); Assert.Equal(1m, w.ScrapQty); });
        // người A ra việc sau 60 phút; B vẫn làm → lượt báo tiếp theo chỉ tính cho B
        await With(async (sp, _) => { await sp.GetRequiredService<LaborService>().ClockOutAsync(a.Code, t0.AddMinutes(60)); return 0; });
        await With((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[] { new ShopAction("lr-2", "report", s.JobId, s.Line.Id, 8, 0, 30, 1, false, null, null, 0, null, 0, DateTime.Now, null) }));
        var ea = await _f.WithDbAsync(db => db.WorkTimeEntries.FirstAsync(w => w.EmployeeId == a.Id && w.WorkJobId == s.JobId)); var eb = await _f.WithDbAsync(db => db.WorkTimeEntries.FirstAsync(w => w.EmployeeId == b.Id && w.WorkJobId == s.JobId));
        Assert.Equal(60m, ea.Minutes); Assert.Equal(5m, ea.GoodQty); Assert.Equal(13m, eb.GoodQty); Assert.Null(eb.EndAt);
        await With(async (sp, _) => { await sp.GetRequiredService<LaborService>().ClockOutAsync(b.Code, t0.AddMinutes(80)); Assert.Null(await sp.GetRequiredService<LaborService>().ClockOutAsync(b.Code, t0.AddMinutes(81))); return 0; });   // ra việc lại không lỗi
        var prod = await With((sp, _) => sp.GetRequiredService<LaborService>().ProductivityAsync(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1), s.Line.Id));
        var pa = prod.Single(p => p.Employee.Id == a.Id); Assert.Equal(60m, pa.Minutes); Assert.Equal(5m, pa.Good); Assert.Equal(5m, pa.PerHour); Assert.Equal(1, pa.Jobs);
        var pb = prod.Single(p => p.Employee.Id == b.Id); Assert.Equal(80m, pb.Minutes); Assert.Equal(13m, pb.Good); Assert.Equal(9.75m, pb.PerHour);
        // không có ai vào việc thì sản lượng không tính cho ai
        await With((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[] { new ShopAction("lr-3", "report", s.JobId, s.Line.Id, 4, 0, 10, 1, false, null, null, 0, null, 0, DateTime.Now, null) }));
        Assert.Equal(18m, (await _f.WithDbAsync(db => db.WorkTimeEntries.Where(w => w.WorkJobId == s.JobId).SumAsync(w => w.GoodQty))));
        // lỗi: mã không có, nghỉ việc, lệnh việc chưa chạy
        await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<LaborService>().ClockInAsync("KHONG-CO", s.JobId, null, null)));
        var idle = await SetupAsync("L2", running: false);
        await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<LaborService>().ClockInAsync(a.Code, idle.JobId, null, null)));
    }

    [Fact]
    public async Task Labor_ClockIn_IsBlockedWithoutSkill_AndSwitchingJobsClosesPrevious()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("L3"); var s2 = await SetupAsync("L4");
        var (a, b, sk) = await PeopleAsync(s);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<LaborService>().ClockInAsync(a.Code, s.JobId, null, null)));   // chuyền yêu cầu kỹ năng mà người này chưa có
        Assert.Contains("điều kiện tay nghề", ex.Message);
        await With(async (sp, _) => { await sp.GetRequiredService<SkillService>().SaveEmployeeSkillAsync(a.Id, sk.Id, 2, null, null, null, null); return 0; });
        var t0 = DateTime.Now.AddMinutes(-30);
        await With(async (sp, _) => { await sp.GetRequiredService<LaborService>().ClockInAsync(a.Code, s.JobId, t0, null); return 0; });
        await With(async (sp, _) => { await sp.GetRequiredService<LaborService>().ClockInAsync(a.Code, s2.JobId, t0.AddMinutes(20), null); return 0; });   // chuyển sang việc khác
        var e1 = await _f.WithDbAsync(db => db.WorkTimeEntries.FirstAsync(w => w.EmployeeId == a.Id && w.WorkJobId == s.JobId));
        Assert.Equal(t0.AddMinutes(20), e1.EndAt); Assert.Equal(20m, e1.Minutes);
        Assert.Single(await _f.WithDbAsync(db => db.WorkTimeEntries.Where(w => w.EmployeeId == a.Id && w.EndAt == null).ToListAsync()));
        var state = await With((sp, _) => sp.GetRequiredService<ShopFloorService>().StateAsync(s2.Line.Id));
        Assert.Contains(a.Code, state.Crew[s2.JobId][0]);
    }

    [Fact]
    public async Task PieceRate_UsesMostSpecificRate_IsIdempotent_AndSkipsMissingRates()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("W1"); var s2 = await SetupAsync("W2");
        var (a, b, sk) = await PeopleAsync(s);
        await _f.WithDbAsync(async db => { await db.SkillRequirements.Where(r => r.WorkCenterId == s.Line.Id).ExecuteDeleteAsync(); return 0; });
        var op = "Son " + s.Tag; var when = DateTime.Today.AddHours(8);
        await _f.WithDbAsync(async db => { await db.PieceRateRules.ExecuteUpdateAsync(x => x.SetProperty(r => r.IsActive, false)); return 0; });   // bỏ đơn giá mẫu để kiểm tra riêng các đơn giá của kịch bản
        await _f.WithDbAsync(async db =>
        {
            db.PieceRateRules.Add(new PieceRateRule { Rate = 1000, EffectiveFrom = DateTime.Today.AddYears(-1) });                                       // chung
            db.PieceRateRules.Add(new PieceRateRule { OperationName = op, Rate = 1500, EffectiveFrom = DateTime.Today.AddYears(-1) });                      // theo công đoạn
            db.PieceRateRules.Add(new PieceRateRule { ItemId = s.Fg.Id, OperationName = op, Rate = 2000, EffectiveFrom = DateTime.Today.AddYears(-1) });    // sản phẩm + công đoạn
            db.PieceRateRules.Add(new PieceRateRule { ItemId = s.Fg.Id, OperationName = op, Rate = 9999, EffectiveFrom = DateTime.Today.AddDays(30) });    // chưa hiệu lực
            db.PieceRateRules.Add(new PieceRateRule { ItemId = s.Fg.Id, OperationName = op, Rate = 5000, EffectiveFrom = DateTime.Today.AddYears(-1), IsActive = false });   // đã ngừng
            await db.SaveChangesAsync(); return 0;
        });
        Assert.Equal(2000m, await With((sp, _) => sp.GetRequiredService<LaborService>().RateForAsync(s.Fg.Id, op, DateTime.Today)));
        Assert.Equal(1500m, await With((sp, _) => sp.GetRequiredService<LaborService>().RateForAsync(null, op, DateTime.Today)));
        Assert.Equal(1000m, await With((sp, _) => sp.GetRequiredService<LaborService>().RateForAsync(s.Fg.Id, "khác", DateTime.Today)));
        // hai lượt làm việc đã ra việc có sản lượng + một lượt còn mở (không tính)
        await _f.WithDbAsync(async db =>
        {
            db.WorkTimeEntries.Add(new WorkTimeEntry { EmployeeId = a.Id, WorkJobId = s.JobId, ProductionOrderId = s.OrderId, WorkCenterId = s.Line.Id, OperationName = op, StartAt = when, EndAt = when.AddHours(2), Minutes = 120, GoodQty = 30 });
            db.WorkTimeEntries.Add(new WorkTimeEntry { EmployeeId = b.Id, WorkJobId = s.JobId, ProductionOrderId = s.OrderId, WorkCenterId = s.Line.Id, OperationName = op, StartAt = when, EndAt = when.AddHours(1), Minutes = 60, GoodQty = 10 });
            db.WorkTimeEntries.Add(new WorkTimeEntry { EmployeeId = a.Id, WorkJobId = s.JobId, ProductionOrderId = s.OrderId, WorkCenterId = s.Line.Id, OperationName = op, StartAt = when.AddHours(3), GoodQty = 5 });
            db.WorkTimeEntries.Add(new WorkTimeEntry { EmployeeId = b.Id, WorkJobId = s2.JobId, ProductionOrderId = s2.OrderId, WorkCenterId = s2.Line.Id, OperationName = "Công đoạn lạ", StartAt = when, EndAt = when.AddHours(1), Minutes = 60, GoodQty = 7 });
            await db.SaveChangesAsync(); return 0;
        });
        // đơn giá chung 1000 vẫn áp cho công đoạn lạ nên cần xóa để kiểm tra phần "chưa có đơn giá"
        await _f.WithDbAsync(async db => { await db.PieceRateRules.Where(r => r.ItemId == null && r.OperationName == null).ExecuteUpdateAsync(x => x.SetProperty(r => r.IsActive, false)); return 0; });
        var res = await With((sp, _) => sp.GetRequiredService<LaborService>().GeneratePieceEntriesAsync(DateTime.Today.Year, DateTime.Today.Month));
        Assert.Equal(2, res.Created); Assert.Equal(30 * 2000m + 10 * 2000m, res.Amount); Assert.True(res.Skipped >= 1); Assert.Contains(res.NoRate, x => x.Contains("Công đoạn lạ"));
        var pieces = await _f.WithDbAsync(db => db.PieceRateEntries.Where(p => p.WorkTimeEntryId != null && p.Quantity > 0 && (p.EmployeeId == a.Id || p.EmployeeId == b.Id) && p.Rate == 2000).OrderBy(p => p.Quantity).ToListAsync());
        Assert.Equal(new[] { 10m, 30m }, pieces.Select(p => p.Quantity).ToArray()); Assert.All(pieces, p => { Assert.Equal(s.Fg.Id, p.ItemId); Assert.Equal(when.Date, p.Date); Assert.Contains(op, p.Description!); });
        Assert.Equal(60000m, pieces.First(p => p.Quantity == 30).Amount);
        var again = await With((sp, _) => sp.GetRequiredService<LaborService>().GeneratePieceEntriesAsync(DateTime.Today.Year, DateTime.Today.Month));
        Assert.Equal(0, again.Created);                                                                                      // chạy lại không tạo trùng
        // bổ sung đơn giá cho công đoạn lạ → lần sau tính nốt phần còn thiếu
        await _f.WithDbAsync(async db => { db.PieceRateRules.Add(new PieceRateRule { OperationName = "Công đoạn lạ", Rate = 700, EffectiveFrom = DateTime.Today.AddYears(-1) }); await db.SaveChangesAsync(); return 0; });
        var third = await With((sp, _) => sp.GetRequiredService<LaborService>().GeneratePieceEntriesAsync(DateTime.Today.Year, DateTime.Today.Month));
        Assert.Equal(1, third.Created); Assert.Equal(7 * 700m, third.Amount);
    }

    // ------------------------------------------------------------------ cảnh báo, trang
    [Fact]
    public async Task Alerts_ReportOpenCcp_ExpiredCertificate_AndOverdueIpqc()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("A1", startedAt: DateTime.Now.AddHours(-3));
        var (a, b, sk) = await PeopleAsync(s);
        await _f.WithDbAsync(async db =>
        {
            db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Muối", MinValue = 1, MaxValue = 2, IsCcp = true, Hazard = "Hóa chất", MonitorEveryMinutes = 30 });
            var p = new QcPlan { Code = "AP" + s.Tag, Name = "IPQC", Stage = QcStage.InProcess, ItemId = s.Fg.Id, FrequencyMinutes = 30 }; p.Lines.Add(new QcPlanLine { Seq = 1, Name = "x" }); db.QcPlans.Add(p);
            db.EmployeeSkills.Add(new EmployeeSkill { EmployeeId = a.Id, SkillId = sk.Id, Level = 2, CertNo = "EXP-" + s.Tag, ExpiryDate = DateTime.Today.AddDays(-3) });
            await db.SaveChangesAsync(); return 0;
        });
        await ParamAsync(s, "Muối", 5, "al-1");
        var items = await With(async (sp, _) => { var al = sp.GetRequiredService<AlertService>(); await al.EnsureRulesAsync(); return await al.ComputeAsync(null, true); });
        Assert.Contains(items, i => i.RuleKey == "mes-quality" && i.Title.Contains("Sai lệch CCP") && i.Detail.Contains("Muối"));
        Assert.Contains(items, i => i.RuleKey == "mes-quality" && i.Title.Contains("IPQC quá hạn"));
        Assert.Contains(items, i => i.RuleKey == "skills" && i.Title.Contains("đã hết hạn") && i.Detail.Contains(a.Code));
    }

    [Fact]
    public async Task Pages_Render_QualityAndLaborAreas_AndShopStateCarriesSopAndCrew()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("G1", running: false);
        await With(async (sp, _) => { await sp.GetRequiredService<SopService>().SaveAsync(null, new Sop { Code = "GS" + s.Tag, Title = "SOP trang", OperationName = "Son " + s.Tag, EffectiveFrom = DateTime.Today.AddDays(-1) }, "!Bước một\nBước hai"); return 0; });
        var c = await _f.LoginAsync("sanxuat");
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/"));
        foreach (var url in new[] { "/QcMes/Ipqc", "/QcMes/Holds", "/QcMes/Holds?all=true", "/QcMes/Ccp", "/QcMes/Spc", "/QcMes/Spc?parameter=Nhiệt%20độ&workCenterId=" + s.Line.Id, "/Sop", "/Sop/Edit", "/Sop/Acks", "/Labor/Roster", "/Labor/Skills", "/Labor/Times", "/Labor/PieceRates", "/Collect/Parameters" })
        {
            var r = await c.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        var plan = WebUtility.HtmlDecode(await (await _f.LoginAsync("admin")).GetStringAsync("/QcPlans/Create")); Assert.Contains("Tần suất kiểm tra", plan); Assert.Contains("Giữ lô", plan);
        var state = JsonDocument.Parse(await c.GetStringAsync($"/Shop/State?workCenterId={s.Line.Id}")).RootElement;
        var job = state.GetProperty("jobs")[0];
        Assert.Equal("SOP trang", job.GetProperty("sop").GetProperty("title").GetString()); Assert.True(job.GetProperty("sop").GetProperty("steps")[0].GetProperty("critical").GetBoolean()); Assert.Equal(0, job.GetProperty("crew").GetArrayLength());
        Assert.Contains("sopOpen", await c.GetStringAsync("/js/shop.js"));   // màn hình xưởng có phần hiển thị SOP và vào / ra việc
        // quyền: kinh doanh không vào khu chất lượng / nhân công của xưởng
        var kd = await _f.LoginAsync("kinhdoanh");
        Assert.NotEqual(HttpStatusCode.OK, (await kd.GetAsync("/Labor/Roster")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await kd.GetAsync("/QcMes/Ipqc")).StatusCode);
    }

    [Fact]
    public async Task Pages_AreTranslatedToEnglish()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("G2");
        var c = await _f.LoginAsync("sanxuat");
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
        var bad = new List<string>();
        try
        {
            foreach (var page in new[] { "/QcMes/Ipqc", "/QcMes/Holds", "/QcMes/Ccp", "/QcMes/Spc", "/Sop", "/Sop/Edit", "/Sop/Acks", "/Labor/Roster", "/Labor/Skills", "/Labor/Times", "/Labor/PieceRates" })
            {
                var html = WebUtility.HtmlDecode(await c.GetStringAsync(page));
                var text = Regex.Replace(Regex.Replace(html, @"<script[^>]*>.*?</script>|<style[^>]*>.*?</style>", " ", RegexOptions.Singleline), "<[^>]+>", " ");
                foreach (var w in new[] { "kiểm tra", "giữ lô", "kỹ năng", "phân công", "tay nghề", "lương", "hướng dẫn", "chất lượng", "thông số", "năng suất", "nhân viên", "chuyền" })
                {
                    var at = text.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                    if (at >= 0) bad.Add($"{page}: …{Regex.Replace(text.Substring(Math.Max(0, at - 50), Math.Min(110, text.Length - Math.Max(0, at - 50))), @"\s+", " ")}…");
                }
            }
        }
        finally { await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/")); }
        Assert.True(bad.Count == 0, "Còn tiếng Việt chưa dịch:" + Environment.NewLine + string.Join(Environment.NewLine, bad));
    }
}
