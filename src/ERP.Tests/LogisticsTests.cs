using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class LogisticsTests
{
    private readonly ErpFixture _f;
    public LogisticsTests(ErpFixture f) => _f = f;

    [Fact]
    public void Quote_UsesHigherOfWeightAndVolume_MinChargeAndFuel()
    {
        var r = new FreightRate { PerKg = 1000, PerCbm = 400_000, MinCharge = 500_000, FuelPct = 10 };
        Assert.Equal(500_000m * 1.1m, LogisticsService.Quote(r, 100, 0.5m));      // dưới cước tối thiểu
        Assert.Equal(2_000_000m * 1.1m, LogisticsService.Quote(r, 2000, 1));      // theo trọng lượng
        Assert.Equal(1_600_000m * 1.1m, LogisticsService.Quote(r, 500, 4));       // theo thể tích
    }

    [Fact]
    public async Task Order_Assign_Track_Pod_Invoice_Release()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<LogisticsService>(); var inv = sp.GetRequiredService<InvoiceService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "VC" + tag, Name = "Khách vận tải " + tag, IsCustomer = true };
            var veh = new DeliveryVehicle { Plate = "VT" + tag, CapacityKg = 1000, Driver = "Tài xế" };
            var old = new DeliveryVehicle { Plate = "OLD" + tag, CapacityKg = 5000 };
            db.AddRange(cust, veh, old); await db.SaveChangesAsync();
            db.VehicleProfiles.AddRange(new VehicleProfile { VehicleId = veh.Id, MaxCbm = 5 }, new VehicleProfile { VehicleId = old.Id, MaxCbm = 50, InspectionExpiry = DateTime.Today.AddDays(-1) });
            var trip = new DeliveryTrip { Number = "T" + tag, Date = DateTime.Today, VehicleId = veh.Id, PlannedFreight = 800_000, ActualFreight = 900_000 };
            var oldTrip = new DeliveryTrip { Number = "O" + tag, Date = DateTime.Today, VehicleId = old.Id };
            var rate = new FreightRate { Name = "Test " + tag, Origin = "A", Destination = "B", PerKg = 1000, PerCbm = 0, MinCharge = 100_000 };
            db.AddRange(trip, oldTrip, rate); await db.SaveChangesAsync();

            TransportOrder New(decimal kg, decimal cbm, int? rateId = null, decimal freight = 0) => new() { CustomerId = cust.Id, Origin = "Kho A", Destination = "Kho B", WeightKg = kg, VolumeCbm = cbm, Pallets = 1, FreightRateId = rateId, Freight = freight, VatRate = 10, RequiredBy = DateTime.Today.AddDays(2) };
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveOrderAsync(new TransportOrder { CustomerId = cust.Id, Origin = "A", Destination = "B" }));
            var o1 = await svc.SaveOrderAsync(New(600, 2, rate.Id));
            Assert.Equal(600_000m, o1.Freight); Assert.Equal(TransportStatus.Booked, o1.Status); Assert.StartsWith("VD", o1.Number);
            var o2 = await svc.SaveOrderAsync(New(600, 1, null, 500_000));
            var o3 = await svc.SaveOrderAsync(New(100, 4, null, 100_000));

            await svc.AssignAsync(o1.Id, trip.Id);
            await Assert.ThrowsAsync<BusinessException>(() => svc.AssignAsync(o2.Id, trip.Id));      // 1200 kg > 1000 kg
            await Assert.ThrowsAsync<BusinessException>(() => svc.AssignAsync(o3.Id, trip.Id));      // 6 m³ > 5 m³
            await Assert.ThrowsAsync<BusinessException>(() => svc.AssignAsync(o2.Id, oldTrip.Id));   // xe hết hạn đăng kiểm
            await Assert.ThrowsAsync<BusinessException>(() => svc.ConfirmPodAsync(o1.Id, "A", null));  // chưa lấy hàng
            await Assert.ThrowsAsync<BusinessException>(() => svc.TrackAsync(o1.Id, TransportStatus.InTransit, null, null)); // phải lấy hàng trước
            await svc.TrackAsync(o1.Id, TransportStatus.PickedUp, "Kho A", null);
            await svc.TrackAsync(o1.Id, TransportStatus.InTransit, "Vinh", null);
            await Assert.ThrowsAsync<BusinessException>(() => svc.TrackAsync(o1.Id, TransportStatus.Delivered, null, null)); // giao phải qua POD
            await Assert.ThrowsAsync<BusinessException>(() => svc.ConfirmPodAsync(o1.Id, " ", null));
            await svc.ConfirmPodAsync(o1.Id, "Nguyễn Văn An", "Đủ hàng");
            await db.Entry(o1).ReloadAsync();
            Assert.Equal(TransportStatus.Delivered, o1.Status); Assert.Equal("Nguyễn Văn An", o1.ReceiverName); Assert.NotNull(o1.PodAt);
            Assert.True(await db.TransportEvents.CountAsync(e => e.OrderId == o1.Id) >= 5);

            var profit = (await svc.TripProfitAsync(DateTime.Today, DateTime.Today)).Single(t => t.Trip.Id == trip.Id);
            Assert.Equal(600_000m, profit.Revenue); Assert.Equal(900_000m, profit.Cost); Assert.Equal(-300_000m, profit.Margin);

            var invoice = await svc.InvoiceOrdersAsync(cust.Id, DateTime.Today);
            Assert.Equal(InvoiceStatus.Draft, invoice.Status); Assert.Single(invoice.Lines); Assert.Equal(600_000m, invoice.Subtotal); Assert.Equal(660_000m, invoice.Total);
            await Assert.ThrowsAsync<BusinessException>(() => svc.InvoiceOrdersAsync(cust.Id, DateTime.Today));   // không lập trùng
            await Assert.ThrowsAsync<BusinessException>(() => svc.CancelOrderAsync(o1.Id, null));
            var full = await db.Invoices.Include(i => i.Lines).FirstAsync(i => i.Id == invoice.Id);
            await inv.DeleteDraftAsync(full);
            Assert.Equal(invoice.Subtotal, (await svc.InvoiceOrdersAsync(cust.Id, DateTime.Today)).Subtotal);   // được lập lại

            await svc.CancelOrderAsync(o3.Id, "Khách hủy");
            Assert.Equal(TransportStatus.Cancelled, await db.TransportOrders.Where(o => o.Id == o3.Id).Select(o => o.Status).SingleAsync());
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task ThirdParty_StorageFee_Invoice_LockAndRelease()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<LogisticsService>(); var inv = sp.GetRequiredService<InvoiceService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var owner = new Partner { Code = "OW" + tag, Name = "Chủ hàng " + tag, IsCustomer = true };
            db.Partners.Add(owner); await db.SaveChangesAsync();
            var g = new ThirdPartyGoods { OwnerId = owner.Id, Sku = "SKU" + tag, Name = "Hàng thử", Unit = "Thùng" };
            var c = new StorageContract { Code = "LK" + tag, CustomerId = owner.Id, PalletDayRate = 1000, InRate = 100, OutRate = 200, VatRate = 10, StartDate = DateTime.Today.AddDays(-10) };
            db.AddRange(g, c); await db.SaveChangesAsync();
            var t = DateTime.Today;

            await Assert.ThrowsAsync<BusinessException>(() => svc.MoveAsync(g.Id, StockMoveKind.Out, t.AddDays(-10), 1, 1, null, null));   // chưa có hàng
            await svc.MoveAsync(g.Id, StockMoveKind.In, t.AddDays(-10), 100, 10, "PNK", null);
            await svc.MoveAsync(g.Id, StockMoveKind.Out, t.AddDays(-5), 40, 4, "PXK", null);
            await Assert.ThrowsAsync<BusinessException>(() => svc.MoveAsync(g.Id, StockMoveKind.Out, t.AddDays(-4), 100, 1, null, null));   // quá tồn
            await Assert.ThrowsAsync<BusinessException>(() => svc.MoveAsync(g.Id, StockMoveKind.In, t.AddDays(1), 1, 1, null, null));      // ngày tương lai
            Assert.Equal(60m, await svc.OnHandAsync(g.Id)); Assert.Equal(6m, await svc.PalletsAsync(owner.Id, t));

            var fee = await svc.CalcFeeAsync(c, t.AddDays(-10), t.AddDays(-1));
            Assert.Equal(80m, fee.PalletDays);            // 5 ngày x 10 + 5 ngày x 6
            Assert.Equal(80_000m, fee.Storage); Assert.Equal(1_000m, fee.InFee); Assert.Equal(800m, fee.OutFee); Assert.Equal(81_800m, fee.Total);

            var invoice = await svc.InvoiceStorageAsync(c.Id, t.AddDays(-1));
            Assert.Equal(3, invoice.Lines.Count); Assert.Equal(81_800m, invoice.Subtotal); Assert.Equal(89_980m, invoice.Total);
            await Assert.ThrowsAsync<BusinessException>(() => svc.InvoiceStorageAsync(c.Id, t.AddDays(-1)));                                   // chưa có kỳ mới
            await Assert.ThrowsAsync<BusinessException>(() => svc.MoveAsync(g.Id, StockMoveKind.In, t.AddDays(-3), 1, 1, null, null));        // kỳ đã tính phí
            Assert.Equal(t, await svc.NextFromAsync(c));

            var full = await db.Invoices.Include(i => i.Lines).FirstAsync(i => i.Id == invoice.Id);
            await inv.DeleteDraftAsync(full);
            Assert.Equal(t.AddDays(-10), await svc.NextFromAsync(c));   // kỳ được tính lại
            Assert.Equal(81_800m, (await svc.InvoiceStorageAsync(c.Id, t.AddDays(-1))).Subtotal);
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Forwarding_Invoice_AndMargin()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<LogisticsService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "GN" + tag, Name = "Khách giao nhận " + tag, IsCustomer = true };
            db.Partners.Add(cust); await db.SaveChangesAsync();
            var j = new ForwardingJob { Number = "GN" + tag, CustomerId = cust.Id, Mode = ForwardMode.Sea, BillNo = "BL" + tag, Origin = "HPH", Destination = "SIN", Revenue = 10_000_000, Cost = 7_500_000, VatRate = 0 };
            var empty = new ForwardingJob { Number = "GE" + tag, CustomerId = cust.Id };
            db.AddRange(j, empty); await db.SaveChangesAsync();
            Assert.Equal(2_500_000m, j.Margin);
            await Assert.ThrowsAsync<BusinessException>(() => svc.InvoiceForwardingAsync(empty.Id, DateTime.Today));   // chưa có doanh thu
            var inv = await svc.InvoiceForwardingAsync(j.Id, DateTime.Today);
            Assert.Equal(10_000_000m, inv.Subtotal); Assert.Contains(j.BillNo!, inv.Lines.Single().Description);
            await Assert.ThrowsAsync<BusinessException>(() => svc.InvoiceForwardingAsync(j.Id, DateTime.Today));
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Pages_DemoData_AndDriverApi()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var url in new[] { "/Logistics", "/Logistics/EditOrder", "/Logistics/Rates", "/Logistics/Fleet", "/Logistics/Stock", "/Logistics/Storage", "/Logistics/Forwarding", "/Logistics/EditJob", "/Logistics/Reports" })
        {
            var r = await admin.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        var demo = await db.TransportOrders.Where(o => o.Number.StartsWith("VD")).ToListAsync();
        Assert.Contains(demo, o => o.Status == TransportStatus.Delivered);
        Assert.True(await db.ThirdPartyMoves.AnyAsync()); Assert.True(await db.ForwardingJobs.AnyAsync(j => j.Number == "GN-DEMO1"));
        var id = demo.First(o => o.Status == TransportStatus.InTransit).Id;
        var detail = await admin.GetAsync($"/Logistics/OrderDetails/{id}");
        Assert.True(detail.IsSuccessStatusCode);
    }
}
