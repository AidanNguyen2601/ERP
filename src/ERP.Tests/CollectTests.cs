using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Controllers;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class CollectIntegrationTests
{
    private readonly ErpFixture _f;
    public CollectIntegrationTests(ErpFixture f) => _f = f;

    private sealed class Scratch
    {
        public WorkCenter Line = null!; public Item Item = null!, Mat = null!; public MesDevice Dev = null!; public int BomId, WarehouseId, OrderId, JobId; public string OrderNo = "";
        public List<int> Specs = new(); public List<int> Clients = new();
    }

    /// <summary>Chuyền + thiết bị + lệnh đã phát; running = true thì phát xuống xưởng và bắt đầu lệnh việc đầu tiên</summary>
    private async Task<Scratch> SetupAsync(string tag, bool withOrder = true, bool running = true)
    {
        var s = await _f.WithDbAsync(async db =>
        {
            var s = new Scratch { WarehouseId = await db.Warehouses.Select(w => w.Id).FirstAsync(), OrderNo = "T-" + tag };
            s.Item = new Item { Code = "CP" + tag, Name = "SP mau " + tag, Type = ItemType.FinishedGood, Barcode = "BC-CP" + tag };
            s.Mat = new Item { Code = "CM" + tag, Name = "Vật tư " + tag, Type = ItemType.Material };
            db.Items.AddRange(s.Item, s.Mat);
            s.Line = new WorkCenter { Code = "CL" + tag, Name = "Chuyền " + tag, Kind = ResourceKind.Line, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 10 };
            db.WorkCenters.Add(s.Line); await db.SaveChangesAsync();
            s.Dev = new MesDevice { Code = "DV" + tag, Name = "PLC " + tag, Kind = DeviceKind.Plc, WorkCenterId = s.Line.Id };
            db.MesDevices.Add(s.Dev);
            var b = new Bom { Code = "B-" + s.Item.Code, FinishedItemId = s.Item.Id }; db.Boms.Add(b); await db.SaveChangesAsync(); s.BomId = b.Id;
            return s;
        });
        if (withOrder)
        {
            s.OrderId = await _f.WithDbAsync(async db =>
            {
                var po = new ProductionOrder { Number = s.OrderNo, ItemId = s.Item.Id, BomId = s.BomId, Quantity = 100, Status = ProductionStatus.Released, StartDate = DateTime.Today, DueDate = DateTime.Today.AddDays(5), MaterialWarehouseId = s.WarehouseId, FinishedWarehouseId = s.WarehouseId };
                po.Operations.Add(new ProductionOperation { Seq = 1, Name = "Gia công " + tag, WorkCenterId = s.Line.Id, PlannedMinutes = 600 });
                po.Lines.Add(new ProductionOrderLine { ItemId = s.Mat.Id, RequiredQty = 50, IssuedQty = 0 });
                db.ProductionOrders.Add(po); await db.SaveChangesAsync(); return po.Id;
            });
            using var scope = _f.Factory!.Services.CreateScope();
            var db2 = scope.ServiceProvider.GetRequiredService<ErpDbContext>(); var disp = scope.ServiceProvider.GetRequiredService<DispatchService>();
            var po2 = await db2.ProductionOrders.Include(p => p.Operations).Include(p => p.Lines).Include(p => p.Outputs).FirstAsync(p => p.Id == s.OrderId);
            await disp.DispatchAsync(po2, new DispatchOptions(0, false));
            s.JobId = (await db2.WorkJobs.FirstAsync(j => j.ProductionOrderId == s.OrderId)).Id;
            if (running) await disp.StartAsync(s.JobId);
        }
        return s;
    }

    private Task CleanAsync(Scratch s) => _f.WithDbAsync(async db =>
    {
        await db.ScanLogs.Where(x => x.WorkCenterId == s.Line.Id).ExecuteDeleteAsync();
        await db.ProcessReadings.Where(r => r.WorkCenterId == s.Line.Id).ExecuteDeleteAsync();
        await db.ProcessSpecs.Where(r => r.WorkCenterId == s.Line.Id).ExecuteDeleteAsync();
        await db.WorkJobs.Where(j => j.ProductionOrderId == s.OrderId).ExecuteDeleteAsync();
        await db.ProductionOutputs.Where(o => o.ProductionOrderId == s.OrderId).ExecuteDeleteAsync();
        await db.ProductionOperations.Where(o => o.ProductionOrderId == s.OrderId).ExecuteDeleteAsync();
        await db.ProductionOrderLines.Where(l => l.ProductionOrderId == s.OrderId).ExecuteDeleteAsync();
        await db.ProductionOrders.Where(o => o.Id == s.OrderId).ExecuteDeleteAsync();
        await db.ResourceStatusLogs.Where(l => l.WorkCenterId == s.Line.Id).ExecuteDeleteAsync();
        await db.MesDevices.Where(d => d.WorkCenterId == s.Line.Id).ExecuteDeleteAsync();
        await db.WorkCenters.Where(w => w.Id == s.Line.Id).ExecuteDeleteAsync();
        await db.Boms.Where(b => b.Id == s.BomId).ExecuteDeleteAsync();
        await db.Items.Where(i => i.Id == s.Item.Id || i.Id == s.Mat.Id).ExecuteDeleteAsync();
        await db.ApiClients.Where(c => s.Clients.Contains(c.Id)).ExecuteDeleteAsync();
        return 0;
    });

    private async Task<T> WithAsync<T>(Func<IServiceProvider, ErpDbContext, Task<T>> act)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await act(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    private Task<IngestResult> IngestAsync(string device, params DeviceReading[] rows) => WithAsync((sp, _) => sp.GetRequiredService<DeviceIngestService>().IngestAsync(device, rows));
    private static DeviceReading R(string tag, decimal? v, string? uid = null, DateTime? at = null, string? reason = null, string? text = null) => new(tag, v, text, at, uid, reason);

    [Fact]
    public async Task Reasons_AreSeeded_AndGroupedByCategory()
    {
        if (!_f.Enabled) return;
        var list = await _f.WithDbAsync(db => db.DowntimeReasons.AsNoTracking().ToListAsync());
        foreach (var code in new[] { "HONG-DIEN", "THIEU-NVL", "DOI-MA", "BT-KH", "CHO-QC", "KHAC" }) Assert.Contains(list, r => r.Code == code);
        Assert.Contains(list, r => r.Category == DowntimeCategory.Planned);
        Assert.Equal(list.Count, list.Select(r => r.Code).Distinct().Count());
    }

    [Fact]
    public async Task Device_State_StopRun_RecordsDowntimeWithCatalogReason_AndIsIdempotent()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C1", withOrder: false);
        try
        {
            var stop = DateTime.Now.AddMinutes(-30).Date.AddHours(DateTime.Now.AddMinutes(-30).Hour).AddMinutes(DateTime.Now.AddMinutes(-30).Minute);
            var r1 = await IngestAsync(s.Dev.Code, R("state", 0, "u-stop", stop, "HONG-DIEN"));
            Assert.Equal(1, r1.Accepted);
            var logs = await _f.WithDbAsync(db => db.ResourceStatusLogs.Include(l => l.DowntimeReason).Where(l => l.WorkCenterId == s.Line.Id).ToListAsync());
            var down = Assert.Single(logs);
            Assert.Equal(ResourceState.Down, down.State); Assert.Equal("HONG-DIEN", down.DowntimeReason!.Code); Assert.Equal("Thiết bị", down.Source); Assert.Equal(stop, down.StartedAt); Assert.Null(down.EndedAt);
            Assert.Equal(down.DowntimeReason.Name, down.Reason);
            var again = await IngestAsync(s.Dev.Code, R("state", 0, "u-stop", stop, "HONG-DIEN"));
            Assert.Equal(1, again.Duplicates); Assert.Equal(0, again.Accepted);
            Assert.Equal(1, await _f.WithDbAsync(db => db.ResourceStatusLogs.CountAsync(l => l.WorkCenterId == s.Line.Id)));
            var runAt = stop.AddMinutes(20);
            Assert.Equal(1, (await IngestAsync(s.Dev.Code, R("state", 1, "u-run", runAt))).Accepted);
            var closed = await _f.WithDbAsync(db => db.ResourceStatusLogs.FirstAsync(l => l.WorkCenterId == s.Line.Id));
            Assert.Equal(runAt, closed.EndedAt); Assert.Equal(20m, Math.Round(closed.Minutes));
            // dừng không kèm mã → lý do tự động
            Assert.Equal(1, (await IngestAsync(s.Dev.Code, R("state", null, "u2", DateTime.Now.AddMinutes(-5), text: "stop"))).Accepted);
            var auto = await _f.WithDbAsync(db => db.ResourceStatusLogs.Include(l => l.DowntimeReason).Where(l => l.WorkCenterId == s.Line.Id && l.EndedAt == null).FirstAsync());
            Assert.Equal("AUTO", auto.DowntimeReason!.Code);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Device_RunSignal_DoesNotOverrideManualStop()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C2", withOrder: false);
        try
        {
            await WithAsync(async (sp, db) => { await sp.GetRequiredService<ResourceStateService>().SetStateAsync(s.Line.Id, ResourceState.Down, "Hỏng motor", null); return 0; });
            var r = await IngestAsync(s.Dev.Code, R("state", 1, "u-run", DateTime.Now));
            Assert.Equal(0, r.Accepted); Assert.Equal(1, r.Ignored);
            Assert.Equal(ResourceState.Down, (await _f.WithDbAsync(db => db.ResourceStatusLogs.FirstAsync(l => l.WorkCenterId == s.Line.Id && l.EndedAt == null))).State);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Device_Counters_AddOutputToRunningJob_AndDedupeByUid()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C3");
        try
        {
            var r = await IngestAsync(s.Dev.Code, R("good", 5, "c-1"), R("scrap", 1, "c-2"), R("good", 5, "c-1"));
            Assert.Equal(2, r.Accepted); Assert.Equal(1, r.Duplicates);
            await IngestAsync(s.Dev.Code, R("good", 5, "c-1"));                       // gửi lại lần nữa vẫn không cộng thêm
            var (job, op, outs) = await _f.WithDbAsync(async db => (await db.WorkJobs.FindAsync(s.JobId), await db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == s.OrderId), await db.ProductionOutputs.Where(o => o.ProductionOrderId == s.OrderId).ToListAsync()));
            Assert.Equal(5m, job!.GoodQty); Assert.Equal(1m, job.ScrapQty); Assert.Equal(5m, op.GoodQty);
            Assert.Equal(2, outs.Count); Assert.All(outs, o => { Assert.Equal("Thiết bị", o.Source); Assert.Equal(s.Line.Id, o.WorkCenterId); Assert.NotNull(o.ClientRef); });
            var dev = await _f.WithDbAsync(db => db.MesDevices.FirstAsync(d => d.Id == s.Dev.Id));
            Assert.NotNull(dev.LastSeenAt); Assert.True(dev.Online); Assert.Contains("good", dev.LastValue);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Device_Counter_WithoutRunningJob_IsIgnoredNotLost()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C4", running: false);
        try
        {
            var r = await IngestAsync(s.Dev.Code, R("good", 3, "x-1"));
            Assert.Equal(0, r.Accepted); Assert.Equal(1, r.Ignored); Assert.Contains(r.Notes, n => n.Contains("không có lệnh việc đang chạy"));
            Assert.Equal(0, await _f.WithDbAsync(db => db.ProductionOutputs.CountAsync(o => o.ProductionOrderId == s.OrderId)));
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Device_Parameters_AreLinkedToBatch_FlagOutOfSpec_AndNotify()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C5");
        try
        {
            await _f.WithDbAsync(async db => { db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Nhiệt độ", Unit = "°C", MinValue = 18, MaxValue = 32 }); await db.SaveChangesAsync(); return 0; });
            var before = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains("Nhiệt độ")));
            var r = await IngestAsync(s.Dev.Code, R("Nhiệt độ", 25, "p-1"), R("Nhiệt độ", 41.5m, "p-2"), R("Nhiệt độ", 41.5m, "p-2"), R("Áp suất", 3, "p-3"));
            Assert.Equal(3, r.Accepted); Assert.Equal(1, r.Duplicates);
            var rd = await _f.WithDbAsync(db => db.ProcessReadings.Where(x => x.WorkCenterId == s.Line.Id).OrderBy(x => x.Id).ToListAsync());
            Assert.Equal(3, rd.Count);
            Assert.All(rd, x => { Assert.Equal(s.JobId, x.WorkJobId); Assert.Equal(s.OrderId, x.ProductionOrderId); Assert.Equal("Thiết bị", x.Source); Assert.Equal(s.Dev.Id, x.DeviceId); Assert.False(string.IsNullOrEmpty(x.LotNo)); });
            Assert.False(rd[0].OutOfSpec); Assert.True(rd[1].OutOfSpec); Assert.Equal("°C", rd[1].Unit); Assert.False(rd[2].OutOfSpec);   // không có giới hạn thì không đánh dấu
            Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains("Nhiệt độ"))) > before, "Phải có thông báo ngoài giới hạn");
        }
        finally { await _f.WithDbAsync(async db => { await db.Notifications.Where(n => n.Title.Contains("Nhiệt độ") && n.Source == "MES" && n.Title.Contains("CLC5")).ExecuteDeleteAsync(); return 0; }); await CleanAsync(s); }
    }

    [Fact]
    public async Task Spec_MostSpecificWins_ItemOverWorkCenter()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C6");
        try
        {
            await _f.WithDbAsync(async db =>
            {
                db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Tốc độ", MinValue = 10, MaxValue = 100 });
                db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, ItemId = s.Item.Id, Parameter = "Tốc độ", MinValue = 40, MaxValue = 60 });
                await db.SaveChangesAsync(); return 0;
            });
            await IngestAsync(s.Dev.Code, R("Tốc độ", 70, "sp-1"));
            Assert.True((await _f.WithDbAsync(db => db.ProcessReadings.FirstAsync(x => x.ClientRef == "sp-1"))).OutOfSpec);   // 70 hợp lệ theo chuyền nhưng vượt giới hạn riêng của sản phẩm
        }
        finally { await _f.WithDbAsync(async db => { await db.ProcessSpecs.Where(p => p.ItemId == s.Item.Id).ExecuteDeleteAsync(); return 0; }); await CleanAsync(s); }
    }

    [Fact]
    public async Task Ingest_RejectsUnknownOrInactiveDevice_AndFutureTimestampsAreClamped()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C7", withOrder: false);
        try
        {
            await Assert.ThrowsAsync<BusinessException>(() => IngestAsync("KHONG-CO", R("heartbeat", 1)));
            await _f.WithDbAsync(async db => { await db.MesDevices.Where(d => d.Id == s.Dev.Id).ExecuteUpdateAsync(x => x.SetProperty(d => d.IsActive, false)); return 0; });
            await Assert.ThrowsAsync<BusinessException>(() => IngestAsync(s.Dev.Code, R("heartbeat", 1)));
            await _f.WithDbAsync(async db => { await db.MesDevices.Where(d => d.Id == s.Dev.Id).ExecuteUpdateAsync(x => x.SetProperty(d => d.IsActive, true)); return 0; });
            await IngestAsync(s.Dev.Code, R("heartbeat", 1, at: DateTime.Now.AddDays(3)));
            var seen = (await _f.WithDbAsync(db => db.MesDevices.FirstAsync(d => d.Id == s.Dev.Id))).LastSeenAt!.Value;
            Assert.True(seen <= DateTime.Now.AddMinutes(1), "Giờ ở tương lai phải được kéo về hiện tại");
            // thiết bị im lặng quá ngưỡng → mất kết nối
            await _f.WithDbAsync(async db => { await db.MesDevices.Where(d => d.Id == s.Dev.Id).ExecuteUpdateAsync(x => x.SetProperty(d => d.LastSeenAt, DateTime.Now.AddHours(-2))); return 0; });
            Assert.False((await _f.WithDbAsync(db => db.MesDevices.FirstAsync(d => d.Id == s.Dev.Id))).Online);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Api_MesReadings_RequiresScope_AndIngests()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C8");
        try
        {
            async Task<string> Key(string scopes)
            {
                var key = "erp_" + Guid.NewGuid().ToString("N")[..24];
                var cid = await _f.WithDbAsync(async db => { var cl = new ApiClient { Name = "T-" + key[..8], KeyPrefix = key[..10], KeyHash = SettingsController.Hash(key), Scopes = scopes }; db.ApiClients.Add(cl); await db.SaveChangesAsync(); return cl.Id; });
                s.Clients.Add(cid); return key;
            }
            var good = await Key("mes.write"); var wrong = await Key("scale.write");
            var c = _f.NewClient();
            HttpRequestMessage Req(string key, object body) { var m = new HttpRequestMessage(HttpMethod.Post, "/api/v1/mes/readings") { Content = JsonContent.Create(body) }; m.Headers.Add("X-Api-Key", key); return m; }
            var body = new { device = s.Dev.Code, readings = new object[] { new { tag = "good", value = 4, uid = "api-1" }, new { tag = "state", value = 0, reason = "THIEU-NVL", at = DateTime.Now.AddMinutes(-3) } } };
            Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(Req(wrong, body))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Req("erp_khongdung000000000000000", body))).StatusCode);
            var ok = await c.SendAsync(Req(good, body));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            var json = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(2, json.GetProperty("accepted").GetInt32());
            Assert.Equal(4m, (await _f.WithDbAsync(db => db.WorkJobs.FindAsync(s.JobId).AsTask()))!.GoodQty);
            var bad = await c.SendAsync(Req(good, new { device = "KHONG-CO", readings = new object[] { new { tag = "good", value = 1 } } }));
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);                           // lỗi nghiệp vụ → 400 JSON
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Sync_OfflineQueue_IsIdempotent_AndKeepsOrderAndTimes()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C9", running: false);
        try
        {
            var reason = (await _f.WithDbAsync(db => db.DowntimeReasons.FirstAsync(r => r.Code == "THIEU-NVL"))).Id;
            var t0 = DateTime.Now.AddMinutes(-90); var t1 = t0.AddMinutes(10); var t2 = t0.AddMinutes(25); var t3 = t0.AddMinutes(30);
            var actions = new List<ShopAction>
            {
                new("o-stop", "stop", null, s.Line.Id, 0, 0, 0, 1, false, reason, null, 0, null, 0, t1, null),
                new("o-run", "resume", null, s.Line.Id, 0, 0, 0, 1, false, null, null, 0, null, 0, t2, null),
                new("o-start", "start", s.JobId, s.Line.Id, 0, 0, 0, 1, false, null, null, 0, null, 0, t0, null),
                new("o-rep", "report", s.JobId, s.Line.Id, 8, 1, 0, 2, false, null, null, 0, null, 0, t3, "ca đêm"),
                new("o-bad", "report", 999999, s.Line.Id, 1, 0, 0, 1, false, null, null, 0, null, 0, t3, null),
            };
            var res = await WithAsync((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(actions));
            Assert.Equal(new[] { "o-start", "o-stop", "o-resume".Replace("resume", "run"), "o-rep", "o-bad" }.Length, res.Count);
            Assert.True(res.Single(x => x.Uid == "o-start").Ok); Assert.True(res.Single(x => x.Uid == "o-stop").Ok); Assert.True(res.Single(x => x.Uid == "o-run").Ok); Assert.True(res.Single(x => x.Uid == "o-rep").Ok);
            Assert.False(res.Single(x => x.Uid == "o-bad").Ok);                               // thao tác lỗi bị từ chối, không làm hỏng các thao tác khác
            // gửi lại toàn bộ hàng đợi (mạng chập chờn): không ghi trùng
            var again = await WithAsync((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(actions.Where(a => a.Uid != "o-bad" && a.Uid != "o-start")));
            Assert.All(again, x => Assert.True(x.Ok));
            var (outs, logs, job) = await _f.WithDbAsync(async db => (await db.ProductionOutputs.Where(o => o.ProductionOrderId == s.OrderId).ToListAsync(),
                await db.ResourceStatusLogs.Include(l => l.DowntimeReason).Where(l => l.WorkCenterId == s.Line.Id).ToListAsync(), await db.WorkJobs.FindAsync(s.JobId)));
            Assert.Single(outs); Assert.Equal("o-rep", outs[0].ClientRef); Assert.Equal("Màn hình xưởng", outs[0].Source); Assert.Equal(8m, outs[0].GoodQty);
            Assert.Equal(8m, job!.GoodQty); Assert.Equal(1m, job.ScrapQty);
            var down = Assert.Single(logs);
            Assert.Equal(t1, down.StartedAt); Assert.Equal(t2, down.EndedAt); Assert.Equal("THIEU-NVL", down.DowntimeReason!.Code); Assert.Equal(15m, Math.Round(down.Minutes));   // giờ thật lúc xảy ra, không phải giờ đồng bộ
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Report_WithoutMinutes_EstimatesElapsedTime()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("CA");
        try
        {
            await _f.WithDbAsync(async db => { var jj = await db.WorkJobs.FindAsync(s.JobId); jj!.StartedAt = DateTime.Now.AddMinutes(-45); await db.SaveChangesAsync(); return 0; });
            await WithAsync((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[] { new ShopAction("m-1", "report", s.JobId, s.Line.Id, 5, 0, 0, 1, false, null, null, 0, null, 0, DateTime.Now, null) }));
            var o = await _f.WithDbAsync(db => db.ProductionOutputs.FirstAsync(x => x.ProductionOrderId == s.OrderId));
            var jb = await _f.WithDbAsync(db => db.WorkJobs.FindAsync(s.JobId).AsTask());
            Assert.True(o.Minutes >= 44m && o.Minutes <= 46m, $"minutes={o.Minutes} started={jb!.StartedAt:O} now={DateTime.Now:O} created={o.CreatedAt:O}");
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Scan_ResolvesJobLotLineFinishedGoodAndMaterial()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("CB");
        try
        {
            var job = await _f.WithDbAsync(db => db.WorkJobs.FirstAsync(j => j.Id == s.JobId));
            async Task<ScanOutcome> Scan(string code, decimal qty = 1, string? uid = null) => await WithAsync((sp, _) => sp.GetRequiredService<ShopFloorService>().ScanAsync(code, s.Line.Id, qty, uid));
            var a = await Scan(job.Number); Assert.True(a.Ok); Assert.Equal("Lệnh việc", a.Kind); Assert.Equal(s.JobId, a.JobId);
            var b = await Scan(job.LotNo!); Assert.True(b.Ok); Assert.Equal("Lô", b.Kind);
            var c = await Scan(s.Line.Code); Assert.True(c.Ok); Assert.Equal("Chuyền / máy", c.Kind);
            var m = await Scan(s.Mat.Code); Assert.True(m.Ok); Assert.Equal("Vật tư", m.Kind); Assert.Contains("Đúng vật tư", m.Message);
            var wrong = await Scan("CM-LA-" + "x"); Assert.False(wrong.Ok); Assert.Equal("Không rõ", wrong.Kind);
            var fg = await Scan(s.Item.Barcode!, 3, "scan-1"); Assert.True(fg.Ok); Assert.Equal("Thành phẩm", fg.Kind); Assert.Equal(3m, fg.Qty);
            var dup = await Scan(s.Item.Barcode!, 3, "scan-1"); Assert.True(dup.Ok);               // quét lại cùng mã giao dịch không cộng thêm
            Assert.Equal(3m, (await _f.WithDbAsync(db => db.WorkJobs.FindAsync(s.JobId).AsTask()))!.GoodQty);
            Assert.Equal(1, await _f.WithDbAsync(db => db.ProductionOutputs.CountAsync(o => o.ProductionOrderId == s.OrderId)));
            var log = await _f.WithDbAsync(db => db.ScanLogs.Where(x => x.WorkCenterId == s.Line.Id).ToListAsync());
            Assert.Equal(6, log.Count); Assert.Contains(log, x => !x.Ok && x.Kind == "Không rõ");
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Scan_Material_NotInBom_IsRejected_AndNeedsRunningJob()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("CC");
        Item? other = null;
        try
        {
            other = await _f.WithDbAsync(async db => { var i = new Item { Code = "CO" + "CC", Name = "Vật tư lạ", Type = ItemType.Material }; db.Items.Add(i); await db.SaveChangesAsync(); return i; });
            var r = await WithAsync((sp, _) => sp.GetRequiredService<ShopFloorService>().ScanAsync(other.Code, s.Line.Id, 1, null));
            Assert.False(r.Ok); Assert.Contains("Sai vật tư", r.Message);
            await WithAsync((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[] { new ShopAction("fin", "report", s.JobId, s.Line.Id, 0, 0, 0, 1, true, null, null, 0, null, 0, DateTime.Now, null) }));
            var none = await WithAsync((sp, _) => sp.GetRequiredService<ShopFloorService>().ScanAsync(s.Mat.Code, s.Line.Id, 1, null));
            Assert.False(none.Ok); Assert.Contains("chưa có lệnh việc đang chạy", none.Message);
        }
        finally { await _f.WithDbAsync(async db => { await db.ScanLogs.Where(x => x.WorkCenterId == s.Line.Id).ExecuteDeleteAsync(); if (other != null) await db.Items.Where(i => i.Id == other.Id).ExecuteDeleteAsync(); return 0; }); await CleanAsync(s); }
    }

    [Fact]
    public async Task Mes_SetState_LinksCatalogReason_ByNameOrCode()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("CD", withOrder: false);
        try
        {
            var c = await _f.LoginAsync("sanxuat");
            var r = await _f.PostAsync(c, "/Mes/Status", "/Mes/SetState", ("id", s.Line.Id.ToString()), ("state", ((int)ResourceState.Down).ToString()), ("reason", "HONG-CO"));
            Assert.True(r.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found, r.StatusCode.ToString());
            var log = await _f.WithDbAsync(db => db.ResourceStatusLogs.Include(l => l.DowntimeReason).FirstAsync(l => l.WorkCenterId == s.Line.Id));
            Assert.Equal("HONG-CO", log.DowntimeReason?.Code); Assert.Equal("Nhập tay", log.Source);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Pages_Render_AndServiceWorkerIsServed()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("CE");
        try
        {
            var c = await _f.LoginAsync("sanxuat");
            await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/"));
            foreach (var url in new[] { "/Shop", $"/Shop?workCenterId={s.Line.Id}", "/Collect/Devices", "/Collect/Reasons", "/Collect/Parameters", "/Collect/Parameters?oos=true", "/Collect/Scans" })
            {
                var r = await c.GetAsync(url);
                Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
            }
            var state = JsonDocument.Parse(await c.GetStringAsync($"/Shop/State?workCenterId={s.Line.Id}")).RootElement;
            Assert.Equal(s.Line.Code, state.GetProperty("center").GetProperty("code").GetString());
            Assert.Equal(1, state.GetProperty("jobs").GetArrayLength()); Assert.Equal(2, state.GetProperty("jobs")[0].GetProperty("status").GetInt32());
            Assert.True(state.GetProperty("reasons").GetArrayLength() >= 10);
            Assert.Contains("mes.write", await (await _f.LoginAsync("admin")).GetStringAsync("/Settings/Api"));
            var sw = await c.GetAsync("/sw.js"); Assert.Equal(HttpStatusCode.OK, sw.StatusCode); Assert.Contains("javascript", sw.Content.Headers.ContentType!.MediaType);
            Assert.Contains("caches.open", await sw.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/js/shop.js")).StatusCode);
            Assert.Contains("token", await c.GetStringAsync("/Shop/Token"));
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Sync_OverHttp_RequiresAntiforgery_AndHonoursRoles()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("CF");
        try
        {
            var c = await _f.LoginAsync("sanxuat");
            var body = new[] { new { uid = "h-1", type = "report", jobId = s.JobId, workCenterId = s.Line.Id, good = 2m, scrap = 0m, minutes = 5m, workers = 1, finish = false, at = DateTime.Now } };
            var noTok = await c.PostAsJsonAsync("/Shop/Sync", body);
            Assert.Equal(HttpStatusCode.BadRequest, noTok.StatusCode);
            var tok = JsonDocument.Parse(await c.GetStringAsync("/Shop/Token")).RootElement.GetProperty("token").GetString()!;
            var req = new HttpRequestMessage(HttpMethod.Post, "/Shop/Sync") { Content = JsonContent.Create(body) }; req.Headers.Add("RequestVerificationToken", tok);
            var ok = await c.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            var res = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()).RootElement;
            Assert.True(res[0].GetProperty("ok").GetBoolean());
            Assert.Equal(2m, (await _f.WithDbAsync(db => db.WorkJobs.FindAsync(s.JobId).AsTask()))!.GoodQty);
        }
        finally { await CleanAsync(s); }
    }

    [Fact]
    public async Task Pages_AreTranslatedToEnglish()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("CG");
        try
        {
            var c = await _f.LoginAsync("sanxuat");
            await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
            var bad = new List<string>();
            foreach (var page in new[] { "/Shop", "/Collect/Devices", "/Collect/Reasons", "/Collect/Parameters", "/Collect/Scans" })
            {
                var html = WebUtility.HtmlDecode(await c.GetStringAsync(page));
                var text = Regex.Replace(Regex.Replace(html, @"<(script)[^>]*>.*?</\1>|<style[^>]*>.*?</style>", " ", RegexOptions.Singleline), "<[^>]+>", " ");
                foreach (var w in new[] { "thiết bị", "nguyên nhân", "thông số", "quét mã", "thu thập", "màn hình", "sản lượng", "giới hạn", "kết nối" })
                {
                    var at = text.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                    if (at >= 0) bad.Add($"{page}: …{Regex.Replace(text.Substring(Math.Max(0, at - 50), Math.Min(110, text.Length - Math.Max(0, at - 50))), @"\s+", " ")}…");
                }
            }
            var state = JsonDocument.Parse(await c.GetStringAsync($"/Shop/State?workCenterId={s.Line.Id}")).RootElement;
            Assert.Equal("Running", state.GetProperty("stateName").GetString());
            await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/"));
            Assert.True(bad.Count == 0, "Còn tiếng Việt chưa dịch:" + Environment.NewLine + string.Join(Environment.NewLine, bad));
        }
        finally { await CleanAsync(s); }
    }
}
