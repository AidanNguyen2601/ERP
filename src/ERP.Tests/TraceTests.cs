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

public class LotCodeLogicTests
{
    private static readonly CodeContext Ctx = new("XSX", "LR 1", "LSX2611-0001", "TP-A", new DateTime(2030, 1, 7));

    [Fact]
    public void Render_ReplacesTokens_AndCleansValues()
    {
        var (t, w) = LotCodeService.Render("{WS}-{LN}-{DATE:yyMMdd}-{SEQ:0000}", Ctx);
        Assert.Equal("XSX-LR-1-300107-#", t); Assert.Equal(4, w);
        Assert.Equal("LSX2611-0001/TP-A/#", LotCodeService.Render("{PO}/{ITEM}/{SEQ}", Ctx).Template);
        Assert.Equal("XX-LN-#", LotCodeService.Render("{WS}-{LN}-{SEQ:0}", new CodeContext(null, "", null, null, DateTime.Today)).Template);
    }

    [Theory]
    [InlineData("{WS}-{LN}")]
    [InlineData("{SEQ:000}-{SEQ:000}")]
    [InlineData("")]
    public void Validate_RequiresExactlyOneSequence(string p) => Assert.Throws<BusinessException>(() => LotCodeService.Validate(p));

    [Fact] public void Validate_AcceptsDefaults() { LotCodeService.Validate(LotCodeService.DefaultLot); LotCodeService.Validate(LotCodeService.DefaultPallet); }
}

[Collection("erp")]
public class TraceIntegrationTests
{
    private readonly ErpFixture _f;
    public TraceIntegrationTests(ErpFixture f) => _f = f;

    private sealed class S
    {
        public Item Rm = null!, Fg = null!; public WorkCenter Shop = null!, Line = null!, Line2 = null!; public int WhId, SupplierId, CustomerId, BomId, OrderId; public string OrderNo = "", Tag = "";
    }

    private async Task<T> With<T>(Func<IServiceProvider, ErpDbContext, Task<T>> act)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await act(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    /// <summary>NVL theo lô (hai lô A, B nhập từ nhà cung cấp), thành phẩm theo lô, một chuyền thuộc xưởng; lệnh 100 sản phẩm cần 200 NVL, hai công đoạn</summary>
    private async Task<S> SetupAsync(string tag, bool backflush = false, decimal stockA = 100, decimal stockB = 100)
    {
        var s = new S { Tag = tag, OrderNo = "T-" + tag };
        await With(async (sp, db) =>
        {
            s.WhId = await db.Warehouses.Select(w => w.Id).FirstAsync();
            s.SupplierId = (await db.Partners.FirstAsync(p => p.IsVendor)).Id; s.CustomerId = (await db.Partners.FirstAsync(p => p.IsCustomer)).Id;
            s.Rm = new Item { Code = "RM" + tag, Name = "NVL " + tag, Type = ItemType.Material, TrackMode = TrackMode.Lot };
            s.Fg = new Item { Code = "FG" + tag, Name = "TP " + tag, Type = ItemType.FinishedGood, TrackMode = TrackMode.Lot };
            db.Items.AddRange(s.Rm, s.Fg);
            s.Shop = new WorkCenter { Code = "S" + tag, Name = "Xuong " + tag, Kind = ResourceKind.Workshop };
            db.WorkCenters.Add(s.Shop); await db.SaveChangesAsync();
            s.Line = new WorkCenter { Code = "L" + tag, Name = "Chuyen " + tag, Kind = ResourceKind.Line, ParentId = s.Shop.Id, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 20 };
            s.Line2 = new WorkCenter { Code = "M" + tag, Name = "Chuyen 2 " + tag, Kind = ResourceKind.Line, ParentId = s.Shop.Id, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 20 };
            db.WorkCenters.AddRange(s.Line, s.Line2);
            var b = new Bom { Code = "B-" + s.Fg.Code, FinishedItemId = s.Fg.Id }; db.Boms.Add(b); await db.SaveChangesAsync(); s.BomId = b.Id;
            var inv = sp.GetRequiredService<InventoryService>();
            foreach (var (lot, q) in new[] { ("A" + tag, stockA), ("B" + tag, stockB) })
                if (q > 0) await inv.CreateAndPostAsync(InvDocType.Receipt, DateTime.Today, s.WhId, DocOrigin.Purchase, "PO-" + tag, 0, s.SupplierId, "Nhập NVL " + lot, new[] { (s.Rm.Id, q, 1000m) }, null, new Dictionary<int, (string? Lot, DateTime? Expiry)> { [s.Rm.Id] = (lot, null) });
            var po = new ProductionOrder { Number = s.OrderNo, ItemId = s.Fg.Id, BomId = s.BomId, Quantity = 100, Status = ProductionStatus.Released, StartDate = DateTime.Today, DueDate = DateTime.Today.AddDays(5), MaterialWarehouseId = s.WhId, FinishedWarehouseId = s.WhId, AutoBackflush = backflush };
            po.Operations.Add(new ProductionOperation { Seq = 1, Name = "Cat " + tag, WorkCenterId = s.Line.Id, PlannedMinutes = 100 });
            po.Operations.Add(new ProductionOperation { Seq = 2, Name = "Lap " + tag, WorkCenterId = s.Line2.Id, PlannedMinutes = 100 });
            po.Lines.Add(new ProductionOrderLine { ItemId = s.Rm.Id, RequiredQty = 200 });
            db.ProductionOrders.Add(po); await db.SaveChangesAsync(); s.OrderId = po.Id;
            return 0;
        });
        return s;
    }

    private Task<DispatchPlan> DispatchAsync(S s, decimal batch = 50) => With(async (sp, db) =>
    {
        var po = await db.ProductionOrders.Include(p => p.Operations).Include(p => p.Lines).Include(p => p.Outputs).FirstAsync(p => p.Id == s.OrderId);
        return await sp.GetRequiredService<DispatchService>().DispatchAsync(po, new DispatchOptions(batch, false));
    });

    private Task<List<WorkJob>> JobsAsync(S s) => _f.WithDbAsync(db => db.WorkJobs.Include(j => j.Operation).Where(j => j.ProductionOrderId == s.OrderId).OrderBy(j => j.Operation!.Seq).ThenBy(j => j.BatchNo).ToListAsync());

    private Task ReportAsync(int jobId, decimal good, decimal scrap = 0, int? reasonId = null, string? uid = null) =>
        With(async (sp, _) => { var d = sp.GetRequiredService<DispatchService>(); await d.ReportAsync(jobId, good, scrap, 10, 1, false, null, uid, "Điều độ", reasonId); return 0; });

    private Task StartAsync(int jobId) => With(async (sp, _) => { await sp.GetRequiredService<DispatchService>().StartAsync(jobId); return 0; });
    private Task FinishAsync(int jobId) => With(async (sp, _) => { await sp.GetRequiredService<DispatchService>().ReportAsync(jobId, 0, 0, 0, 1, true, null); return 0; });

    // ------------------------------------------------------------------ mã lô theo quy tắc
    [Fact]
    public async Task Dispatch_GeneratesLotsByRule_SharedAcrossOperations_AndSequencesPerPrefix()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T1");
        await DispatchAsync(s);
        var jobs = await JobsAsync(s);
        var day = jobs[0].PlannedDate.ToString("yyMMdd");
        var lots = jobs.Select(j => j.LotNo).Distinct().OrderBy(x => x).ToList();
        Assert.Equal(new[] { $"ST1-MT1-{day}-001", $"ST1-MT1-{day}-002" }, lots);
        foreach (var batch in jobs.GroupBy(j => j.BatchNo)) Assert.Single(batch.Select(j => j.LotNo).Distinct());      // hai công đoạn của một mẻ dùng chung số lô
        // lệnh khác cùng chuyền, cùng ngày: số thứ tự tiếp nối
        var o2 = await With(async (sp, db) =>
        {
            var po = new ProductionOrder { Number = "T-T1B", ItemId = s.Fg.Id, BomId = s.BomId, Quantity = 10, Status = ProductionStatus.Released, StartDate = DateTime.Today, DueDate = DateTime.Today.AddDays(5), MaterialWarehouseId = s.WhId, FinishedWarehouseId = s.WhId };
            po.Operations.Add(new ProductionOperation { Seq = 1, Name = "Cat", WorkCenterId = s.Line2.Id, PlannedMinutes = 20 });
            db.ProductionOrders.Add(po); await db.SaveChangesAsync();
            var plan = await sp.GetRequiredService<DispatchService>().DispatchAsync(await db.ProductionOrders.Include(p => p.Operations).Include(p => p.Lines).Include(p => p.Outputs).FirstAsync(p => p.Id == po.Id), new DispatchOptions(0, false));
            return plan.Jobs.Single().LotNo;
        });
        Assert.Equal($"ST1-MT1-{day}-003", o2);
        // thu hồi rồi phát lại: mẻ mới nhận số mới, không dùng lại số cũ
        await With(async (sp, _) => await sp.GetRequiredService<DispatchService>().RecallAsync(s.OrderId));
        var again = await DispatchAsync(s);
        Assert.DoesNotContain(again.Jobs, j => lots.Contains(j.LotNo!));
    }

    [Fact]
    public async Task LotCodeService_SavesRule_AndRejectsInvalidPattern()
    {
        if (!_f.Enabled) return;
        var c = new CodeContext("XSX", "LR", "PO", "I", new DateTime(2031, 3, 5));
        try
        {
            await With(async (sp, _) => { await sp.GetRequiredService<LotCodeService>().SaveRuleAsync(LotCodeKind.Pallet, "PAL-{DATE:yyyyMM}-{SEQ:00}"); return 0; });
            Assert.Equal("PAL-203103-01", await With((sp, _) => sp.GetRequiredService<LotCodeService>().NextAsync(LotCodeKind.Pallet, c)));
            Assert.Equal("PAL-203103-02", await With((sp, _) => sp.GetRequiredService<LotCodeService>().NextAsync(LotCodeKind.Pallet, c)));
            Assert.Equal("PAL-203104-01", await With((sp, _) => sp.GetRequiredService<LotCodeService>().NextAsync(LotCodeKind.Pallet, new CodeContext("XSX", "LR", "PO", "I", new DateTime(2031, 4, 1)))));   // sang tháng mới đếm lại
            await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<LotCodeService>().SaveRuleAsync(LotCodeKind.Pallet, "PAL-{WS}"); return 0; }));
            Assert.Equal("PAL-{DATE:yyyyMM}-{SEQ:00}", await With((sp, _) => sp.GetRequiredService<LotCodeService>().PatternAsync(LotCodeKind.Pallet)));
        }
        finally { await With(async (sp, _) => { await sp.GetRequiredService<LotCodeService>().SaveRuleAsync(LotCodeKind.Pallet, LotCodeService.DefaultPallet); return 0; }); }
    }

    // ------------------------------------------------------------------ backflush, liên kết lô, truy xuất
    [Fact]
    public async Task Backflush_IssuesMaterialOnFinalOperation_LinksLots_AndCompletesPerLot()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T2", backflush: true);
        await DispatchAsync(s);
        var jobs = await JobsAsync(s);
        var op1 = jobs.Where(j => j.Operation!.Seq == 1).ToList(); var op2 = jobs.Where(j => j.Operation!.Seq == 2).ToList();
        var reason = (await _f.WithDbAsync(db => db.ScrapReasons.FirstAsync(r => r.Code == "MAY-LOI"))).Id;
        // công đoạn đầu không trừ NVL
        await StartAsync(op1[0].Id); await ReportAsync(op1[0].Id, 50, 0); await FinishAsync(op1[0].Id);
        Assert.Equal(0m, (await _f.WithDbAsync(db => db.ProductionOrderLines.FirstAsync(l => l.ProductionOrderId == s.OrderId))).IssuedQty);
        // công đoạn cuối: 48 đạt + 2 lỗi → trừ 100 NVL (2 / sản phẩm), lấy từ lô A (nhập trước)
        await StartAsync(op2[0].Id); await ReportAsync(op2[0].Id, 48, 2, reason, "bf-1"); await FinishAsync(op2[0].Id);
        var line = await _f.WithDbAsync(db => db.ProductionOrderLines.FirstAsync(l => l.ProductionOrderId == s.OrderId));
        Assert.Equal(100m, line.IssuedQty); Assert.True(line.Cost > 0);
        var links = await _f.WithDbAsync(db => db.LotLinks.Where(l => l.ProductionOrderId == s.OrderId).ToListAsync());
        var l1 = Assert.Single(links); Assert.Equal("A" + s.Tag, l1.RmLotNo); Assert.Equal(100m, l1.Qty); Assert.Equal(op2[0].LotNo, l1.FgLotNo); Assert.Equal("Backflush", l1.Source); Assert.Equal(op2[0].Id, l1.WorkJobId);
        Assert.Equal(100m, (await _f.WithDbAsync(db => db.StockLevels.FirstAsync(x => x.ItemId == s.Rm.Id && x.WarehouseId == s.WhId))).Quantity);   // 200 - 100
        // mẻ thứ hai
        await StartAsync(op1[1].Id); await ReportAsync(op1[1].Id, 50); await FinishAsync(op1[1].Id);
        await StartAsync(op2[1].Id); await ReportAsync(op2[1].Id, 50); await FinishAsync(op2[1].Id);
        var b = await _f.WithDbAsync(db => db.LotLinks.FirstAsync(l => l.WorkJobId == op2[1].Id));
        Assert.Equal("B" + s.Tag, b.RmLotNo);                                                    // lô A đã hết nên sang lô B
        // hoàn thành: nhập kho thành phẩm riêng từng lô
        await With(async (sp, db) =>
        {
            var po = await db.ProductionOrders.Include(p => p.Lines).Include(p => p.Operations).Include(p => p.Outputs).FirstAsync(p => p.Id == s.OrderId);
            await sp.GetRequiredService<ProductionService>().CompleteAsync(po, DateTime.Today, 98, 100000, 50000);
            return 0;
        });
        var fgLots = await _f.WithDbAsync(db => db.StockLots.Where(x => x.ItemId == s.Fg.Id).OrderBy(x => x.LotNo).ToListAsync());
        Assert.Equal(2, fgLots.Count); Assert.Equal(new[] { op2[0].LotNo, op2[1].LotNo }.OrderBy(x => x), fgLots.Select(x => x.LotNo)); Assert.Equal(98m, fgLots.Sum(x => x.Quantity));
        Assert.Equal(48m, fgLots.First(x => x.LotNo == op2[0].LotNo).Quantity); Assert.Equal(50m, fgLots.First(x => x.LotNo == op2[1].LotNo).Quantity);
        var po2 = await _f.WithDbAsync(db => db.ProductionOrders.FirstAsync(p => p.Id == s.OrderId));
        var received = await _f.WithDbAsync(async db => await db.InventoryDocLines.Where(l => l.InventoryDoc!.Origin == DocOrigin.Production && l.InventoryDoc.OriginId == s.OrderId && l.InventoryDoc.Type == InvDocType.Receipt).SumAsync(l => l.Amount));
        Assert.Equal(po2.TotalCost, received);                                                    // TK 154 về 0 dù tách nhiều phiếu nhập
    }

    [Fact]
    public async Task Backflush_ShortStock_IssuesWhatExists_NotifiesAndKeepsOutput()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T3", backflush: true, stockA: 30, stockB: 0);
        await DispatchAsync(s, 0);
        var jobs = await JobsAsync(s); var last = jobs.Last(j => j.Operation!.Seq == 2);
        var before = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains("Backflush")));
        await StartAsync(last.Id); await ReportAsync(last.Id, 40);                                  // cần 80, kho chỉ có 30
        Assert.Equal(30m, (await _f.WithDbAsync(db => db.ProductionOrderLines.FirstAsync(l => l.ProductionOrderId == s.OrderId))).IssuedQty);
        Assert.Equal(40m, (await _f.WithDbAsync(db => db.WorkJobs.FindAsync(last.Id).AsTask()))!.GoodQty);   // sản lượng vẫn được ghi
        Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains("Backflush"))) > before);
    }

    [Fact]
    public async Task Backflush_Off_DoesNotIssue_AndCompleteStillRequiresFullIssue()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T4");
        await DispatchAsync(s, 0);
        var last = (await JobsAsync(s)).Last(j => j.Operation!.Seq == 2);
        await StartAsync(last.Id); await ReportAsync(last.Id, 100);
        Assert.Equal(0m, (await _f.WithDbAsync(db => db.ProductionOrderLines.FirstAsync(l => l.ProductionOrderId == s.OrderId))).IssuedQty);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, db) =>
        {
            var po = await db.ProductionOrders.Include(p => p.Lines).Include(p => p.Operations).Include(p => p.Outputs).FirstAsync(p => p.Id == s.OrderId);
            await sp.GetRequiredService<ProductionService>().CompleteAsync(po, DateTime.Today, 100, 0, 0); return 0;
        }));
        Assert.Contains("Chưa xuất đủ", ex.Message);
    }

    [Fact]
    public async Task Trace_Backward_Forward_AndCustomers()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T5", backflush: true);
        await DispatchAsync(s);
        var jobs = await JobsAsync(s); var op2 = jobs.Where(j => j.Operation!.Seq == 2).ToList(); var lot1 = op2[0].LotNo!; var lot2 = op2[1].LotNo!;
        foreach (var j in op2) { await StartAsync(j.Id); await ReportAsync(j.Id, 50); await FinishAsync(j.Id); }
        await With(async (sp, db) =>
        {
            var po = await db.ProductionOrders.Include(p => p.Lines).Include(p => p.Operations).Include(p => p.Outputs).FirstAsync(p => p.Id == s.OrderId);
            await sp.GetRequiredService<ProductionService>().CompleteAsync(po, DateTime.Today, 100, 0, 0);
            // bán 10 sản phẩm của lô 1 cho khách
            await sp.GetRequiredService<InventoryService>().CreateAndPostAsync(InvDocType.Issue, DateTime.Today, s.WhId, DocOrigin.Sales, "SO-T5", 0, s.CustomerId, "Bán T5", new[] { (s.Fg.Id, 10m, 0m) }, null, new Dictionary<int, (string? Lot, DateTime? Expiry)> { [s.Fg.Id] = (lot1, null) });
            return 0;
        });
        var cust = (await _f.WithDbAsync(db => db.Partners.FindAsync(s.CustomerId).AsTask()))!.Name;
        var back = await With((sp, _) => sp.GetRequiredService<TraceService>().TraceAsync(lot1));
        var batch = Assert.Single(back.Batches); Assert.Equal(s.OrderNo, batch.OrderNo); Assert.Equal(50m, batch.Produced);
        var rm = Assert.Single(back.Materials); Assert.Equal("A" + s.Tag, rm.LotNo); Assert.Equal(100m, rm.Qty); Assert.StartsWith("Theo mẻ", rm.Source);
        Assert.Equal((await _f.WithDbAsync(db => db.Partners.FindAsync(s.SupplierId).AsTask()))!.Name, rm.Supplier);   // nhà cung cấp của lô NVL
        var sold = Assert.Single(batch.Customers); Assert.Equal(cust, sold.Partner); Assert.Equal(10m, sold.Qty); Assert.Equal("SO-T5", (await _f.WithDbAsync(db => db.InventoryDocs.FirstAsync(d => d.Number == sold.Doc))).OriginRef);
        var back2 = await With((sp, _) => sp.GetRequiredService<TraceService>().TraceAsync(lot2));
        Assert.Equal("B" + s.Tag, Assert.Single(back2.Materials).LotNo); Assert.Empty(back2.Batches[0].Customers);
        // truy xuôi từ lô NVL A → chỉ lô thành phẩm 1, kèm khách hàng
        var fwd = await With((sp, _) => sp.GetRequiredService<TraceService>().TraceAsync("A" + s.Tag));
        var f1 = Assert.Single(fwd.Forward); Assert.Equal(lot1, f1.LotNo); Assert.Equal(cust, Assert.Single(f1.Customers).Partner); Assert.Empty(fwd.Batches);
        Assert.False((await With((sp, _) => sp.GetRequiredService<TraceService>().TraceAsync("KHONG-CO-LO"))).Found);
    }

    [Fact]
    public async Task Scan_RmLot_LinksToRunningBatch_AndRejectsForeignMaterial()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T6");
        await DispatchAsync(s, 0);
        var job = (await JobsAsync(s)).First(j => j.Operation!.Seq == 1);
        await StartAsync(job.Id);
        async Task<ScanOutcome> Scan(string code, decimal q, string? uid) => await With((sp, _) => sp.GetRequiredService<ShopFloorService>().ScanAsync(code, s.Line.Id, q, uid));
        var ok = await Scan("A" + s.Tag, 20, "rm-1"); Assert.True(ok.Ok); Assert.Equal("Lô NVL", ok.Kind);
        await Scan("A" + s.Tag, 20, "rm-1");                                                       // gửi lại cùng mã giao dịch
        await Scan("B" + s.Tag, 5, "rm-2");
        var links = await _f.WithDbAsync(db => db.LotLinks.Where(l => l.ProductionOrderId == s.OrderId).OrderBy(l => l.Id).ToListAsync());
        Assert.Equal(2, links.Count); Assert.Equal(20m, links[0].Qty); Assert.Equal(job.LotNo, links[0].FgLotNo); Assert.Equal("Quét lô", links[0].Source); Assert.Equal(job.Id, links[0].WorkJobId);
        // lô của vật tư không thuộc định mức
        var other = await _f.WithDbAsync(async db => { var i = new Item { Code = "XX" + s.Tag, Name = "Vật tư lạ", Type = ItemType.Material, TrackMode = TrackMode.Lot }; db.Items.Add(i); await db.SaveChangesAsync(); return i; });
        await With(async (sp, _) => { await sp.GetRequiredService<InventoryService>().CreateAndPostAsync(InvDocType.Receipt, DateTime.Today, s.WhId, DocOrigin.Purchase, "PO-X", 0, s.SupplierId, "x", new[] { (other.Id, 5m, 100m) }, null, new Dictionary<int, (string? Lot, DateTime? Expiry)> { [other.Id] = ("LOT-LA-" + s.Tag, null) }); return 0; });
        var bad = await Scan("LOT-LA-" + s.Tag, 1, null); Assert.False(bad.Ok); Assert.Contains("Sai vật tư", bad.Message);
        // truy ngược thấy lô NVL đã quét gắn với mẻ
        var t = await With((sp, _) => sp.GetRequiredService<TraceService>().TraceAsync(job.LotNo!));
        Assert.Contains(t.Materials, m => m.LotNo == "A" + s.Tag && m.Source.StartsWith("Theo mẻ (Quét lô"));
    }

    // ------------------------------------------------------------------ yêu cầu & cấp phát NVL
    private async Task<HttpResponseMessage> PostFormAsync(HttpClient c, string formPage, string url, IEnumerable<KeyValuePair<string, string>> data)
    {
        var tok = ErpFixture.Token(await c.GetStringAsync(formPage));
        return await c.PostAsync(url, new FormUrlEncodedContent(data.Append(new("__RequestVerificationToken", tok))));
    }

    [Fact]
    public async Task MaterialRequest_FullFlow_WithSegregationOfDuties_AndDiscrepancy()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T7");
        var sx = await _f.LoginAsync("sanxuat"); var adm = await _f.LoginAsync("admin"); var kho = await _f.LoginAsync("thukho");
        var r = await PostFormAsync(sx, "/Material/Create", "/Material/Save", new[] { new KeyValuePair<string, string>("orderId", s.OrderId.ToString()), new("kind", "Issue"), new("priority", "3"), new("itemId", s.Rm.Id.ToString()), new("qty", "60"), new("lotNo", "") });
        Assert.True(r.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found, r.StatusCode.ToString());
        var req = await _f.WithDbAsync(db => db.MaterialRequests.Include(x => x.Lines).FirstAsync(x => x.ProductionOrderId == s.OrderId));
        Assert.Equal(MaterialRequestStatus.Pending, req.Status); Assert.Equal(MaterialRequestKind.Issue, req.Kind); Assert.StartsWith("YC", req.Number); Assert.Equal(60m, req.Lines.Single().Qty);
        var detail = $"/Material/Details/{req.Id}";
        // người lập không tự duyệt; kho không duyệt thay
        await PostFormAsync(sx, detail, $"/Material/Approve/{req.Id}", Array.Empty<KeyValuePair<string, string>>());
        Assert.Equal(MaterialRequestStatus.Pending, (await _f.WithDbAsync(db => db.MaterialRequests.FindAsync(req.Id).AsTask()))!.Status);
        Assert.Equal(MaterialRequestStatus.Pending, (await _f.WithDbAsync(db => db.MaterialRequests.FindAsync(req.Id).AsTask()))!.Status);
        // chưa duyệt thì kho chưa xuất được
        await PostFormAsync(kho, detail, $"/Material/Issue/{req.Id}", new[] { new KeyValuePair<string, string>("lineId", req.Lines.Single().Id.ToString()), new("qty", "60") });
        Assert.Equal(MaterialRequestStatus.Pending, (await _f.WithDbAsync(db => db.MaterialRequests.FindAsync(req.Id).AsTask()))!.Status);
        await PostFormAsync(adm, detail, $"/Material/Approve/{req.Id}", Array.Empty<KeyValuePair<string, string>>());
        var ap = await _f.WithDbAsync(db => db.MaterialRequests.FindAsync(req.Id).AsTask()); Assert.Equal(MaterialRequestStatus.Approved, ap!.Status); Assert.NotNull(ap.ApprovedAt);
        // kho xuất 50 / 60
        await PostFormAsync(kho, detail, $"/Material/Issue/{req.Id}", new[] { new KeyValuePair<string, string>("lineId", req.Lines.Single().Id.ToString()), new("qty", "50") });
        var iss = await _f.WithDbAsync(db => db.MaterialRequests.Include(x => x.Lines).FirstAsync(x => x.Id == req.Id));
        Assert.Equal(MaterialRequestStatus.Issued, iss.Status); Assert.Equal(50m, iss.Lines.Single().IssuedQty); Assert.NotNull(iss.InventoryDocId);
        var (line, level, po) = await _f.WithDbAsync(async db => (await db.ProductionOrderLines.FirstAsync(l => l.ProductionOrderId == s.OrderId), await db.StockLevels.FirstAsync(x => x.ItemId == s.Rm.Id && x.WarehouseId == s.WhId), await db.ProductionOrders.FindAsync(s.OrderId)));
        Assert.Equal(50m, line.IssuedQty); Assert.Equal(150m, level.Quantity); Assert.Equal(ProductionStatus.InProgress, po!.Status); Assert.True(po.MaterialCost > 0);
        // xưởng nhận thiếu 5
        await PostFormAsync(sx, detail, $"/Material/Receive/{req.Id}", new[] { new KeyValuePair<string, string>("lineId", iss.Lines.Single().Id.ToString()), new("qty", "45") });
        var rc = await _f.WithDbAsync(db => db.MaterialRequests.Include(x => x.Lines).FirstAsync(x => x.Id == req.Id));
        Assert.Equal(MaterialRequestStatus.Received, rc.Status); Assert.Equal(45m, rc.Lines.Single().ReceivedQty); Assert.Contains("Chênh lệch", rc.Note);
        // trả NVL thừa 10: kho nhận → tăng tồn, giảm số đã xuất
        await PostFormAsync(sx, "/Material/Create", "/Material/Save", new[] { new KeyValuePair<string, string>("orderId", s.OrderId.ToString()), new("kind", "Return"), new("priority", "2"), new("itemId", s.Rm.Id.ToString()), new("qty", "10"), new("lotNo", "") });
        var ret = await _f.WithDbAsync(db => db.MaterialRequests.FirstAsync(x => x.ProductionOrderId == s.OrderId && x.Kind == MaterialRequestKind.Return));
        Assert.StartsWith("TR", ret.Number); Assert.Equal(MaterialRequestStatus.Pending, ret.Status);
        await PostFormAsync(kho, $"/Material/Details/{ret.Id}", $"/Material/AcceptReturn/{ret.Id}", Array.Empty<KeyValuePair<string, string>>());
        Assert.Equal(MaterialRequestStatus.Received, (await _f.WithDbAsync(db => db.MaterialRequests.FindAsync(ret.Id).AsTask()))!.Status);
        Assert.Equal(40m, (await _f.WithDbAsync(db => db.ProductionOrderLines.FirstAsync(l => l.ProductionOrderId == s.OrderId))).IssuedQty);
        Assert.Equal(160m, (await _f.WithDbAsync(db => db.StockLevels.FirstAsync(x => x.ItemId == s.Rm.Id && x.WarehouseId == s.WhId))).Quantity);
        // lô NVL đã xuất cho lệnh được truy xuôi theo lệnh (chưa gắn mẻ)
        var t = await With((sp, _) => sp.GetRequiredService<TraceService>().TraceAsync("A" + s.Tag));
        Assert.Contains(t.Origin, o => o.UsedFor == s.OrderNo);
    }

    [Fact]
    public async Task MaterialRequest_Validation()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T8");
        async Task<MaterialRequest> Create(MaterialRequestKind k, decimal q, int? item = null) => await With((sp, _) => sp.GetRequiredService<MaterialFlowService>().CreateAsync(k, s.OrderId, null, null, OrderPriority.Normal, null, new[] { new RequestLineInput(item ?? s.Rm.Id, q, null) }));
        await Assert.ThrowsAsync<BusinessException>(() => Create(MaterialRequestKind.Issue, 0));                        // không có số lượng
        await Assert.ThrowsAsync<BusinessException>(() => Create(MaterialRequestKind.Issue, 5, s.Fg.Id));              // vật tư ngoài định mức
        await Assert.ThrowsAsync<BusinessException>(() => Create(MaterialRequestKind.Return, 5));                      // chưa xuất nên chưa có gì để trả
        var r = await Create(MaterialRequestKind.Issue, 5);
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<MaterialFlowService>().IssueAsync(r.Id); return 0; }));   // chưa duyệt
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<MaterialFlowService>().RejectAsync(r.Id, " "); return 0; }));
        await With(async (sp, _) => { var f = sp.GetRequiredService<MaterialFlowService>(); await f.ApproveAsync(r.Id); await f.RejectAsync(r.Id, "đủ hàng"); return 0; });
        var rj = await _f.WithDbAsync(db => db.MaterialRequests.FindAsync(r.Id).AsTask()); Assert.Equal(MaterialRequestStatus.Rejected, rj!.Status); Assert.Equal("đủ hàng", rj.RejectReason);
        // kho không đủ tồn → không xuất, không tạo phiếu kho
        var big = await Create(MaterialRequestKind.Issue, 9999);
        await With(async (sp, _) => { await sp.GetRequiredService<MaterialFlowService>().ApproveAsync(big.Id); return 0; });
        var ex = await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<MaterialFlowService>().IssueAsync(big.Id); return 0; }));
        Assert.Contains("chỉ còn", ex.Message);
        Assert.Equal(0m, (await _f.WithDbAsync(db => db.ProductionOrderLines.FirstAsync(l => l.ProductionOrderId == s.OrderId))).IssuedQty);
    }

    // ------------------------------------------------------------------ hao hụt, phế phẩm, pallet, tem
    [Fact]
    public async Task Waste_Report_VarianceAndScrapByReasonAndOperation()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("T9", backflush: true);
        await DispatchAsync(s, 0);
        var jobs = await JobsAsync(s); var last = jobs.Last(j => j.Operation!.Seq == 2); var first = jobs.First(j => j.Operation!.Seq == 1);
        var reason = (await _f.WithDbAsync(db => db.ScrapReasons.FirstAsync(r => r.Code == "NVL-LOI")));
        await StartAsync(first.Id); await ReportAsync(first.Id, 95, 5, reason.Id); await FinishAsync(first.Id);
        await StartAsync(last.Id); await ReportAsync(last.Id, 95, 5, null); await FinishAsync(last.Id);
        await With(async (sp, db) => { var po = await db.ProductionOrders.Include(p => p.Lines).Include(p => p.Operations).Include(p => p.Outputs).FirstAsync(p => p.Id == s.OrderId); await sp.GetRequiredService<ProductionService>().CompleteAsync(po, DateTime.Today, 95, 0, 0); return 0; });
        var rep = await With((sp, _) => sp.GetRequiredService<WasteService>().ReportAsync(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1)));
        var m = Assert.Single(rep.Materials, x => x.Order.Id == s.OrderId);
        Assert.Equal(190m, m.Norm); Assert.Equal(200m, m.Net); Assert.Equal(10m, m.Variance); Assert.Equal(5.3m, m.VariancePct); Assert.True(m.Over);       // 5,3% > ngưỡng 5%
        Assert.False((await With((sp, _) => sp.GetRequiredService<WasteService>().ReportAsync(DateTime.Today, DateTime.Today, 10))).Materials.First(x => x.Order.Id == s.OrderId).Over);
        Assert.Contains(rep.ByReason, r => r.Name == reason.Name && r.Scrap >= 5);
        Assert.Contains(rep.ByReason, r => r.Name.Contains("chưa ghi nguyên nhân") && r.Scrap >= 5);
        var cat = rep.ByOperation.First(r => r.Name == "Cat T9"); Assert.Equal(5m, cat.Scrap); Assert.Equal(0.05m, cat.Rate);
    }

    [Fact]
    public async Task Pallets_AreCodedByRule_LimitedToGoodQuantity_AndLabelsRender()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("TA");
        await DispatchAsync(s, 0);
        var last = (await JobsAsync(s)).Last(j => j.Operation!.Seq == 2);
        await StartAsync(last.Id); await ReportAsync(last.Id, 50);
        var p1 = await With((sp, _) => sp.GetRequiredService<PalletService>().CreateAsync(last.Id, 30, "đợt 1"));
        var day = DateTime.Today.ToString("yyMMdd");
        Assert.Equal($"PL-S{s.Tag}-{day}-0001", p1.Code);
        var item = await _f.WithDbAsync(db => db.PalletItems.FirstAsync(i => i.PalletId == p1.Id));
        Assert.Equal(last.LotNo, item.LotNo); Assert.Equal(30m, item.Quantity); Assert.Equal(s.Fg.Id, item.ItemId);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<PalletService>().CreateAsync(last.Id, 30, null)));
        Assert.Contains("Vượt số lượng đạt", ex.Message);
        var p2 = await With((sp, _) => sp.GetRequiredService<PalletService>().CreateAsync(last.Id, 20, null)); Assert.EndsWith("-0002", p2.Code);
        var c = await _f.LoginAsync("sanxuat");
        var lab = WebUtility.HtmlDecode(await c.GetStringAsync($"/Trace/JobLabel/{last.Id}?copies=2&perPack=10")); Assert.Contains(last.LotNo!, lab); Assert.Contains("<svg", lab); Assert.Contains("/bao", lab);
        var pl = WebUtility.HtmlDecode(await c.GetStringAsync($"/Trace/PalletLabel/{p1.Id}")); Assert.Contains(p1.Code, pl); Assert.Contains(last.LotNo!, pl);
    }

    [Fact]
    public async Task Shop_ScrapReason_IsRecordedOnOutput_ThroughOfflineSync()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("TB");
        await DispatchAsync(s, 0);
        var job = (await JobsAsync(s)).First(j => j.Operation!.Seq == 1);
        var rid = (await _f.WithDbAsync(db => db.ScrapReasons.FirstAsync(r => r.Code == "TT-SAI"))).Id;
        var res = await With((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[]
        {
            new ShopAction("sr-1", "start", job.Id, s.Line.Id, 0, 0, 0, 1, false, null, null, 0, null, 0, DateTime.Now.AddMinutes(-5), null),
            new ShopAction("sr-2", "report", job.Id, s.Line.Id, 7, 3, 20, 1, false, null, null, 0, null, 0, DateTime.Now, null, rid)
        }));
        Assert.All(res, x => Assert.True(x.Ok, x.Message));
        var o = await _f.WithDbAsync(db => db.ProductionOutputs.FirstAsync(x => x.ProductionOrderId == s.OrderId));
        Assert.Equal(rid, o.ScrapReasonId); Assert.Equal(3m, o.ScrapQty);
        var good = await With((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[] { new ShopAction("sr-3", "report", job.Id, s.Line.Id, 5, 0, 5, 1, false, null, null, 0, null, 0, DateTime.Now, null, rid) }));
        Assert.Null((await _f.WithDbAsync(db => db.ProductionOutputs.Where(x => x.ProductionOrderId == s.OrderId && x.ClientRef == "sr-3").FirstAsync())).ScrapReasonId);   // không có lỗi thì không gắn nguyên nhân
        var st = await With((sp, _) => sp.GetRequiredService<ShopFloorService>().StateAsync(s.Line.Id));
        Assert.Contains(st.ScrapReasons, r => r.Code == "TT-SAI");
    }

    // ------------------------------------------------------------------ trang
    [Fact]
    public async Task Pages_Render_AndCodeRuleEditing()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("TC");
        await DispatchAsync(s);
        var c = await _f.LoginAsync("sanxuat");
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/"));
        var lot = (await JobsAsync(s))[0].LotNo!;
        foreach (var url in new[] { "/Material", "/Material?status=1&kind=1", $"/Material/Create?orderId={s.OrderId}", $"/Material/Create?orderId={s.OrderId}&kind=Return", "/Material/Waste", "/Material/ScrapReasons", "/Trace", $"/Trace?lot={lot}", "/Trace/SemiFinished", "/Trace/SemiFinished?all=true", "/Trace/Lots", "/Trace/Codes", $"/Production/Details/{s.OrderId}" })
        {
            var r = await c.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        var det = await c.GetStringAsync($"/Production/Details/{s.OrderId}");
        Assert.Contains("Tự trừ NVL", det); Assert.Contains("Yêu cầu NVL", det);
        // đổi quy tắc qua giao diện; quy tắc sai bị từ chối
        var bad = await _f.PostAsync(c, "/Trace/Codes", "/Trace/SaveCode", ("kind", "Lot"), ("pattern", "KHONG-CO-SEQ"));
        Assert.True(bad.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found);
        Assert.Equal(LotCodeService.DefaultLot, await With((sp, _) => sp.GetRequiredService<LotCodeService>().PatternAsync(LotCodeKind.Lot)));
        // bật tự trừ NVL
        await _f.PostAsync(c, $"/Production/Details/{s.OrderId}", "/Material/Backflush", ("orderId", s.OrderId.ToString()), ("on", "true"), ("returnUrl", $"/Production/Details/{s.OrderId}"));
        Assert.True((await _f.WithDbAsync(db => db.ProductionOrders.FindAsync(s.OrderId).AsTask()))!.AutoBackflush);
        // quyền: nhân viên kinh doanh xem được truy xuất nhưng không tạo phiếu NVL
        var kd = await _f.LoginAsync("kinhdoanh");
        Assert.True((await kd.GetAsync("/Trace")).IsSuccessStatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await kd.GetAsync("/Material")).StatusCode);
    }

    [Fact]
    public async Task Pages_AreTranslatedToEnglish()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("TD");
        await DispatchAsync(s);
        var job = (await JobsAsync(s))[0];
        var req = await With((sp, _) => sp.GetRequiredService<MaterialFlowService>().CreateAsync(MaterialRequestKind.Issue, s.OrderId, null, null, OrderPriority.Normal, null, new[] { new RequestLineInput(s.Rm.Id, 10, null) }));
        var c = await _f.LoginAsync("sanxuat");
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
        var bad = new List<string>();
        try
        {
            foreach (var page in new[] { "/Material", $"/Material/Create?orderId={s.OrderId}", $"/Material/Details/{req.Id}", "/Material/Waste", "/Material/ScrapReasons", "/Trace", $"/Trace?lot={job.LotNo}", "/Trace/SemiFinished", "/Trace/Lots", "/Trace/Codes" })
            {
                var html = WebUtility.HtmlDecode(await c.GetStringAsync(page));
                var text = Regex.Replace(Regex.Replace(html, @"<script[^>]*>.*?</script>|<style[^>]*>.*?</style>", " ", RegexOptions.Singleline), "<[^>]+>", " ");
                foreach (var w in new[] { "vật tư", "yêu cầu", "truy xuất", "nguyên nhân", "phế phẩm", "hao hụt", "cấp phát", "quy tắc", "lô ", "bán thành phẩm", "trạng thái" })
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
