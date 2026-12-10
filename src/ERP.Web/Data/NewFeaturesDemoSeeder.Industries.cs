using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Data;

/// <summary>Dữ liệu mẫu cho các ngành: xây dựng, phân phối, thực phẩm &amp; đồ uống</summary>
public static partial class NewFeaturesDemoSeeder
{
    /// <summary>Xây dựng: một công trình có BoQ, hai đợt nghiệm thu (một đã lập hóa đơn), thầu phụ và chi phí</summary>
    private static async Task Construction(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.BoqItems.AnyAsync()) return;
        var cust = await db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Id).FirstOrDefaultAsync(); if (cust == null) return;
        var vendor = await db.Partners.Where(p => p.IsVendor && p.IsActive).OrderBy(p => p.Id).FirstOrDefaultAsync(); if (vendor == null) return;
        var svc = sp.GetRequiredService<ConstructionService>();
        var today = DateTime.Today;
        var project = await db.ServiceProjects.FirstOrDefaultAsync(p => p.Code == "CT-DEMO1");
        if (project == null)
        {
            project = new ServiceProject { Code = "CT-DEMO1", Name = "Nhà xưởng 1.200 m² – KCN Quế Võ", CustomerId = cust.Id, Billing = ProjectBilling.Milestone, StartDate = today.AddDays(-90), EndDate = today.AddDays(120), Budget = 3_000_000_000, DefaultRate = 0, VatRate = 10 };
            db.ServiceProjects.Add(project); await db.SaveChangesAsync();
        }
        var boq = new List<BoqItem>();
        foreach (var (code, name, unit, qty, price, cost, variation) in new[]
        {
            ("A01", "Đào đất và san nền", "m3", 1500m, 85_000m, 60_000m, false),
            ("A02", "Bê tông móng M300", "m3", 420m, 1_850_000m, 1_450_000m, false),
            ("A03", "Cốt thép móng và cột", "tấn", 38m, 19_500_000m, 16_800_000m, false),
            ("B01", "Khung thép tiền chế", "tấn", 62m, 32_000_000m, 27_500_000m, false),
            ("B02", "Lợp tôn mái 2 lớp", "m2", 1300m, 420_000m, 330_000m, false),
            ("P01", "Phát sinh: gia cố nền khu vực máy ép", "m2", 120m, 650_000m, 500_000m, true),
        })
            boq.Add(await svc.SaveBoqAsync(new BoqItem { ProjectId = project.Id, Code = code, Name = name, Unit = unit, Quantity = qty, UnitPrice = price, CostPrice = cost, IsVariation = variation }));

        // Đợt 1: móng, đã duyệt và lập hóa đơn nháp; đợt 2: đã duyệt, chưa lập hóa đơn
        var a1 = await svc.CreateAcceptanceAsync(project.Id, today.AddDays(-45), 5, new Dictionary<int, decimal> { [boq[0].Id] = 1500, [boq[1].Id] = 300, [boq[2].Id] = 26 }, "Nghiệm thu phần móng đợt 1");
        await svc.ApproveAsync(a1.Id); await svc.InvoiceAsync(a1.Id, today.AddDays(-40));
        var a2 = await svc.CreateAcceptanceAsync(project.Id, today.AddDays(-10), 5, new Dictionary<int, decimal> { [boq[1].Id] = 120, [boq[2].Id] = 12, [boq[3].Id] = 25 }, "Nghiệm thu móng hoàn thiện và khung thép đợt 1");
        await svc.ApproveAsync(a2.Id);

        var sub = await svc.SaveSubcontractAsync(new Subcontract { ProjectId = project.Id, VendorId = vendor.Id, Scope = "Thi công lắp dựng khung thép và lợp mái", Value = 650_000_000, RetentionPct = 5 });
        await svc.AddSubPaymentAsync(sub.Id, today.AddDays(-20), "Đợt 1: lắp dựng khung", 280_000_000);
        var pay = await db.SubcontractPayments.Where(p => p.SubcontractId == sub.Id).OrderBy(p => p.Id).FirstAsync();
        await svc.PaySubAsync(pay.Id, today.AddDays(-12), 150_000_000);

        await svc.AddCostAsync(new SiteCost { ProjectId = project.Id, Date = today.AddDays(-50), Kind = SiteCostKind.Material, Description = "Thép xây dựng đợt 1", Amount = 410_000_000, BoqItemId = boq[2].Id });
        await svc.AddCostAsync(new SiteCost { ProjectId = project.Id, Date = today.AddDays(-35), Kind = SiteCostKind.Machine, Description = "Thuê máy đào và xe tải", Amount = 96_000_000, BoqItemId = boq[0].Id });
        await svc.AddCostAsync(new SiteCost { ProjectId = project.Id, Date = today.AddDays(-25), Kind = SiteCostKind.Labor, Description = "Nhân công đổ bê tông móng", Amount = 128_000_000, BoqItemId = boq[1].Id });
    }

    /// <summary>Phân phối: hai tuyến, lịch viếng thăm hôm nay, khuyến mại mua X tặng Y, một lượt đã lên đơn và một lượt không đặt hàng</summary>
    private static async Task Distribution(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.SalesRoutes.AnyAsync()) return;
        var custs = await db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Id).Take(4).ToListAsync(); if (custs.Count < 2) return;
        var items = await db.Items.Where(i => i.IsActive && i.Type == ItemType.FinishedGood).OrderBy(i => i.Id).Take(2).ToListAsync();
        if (items.Count < 2) items = await db.Items.Where(i => i.IsActive).OrderBy(i => i.Id).Take(2).ToListAsync(); if (items.Count < 2) return;
        var svc = sp.GetRequiredService<DistributionService>();
        var today = DateTime.Today;
        var rep = await db.Users.Where(u => u.IsActive).OrderBy(u => u.Id).Select(u => (int?)u.Id).FirstOrDefaultAsync();

        var r1 = await svc.SaveRouteAsync(new SalesRoute { Code = "T-DEMO1", Name = "Tuyến nội thành", RepUserId = rep });
        var r2 = await svc.SaveRouteAsync(new SalesRoute { Code = "T-DEMO2", Name = "Tuyến ngoại thành", RepUserId = rep });
        int seq = 1;
        foreach (var c in custs.Take(2)) await svc.AddRouteCustomerAsync(r1.Id, c.Id, today.DayOfWeek, seq++);
        seq = 1;
        foreach (var c in custs.Skip(2)) await svc.AddRouteCustomerAsync(r2.Id, c.Id, today.DayOfWeek, seq++);
        await svc.AddRouteCustomerAsync(r1.Id, custs[0].Id, today.AddDays(1).DayOfWeek, 1);

        await svc.SaveFreeGoodsAsync(new FreeGoodsPromo { Code = "KM-DEMO1", Name = "Mua 10 tặng 1", FromDate = today.AddDays(-5), ToDate = today.AddDays(25), ItemId = items[0].Id, MinQty = 10, FreeItemId = items[0].Id, FreeQty = 1 });
        await svc.PlanVisitsAsync(today);

        var visits = await db.CustomerVisits.Where(v => v.Date == today && v.RouteId == r1.Id).OrderBy(v => v.Sequence).ToListAsync();
        if (visits.Count >= 1)
        {
            await svc.CheckInAsync(visits[0].Id, 21.0285m, 105.8542m, true);
            try { await svc.CreateOrderAsync(visits[0].Id, new[] { (items[0].Id, 20m), (items[1].Id, 5m) }, null, true); } catch (BusinessException) { }
        }
        if (visits.Count >= 2)
        {
            await svc.CheckInAsync(visits[1].Id, null, null, true);
            await svc.CompleteAsync(visits[1].Id, VisitResult.NoOrder, "Còn tồn nhiều, hẹn tuần sau", true);
        }
    }

    /// <summary>Thực phẩm: khu lạnh, yêu cầu bảo quản, số đo trong và ngoài giới hạn, một vụ thu hồi theo lô; hiệu suất nếu đã có lệnh sản xuất</summary>
    private static async Task Food(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.StorageZones.AnyAsync() || await db.RecallCases.AnyAsync()) return;
        async Task<int?> Acc(string code) => await db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith(code)).OrderBy(a => a.Code).Select(a => (int?)a.Id).FirstOrDefaultAsync();
        var capital = await Acc("4111") ?? await Acc("711"); if (capital == null) return;
        var inv = sp.GetRequiredService<InventoryService>(); var svc = sp.GetRequiredService<FoodSafetyService>();
        var day = await OpenDay(db, DateTime.Today.AddDays(-4));

        var wh = await db.Warehouses.FirstOrDefaultAsync(w => w.Code == "KLA") ?? db.Warehouses.Add(new Warehouse { Code = "KLA", Name = "Kho lạnh thực phẩm (mẫu)", IsActive = true }).Entity;
        await db.SaveChangesAsync();
        var items = new List<Item>();
        foreach (var (code, name, cost) in new[] { ("TP-SUA01", "Sữa tươi tiệt trùng hộp 1L", 22_000m), ("TP-YOG01", "Sữa chua uống lọ 100ml", 4_500m), ("TP-NUOC01", "Nước khoáng chai 500ml", 3_000m) })
            items.Add(await db.Items.FirstOrDefaultAsync(i => i.Code == code) ?? db.Items.Add(new Item { Code = code, Name = name, Unit = "Cái", Type = ItemType.Merchandise, AvgCost = cost, TrackMode = TrackMode.Lot }).Entity);
        await db.SaveChangesAsync();

        var doc = new InventoryDoc { Type = InvDocType.Receipt, Origin = DocOrigin.Manual, Date = day, WarehouseId = wh.Id, CounterAccountId = capital, Reason = "Nhập hàng thực phẩm (mẫu)", Number = await inv.NextNumberAsync(InvDocType.Receipt, day) };
        doc.Lines.Add(new InventoryDocLine { ItemId = items[0].Id, Quantity = 600, UnitCost = items[0].AvgCost, LotNo = "SUA-2612A", ExpiryDate = day.AddDays(120) });
        doc.Lines.Add(new InventoryDocLine { ItemId = items[1].Id, Quantity = 1200, UnitCost = items[1].AvgCost, LotNo = "YOG-2612B", ExpiryDate = day.AddDays(30) });
        doc.Lines.Add(new InventoryDocLine { ItemId = items[2].Id, Quantity = 2400, UnitCost = items[2].AvgCost, LotNo = "NUOC-2612C", ExpiryDate = day.AddDays(365) });
        db.InventoryDocs.Add(doc); await db.SaveChangesAsync(); await inv.PostAsync(doc);

        await svc.SaveItemStorageAsync(new ItemStorage { ItemId = items[1].Id, MinTemp = 0, MaxTemp = 6, ShelfLifeDays = 30, Note = "Bảo quản lạnh" });
        await svc.SaveItemStorageAsync(new ItemStorage { ItemId = items[0].Id, MinTemp = 2, MaxTemp = 25, ShelfLifeDays = 120, Note = "Tránh ánh nắng" });
        var cold = await svc.SaveZoneAsync(new StorageZone { WarehouseId = wh.Id, Name = "Phòng mát 0–6°C", MinTemp = 0, MaxTemp = 6, CheckEveryHours = 4, IsActive = true });
        await svc.LogTempAsync(cold.Id, 4.2m, DateTime.Now.AddHours(-9));
        await svc.LogTempAsync(cold.Id, 4.8m, DateTime.Now.AddHours(-5));
        await svc.LogTempAsync(cold.Id, 8.5m, DateTime.Now.AddHours(-1));   // sai lệch chưa xử lý: yogurt có yêu cầu 0–6°C

        // Vụ thu hồi lô nước khoáng: giữ lô và liệt kê hàng còn trong kho
        await svc.OpenRecallAsync(items[2].Id, "NUOC-2612C", "Phát hiện cặn lạ trong một số chai khi kiểm mẫu", RecallClass.ClassII);

        // Hiệu suất: chỉ khi đã có lệnh sản xuất đang chạy hoặc đã xong
        var order = await db.ProductionOrders.Where(o => o.Status == ProductionStatus.Completed || o.Status == ProductionStatus.InProgress).OrderByDescending(o => o.Id).FirstOrDefaultAsync();
        if (order != null && !await db.YieldRecords.AnyAsync(y => y.ProductionOrderId == order.Id))
        {
            await svc.SaveStandardAsync(new YieldStandard { ItemId = order.ItemId, StdYieldPct = 92, TolerancePct = 2 });
            await svc.RecordYieldAsync(order.Id, 1000, 880, 0, "Hao hụt cao hơn bình thường do thay khuôn");
        }
    }
}
