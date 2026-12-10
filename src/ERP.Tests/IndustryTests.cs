using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

/// <summary>Xây dựng, phân phối, thực phẩm &amp; đồ uống</summary>
[Collection("erp")]
public class IndustryTests
{
    private readonly ErpFixture _f;
    public IndustryTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Construction_Acceptance_Retention_Invoice_Release()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<ConstructionService>(); var inv = sp.GetRequiredService<InvoiceService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "XC" + tag, Name = "Chủ đầu tư " + tag, IsCustomer = true };
            var vendor = new Partner { Code = "XV" + tag, Name = "Thầu phụ " + tag, IsVendor = true };
            db.AddRange(cust, vendor); await db.SaveChangesAsync();
            var p = new ServiceProject { Code = "CT" + tag, Name = "Công trình " + tag, CustomerId = cust.Id, Billing = ProjectBilling.Milestone, StartDate = DateTime.Today, VatRate = 10 };
            db.ServiceProjects.Add(p); await db.SaveChangesAsync();

            var b1 = await svc.SaveBoqAsync(new BoqItem { ProjectId = p.Id, Code = "A1", Name = "Bê tông", Unit = "m3", Quantity = 100, UnitPrice = 2_000_000, CostPrice = 1_500_000 });
            var b2 = await svc.SaveBoqAsync(new BoqItem { ProjectId = p.Id, Code = "A2", Name = "Cốt thép", Unit = "tấn", Quantity = 10, UnitPrice = 20_000_000, CostPrice = 17_000_000 });
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveBoqAsync(new BoqItem { ProjectId = p.Id, Code = "A1", Name = "Trùng mã", Quantity = 1 }));

            // Không nghiệm thu vượt khối lượng hợp đồng
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateAcceptanceAsync(p.Id, DateTime.Today, 5, new Dictionary<int, decimal> { [b1.Id] = 101 }, null));
            var a1 = await svc.CreateAcceptanceAsync(p.Id, DateTime.Today, 5, new Dictionary<int, decimal> { [b1.Id] = 40, [b2.Id] = 5 }, "Đợt 1");
            Assert.StartsWith("NT", a1.Number); Assert.Equal(1, a1.PeriodNo);
            Assert.Equal(180_000_000m, a1.Lines.Sum(l => Math.Round(l.Quantity * l.UnitPrice, 0)));
            await Assert.ThrowsAsync<BusinessException>(() => svc.InvoiceAsync(a1.Id, DateTime.Today));   // chưa duyệt
            await svc.ApproveAsync(a1.Id);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateAcceptanceAsync(p.Id, DateTime.Today, 5, new Dictionary<int, decimal> { [b1.Id] = 61 }, null));   // lũy kế 101

            var draft = await svc.InvoiceAsync(a1.Id, DateTime.Today);
            Assert.Equal(180_000_000m, draft.Subtotal);                         // hóa đơn đủ giá trị, giữ lại chỉ theo dõi
            Assert.Equal(9_000_000m, await svc.RetentionHeldAsync(p.Id));
            await Assert.ThrowsAsync<BusinessException>(() => svc.ReleaseRetentionAsync(p.Id, DateTime.Today, 10_000_000, null));   // vượt số đang giữ
            await svc.ReleaseRetentionAsync(p.Id, DateTime.Today, 4_000_000, "Hoàn trả một phần");
            Assert.Equal(5_000_000m, await svc.RetentionHeldAsync(p.Id));

            var prog = (await svc.ProgressAsync(p.Id)).Single();
            Assert.Equal(180_000_000m, prog.Accepted); Assert.Equal(400_000_000m, prog.ContractValue);

            // Xóa hóa đơn nháp: biên bản trở về đã duyệt để lập lại
            var full = await db.Invoices.Include(i => i.Lines).FirstAsync(i => i.Id == draft.Id);
            await inv.DeleteDraftAsync(full);
            Assert.Equal(AcceptanceStatus.Approved, await db.SiteAcceptances.Where(a => a.Id == a1.Id).Select(a => a.Status).SingleAsync());
            await svc.InvoiceAsync(a1.Id, DateTime.Today);

            // Thầu phụ: không xác nhận vượt giá trị, không trả vượt phần phải trả sau khi trừ giữ lại
            var sub = await svc.SaveSubcontractAsync(new Subcontract { ProjectId = p.Id, VendorId = vendor.Id, Scope = "Lắp dựng", Value = 100_000_000, RetentionPct = 10 });
            Assert.StartsWith("TP", sub.Number);
            await Assert.ThrowsAsync<BusinessException>(() => svc.AddSubPaymentAsync(sub.Id, DateTime.Today, "Vượt", 100_000_001));
            await svc.AddSubPaymentAsync(sub.Id, DateTime.Today, "Đợt 1", 60_000_000);
            var pay = await db.SubcontractPayments.SingleAsync(x => x.SubcontractId == sub.Id);
            Assert.Equal(6_000_000m, pay.Retention);
            await Assert.ThrowsAsync<BusinessException>(() => svc.PaySubAsync(pay.Id, DateTime.Today, 54_000_001));
            await svc.PaySubAsync(pay.Id, DateTime.Today, 54_000_000);

            await svc.AddCostAsync(new SiteCost { ProjectId = p.Id, Date = DateTime.Today, Kind = SiteCostKind.Material, Description = "Thép", Amount = 50_000_000 });
            prog = (await svc.ProgressAsync(p.Id)).Single();
            Assert.Equal(110_000_000m, prog.ActualCost);   // 50 triệu chi phí + 60 triệu thầu phụ đã xác nhận
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Distribution_Route_Visit_FreeGoods_Order()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<DistributionService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var c1 = new Partner { Code = "PC" + tag, Name = "Đại lý A " + tag, IsCustomer = true };
            var c2 = new Partner { Code = "PD" + tag, Name = "Đại lý B " + tag, IsCustomer = true };
            var it = new Item { Code = "PH" + tag, Name = "Nước ngọt " + tag, Unit = "Thùng", Type = ItemType.Merchandise, SalePrice = 200_000 };
            db.AddRange(c1, c2, it); await db.SaveChangesAsync();
            var route = await svc.SaveRouteAsync(new SalesRoute { Code = "R" + tag, Name = "Tuyến " + tag });
            await svc.AddRouteCustomerAsync(route.Id, c1.Id, DateTime.Today.DayOfWeek, 1);
            await svc.AddRouteCustomerAsync(route.Id, c2.Id, DateTime.Today.DayOfWeek, 2);
            await Assert.ThrowsAsync<BusinessException>(() => svc.AddRouteCustomerAsync(route.Id, c1.Id, DateTime.Today.DayOfWeek, 3));   // trùng thứ

            Assert.True(await svc.PlanVisitsAsync(DateTime.Today) >= 2);
            Assert.Equal(0, await svc.PlanVisitsAsync(DateTime.Today));   // lập lại không sinh trùng
            var visits = await db.CustomerVisits.Where(v => v.RouteId == route.Id).OrderBy(v => v.Sequence).ToListAsync();
            Assert.Equal(2, visits.Count);

            await svc.SaveFreeGoodsAsync(new FreeGoodsPromo { Code = "K" + tag, Name = "Mua 10 tặng 1", FromDate = DateTime.Today.AddDays(-1), ToDate = DateTime.Today.AddDays(5), ItemId = it.Id, MinQty = 10, FreeItemId = it.Id, FreeQty = 1 });
            var lines = await svc.PriceAsync(new[] { (it.Id, 25m) }, c1.Id, DateTime.Today);
            Assert.Equal(27m, lines.Sum(l => l.Quantity));                       // 25 mua + 2 tặng
            Assert.Equal(2m, lines.Where(l => l.UnitPrice == 0).Sum(l => l.Quantity));   // hàng tặng giá 0
            await Assert.ThrowsAsync<BusinessException>(() => svc.PriceAsync(new[] { (it.Id, -1m) }, c1.Id, DateTime.Today));

            await svc.CheckInAsync(visits[0].Id, 21m, 105m, true);
            var res = await svc.CreateOrderAsync(visits[0].Id, new[] { (it.Id, 10m) }, null, true);
            Assert.StartsWith("DBH", res.Order.Number); Assert.Equal(SoStatus.Draft, res.Order.Status);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateOrderAsync(visits[0].Id, new[] { (it.Id, 1m) }, null, true));   // đã lên đơn

            await Assert.ThrowsAsync<BusinessException>(() => svc.CompleteAsync(visits[1].Id, VisitResult.NoOrder, " ", true));        // bắt buộc lý do
            await svc.CompleteAsync(visits[1].Id, VisitResult.NoOrder, "Còn tồn", true);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CheckInAsync(visits[1].Id, null, null, true));                       // lượt đã kết thúc
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Food_Recall_ColdChain_Yield()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<FoodSafetyService>(); var inv = sp.GetRequiredService<InventoryService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            async Task<int?> Acc(string code) => await db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith(code)).OrderBy(a => a.Code).Select(a => (int?)a.Id).FirstOrDefaultAsync();
            var capital = await Acc("4111") ?? await Acc("711"); Assert.NotNull(capital);
            var wh = new Warehouse { Code = "KL" + tag, Name = "Kho lạnh " + tag, IsActive = true };
            var yogurt = new Item { Code = "YG" + tag, Name = "Sữa chua " + tag, Unit = "Hộp", Type = ItemType.Merchandise, AvgCost = 5_000, TrackMode = TrackMode.Lot };
            var water = new Item { Code = "NC" + tag, Name = "Nước " + tag, Unit = "Chai", Type = ItemType.Merchandise, AvgCost = 3_000, TrackMode = TrackMode.Lot };
            db.AddRange(wh, yogurt, water); await db.SaveChangesAsync();
            var doc = new InventoryDoc { Type = InvDocType.Receipt, Origin = DocOrigin.Manual, Date = DateTime.Today, WarehouseId = wh.Id, CounterAccountId = capital, Reason = "Nhập thử", Number = await inv.NextNumberAsync(InvDocType.Receipt, DateTime.Today) };
            doc.Lines.Add(new InventoryDocLine { ItemId = yogurt.Id, Quantity = 100, UnitCost = 5_000, LotNo = "Y" + tag, ExpiryDate = DateTime.Today.AddDays(20) });
            doc.Lines.Add(new InventoryDocLine { ItemId = water.Id, Quantity = 200, UnitCost = 3_000, LotNo = "W" + tag, ExpiryDate = DateTime.Today.AddDays(200) });
            db.InventoryDocs.Add(doc); await db.SaveChangesAsync(); await inv.PostAsync(doc);

            // Kho lạnh: số đo trong giới hạn không tạo sai lệch, ngoài giới hạn thì giữ lô bị ảnh hưởng
            await svc.SaveItemStorageAsync(new ItemStorage { ItemId = yogurt.Id, MinTemp = 0, MaxTemp = 6 });
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveItemStorageAsync(new ItemStorage { ItemId = yogurt.Id, MinTemp = 8, MaxTemp = 2 }));
            var zone = await svc.SaveZoneAsync(new StorageZone { WarehouseId = wh.Id, Name = "Phòng mát " + tag, MinTemp = 0, MaxTemp = 6, CheckEveryHours = 4, IsActive = true });
            Assert.True((await svc.LogTempAsync(zone.Id, 4m, null)).InRange);
            var bad = await svc.LogTempAsync(zone.Id, 9m, null);
            Assert.False(bad.InRange);
            var affected = await svc.AffectedLotsAsync(bad.Id);
            Assert.Contains(affected, a => a.Lot.LotNo == "Y" + tag); Assert.DoesNotContain(affected, a => a.Lot.LotNo == "W" + tag);   // nước không có yêu cầu nhiệt độ
            Assert.Equal(1, await svc.HoldAffectedAsync(bad.Id));
            await svc.ResolveTempAsync(bad.Id, "Sửa máy lạnh, kiểm tra cảm quan đạt", true);
            Assert.True(await db.TempLogs.Where(t => t.Id == bad.Id).Select(t => t.Resolved).SingleAsync());

            // Thu hồi: giữ lô, đóng vụ phải có kết luận
            var rc = await svc.OpenRecallAsync(water.Id, "W" + tag, "Cặn lạ trong chai", RecallClass.ClassII);
            Assert.StartsWith("TH", rc.Number);
            Assert.Contains(rc.Lines, l => l.Kind == RecallLineKind.OnHand && l.Quantity == 200);
            await Assert.ThrowsAsync<BusinessException>(() => svc.OpenRecallAsync(water.Id, "KHONGCO" + tag, "x", RecallClass.ClassI));   // lô không tồn tại
            await Assert.ThrowsAsync<BusinessException>(() => svc.CloseRecallAsync(rc.Id, false, " "));
            await svc.CloseRecallAsync(rc.Id, false, "Tiêu hủy toàn bộ lô");
            Assert.Equal(RecallStatus.Closed, await db.RecallCases.Where(r => r.Id == rc.Id).Select(r => r.Status).SingleAsync());

            // Hiệu suất: chỉ ghi cho lệnh đang chạy hoặc đã xong, hao hụt = vào - thành phẩm - phụ phẩm
            await Assert.ThrowsAsync<BusinessException>(() => svc.RecordYieldAsync(int.MaxValue, 100, 90, 0, null));
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Pages_DemoData_AndRouteApi()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var url in new[] { "/Construction", "/Construction/Boq", "/Construction/Acceptances", "/Construction/Subcontracts", "/Construction/Costs",
            "/Distribution/Routes", "/Distribution/Visits", "/Distribution/FreeGoods", "/Distribution/Reports",
            "/Food/Recalls", "/Food/ColdChain", "/Food/StorageSpecs", "/Food/Yield" })
        {
            var r = await admin.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        var pid = await db.ServiceProjects.Where(p => p.Code == "CT-DEMO1").Select(p => p.Id).SingleAsync(); Assert.True(await db.BoqItems.AnyAsync(b => b.ProjectId == pid));
        Assert.True((await admin.GetAsync($"/Construction/EditAcceptance?projectId={pid}")).IsSuccessStatusCode);
        Assert.True(await db.SiteAcceptances.AnyAsync(a => a.Status == AcceptanceStatus.Invoiced));
        Assert.True(await db.SalesRoutes.AnyAsync(r => r.Code == "T-DEMO1"));
        Assert.True(await db.StorageZones.AnyAsync()); Assert.True(await db.RecallCases.AnyAsync(r => r.Status == RecallStatus.Open));
        var recall = await db.RecallCases.FirstAsync(r => r.Status == RecallStatus.Open);
        Assert.True((await admin.GetAsync($"/Food/RecallDetails/{recall.Id}")).IsSuccessStatusCode);
        var excursion = await db.TempLogs.Where(t => !t.InRange).OrderByDescending(t => t.Id).FirstAsync();
        Assert.True((await admin.GetAsync($"/Food/Excursion/{excursion.Id}")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Restricted_Roles_AreDenied()
    {
        if (!_f.Enabled) return;
        var wh = await _f.LoginAsync("thukho");
        foreach (var url in new[] { "/Construction", "/Distribution/Routes" })
        {
            var r = await wh.GetAsync(url);
            Assert.True(r.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect && r.Headers.Location?.ToString().Contains("Construction/Index") != true,
                $"{url} -> {(int)r.StatusCode} {r.Headers.Location}");
        }
    }

    [Fact]
    public async Task Route_Api_CheckIn_Quote_Order_And_Permissions()
    {
        if (!_f.Enabled) return;
        var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
        int visitId, itemId;
        using (var scope = _f.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>(); var svc = scope.ServiceProvider.GetRequiredService<DistributionService>();
            var admin = await db.Users.FirstAsync(u => u.Username == "admin");
            var cust = new Partner { Code = "MC" + tag, Name = "Khách tuyến " + tag, IsCustomer = true };
            var it = new Item { Code = "MI" + tag, Name = "Hàng tuyến " + tag, Unit = "Thùng", Type = ItemType.Merchandise, SalePrice = 100_000 };
            db.AddRange(cust, it); await db.SaveChangesAsync();
            var route = await svc.SaveRouteAsync(new SalesRoute { Code = "M" + tag, Name = "Tuyến " + tag, RepUserId = admin.Id });
            await svc.AddRouteCustomerAsync(route.Id, cust.Id, DateTime.Today.DayOfWeek, 1);
            await svc.PlanVisitsAsync(DateTime.Today);
            visitId = await db.CustomerVisits.Where(v => v.RouteId == route.Id).Select(v => v.Id).SingleAsync(); itemId = it.Id;
        }
        var api = _f.NewClient();
        var login = await api.PostAsJsonAsync("/api/mobile/login", new { username = "admin", password = "Abc@123" });
        api.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        var me = await api.GetFromJsonAsync<JsonElement>("/api/mobile/me");
        Assert.True(me.GetProperty("features").GetProperty("distribution").GetBoolean());
        var today = await api.GetFromJsonAsync<JsonElement>("/api/mobile/route");
        Assert.Contains(today.EnumerateArray(), v => v.GetProperty("id").GetInt32() == visitId);

        Assert.True((await api.PostAsJsonAsync($"/api/mobile/route/{visitId}/checkin", new { latitude = 21.02, longitude = 105.85 })).IsSuccessStatusCode);
        var quote = await api.PostAsJsonAsync($"/api/mobile/route/{visitId}/quote", new { lines = new[] { new { itemId, quantity = 3 } } });
        Assert.True(quote.IsSuccessStatusCode, await quote.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsJsonAsync($"/api/mobile/route/{visitId}/result", new { result = VisitResult.NoOrder, note = "" })).StatusCode);   // thiếu lý do
        var order = await api.PostAsJsonAsync($"/api/mobile/route/{visitId}/order", new { lines = new[] { new { itemId, quantity = 3 } } });
        Assert.True(order.IsSuccessStatusCode, await order.Content.ReadAsStringAsync());
        Assert.StartsWith("DBH", (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsJsonAsync($"/api/mobile/route/{visitId}/order", new { lines = new[] { new { itemId, quantity = 1 } } })).StatusCode);   // không lên đơn hai lần

        var wh = _f.NewClient();
        var l2 = await wh.PostAsJsonAsync("/api/mobile/login", new { username = "thukho", password = "Abc@123" });
        wh.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", (await l2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await wh.GetAsync("/api/mobile/route")).StatusCode);
    }
}
