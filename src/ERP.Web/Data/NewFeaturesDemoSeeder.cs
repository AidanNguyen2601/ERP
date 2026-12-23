using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.ViewModels;

namespace ERP.Web.Data;

/// <summary>
/// Dữ liệu mẫu cho các tính năng mới: chi phí &amp; tạm ứng nhân viên, chiết khấu doanh số, đối chiếu công nợ, an toàn lao động &amp; PCCC,
/// giấy phép, cửa kho &amp; lịch giao nhận. Mỗi bước chạy một lần (tự bỏ qua nếu bảng đã có dữ liệu); tắt bằng Database:SeedProcessDemo = false.
/// </summary>
public static partial class NewFeaturesDemoSeeder
{
    public static async Task SeedAsync(IServiceProvider sp, ErpDbContext db, ILogger log)
    {
        if (!sp.GetRequiredService<IConfiguration>().GetValue("Database:SeedProcessDemo", true)) return;
        async Task Run(string name, Func<Task> work)
        {
            try { await work(); }
            catch (Exception ex) { db.ChangeTracker.Clear(); log.LogWarning(ex, "Dữ liệu mẫu tính năng mới \"{Name}\" chưa nạp được: {Msg}", name, ex.Message); }
        }
        await Run("Chi phí nhân viên", () => Expenses(sp, db));
        await Run("Chiết khấu doanh số", () => Rebates(sp, db));
        await Run("Đối chiếu công nợ", () => Confirmations(sp, db));
        await Run("An toàn lao động", () => Safety(sp, db));
        await Run("Giấy phép", () => Licenses(sp, db));
        await Run("Cửa kho & lịch hẹn", () => Dock(sp, db));
        await Run("Dịch vụ & dự án", () => Services(sp, db));
        await Run("Logistics", () => Logistics(sp, db));
        await Run("Logistics nâng cao", () => LogisticsPlus(sp, db));
        await Run("Logistics vận hành", () => LogisticsOps(sp, db));
        await Run("Kho nâng cao", () => WarehousePlus(sp, db));
        await Run("Xây dựng", () => Construction(sp, db));
        await Run("Phân phối", () => Distribution(sp, db));
        await Run("Thực phẩm", () => Food(sp, db));
        await Run("Bán lẻ", () => Retail(sp, db));
        log.LogInformation("Đã nạp dữ liệu mẫu các tính năng mới.");
    }

    /// <summary>Ngày gần nhất không sớm hơn ngày mong muốn mà kỳ kế toán còn mở (dữ liệu mẫu cũ có thể đã khóa sổ các tháng trước)</summary>
    private static async Task<DateTime> OpenDay(ErpDbContext db, DateTime want)
    {
        var d = want.Date;
        while (d < DateTime.Today && await db.FiscalPeriods.AnyAsync(p => p.Year == d.Year && p.Month == d.Month && p.IsClosed)) d = new DateTime(d.Year, d.Month, 1).AddMonths(1);
        return d > DateTime.Today ? DateTime.Today : d;
    }

    /// <summary>Dịch vụ & dự án: 2 dự án (theo giờ, theo mốc), giờ công đã duyệt / chờ duyệt, một hóa đơn nháp và 2 hợp đồng thuê bao</summary>
    private static async Task Services(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.ServiceProjects.AnyAsync() || await db.Subscriptions.AnyAsync()) return;
        var emps = await db.Employees.Where(e => e.IsActive).OrderBy(e => e.Id).Take(3).ToListAsync(); if (emps.Count < 3) return;
        var custs = await db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Id).Take(2).ToListAsync(); if (custs.Count < 2) return;
        var svc = sp.GetRequiredService<ProjectService>();
        var today = DateTime.Today;
        DateTime Workday(int back) { var d = today.AddDays(-back); while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(-1); return d; }

        var tm = new ServiceProject { Code = "DA-DEMO1", Name = "Tư vấn triển khai ERP", CustomerId = custs[0].Id, Billing = ProjectBilling.TimeAndMaterial, StartDate = today.AddDays(-30), Budget = 60_000_000, DefaultRate = 500_000, VatRate = 10, ManagerId = emps[0].Id };
        tm.Members.Add(new ProjectMember { EmployeeId = emps[0].Id, BillRate = 700_000, CostRate = 250_000 });
        tm.Members.Add(new ProjectMember { EmployeeId = emps[1].Id, CostRate = 150_000 });
        var ms = new ServiceProject { Code = "DA-DEMO2", Name = "Thiết kế bộ nhận diện thương hiệu", CustomerId = custs[1].Id, Billing = ProjectBilling.Milestone, StartDate = today.AddDays(-40), EndDate = today.AddDays(30), Budget = 45_000_000, DefaultRate = 400_000, VatRate = 10, ManagerId = emps[2].Id };
        ms.Members.Add(new ProjectMember { EmployeeId = emps[2].Id, CostRate = 120_000 });
        ms.Members.Add(new ProjectMember { EmployeeId = emps[1].Id, CostRate = 150_000 });
        ms.Milestones.Add(new ProjectMilestone { Name = "Nghiệm thu bản phác thảo", DueDate = today.AddDays(-15), Amount = 15_000_000 });
        ms.Milestones.Add(new ProjectMilestone { Name = "Nghiệm thu bộ nhận diện hoàn chỉnh", DueDate = today.AddDays(20), Amount = 30_000_000 });
        db.ServiceProjects.AddRange(tm, ms); await db.SaveChangesAsync();

        var done = new List<int>();
        foreach (var (back, e, h, what) in new[] { (20, emps[0], 8m, "Khảo sát quy trình"), (19, emps[0], 8m, "Phân tích yêu cầu"), (18, emps[1], 6m, "Thiết lập danh mục"), (17, emps[1], 8m, "Nhập dữ liệu đầu kỳ"), (14, emps[0], 4m, "Đào tạo người dùng") })
            done.Add((await svc.LogTimeAsync(new ProjectTime { ProjectId = tm.Id, EmployeeId = e.Id, Date = Workday(back), Hours = h, Description = what })).Id);
        done.Add((await svc.LogTimeAsync(new ProjectTime { ProjectId = tm.Id, EmployeeId = emps[0].Id, Date = Workday(13), Hours = 2, Description = "Họp nội bộ", Billable = false })).Id);
        done.Add((await svc.LogTimeAsync(new ProjectTime { ProjectId = ms.Id, EmployeeId = emps[2].Id, Date = Workday(30), Hours = 8, Description = "Phác thảo logo" })).Id);
        done.Add((await svc.LogTimeAsync(new ProjectTime { ProjectId = ms.Id, EmployeeId = emps[2].Id, Date = Workday(29), Hours = 8, Description = "Phác thảo bảng màu" })).Id);
        await svc.ApproveTimesAsync(done, true);
        await svc.AcceptMilestoneAsync(ms.Milestones.OrderBy(m => m.DueDate).First().Id);
        await svc.CreateInvoiceAsync(tm.Id, today.AddDays(-12));   // hóa đơn nháp cho phần giờ công đã duyệt
        // Giờ mới ghi, còn chờ duyệt
        await svc.LogTimeAsync(new ProjectTime { ProjectId = tm.Id, EmployeeId = emps[1].Id, Date = Workday(2), Hours = 6, Description = "Kiểm thử và hiệu chỉnh" });
        await svc.LogTimeAsync(new ProjectTime { ProjectId = tm.Id, EmployeeId = emps[0].Id, Date = Workday(1), Hours = 5, Description = "Hỗ trợ vận hành thử" });

        var startA = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
        db.Subscriptions.AddRange(
            new Subscription { Code = "TB-DEMO1", Name = "Dịch vụ bảo trì phần mềm hằng tháng", CustomerId = custs[0].Id, Amount = 3_000_000, VatRate = 10, PeriodMonths = 1, StartDate = startA, Note = "Thu trước đầu mỗi tháng" },
            new Subscription { Code = "TB-DEMO2", Name = "Thuê máy chủ và sao lưu theo quý", CustomerId = custs[1].Id, Amount = 12_000_000, VatRate = 10, PeriodMonths = 3, StartDate = startA.AddMonths(-1), Note = "Thu trước mỗi quý" });
        await db.SaveChangesAsync();
        await svc.RunSubscriptionsAsync(today);
    }

    /// <summary>Logistics: bảng cước, xe, đơn vận chuyển ở nhiều trạng thái, kho 3PL, hợp đồng lưu kho, lô giao nhận</summary>
    private static async Task Logistics(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.TransportOrders.AnyAsync() || await db.FreightRates.AnyAsync()) return;
        var custs = await db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Id).Take(3).ToListAsync(); if (custs.Count < 2) return;
        var svc = sp.GetRequiredService<LogisticsService>();
        var today = DateTime.Today;

        var hn = new FreightRate { Name = "Hà Nội – TP.HCM đường bộ", Origin = "Hà Nội", Destination = "TP.HCM", PerKg = 1_800, PerCbm = 450_000, MinCharge = 1_200_000, FuelPct = 5 };
        var dn = new FreightRate { Name = "Hà Nội – Đà Nẵng đường bộ", Origin = "Hà Nội", Destination = "Đà Nẵng", PerKg = 1_100, PerCbm = 300_000, MinCharge = 800_000, FuelPct = 5 };
        db.FreightRates.AddRange(hn, dn);

        var vehicles = new List<DeliveryVehicle> { new() { Plate = "29C-123.45", Driver = "Nguyễn Văn Hùng", CapacityKg = 5000, RatePerTrip = 3_000_000 }, new() { Plate = "30H-678.90", Driver = "Trần Văn Nam", CapacityKg = 1500, RatePerTrip = 1_200_000 } };
        db.DeliveryVehicles.AddRange(vehicles);
        await db.SaveChangesAsync();
        db.VehicleProfiles.AddRange(
            new VehicleProfile { VehicleId = vehicles[0].Id, MaxCbm = 30, InspectionExpiry = today.AddDays(18), InsuranceExpiry = today.AddDays(200) },
            new VehicleProfile { VehicleId = vehicles[1].Id, MaxCbm = 9, InspectionExpiry = today.AddDays(150), InsuranceExpiry = today.AddDays(10) });
        var trip = new DeliveryTrip { Number = "CH-LG-" + today.ToString("MMdd"), Date = today, VehicleId = vehicles[0].Id, RouteName = "Hà Nội – TP.HCM", DistanceKm = 1700, PlannedFreight = 9_000_000, ActualFreight = 9_500_000 };
        db.DeliveryTrips.Add(trip);
        await db.SaveChangesAsync();

        async Task<TransportOrder> Order(Partner c, FreightRate r, string cargo, decimal kg, decimal cbm, decimal pal, int dueIn)
            => await svc.SaveOrderAsync(new TransportOrder { CustomerId = c.Id, Date = today.AddDays(-3), Origin = r.Origin, Destination = r.Destination, Cargo = cargo, WeightKg = kg, VolumeCbm = cbm, Pallets = pal, RequiredBy = today.AddDays(dueIn), FreightRateId = r.Id });
        var o1 = await Order(custs[0], hn, "Thùng carton thành phẩm", 2200, 14, 4, 2);
        var o2 = await Order(custs[1], hn, "Linh kiện điện tử", 800, 6, 2, 3);
        var o3 = await Order(custs[0], dn, "Hàng tiêu dùng", 600, 4, 2, 5);
        var o4 = await Order(custs[1], dn, "Vật tư bao bì", 1200, 8, 3, -1);
        await svc.AssignAsync(o1.Id, trip.Id); await svc.AssignAsync(o2.Id, trip.Id);
        await svc.TrackAsync(o1.Id, TransportStatus.PickedUp, "Kho Hà Nội", "Đã bốc hàng lên xe");
        await svc.TrackAsync(o1.Id, TransportStatus.InTransit, "Vinh, Nghệ An", "Xe đang chạy đúng lịch");
        await svc.TrackAsync(o2.Id, TransportStatus.PickedUp, "Kho Hà Nội", null);
        await svc.ConfirmPodAsync(o2.Id, "Lê Thị Hoa", "Đủ hàng, nguyên niêm phong", "TP.HCM");
        // o3 chưa xếp xe; o4 đã nhận nhưng quá hạn giao

        // Kho 3PL
        var g1 = new ThirdPartyGoods { OwnerId = custs[0].Id, Sku = "TP-CARTON-A", Name = "Thùng carton A5", Unit = "Thùng", Location = "A-01-02" };
        var g2 = new ThirdPartyGoods { OwnerId = custs[0].Id, Sku = "TP-NHAN", Name = "Nhãn dán sản phẩm", Unit = "Cuộn", Location = "A-02-01" };
        var g3 = new ThirdPartyGoods { OwnerId = custs[1].Id, Sku = "TP-LINHKIEN", Name = "Linh kiện lắp ráp", Unit = "Hộp", Location = "B-01-01" };
        db.ThirdPartyGoods.AddRange(g1, g2, g3); await db.SaveChangesAsync();
        await svc.MoveAsync(g1.Id, StockMoveKind.In, today.AddDays(-40), 2000, 10, "PNK-001", null);
        await svc.MoveAsync(g2.Id, StockMoveKind.In, today.AddDays(-40), 500, 2, "PNK-001", null);
        await svc.MoveAsync(g1.Id, StockMoveKind.Out, today.AddDays(-20), 800, 4, "PXK-001", "Giao đại lý Hải Phòng");
        await svc.MoveAsync(g3.Id, StockMoveKind.In, today.AddDays(-25), 300, 6, "PNK-002", null);
        await svc.MoveAsync(g3.Id, StockMoveKind.Out, today.AddDays(-5), 100, 2, "PXK-002", null);
        db.StorageContracts.AddRange(
            new StorageContract { Code = "LK-DEMO1", CustomerId = custs[0].Id, PalletDayRate = 12_000, InRate = 30_000, OutRate = 30_000, VatRate = 8, StartDate = today.AddDays(-45), Note = "Lưu kho thường" },
            new StorageContract { Code = "LK-DEMO2", CustomerId = custs[1].Id, PalletDayRate = 15_000, InRate = 35_000, OutRate = 35_000, VatRate = 8, StartDate = today.AddDays(-30) });

        db.ForwardingJobs.AddRange(
            new ForwardingJob { Number = "GN-DEMO1", CustomerId = custs[0].Id, Date = today.AddDays(-10), Mode = ForwardMode.Sea, Incoterm = "FOB", Origin = "Cảng Hải Phòng", Destination = "Singapore", BillNo = "HPH-SIN-88231", ContainerNo = "MSKU1234567", Vessel = "MV Ocean Star 021", Etd = today.AddDays(-4), Eta = today.AddDays(3), CustomsNo = "30112233445", Status = ForwardStatus.InTransit, Revenue = 28_000_000, Cost = 21_500_000 },
            new ForwardingJob { Number = "GN-DEMO2", CustomerId = custs[1].Id, Date = today.AddDays(-6), Mode = ForwardMode.Air, Incoterm = "EXW", Origin = "Nội Bài", Destination = "Frankfurt", BillNo = "176-55443322", ContainerNo = "VN-37", Etd = today.AddDays(1), Eta = today.AddDays(2), Status = ForwardStatus.Booked, Revenue = 15_000_000, Cost = 12_800_000 });
        await db.SaveChangesAsync();
    }

    private static async Task Expenses(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.ExpenseClaims.AnyAsync() || await db.ExpenseAdvances.AnyAsync()) return;
        var emps = await db.Employees.OrderBy(e => e.Id).Take(5).ToListAsync(); if (emps.Count < 3) return;
        var ca = await db.CashAccounts.Where(c => c.CurrencyCode == "VND").OrderBy(c => c.Id).FirstOrDefaultAsync(); if (ca == null) return;
        var svc = sp.GetRequiredService<ExpenseService>(); var cash = sp.GetRequiredService<CashService>();
        if (await cash.BalanceAsync(ca) < 30_000_000)
        {
            var other = await db.Accounts.FirstAsync(a => a.Code == "3388");
            await cash.CreateAsync(new CashVoucherForm { Type = CashVoucherType.Receipt, Date = await OpenDay(db, DateTime.Today.AddDays(-60)), CashAccountId = ca.Id, Purpose = CashPurpose.Other, CounterAccountId = other.Id, Amount = 60_000_000, Description = "Nạp quỹ tiền mặt (dữ liệu mẫu)" });
        }
        await svc.AdvanceAsync(emps[0].Id, await OpenDay(db, DateTime.Today.AddDays(-12)), 5_000_000, "Công tác Đà Nẵng gặp khách hàng", ca.Id);
        await svc.AdvanceAsync(emps[1].Id, await OpenDay(db, DateTime.Today.AddDays(-45)), 2_000_000, "Mua văn phòng phẩm xưởng", ca.Id);   // tạm ứng tồn lâu → vào danh sách việc cần làm

        // 1) Đã thanh toán, cấn trừ tạm ứng
        var paid = await svc.SaveDraftAsync(new ExpenseClaim { EmployeeId = emps[0].Id, Date = DateTime.Today.AddDays(-5), Title = "Công tác Đà Nẵng" }, new[]
        {
            new ExpenseClaimLine { Description = "Vé máy bay khứ hồi", AccountCode = "6428", Amount = 3_200_000, ReceiptNo = "HD0123" },
            new ExpenseClaimLine { Description = "Khách sạn 2 đêm", AccountCode = "6428", Amount = 2_400_000, ReceiptNo = "HD0456" },
            new ExpenseClaimLine { Description = "Ăn uống tiếp khách", AccountCode = "6417", Amount = 1_100_000 },
        });
        await svc.SubmitAsync(paid.Id); await svc.ApproveAsync(paid.Id); await svc.PayAsync(paid.Id, ca.Id, await OpenDay(db, DateTime.Today.AddDays(-3)));
        // 2) Đã duyệt, chờ kế toán chi
        var appr = await svc.SaveDraftAsync(new ExpenseClaim { EmployeeId = emps[2].Id, Date = DateTime.Today.AddDays(-4), Title = "Chi phí giao hàng và gửi xe tháng này" }, new[]
        {
            new ExpenseClaimLine { Description = "Phí gửi xe, cầu đường", AccountCode = "6428", Amount = 640_000 },
            new ExpenseClaimLine { Description = "Gửi hàng mẫu chuyển phát nhanh", AccountCode = "6417", Amount = 380_000, ReceiptNo = "BL778" },
        });
        await svc.SubmitAsync(appr.Id); await svc.ApproveAsync(appr.Id);
        // 3) Chờ duyệt
        var sub = await svc.SaveDraftAsync(new ExpenseClaim { EmployeeId = emps[1].Id, Date = DateTime.Today.AddDays(-2), Title = "Văn phòng phẩm và đồ bảo hộ lẻ" }, new[]
        {
            new ExpenseClaimLine { Description = "Giấy, bút, mực in", AccountCode = "6428", Amount = 1_250_000, ReceiptNo = "HD0900" },
        });
        await svc.SubmitAsync(sub.Id);
        // 4) Nháp
        if (emps.Count > 3)
            await svc.SaveDraftAsync(new ExpenseClaim { EmployeeId = emps[3].Id, Date = DateTime.Today, Title = "Tiếp khách cuối tuần (đang nhập)" }, new[] { new ExpenseClaimLine { Description = "Ăn tối", AccountCode = "6417", Amount = 1_800_000 } });
    }

    private static async Task Rebates(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.RebatePrograms.AnyAsync()) return;
        var svc = sp.GetRequiredService<RebateService>();
        var tiers = new List<(decimal From, decimal Rate)> { (50_000_000, 1m), (200_000_000, 2m), (500_000_000, 3m) };
        var p = await svc.SaveProgramAsync(new RebateProgram { Name = "Chiết khấu doanh số quý – mọi khách hàng", Period = RebatePeriod.Quarter, ValidFrom = new DateTime(DateTime.Today.Year - 1, 1, 1), IsActive = true }, tiers);
        await svc.SaveProgramAsync(new RebateProgram { Name = "Chiết khấu doanh số năm – khách chiến lược", Period = RebatePeriod.Year, ValidFrom = new DateTime(DateTime.Today.Year, 1, 1), IsActive = true },
            new List<(decimal, decimal)> { (1_000_000_000, 1.5m), (3_000_000_000, 3m) });
        // trích trước cho quý trước (nếu có doanh số) để màn hình có số liệu
        var prev = DateTime.Today.AddMonths(-3);
        try { await svc.AccrueAsync(p.Id, prev); } catch (BusinessException) { }
    }

    private static async Task Confirmations(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.DebtConfirmations.AnyAsync()) return;
        var svc = sp.GetRequiredService<DebtConfirmService>();
        var made = await svc.CreateBatchAsync(DateTime.Today.AddDays(-1));
        var i = 0;
        foreach (var c in made.Take(4))
        {
            try
            {
                var p = await db.Partners.FindAsync(c.PartnerId);
                if (!string.IsNullOrWhiteSpace(p?.Email)) await svc.SendAsync(c.Id);
                if (i == 0) await svc.RespondAsync(c.Id, true, null, "Số dư khớp sổ sách của khách.", "Kế toán khách hàng", "Email");
                else if (i == 1) await svc.RespondAsync(c.Id, false, c.OurBalance - 2_000_000, "Khách ghi nhận đã chuyển 2.000.000 ngày hôm trước, chưa thấy bên bán hạch toán.", "Kế toán khách hàng", "Email");
            }
            catch (BusinessException) { }
            i++;
        }
    }

    private static async Task Safety(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.SafetyIncidents.AnyAsync() || await db.FireEquipments.AnyAsync()) return;
        var svc = sp.GetRequiredService<SafetyService>();
        var emps = await db.Employees.OrderBy(e => e.Id).Take(6).ToListAsync();
        int? E(int i) => i < emps.Count ? emps[i].Id : null;
        var today = DateTime.Today;

        var a = await svc.ReportAsync(new SafetyIncident { Date = today.AddDays(-40), Kind = IncidentKind.NearMiss, Severity = IncidentSeverity.Minor, Location = "Khu máy sóng", EmployeeId = E(0), Description = "Cuộn giấy lệch kệ suýt đổ vào lối đi." });
        await svc.CloseIncidentAsync(a.Id, "Kệ chất quá tải, không có chốt chặn", "Giới hạn 3 tầng cuộn, lắp thanh chặn");
        var b = await svc.ReportAsync(new SafetyIncident { Date = today.AddDays(-18), Kind = IncidentKind.FirstAid, Severity = IncidentSeverity.Minor, Location = "Máy bế", EmployeeId = E(1), Description = "Đứt tay nhẹ khi thay dao bế, sơ cứu tại chỗ." });
        await svc.CloseIncidentAsync(b.Id, "Không dùng găng chống cắt", "Bắt buộc găng chống cắt khi thay dao");
        await svc.ReportAsync(new SafetyIncident { Date = today.AddDays(-4), Kind = IncidentKind.LostTime, Severity = IncidentSeverity.Moderate, Location = "Kho thành phẩm", EmployeeId = E(2), Description = "Trượt chân tại dốc xe nâng, bong gân cổ chân.", LostDays = 3 });
        await svc.ReportAsync(new SafetyIncident { Date = today.AddDays(-1), Kind = IncidentKind.Property, Severity = IncidentSeverity.Minor, Location = "Cửa kho số 1", Description = "Xe nâng va nhẹ vào khung cửa cuốn." });

        var codes = new (string Code, FireEquipmentKind Kind, string Loc, int Every, int lastAgo, int? expiryDays)[]
        {
            ("BC-01", FireEquipmentKind.Extinguisher, "Cổng chính", 30, 10, 200), ("BC-02", FireEquipmentKind.Extinguisher, "Khu máy sóng", 30, 45, 25),
            ("BC-03", FireEquipmentKind.Extinguisher, "Kho giấy cuộn", 30, 5, 400), ("HN-01", FireEquipmentKind.Hydrant, "Sân sau", 90, 30, null),
            ("BCH-01", FireEquipmentKind.Alarm, "Văn phòng", 90, 60, null), ("DK-01", FireEquipmentKind.EmergencyLight, "Hành lang xưởng", 60, 20, null),
        };
        foreach (var c in codes)
        {
            var eq = await svc.SaveEquipmentAsync(new FireEquipment { Code = c.Code, Kind = c.Kind, Location = c.Loc, InspectEveryDays = c.Every, InstalledDate = today.AddYears(-2), ExpiryDate = c.expiryDays == null ? null : today.AddDays(c.expiryDays.Value), IsActive = true });
            await svc.InspectAsync(eq.Id, today.AddDays(-c.lastAgo), c.Code != "DK-01", c.Code == "DK-01" ? "Một bóng đèn hỏng, đã báo thay" : "Bình thường");
        }

        if (emps.Count >= 3)
        {
            var ppe = await svc.IssuePpeAsync(new PpeIssue { EmployeeId = emps[0].Id, Item = "Giày bảo hộ", Quantity = 1, IssuedDate = today.AddDays(-200), ExpiryDate = today.AddDays(20) });
            await svc.IssuePpeAsync(new PpeIssue { EmployeeId = emps[1].Id, Item = "Găng tay chống cắt", Quantity = 2, IssuedDate = today.AddDays(-60), ExpiryDate = today.AddDays(120) });
            var old = await svc.IssuePpeAsync(new PpeIssue { EmployeeId = emps[2].Id, Item = "Mũ bảo hộ", Quantity = 1, IssuedDate = today.AddDays(-300) });
            await svc.ReturnPpeAsync(old.Id, today.AddDays(-30));
            await svc.AddTrainingAsync(new SafetyTraining { EmployeeId = emps[0].Id, Course = "Huấn luyện PCCC cơ bản", TrainedDate = today.AddDays(-340), ExpiryDate = today.AddDays(25), CertificateNo = "PCCC-0123" });
            await svc.AddTrainingAsync(new SafetyTraining { EmployeeId = emps[1].Id, Course = "An toàn vận hành xe nâng", TrainedDate = today.AddDays(-90), ExpiryDate = today.AddDays(275), CertificateNo = "XN-0456" });
            await svc.AddTrainingAsync(new SafetyTraining { EmployeeId = emps[2].Id, Course = "An toàn lao động định kỳ", TrainedDate = today.AddDays(-400), ExpiryDate = today.AddDays(-35) });
        }
    }

    private static async Task Licenses(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.CompanyLicenses.AnyAsync()) return;
        var svc = sp.GetRequiredService<LicenseService>(); var today = DateTime.Today;
        var list = new CompanyLicense[]
        {
            new() { Name = "Giấy chứng nhận đăng ký doanh nghiệp", Kind = LicenseKind.Business, Number = "0312345678", Authority = "Sở Kế hoạch và Đầu tư", IssuedDate = today.AddYears(-6), AlertDays = 60 },
            new() { Name = "Giấy phép môi trường", Kind = LicenseKind.Environment, Number = "GPMT-88/2023", Authority = "UBND tỉnh", IssuedDate = today.AddYears(-3), ExpiryDate = today.AddDays(45), AlertDays = 90 },
            new() { Name = "Giấy chứng nhận thẩm duyệt PCCC", Kind = LicenseKind.Fire, Number = "PCCC-452", Authority = "Cảnh sát PCCC", IssuedDate = today.AddYears(-2), ExpiryDate = today.AddDays(210), AlertDays = 60 },
            new() { Name = "Chứng nhận ISO 9001:2015", Kind = LicenseKind.Iso, Number = "QMS-7781", Authority = "Tổ chức chứng nhận", IssuedDate = today.AddYears(-2), ExpiryDate = today.AddDays(-12), AlertDays = 90, Status = LicenseStatus.Renewing, Note = "Đang đánh giá tái chứng nhận" },
            new() { Name = "Kiểm định nồi hơi", Kind = LicenseKind.Labor, Number = "KD-NH-19", Authority = "Trung tâm kiểm định", IssuedDate = today.AddMonths(-11), ExpiryDate = today.AddDays(18), AlertDays = 30 },
        };
        foreach (var l in list) await svc.SaveAsync(l);
    }


    /// <summary>Kho nâng cao: một kho riêng có vị trí, hàng đã cất, đợt lấy hàng đang soạn và đã xong, lệnh cross-dock, công việc cất hàng và các kiện đóng gói</summary>
    private static async Task WarehousePlus(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.PickWaves.AnyAsync() || await db.CrossDocks.AnyAsync() || await db.PackUnits.AnyAsync()) return;
        var customers = await db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Id).Take(2).ToListAsync(); if (customers.Count < 2) return;
        async Task<int?> Acc(string code) => await db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith(code)).OrderBy(a => a.Code).Select(a => (int?)a.Id).FirstOrDefaultAsync();
        var capital = await Acc("4111") ?? await Acc("711"); var cogs = await Acc("632") ?? await Acc("711"); if (capital == null || cogs == null) return;
        var inv = sp.GetRequiredService<InventoryService>(); var stock = sp.GetRequiredService<StockCenterService>(); var plus = sp.GetRequiredService<WarehousePlusService>();
        var day = await OpenDay(db, DateTime.Today.AddDays(-3));

        var wh = await db.Warehouses.FirstOrDefaultAsync(w => w.Code == "KNC") ?? db.Warehouses.Add(new Warehouse { Code = "KNC", Name = "Kho thao tác nâng cao (mẫu)", IsActive = true }).Entity;
        await db.SaveChangesAsync();
        var items = new List<Item>();
        foreach (var (code, name, cost) in new[] { ("NC-SP01", "Thùng carton 5 lớp 40x30x30", 12_000m), ("NC-SP02", "Màng co PE cuộn 50cm", 85_000m), ("NC-SP03", "Băng keo OPP 100 yard", 18_000m) })
        {
            var it = await db.Items.FirstOrDefaultAsync(i => i.Code == code) ?? db.Items.Add(new Item { Code = code, Name = name, Unit = "Cái", Type = ItemType.Merchandise, AvgCost = cost }).Entity;
            items.Add(it);
        }
        await db.SaveChangesAsync();
        var bins = new List<BinLocation>();
        foreach (var (code, name) in new[] { ("A1-01", "Dãy A tầng 1 ô 1"), ("A1-02", "Dãy A tầng 1 ô 2"), ("B2-01", "Dãy B tầng 2 ô 1"), ("B2-02", "Dãy B tầng 2 ô 2 (trống)") })
        {
            bins.Add(await db.BinLocations.FirstOrDefaultAsync(b => b.WarehouseId == wh.Id && b.Code == code) ?? db.BinLocations.Add(new BinLocation { WarehouseId = wh.Id, Code = code, Name = name }).Entity);
        }
        await db.SaveChangesAsync();

        async Task<InventoryDoc> Doc(InvDocType type, int? partner, string reason, bool post, params (Item I, decimal Q)[] lines)
        {
            var d = new InventoryDoc { Type = type, Origin = type == InvDocType.Issue ? DocOrigin.Sales : DocOrigin.Manual, Date = day, WarehouseId = wh.Id, PartnerId = partner, CounterAccountId = type == InvDocType.Receipt ? capital : cogs, Reason = reason, Number = await inv.NextNumberAsync(type, day) };
            foreach (var l in lines) d.Lines.Add(new InventoryDocLine { ItemId = l.I.Id, Quantity = l.Q, UnitCost = l.I.AvgCost });
            db.InventoryDocs.Add(d); await db.SaveChangesAsync();
            if (post) await inv.PostAsync(d);
            return d;
        }

        // 1) tồn đầu đã cất đúng vị trí
        await Doc(InvDocType.Receipt, null, "Tồn đầu kho thao tác (mẫu)", true, (items[0], 200), (items[1], 120), (items[2], 80));
        void Place(Item it, BinLocation b, decimal q) { db.StockBins.Add(new StockBin { ItemId = it.Id, WarehouseId = wh.Id, BinId = b.Id, Quantity = q }); db.BinMoveLogs.Add(new BinMoveLog { ItemId = it.Id, WarehouseId = wh.Id, ToBinId = b.Id, Quantity = q, Source = "Cất hàng (mẫu)", CreatedBy = "Dữ liệu mẫu" }); }
        Place(items[0], bins[0], 200); Place(items[1], bins[1], 120); Place(items[2], bins[2], 80);
        await db.SaveChangesAsync();

        // 2) hàng mới về: 30 thùng chờ cất, 40 băng keo dành thẳng cho khách (cross-dock)
        var inbound = await Doc(InvDocType.Receipt, null, "Hàng mới về chờ cất (mẫu)", true, (items[0], 30), (items[2], 40));
        var direct = await Doc(InvDocType.Issue, customers[1].Id, "Giao thẳng băng keo cho khách (mẫu)", false, (items[2], 40));
        await plus.CreateCrossDockAsync(inbound.Id, direct.Id, items[2].Id, 40, "Khách lấy ngay khi hàng về");
        await stock.GenerateTasksAsync(inbound.Id);   // chỉ còn công việc cất 30 thùng

        // 3) đợt lấy hàng đang soạn gom 2 phiếu xuất
        var x1 = await Doc(InvDocType.Issue, customers[0].Id, "Xuất bán đơn 1 (mẫu)", false, (items[0], 30), (items[1], 20));
        var x2 = await Doc(InvDocType.Issue, customers[1].Id, "Xuất bán đơn 2 (mẫu)", false, (items[0], 40), (items[2], 10));
        await plus.CreateWaveAsync(wh.Id, new[] { x1.Id, x2.Id }, "Đợt sáng: gom 2 đơn cùng dãy A");

        // 4) đợt đã xong, phiếu đã ghi sổ và đóng gói
        var x3 = await Doc(InvDocType.Issue, customers[0].Id, "Xuất bán đơn 3 (mẫu)", false, (items[1], 15));
        var done = await plus.CreateWaveAsync(wh.Id, new[] { x3.Id }, "Đợt chiều đã soạn xong");
        await plus.CompleteWaveAsync(done.Id);
        x3 = await db.InventoryDocs.Include(d => d.Lines).FirstAsync(d => d.Id == x3.Id); await inv.PostAsync(x3);
        var carton = await plus.CreatePackAsync(x3.Id, PackKind.Carton, 9, "Thùng 1"); await plus.AddPackLineAsync(carton.Id, items[1].Id, 8); await plus.SealPackAsync(carton.Id);
        var pallet = await plus.CreatePackAsync(x3.Id, PackKind.Pallet, 0, "Pallet còn lại"); await plus.AddPackLineAsync(pallet.Id, items[1].Id, 4);
        var packX1 = await plus.CreatePackAsync(x1.Id, PackKind.Carton, 14, "Kiện đơn 1"); await plus.AddPackLineAsync(packX1.Id, items[0].Id, 30); await plus.AddPackLineAsync(packX1.Id, items[1].Id, 10); await plus.SealPackAsync(packX1.Id);
    }

    private static async Task Dock(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.DockDoors.AnyAsync()) return;
        var svc = sp.GetRequiredService<DockService>();
        var wh = await db.Warehouses.Where(w => w.IsActive && w.ConsignmentPartnerId == null).OrderBy(w => w.Id).FirstOrDefaultAsync(); if (wh == null) return;
        var d1 = await svc.SaveDoorAsync(new DockDoor { WarehouseId = wh.Id, Code = "C1", Name = "Cửa nhập giấy cuộn", Direction = DockDirection.Inbound, IsActive = true });
        var d2 = await svc.SaveDoorAsync(new DockDoor { WarehouseId = wh.Id, Code = "C2", Name = "Cửa xuất thành phẩm", Direction = DockDirection.Outbound, IsActive = true });
        await svc.SaveDoorAsync(new DockDoor { WarehouseId = wh.Id, Code = "C3", Name = "Cửa đa dụng", Direction = DockDirection.Both, IsActive = true });
        var vendors = await db.Partners.Where(p => p.IsActive && p.IsVendor).OrderBy(p => p.Id).Take(3).ToListAsync();
        var customers = await db.Partners.Where(p => p.IsActive && p.IsCustomer).OrderBy(p => p.Id).Take(2).ToListAsync();
        var open = await svc.OpenHourAsync();

        // Lịch sử 3 tuần: xe đúng giờ, xe trễ, xe không đến (ghi trực tiếp vì dịch vụ không cho đặt ngày đã qua)
        var rnd = new Random(7); var n = 0;
        for (var day = 21; day >= 1; day--)
        {
            var date = DateTime.Today.AddDays(-day); if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            for (var k = 0; k < 2; k++)
            {
                var vendor = vendors.Count > 0 ? vendors[(n + k) % vendors.Count] : null;
                var start = date.AddHours(open + 1 + k * 3); var end = start.AddHours(1);
                var roll = rnd.Next(10); n++;
                var a = new DockAppointment
                {
                    DoorId = d1.Id, Direction = DockDirection.Inbound, PartnerId = vendor?.Id, Start = start, End = end, Plate = $"51C-{rnd.Next(10000, 99999)}", Driver = "Tài xế " + (n % 9 + 1), Phone = "09" + rnd.Next(10000000, 99999999),
                    Number = $"LH{date:yyMMdd}{n:000}", Status = DockStatus.Completed, CreatedAt = start.AddDays(-2),
                };
                if (roll == 0) a.Status = DockStatus.NoShow;
                else
                {
                    var late = roll <= 3 ? rnd.Next(25, 70) : rnd.Next(-10, 6);   // ~30% xe trễ
                    a.ArrivedAt = start.AddMinutes(late); a.StartedAt = a.ArrivedAt.Value.AddMinutes(8); a.FinishedAt = a.StartedAt.Value.AddMinutes(rnd.Next(30, 55));
                }
                db.DockAppointments.Add(a);
            }
        }
        await db.SaveChangesAsync();

        // Lịch sắp tới đặt qua dịch vụ để kiểm tra khung giờ / trùng cửa như thao tác thật
        var t = DateTime.Today.AddDays(1); while (t.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) t = t.AddDays(1);
        await svc.BookAsync(new DockAppointment { DoorId = d1.Id, Direction = DockDirection.Inbound, PartnerId = vendors.FirstOrDefault()?.Id, Start = t.AddHours(open + 1), End = t.AddHours(open + 2), Plate = "51D-30421", Driver = "Nguyễn Văn Hải", Phone = "0903123456", Note = "Giấy cuộn khổ 1,6 m" });
        await svc.BookAsync(new DockAppointment { DoorId = d1.Id, Direction = DockDirection.Inbound, PartnerId = vendors.Skip(1).FirstOrDefault()?.Id, Start = t.AddHours(open + 4), End = t.AddHours(open + 5), Plate = "60C-77881", Driver = "Trần Quốc Bảo" });
        if (customers.Count > 0) await svc.BookAsync(new DockAppointment { DoorId = d2.Id, Direction = DockDirection.Outbound, PartnerId = customers[0].Id, Start = t.AddHours(open + 2), End = t.AddHours(open + 3), Plate = "51C-98765", Driver = "Lê Minh Tuấn", Note = "Giao thùng carton 5 lớp" });
    }
}
