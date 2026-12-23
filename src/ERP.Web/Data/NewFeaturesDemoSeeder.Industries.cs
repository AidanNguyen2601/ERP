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

    /// <summary>Bán lẻ: 2 cửa hàng có kho riêng, thành viên, một ca đã kết (hóa đơn tổng hợp, phiếu thu) và một ca đang bán</summary>
    private static async Task Retail(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.RetailStores.AnyAsync()) return;
        async Task<int?> Acc(string code) => await db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith(code)).OrderBy(a => a.Code).Select(a => (int?)a.Id).FirstOrDefaultAsync();
        var capital = await Acc("4111") ?? await Acc("711"); if (capital == null) return;
        if (await db.FiscalPeriods.AnyAsync(p => p.Year == DateTime.Today.Year && p.Month == DateTime.Today.Month && p.IsClosed)) return;   // bán lẻ ghi sổ theo ngày hôm nay
        var inv = sp.GetRequiredService<InventoryService>(); var svc = sp.GetRequiredService<RetailService>();
        var today = DateTime.Today;

        var whs = new List<Warehouse>();
        foreach (var (code, name) in new[] { ("CH-Q1", "Cửa hàng Quận 1 (mẫu)"), ("CH-TD", "Cửa hàng Thủ Đức (mẫu)") })
            whs.Add(await db.Warehouses.FirstOrDefaultAsync(w => w.Code == code) ?? db.Warehouses.Add(new Warehouse { Code = code, Name = name, IsActive = true }).Entity);
        await db.SaveChangesAsync();
        var items = new List<Item>();
        foreach (var (code, name, unit, price, cost, vat, barcode) in new[]
        {
            ("BL-NUOC", "Nước suối 500ml", "Chai", 5_000m, 3_200m, 10, "8935001000011"),
            ("BL-MI", "Mì ăn liền gói", "Gói", 4_500m, 3_000m, 10, "8935001000028"),
            ("BL-GAO", "Gạo thơm túi 5kg", "Túi", 110_000m, 85_000m, 5, "8935001000035"),
            ("BL-SUA", "Sữa tươi hộp 1L", "Hộp", 32_000m, 24_000m, 5, "8935001000042"),
            ("BL-DAU", "Dầu ăn chai 1L", "Chai", 52_000m, 41_000m, 10, "8935001000059"),
        })
        {
            var it = await db.Items.FirstOrDefaultAsync(i => i.Code == code);
            if (it == null) { it = new Item { Code = code, Name = name, Unit = unit, Type = ItemType.Merchandise, SalePrice = price, AvgCost = cost, VatRate = vat, Barcode = barcode }; db.Items.Add(it); }
            items.Add(it);
        }
        await db.SaveChangesAsync();
        foreach (var (wh, factor) in new[] { (whs[0], 1m), (whs[1], 0.5m) })
        {
            var rc = new InventoryDoc { Type = InvDocType.Receipt, Origin = DocOrigin.Manual, Date = today, WarehouseId = wh.Id, CounterAccountId = capital, Reason = "Nhập hàng cho cửa hàng (mẫu)", Number = await inv.NextNumberAsync(InvDocType.Receipt, today) };
            foreach (var (it, q) in items.Zip(new[] { 200m, 300m, 40m, 80m, 50m })) rc.Lines.Add(new InventoryDocLine { ItemId = it.Id, Quantity = Math.Round(q * factor, 0), UnitCost = it.AvgCost });
            db.InventoryDocs.Add(rc); await db.SaveChangesAsync(); await inv.PostAsync(rc);
        }
        var q1 = await svc.SaveStoreAsync(new RetailStore { Code = "CH-Q1", Name = "Cửa hàng Quận 1", WarehouseId = whs[0].Id, SpendPerPoint = 10_000, PointValue = 1_000 });
        var td = await svc.SaveStoreAsync(new RetailStore { Code = "CH-TD", Name = "Cửa hàng Thủ Đức", WarehouseId = whs[1].Id, SpendPerPoint = 10_000, PointValue = 1_000, PricesIncludeVat = true, ReceiptFooter = "Giá đã gồm VAT. Đổi trả trong 7 ngày kèm hóa đơn." });
        var lan = await svc.SaveMemberAsync(new LoyaltyMember { Phone = "0901000001", Name = "Nguyễn Thị Lan" });
        var minh = await svc.SaveMemberAsync(new LoyaltyMember { Phone = "0901000002", Name = "Trần Văn Minh" });
        await svc.SaveMemberAsync(new LoyaltyMember { Phone = "0901000003", Name = "Lê Hoàng Anh" });

        // Ca sáng ở Quận 1: đã kết, có một hóa đơn trả hàng trong ca
        var morning = await svc.OpenShiftAsync(q1.Id, 1_000_000);
        var first = await svc.CheckoutAsync(morning.Id, new[] { new PosLineIn(items[0].Id, 6), new PosLineIn(items[1].Id, 10) }, lan.Id, 0, 100_000, 0, 0);
        await svc.CheckoutAsync(morning.Id, new[] { new PosLineIn(items[2].Id, 1), new PosLineIn(items[4].Id, 2) }, minh.Id, 0, 0, 0, 229_900);
        var back = await svc.CheckoutAsync(morning.Id, new[] { new PosLineIn(items[3].Id, 2) }, null, 0, 70_000, 0, 0);
        await svc.RefundAsync(back.Sale.Id, new Dictionary<int, decimal> { [back.Sale.Lines.First().Id] = 1 }, PosPayMethod.Cash, "Một hộp sữa bị móp, khách trả lại");
        await svc.CheckoutAsync(morning.Id, new[] { new PosLineIn(items[3].Id, 3), new PosLineIn(items[0].Id, 12) }, lan.Id, 5, 200_000, 0, 0);
        var expected = (await db.PosShifts.AsNoTracking().SingleAsync(s => s.Id == morning.Id)).ExpectedCash;
        await svc.CloseShiftAsync(morning.Id, expected - 2_000, "Thiếu 2.000 do thối nhầm");

        // Ca đang bán ở Thủ Đức
        var now = await svc.OpenShiftAsync(td.Id, 500_000);
        await svc.CheckoutAsync(now.Id, new[] { new PosLineIn(items[1].Id, 20), new PosLineIn(items[0].Id, 24) }, null, 0, 300_000, 0, 0);
        await svc.CheckoutAsync(now.Id, new[] { new PosLineIn(items[2].Id, 2) }, minh.Id, 0, 0, 0, 231_000);
        await svc.TransferAsync(q1.Id, td.Id, items[2].Id, 5, "Bổ sung gạo cho Thủ Đức");
        // Bán lúc mất mạng ở Thủ Đức, đồng bộ sau (giá theo danh mục máy đã tải)
        await svc.CheckoutAsync(now.Id, new[] { new PosLineIn(items[3].Id, 2, RetailService.ShelfPrice(items[3].SalePrice, items[3].VatRate, true)) }, null, 0, 70_000, 0, 0, "DEMO-OFFLINE-1", true, DateTime.Now.AddMinutes(-40));
        // Khách của ca sáng Quận 1 (ca đã kết) quay lại trả 2 chai nước: hóa đơn điều chỉnh giảm + chuyển khoản trả khách
        await svc.RefundAsync(first.Sale.Id, new Dictionary<int, decimal> { [first.Sale.Lines.First(l => l.ItemId == items[0].Id).Id] = 2 }, PosPayMethod.Transfer, "Nước bị rò, khách mang trả");
    }

    /// <summary>Logistics nâng cao: tài xế là nhân viên và lương chuyến, chi phí xe, tạm ứng / quyết toán chuyến, nhà xe thuê ngoài, container và tờ khai, vị trí xe</summary>
    private static async Task LogisticsPlus(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.VehicleCosts.AnyAsync() || await db.CarrierRates.AnyAsync()) return;
        if (await db.FiscalPeriods.AnyAsync(p => p.Year == DateTime.Today.Year && p.Month == DateTime.Today.Month && p.IsClosed)) return;
        var big = await db.DeliveryVehicles.FirstOrDefaultAsync(v => v.Plate == "29C-123.45"); var small = await db.DeliveryVehicles.FirstOrDefaultAsync(v => v.Plate == "30H-678.90");
        var cust = await db.Partners.Where(p => p.IsCustomer && p.IsActive && p.Code != "KHACHLE").OrderBy(p => p.Id).FirstOrDefaultAsync();
        var cash = await db.CashAccounts.Where(c => c.IsActive && c.Type == CashAccountType.Cash).OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefaultAsync();
        if (big == null || small == null || cust == null || cash == null) return;
        var svc = sp.GetRequiredService<LogisticsPlusService>(); var logi = sp.GetRequiredService<LogisticsService>();
        var today = DateTime.Today;

        // Tài xế là nhân viên, lương chuyến
        async Task<Employee> Driver(string code, string name)
        {
            var e = await db.Employees.FirstOrDefaultAsync(x => x.Code == code);
            if (e == null) { e = new Employee { Code = code, FullName = name, Department = "Kho vận", IsActive = true }; db.Employees.Add(e); await db.SaveChangesAsync(); }
            return e;
        }
        var hung = await Driver("TX-DEMO1", "Nguyễn Văn Hùng"); var nam = await Driver("TX-DEMO2", "Trần Văn Nam");
        foreach (var (v, e, fix, km) in new[] { (big, hung, 400_000m, 1_500m), (small, nam, 250_000m, 1_000m) })
        {
            var p = await db.VehicleProfiles.FirstOrDefaultAsync(x => x.VehicleId == v.Id) ?? db.VehicleProfiles.Add(new VehicleProfile { VehicleId = v.Id }).Entity;
            p.DriverEmployeeId = e.Id; p.TripPayFixed = fix; p.TripPayPerKm = km;
        }
        await db.SaveChangesAsync();

        // Chuyến Bắc Ninh đã chạy xong bằng xe nhỏ: chi phí công ty chi và tài xế ứng, tạm ứng rồi quyết toán
        async Task<TransportOrder> Order(string dest, decimal kg, decimal freight, int dueIn) => await logi.SaveOrderAsync(new TransportOrder { CustomerId = cust.Id, Date = today, Origin = "Kho Long Biên, Hà Nội", Destination = dest, Cargo = "Hàng tiêu dùng", WeightKg = kg, VolumeCbm = kg / 250, Pallets = Math.Ceiling(kg / 400), Freight = freight, RequiredBy = today.AddDays(dueIn) });
        var a = await Order("KCN Quế Võ, Bắc Ninh", 700, 1_400_000, 1); var b = await Order("TP Bắc Ninh, Bắc Ninh", 500, 1_100_000, 1);
        var trip = await svc.CreateTripAsync(today, small.Id, new[] { a.Id, b.Id }, "Đi Bắc Ninh", 70);
        await svc.AdvanceAsync(trip.Id, 300_000, cash.Value);
        await svc.StartTripAsync(trip.Id);
        foreach (var o in new[] { a, b }) { await logi.TrackAsync(o.Id, TransportStatus.PickedUp, "Kho Long Biên", null); await logi.ConfirmPodAsync(o.Id, "Thủ kho khách", "Đủ hàng", "Bắc Ninh"); }
        await svc.SaveCostAsync(new VehicleCost { VehicleId = small.Id, TripId = trip.Id, Date = today, Kind = VehicleCostKind.Fuel, Amount = 620_000, Liters = 25, OdometerKm = 84_210, PaidBy = CostPaidBy.Company, ReceiptNo = "HĐ xăng 0012" }, cash);
        await svc.SaveCostAsync(new VehicleCost { VehicleId = small.Id, TripId = trip.Id, Date = today, Kind = VehicleCostKind.Toll, Amount = 120_000, PaidBy = CostPaidBy.Driver, Note = "Trạm BOT QL1" }, null);
        await svc.SaveCostAsync(new VehicleCost { VehicleId = small.Id, TripId = trip.Id, Date = today, Kind = VehicleCostKind.Loading, Amount = 150_000, PaidBy = CostPaidBy.Driver, Note = "Bốc xếp tại kho khách" }, null);
        await svc.FinishTripAsync(trip.Id, 76, 0);
        await svc.SettleTripAsync(trip.Id);
        await svc.SaveCostAsync(new VehicleCost { VehicleId = big.Id, Date = today.AddDays(-3), Kind = VehicleCostKind.Repair, Amount = 2_400_000, PaidBy = CostPaidBy.Supplier, ReceiptNo = "Gara Thành Công 0458", Note = "Thay má phanh, bảo dưỡng 20.000 km" }, null);

        // Nhà xe thuê ngoài: giá cước, giao đơn Đà Nẵng cho nhà xe
        var carrier = await db.Partners.FirstOrDefaultAsync(p => p.Code == "NX-DEMO1");
        if (carrier == null) { carrier = new Partner { Code = "NX-DEMO1", Name = "Nhà xe Minh Phát (mẫu)", IsVendor = true, IsActive = true }; db.Partners.Add(carrier); await db.SaveChangesAsync(); }
        await svc.SaveCarrierRateAsync(new CarrierRate { CarrierId = carrier.Id, Origin = "Hà Nội", Destination = "Đà Nẵng", PerTrip = 500_000, PerKg = 700, MinCharge = 700_000, VatRate = 8 });
        await svc.SaveCarrierRateAsync(new CarrierRate { CarrierId = carrier.Id, Origin = "Hà Nội", Destination = "TP.HCM", PerTrip = 1_500_000, PerKg = 1_200, MinCharge = 2_000_000, VatRate = 8 });
        var dn = await db.TransportOrders.Where(o => o.Status == TransportStatus.Booked && o.Destination == "Đà Nẵng").OrderBy(o => o.Id).FirstOrDefaultAsync();
        if (dn != null) await svc.SubcontractAsync(dn.Id, carrier.Id, null);
        await Order("KCN Đình Vũ, Hải Phòng", 900, 1_600_000, 2);   // đơn chờ xếp xe cho bảng điều phối

        // Vị trí xe của chuyến đang chạy Hà Nội – TP.HCM
        var road = await db.DeliveryTrips.Where(t => t.VehicleId == big.Id && t.Status == TripStatus.Planned).OrderByDescending(t => t.Id).FirstOrDefaultAsync();
        if (road != null)
            foreach (var (h, lat, lng) in new[] { (-5, 20.2506m, 105.9745m), (-3, 19.8075m, 105.7760m), (-1, 18.6796m, 105.6813m) })
                db.VehiclePositions.Add(new VehiclePosition { TripId = road.Id, At = DateTime.Now.AddHours(h), Latitude = lat, Longitude = lng, AccuracyM = 12, SpeedKmh = 55 });
        await db.SaveChangesAsync();

        // Container và tờ khai của lô nhập đường biển
        var job = await db.ForwardingJobs.FirstOrDefaultAsync(j => j.Number == "GN-DEMO1");
        if (job != null)
        {
            string No(string p) => p + LogisticsPlusService.CheckDigit(p);
            var c1 = await svc.SaveContainerAsync(new ContainerUnit { JobId = job.Id, ContainerNo = No("MSKU123456"), SizeType = "40HC", SealNo = "ML-884120", ShippingLine = "Maersk", IsImport = true, FreeDemDays = 5, FreeDetDays = 7, DemPerDay = 1_100_000, DetPerDay = 600_000 });
            await svc.ContainerEventAsync(c1.Id, ContainerStatus.Discharged, today.AddDays(-6).AddHours(8));
            var c2 = await svc.SaveContainerAsync(new ContainerUnit { JobId = job.Id, ContainerNo = No("MSKU765432"), SizeType = "20GP", SealNo = "ML-884121", ShippingLine = "Maersk", IsImport = true, FreeDemDays = 5, FreeDetDays = 7, DemPerDay = 800_000, DetPerDay = 400_000 });
            await svc.ContainerEventAsync(c2.Id, ContainerStatus.Discharged, today.AddDays(-6).AddHours(8));
            await svc.ContainerEventAsync(c2.Id, ContainerStatus.GatedOut, today.AddDays(-3).AddHours(14));
            await svc.SaveDeclarationAsync(new CustomsDeclaration { JobId = job.Id, DeclarationNo = "106000123456", IsImport = true, TypeCode = "A11", RegisteredAt = today.AddDays(-4), Channel = CustomsChannel.Yellow, DutyAmount = 12_500_000, VatAmount = 18_300_000, ClearedAt = today.AddDays(-3) });
            var docs = await svc.DocumentsAsync(job.Id);
            foreach (var d in docs.Take(4)) await svc.SetDocumentAsync(d.Id, true, null);
        }
    }

    /// <summary>Logistics vận hành: phụ phí, giá dầu, nấc trọng lượng, đơn có thu hộ COD, báo khách, khoản thu / chi của lô, lệnh kho 3PL có lô và dịch vụ cộng thêm</summary>
    private static async Task LogisticsOps(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.SurchargeTypes.AnyAsync() || await db.ThirdPartyOrders.AnyAsync()) return;
        if (await db.FiscalPeriods.AnyAsync(p => p.Year == DateTime.Today.Year && p.Month == DateTime.Today.Month && p.IsClosed)) return;
        var ops = sp.GetRequiredService<LogisticsOpsService>(); var notice = sp.GetRequiredService<TransportNoticeService>();
        var today = DateTime.Today;
        var cust = await db.Partners.Where(p => p.IsCustomer && p.IsActive && p.Code != "KHACHLE").OrderBy(p => p.Id).FirstOrDefaultAsync();
        if (cust == null) return;

        // Phụ phí, giá dầu, nấc trọng lượng của bảng cước Hà Nội – TP.HCM
        await ops.SaveSurchargeTypeAsync(new SurchargeType { Code = "CHO", Name = "Phí chờ xếp / dỡ hàng", Basis = SurchargeBasis.PerUnit, Unit = "giờ", Rate = 150_000 });
        await ops.SaveSurchargeTypeAsync(new SurchargeType { Code = "BOCXEP", Name = "Phí bốc xếp", Basis = SurchargeBasis.PerUnit, Unit = "pallet", Rate = 40_000 });
        await ops.SaveSurchargeTypeAsync(new SurchargeType { Code = "GIAOLAI", Name = "Phí giao lại", Basis = SurchargeBasis.Fixed, Rate = 300_000 });
        var qk = await ops.SaveSurchargeTypeAsync(new SurchargeType { Code = "QUAKHO", Name = "Phụ phí hàng quá khổ", Basis = SurchargeBasis.Percent, Rate = 15 });
        await ops.SaveFuelAsync(new FuelSurcharge { FromDate = today.AddDays(-30), DieselPrice = 20_150, Pct = 4, Note = "Giá dầu DO kỳ đầu tháng" });
        await ops.SaveFuelAsync(new FuelSurcharge { FromDate = today.AddDays(-5), DieselPrice = 21_300, Pct = 6, Note = "Giá dầu tăng" });
        var hcm = await db.FreightRates.FirstOrDefaultAsync(r => r.Destination == "TP.HCM");
        if (hcm != null) { await ops.SaveBreaksAsync(hcm.Id, new[] { (1000m, 1_500m), (3000m, 1_250m) }); hcm.UseFuelIndex = true; await db.SaveChangesAsync(); }

        // Đơn đang giao có thu hộ và phụ phí; báo khách qua email
        var moving = await db.TransportOrders.Where(o => o.Status == TransportStatus.InTransit).OrderBy(o => o.Id).FirstOrDefaultAsync();
        if (moving != null)
        {
            moving.CodAmount = 3_500_000; await db.SaveChangesAsync();
            await ops.AddChargeAsync(moving.Id, qk.Id, null, 1, null);
            await notice.SaveAsync(new TransportNoticeSetting { CustomerId = moving.CustomerId!.Value, Email = "giaonhan@khachhang.vn", OnPickedUp = true, OnInTransit = true, OnDelivered = true, OnFailed = true, IsActive = true });
        }

        // Khoản thu / chi chi tiết của lô nhập đường biển (USD và VND)
        var job = await db.ForwardingJobs.FirstOrDefaultAsync(j => j.Number == "GN-DEMO1");
        var line = await db.Partners.FirstOrDefaultAsync(p => p.Code == "HT-DEMO1");
        if (line == null) { line = new Partner { Code = "HT-DEMO1", Name = "Hãng tàu Ocean Star (mẫu)", IsVendor = true, IsActive = true }; db.Partners.Add(line); await db.SaveChangesAsync(); }
        if (job != null && job.InvoiceId == null)
        {
            await ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = true, Description = "Ocean freight", Currency = "USD", FcAmount = 850, ExchangeRate = 25_420, VatRate = 0 });
            await ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = true, Description = "THC đầu nhập", Currency = "USD", FcAmount = 120, ExchangeRate = 25_420, VatRate = 8 });
            await ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = true, Description = "Phí làm hàng, khai hải quan", Currency = "VND", FcAmount = 2_500_000, VatRate = 8 });
            await ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = false, PartnerId = line.Id, Description = "Cước tàu", Currency = "USD", FcAmount = 700, ExchangeRate = 25_420, VatRate = 0 });
            await ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = false, PartnerId = line.Id, Description = "THC", Currency = "USD", FcAmount = 100, ExchangeRate = 25_420, VatRate = 8 });
        }

        // Kho 3PL: mã vạch, thể tích, lệnh nhập có lô đã xong, lệnh xuất đang chờ, dịch vụ cộng thêm, phí theo m³
        var goods = await db.ThirdPartyGoods.Where(g => g.OwnerId == cust.Id).OrderBy(g => g.Id).ToListAsync();
        if (goods.Count > 0)
        {
            var i = 0; foreach (var g in goods) { g.Barcode ??= "89350099" + (1000 + ++i); if (g.CbmPerUnit == 0) g.CbmPerUnit = 0.06m; }
            await db.SaveChangesAsync();
            var g1 = goods[0];
            var nk = await ops.CreateTplOrderAsync(cust.Id, TplOrderKind.In, today.AddDays(-2), "PO-KH-0112", "Hàng về từ nhà máy", new[]
            {
                new ThirdPartyOrderLine { GoodsId = g1.Id, Quantity = 300, Pallets = 3, LotNo = "LOT-A1", ExpiryDate = today.AddDays(20), Bin = "A-01-03" },
                new ThirdPartyOrderLine { GoodsId = g1.Id, Quantity = 200, Pallets = 2, LotNo = "LOT-A2", ExpiryDate = today.AddDays(90), Bin = "A-01-04" },
            });
            await ops.CompleteTplOrderAsync(nk.Id, useScanned: false);
            await ops.CreateTplOrderAsync(cust.Id, TplOrderKind.Out, today, "DH-KH-5531", "Giao đại lý Hải Phòng", new[] { new ThirdPartyOrderLine { GoodsId = g1.Id, Quantity = 350, Pallets = 3 } });
            await ops.AddServiceAsync(new ThirdPartyService { OwnerId = cust.Id, Date = today.AddDays(-1), Name = "Dán tem phụ tiếng Việt", Quantity = 300, Unit = "thùng", UnitPrice = 1_500 });
            var contract = await db.StorageContracts.FirstOrDefaultAsync(c => c.CustomerId == cust.Id);
            if (contract != null && !await db.StorageBills.AnyAsync(b => b.ContractId == contract.Id)) { contract.CbmDayRate = 8_000; await db.SaveChangesAsync(); }
        }
    }
}
