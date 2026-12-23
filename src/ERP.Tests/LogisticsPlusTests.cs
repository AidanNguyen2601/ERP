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

/// <summary>Logistics nâng cao: chi phí xe & tài xế, nhà xe thuê ngoài, container & hải quan, điều phối & tra cứu</summary>
[Collection("erp")]
public class LogisticsPlusTests
{
    private readonly ErpFixture _f;
    public LogisticsPlusTests(ErpFixture f) => _f = f;

    [Fact]
    public void ContainerNumber_Iso6346()
    {
        Assert.True(LogisticsPlusService.ValidContainerNo("CSQU3054383"));
        Assert.False(LogisticsPlusService.ValidContainerNo("CSQU3054384"));
        Assert.False(LogisticsPlusService.ValidContainerNo("CSQ13054383"));
        Assert.Equal("Bình Dương", LogisticsPlusService.Region("Lô A2, KCN VSIP, Bình Dương"));
    }

    [Fact]
    public void ContainerCharges_DemDet()
    {
        var today = new DateTime(2026, 12, 20);
        var c = new ContainerUnit { IsImport = true, FreeDemDays = 5, FreeDetDays = 7, DemPerDay = 100_000, DetPerDay = 50_000, DischargedAt = today.AddDays(-10), GatedOutAt = today.AddDays(-2) };
        var r = LogisticsPlusService.Charges(c, today);
        Assert.Equal(9, r.Dem!.Days); Assert.Equal(4, r.Dem.Over); Assert.Equal(400_000m, r.Dem.Amount); Assert.False(r.Dem.Running);
        Assert.Equal(3, r.Det!.Days); Assert.Equal(0m, r.Det.Amount); Assert.True(r.Det.Running); Assert.Equal(4, r.Det.DaysLeft);
        var exp = LogisticsPlusService.Charges(new ContainerUnit { IsImport = false, FreeDetDays = 3, DetPerDay = 10, EmptyPickedAt = today.AddDays(-5) }, today);
        Assert.Equal(6, exp.Det!.Days); Assert.Equal(30m, exp.Det.Amount); Assert.Null(exp.Dem);
    }

    [Fact]
    public async Task Costs_Driver_Carrier_Dispatch_Flow()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<LogisticsPlusService>(); var logi = sp.GetRequiredService<LogisticsService>();
        var inv = sp.GetRequiredService<InvoiceService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cash = await db.CashAccounts.Where(c => c.IsActive && c.Type == CashAccountType.Cash).Select(c => c.Id).FirstAsync();
            var cust = new Partner { Code = "LC" + tag, Name = "Chủ hàng " + tag, IsCustomer = true };
            var carrier = new Partner { Code = "LN" + tag, Name = "Nhà xe " + tag, IsVendor = true };
            var emp = new Employee { Code = "TX" + tag, FullName = "Tài xế " + tag, Department = "Kho vận", IsActive = true };
            var own = new DeliveryVehicle { Plate = "OW" + tag, Driver = "Tài xế " + tag, CapacityKg = 3000 };
            var small = new DeliveryVehicle { Plate = "SM" + tag, CapacityKg = 500 };
            var hired = new DeliveryVehicle { Plate = "HI" + tag, CapacityKg = 5000, IsHired = true, RatePerTrip = 2_000_000 };
            db.AddRange(cust, carrier, emp, own, small, hired); await db.SaveChangesAsync();
            hired.CarrierId = carrier.Id;
            db.VehicleProfiles.Add(new VehicleProfile { VehicleId = own.Id, MaxCbm = 20, DriverEmployeeId = emp.Id, TripPayFixed = 300_000, TripPayPerKm = 1_000 });
            await db.SaveChangesAsync();

            async Task<TransportOrder> Order(string dest, decimal kg, decimal freight) => await logi.SaveOrderAsync(new TransportOrder { CustomerId = cust.Id, Origin = "Kho Long Biên, Hà Nội", Destination = dest, WeightKg = kg, VolumeCbm = 2, Pallets = 1, Freight = freight, RequiredBy = DateTime.Today.AddDays(2) });
            var o1 = await Order("KCN Quế Võ, Bắc Ninh", 1200, 2_000_000);
            var o2 = await Order("TP Bắc Ninh, Bắc Ninh", 800, 1_500_000);
            Assert.NotNull(o1.TrackingCode); Assert.Equal(10, o1.TrackingCode!.Length);

            // Gợi ý gom đơn: 2 đơn Bắc Ninh cùng một xe
            var sug = await svc.SuggestAsync(DateTime.Today);
            var bn = sug.Single(s => s.Region == "Bắc Ninh" && s.Orders.Any(o => o.Id == o1.Id));
            Assert.True(bn.Orders.Any(o => o.Id == o2.Id), string.Join(" | ", sug.Select(s => $"{s.Region}:{s.Vehicle.Plate}({s.Vehicle.CapacityKg}):{string.Join(",", s.Orders.Select(o => o.Number + "/" + o.WeightKg))}")));
            Assert.Contains(bn.Orders, o => o.Id == o2.Id);
            var trip = await svc.CreateTripAsync(DateTime.Today, own.Id, new[] { o1.Id, o2.Id }, "Đi Bắc Ninh", 120);
            Assert.Equal(TransportStatus.Assigned, (await db.TransportOrders.AsNoTracking().SingleAsync(o => o.Id == o1.Id)).Status);
            var o3 = await Order("Cảng Đình Vũ, Hải Phòng", 2500, 4_000_000);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateTripAsync(DateTime.Today, small.Id, new[] { o3.Id }, null, 0));   // vượt tải trọng xe nhỏ

            // GPS và tra cứu
            await svc.RecordPositionAsync(trip.Id, 21.0285m, 105.8542m, 10, 40);
            await Assert.ThrowsAsync<BusinessException>(() => svc.RecordPositionAsync(trip.Id, 95, 0, null, null));
            Assert.Equal(1, await db.VehiclePositions.CountAsync(p => p.TripId == trip.Id));

            // Chi phí xe: công ty chi (phiếu chi), tài xế ứng (quyết toán), tạm ứng
            var fuel = await svc.SaveCostAsync(new VehicleCost { VehicleId = own.Id, TripId = trip.Id, Kind = VehicleCostKind.Fuel, Amount = 1_500_000, Liters = 60, PaidBy = CostPaidBy.Company }, cash);
            Assert.NotNull(fuel.CashVoucherId); Assert.Equal("6272", fuel.AccountCode);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveCostAsync(new VehicleCost { VehicleId = own.Id, Kind = VehicleCostKind.Fuel, Amount = 100, PaidBy = CostPaidBy.Company }, cash));   // thiếu số lít
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveCostAsync(new VehicleCost { VehicleId = own.Id, Kind = VehicleCostKind.Toll, Amount = 100, PaidBy = CostPaidBy.Driver }, null));   // tài xế ứng phải gắn chuyến
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveCostAsync(new VehicleCost { VehicleId = small.Id, TripId = trip.Id, Kind = VehicleCostKind.Toll, Amount = 100, PaidBy = CostPaidBy.Supplier }, null));   // chuyến không phải của xe
            await svc.SaveCostAsync(new VehicleCost { VehicleId = own.Id, TripId = trip.Id, Kind = VehicleCostKind.Toll, Amount = 200_000, PaidBy = CostPaidBy.Driver }, null);
            await svc.SaveCostAsync(new VehicleCost { VehicleId = own.Id, TripId = trip.Id, Kind = VehicleCostKind.Loading, Amount = 100_000, PaidBy = CostPaidBy.Driver }, null);
            var adv = await svc.AdvanceAsync(trip.Id, 500_000, cash);
            Assert.Equal(emp.Id, adv.EmployeeId);
            var claim = await svc.SettleTripAsync(trip.Id);
            Assert.Equal(300_000m, claim.Total); Assert.Equal(ClaimStatus.Submitted, claim.Status);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SettleTripAsync(trip.Id));   // đã quyết toán hết
            var claimed = await db.VehicleCosts.FirstAsync(c => c.ClaimId == claim.Id);
            await Assert.ThrowsAsync<BusinessException>(() => svc.DeleteCostAsync(claimed.Id));

            // Xuất phát, giao xong, hoàn thành chuyến; lãi lỗ xe và lương chuyến
            await Assert.ThrowsAsync<BusinessException>(() => svc.FinishTripAsync(trip.Id, 130, 0));   // chưa xuất phát
            await svc.StartTripAsync(trip.Id);
            await Assert.ThrowsAsync<BusinessException>(() => svc.FinishTripAsync(trip.Id, 130, 0));   // còn đơn chưa giao
            foreach (var o in new[] { o1, o2 }) { await logi.TrackAsync(o.Id, TransportStatus.PickedUp, null, null); await logi.ConfirmPodAsync(o.Id, "Người nhận", null); }
            await svc.FinishTripAsync(trip.Id, 130, 0);
            var prof = (await svc.VehicleProfitAsync(DateTime.Today, DateTime.Today)).Single(r => r.Vehicle.Id == own.Id);
            Assert.Equal(3_500_000m, prof.Revenue); Assert.Equal(1_800_000m, prof.Costs); Assert.Equal(300_000m + 130_000m, prof.DriverPay); Assert.Equal(46.2m, prof.LitersPer100Km);
            Assert.Equal(430_000m, (await svc.DriverPayAsync(DateTime.Today, DateTime.Today)).Single(r => r.Employee?.Id == emp.Id).Pay);

            // Nhà xe thuê ngoài: giá cước, giao đơn, xe thuê theo chuyến, bảng kê → hóa đơn mua nháp; xóa hóa đơn thì lập lại được
            await svc.SaveCarrierRateAsync(new CarrierRate { CarrierId = carrier.Id, Origin = "Hà Nội", Destination = "Hải Phòng", PerTrip = 1_000_000, PerKg = 600, MinCharge = 1_500_000, VatRate = 8 });
            var quotes = await svc.CarrierQuotesAsync(o3);
            Assert.Equal(2_500_000m, quotes.Single(q => q.Rate.CarrierId == carrier.Id).Cost);   // 1.000.000 + 2.500 kg × 600
            var sub = await svc.SubcontractAsync(o3.Id, carrier.Id, null);
            Assert.Equal(2_500_000m, sub.BuyCost); Assert.Equal(TransportStatus.Assigned, sub.Status);
            await Assert.ThrowsAsync<BusinessException>(() => logi.AssignAsync(o3.Id, trip.Id));   // đã giao nhà xe
            await logi.TrackAsync(o3.Id, TransportStatus.PickedUp, null, null); await logi.ConfirmPodAsync(o3.Id, "Kho cảng", null);
            var o4 = await Order("Cảng Đình Vũ, Hải Phòng", 3000, 4_500_000);
            var ht = await svc.CreateTripAsync(DateTime.Today, hired.Id, new[] { o4.Id }, "Hải Phòng", 110);
            await svc.StartTripAsync(ht.Id);
            await logi.TrackAsync(o4.Id, TransportStatus.PickedUp, null, null); await logi.ConfirmPodAsync(o4.Id, "Kho cảng", null);
            await svc.FinishTripAsync(ht.Id, 110, 2_800_000);

            var due = (await svc.CarrierDueAsync(DateTime.Today)).Single(d => d.Carrier.Id == carrier.Id);
            Assert.Single(due.Orders); Assert.Single(due.Trips); Assert.Equal(5_300_000m, due.Amount);
            var bill = await svc.BillCarrierAsync(carrier.Id, DateTime.Today);
            var pinv = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == bill.InvoiceId);
            Assert.Equal(InvoiceDirection.Purchase, pinv.Direction); Assert.Equal(InvoiceStatus.Draft, pinv.Status); Assert.Equal(5_300_000m, pinv.Subtotal); Assert.Equal(2, pinv.Lines.Count);
            Assert.DoesNotContain(await svc.CarrierDueAsync(DateTime.Today), d => d.Carrier.Id == carrier.Id);
            await inv.DeleteDraftAsync(pinv);
            Assert.Equal(5_300_000m, (await svc.CarrierDueAsync(DateTime.Today)).Single(d => d.Carrier.Id == carrier.Id).Amount);

            var modes = (await svc.ModeMarginAsync(DateTime.Today, DateTime.Today)).ToDictionary(m => m.Mode);
            Assert.True(modes["Giao nhà xe"].Orders >= 1 && modes["Xe thuê theo chuyến"].Orders >= 1 && modes["Xe công ty"].Orders >= 2);

            // Container & hải quan
            var job = new ForwardingJob { Number = "GN" + tag, CustomerId = cust.Id, Mode = ForwardMode.Sea, Status = ForwardStatus.Arrived };
            db.ForwardingJobs.Add(job); await db.SaveChangesAsync();
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveContainerAsync(new ContainerUnit { JobId = job.Id, ContainerNo = "CSQU3054384", SizeType = "40HC" }));
            var cu = await svc.SaveContainerAsync(new ContainerUnit { JobId = job.Id, ContainerNo = "csqu 305438-3", SizeType = "40hc", FreeDemDays = 3, DemPerDay = 1_000_000 });
            Assert.Equal("CSQU3054383", cu.ContainerNo);
            await svc.ContainerEventAsync(cu.Id, ContainerStatus.Discharged, DateTime.Now.AddDays(-5));
            await Assert.ThrowsAsync<BusinessException>(() => svc.ContainerEventAsync(cu.Id, ContainerStatus.GatedIn, DateTime.Now));   // không lùi bước
            var row = (await svc.ContainersAsync(job.Id)).Single();
            Assert.True(row.Dem!.Running); Assert.Equal(6, row.Dem.Days); Assert.Equal(3_000_000m, row.Dem.Amount);
            await svc.SaveDeclarationAsync(new CustomsDeclaration { JobId = job.Id, DeclarationNo = "106123456789", RegisteredAt = DateTime.Today.AddDays(-1), Channel = CustomsChannel.Yellow, ClearedAt = DateTime.Today, DutyAmount = 5_000_000 });
            var j2 = await db.ForwardingJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id);
            Assert.Equal(ForwardStatus.Cleared, j2.Status); Assert.Equal("106123456789", j2.CustomsNo);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveDeclarationAsync(new CustomsDeclaration { JobId = job.Id, DeclarationNo = "ABC" }));
            var docs = await svc.DocumentsAsync(job.Id);
            Assert.Equal(LogisticsPlusService.DefaultDocuments.Length, docs.Count);
            await svc.SetDocumentAsync(docs[0].Id, true, "HĐ-01");
            Assert.True((await db.ShipmentDocuments.AsNoTracking().SingleAsync(d => d.Id == docs[0].Id)).Received);
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Pages_PublicTracking_DriverApi_AndAccess()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var url in new[] { "/Transport/Dispatch", "/Transport/Costs", "/Transport/Carriers", "/Transport/Containers", "/Logistics/Fleet" })
        {
            var r = await admin.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        var (orderId, code, jobId, tripId) = await _f.WithDbAsync(async db =>
        {
            var o = await db.TransportOrders.OrderBy(x => x.Id).FirstAsync(x => x.Status == TransportStatus.InTransit);
            var job = await db.ForwardingJobs.OrderBy(x => x.Id).FirstAsync();
            return (o.Id, o.TrackingCode, job.Id, o.TripId);
        });
        Assert.True((await admin.GetAsync($"/Logistics/OrderDetails/{orderId}")).IsSuccessStatusCode);
        Assert.True((await admin.GetAsync($"/Transport/Job/{jobId}")).IsSuccessStatusCode);
        Assert.True(await _f.WithDbAsync(db => db.VehicleCosts.AnyAsync(c => c.ClaimId != null)), "Dữ liệu mẫu: quyết toán chuyến");
        Assert.True(await _f.WithDbAsync(db => db.ContainerUnits.CountAsync()) >= 2, "Dữ liệu mẫu: container");
        Assert.True(await _f.WithDbAsync(db => db.TransportOrders.AnyAsync(o => o.CarrierId != null)), "Dữ liệu mẫu: giao nhà xe");
        code ??= await _f.WithDbAsync(db => db.TransportOrders.Where(x => x.Id == orderId).Select(x => x.TrackingCode).SingleAsync());
        Assert.NotNull(code);

        // Trang tra cứu công khai: không cần đăng nhập, không lộ giá cước
        var anon = _f.NewClient();
        var page = WebUtility.HtmlDecode(await anon.GetStringAsync($"/Track?code={code}"));
        Assert.Contains("Đang vận chuyển", page);
        var freight = await _f.WithDbAsync(db => db.TransportOrders.Where(x => x.Id == orderId).Select(x => x.Freight).SingleAsync());
        Assert.DoesNotContain(freight.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")), page);
        Assert.Contains("Không tìm thấy", WebUtility.HtmlDecode(await anon.GetStringAsync("/Track?code=ZZZZZZZZZZ")));

        // App tài xế gửi vị trí
        var api = _f.NewClient();
        var login = await api.PostAsJsonAsync("/api/mobile/login", new { username = "admin", password = "Abc@123" });
        api.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        var list = await api.GetFromJsonAsync<JsonElement>("/api/mobile/driver");
        Assert.Contains(list.EnumerateArray(), o => o.TryGetProperty("tripId", out var t) && t.ValueKind == JsonValueKind.Number);
        var ok = await api.PostAsJsonAsync("/api/mobile/driver/location", new { tripId = tripId, latitude = 20.86m, longitude = 106.68m, accuracy = 8m, speed = 45m });
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsJsonAsync("/api/mobile/driver/location", new { tripId = tripId, latitude = 200m, longitude = 0m })).StatusCode);
        Assert.Contains("openstreetmap", await anon.GetStringAsync($"/Track?code={code}"));

        var prod = await _f.LoginAsync("sanxuat");
        var denied = await prod.GetAsync("/Transport/Dispatch");
        Assert.True(denied.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect && denied.Headers.Location?.ToString().Contains("AccessDenied") == true, $"{(int)denied.StatusCode} {denied.Headers.Location}");
    }
}
