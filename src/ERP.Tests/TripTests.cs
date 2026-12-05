using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class TripTests
{
    private readonly ErpFixture _f;
    public TripTests(ErpFixture f) => _f = f;

    [Fact]
    public void RouteKey_TakesLastSegment()
    {
        Assert.Equal("Hải Phòng", TripPlanner.RouteKey("12 Lê Lợi, Ngô Quyền, Hải Phòng"));
        Assert.Equal("(chưa có địa chỉ)", TripPlanner.RouteKey(null)); Assert.Equal("(chưa có địa chỉ)", TripPlanner.RouteKey("  "));
    }

    [Fact]
    public void Planner_GroupsByRoute_PicksSmallestFittingVehicle_AndSplitsWhenTooHeavy()
    {
        var vehicles = new[] { new TripVehicle(1, 1000), new TripVehicle(2, 3000), new TripVehicle(3, 500) };
        // tuyến A 800 kg: xe 1000 là nhỏ nhất đủ tải; tuyến B 2500 kg: xe 3000
        var plan = TripPlanner.Plan(new[] { new TripItem(1, "A", 500), new TripItem(2, "A", 300), new TripItem(3, "B", 2000), new TripItem(4, "B", 500) }, vehicles);
        Assert.Equal(2, plan.Count);
        Assert.Equal(2, plan.First(p => p.Route == "B").VehicleId); Assert.Equal(1, plan.First(p => p.Route == "A").VehicleId);
        Assert.All(plan, p => Assert.False(p.Overloaded));
        // tuyến C 4500 kg vượt xe lớn nhất 3000: tách sang hai xe
        var split = TripPlanner.Plan(new[] { new TripItem(1, "C", 2000), new TripItem(2, "C", 1500), new TripItem(3, "C", 1000) }, new[] { new TripVehicle(1, 3000), new TripVehicle(2, 2000) });
        Assert.Equal(2, split.Count); Assert.Equal(3, split.SelectMany(s => s.Ids).Distinct().Count()); Assert.All(split, s => Assert.True(s.WeightKg <= s.CapacityKg));
        // hết xe: phần còn lại vào chuyến chưa có xe; kiện nặng hơn tải trọng đi riêng và bị đánh dấu quá tải
        var none = TripPlanner.Plan(new[] { new TripItem(1, "D", 900), new TripItem(2, "E", 100) }, new[] { new TripVehicle(1, 500) });
        Assert.Contains(none, p => p.VehicleId == null); Assert.Contains(none, p => p.Overloaded && p.Route == "D");
    }

    [Fact]
    public async Task Flow_CreateDepartComplete_SplitsFreightByWeight_AndGuards()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<TripService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "TR" + tag, Name = "Khách chuyến", IsCustomer = true };
            var item = new Item { Code = "TI" + tag, Name = "Thùng nặng", Type = ItemType.FinishedGood, UnitWeightKg = 2 };
            db.AddRange(cust, item); await db.SaveChangesAsync();
            var wh = await db.Warehouses.FirstAsync();
            async Task<Shipment> Ship(int n, decimal qty, string addr)
            {
                var so = new SalesOrder { Number = $"DBH-R{tag}{n}", CustomerId = cust.Id, WarehouseId = wh.Id, Date = DateTime.Today, DeliveryDate = DateTime.Today, Status = SoStatus.Confirmed };
                var doc = new InventoryDoc { Type = InvDocType.Issue, Date = DateTime.Today, WarehouseId = wh.Id, Origin = DocOrigin.Sales, Reason = "Chuyến", Number = $"PX-R{tag}{n}" };
                doc.Lines.Add(new InventoryDocLine { ItemId = item.Id, Quantity = qty });
                db.AddRange(so, doc); await db.SaveChangesAsync();
                var s = new Shipment { Number = $"VD-R{tag}{n}", InventoryDocId = doc.Id, SalesOrderId = so.Id, Address = addr, Status = ShipmentStatus.Preparing };
                db.Shipments.Add(s); await db.SaveChangesAsync(); return s;
            }
            var s1 = await Ship(1, 100, "1 A, Hải Phòng"); var s2 = await Ship(2, 300, "2 B, Hải Phòng");   // 200 kg + 600 kg
            var w = await svc.WeightsAsync(new[] { s1.Id, s2.Id }); Assert.Equal(200m, w[s1.Id]); Assert.Equal(600m, w[s2.Id]);

            var small = new DeliveryVehicle { Plate = "T" + tag + "S", CapacityKg = 500, RatePerTrip = 100_000, RatePerKm = 5_000 }; var big = new DeliveryVehicle { Plate = "T" + tag + "B", CapacityKg = 1500, RatePerTrip = 200_000, RatePerKm = 6_000, Driver = "Bác Tư" };
            db.AddRange(small, big); await db.SaveChangesAsync();
            var ex = await Assert.ThrowsAsync<BusinessException>(() => svc.CreateAsync(DateTime.Today, small.Id, "Hải Phòng", 100, new[] { s1.Id, s2.Id }));   // 800 kg > 500 kg
            Assert.Contains("vượt tải trọng", ex.Message);
            var trip = await svc.CreateAsync(DateTime.Today, big.Id, "Hải Phòng", 100, new[] { s1.Id, s2.Id });
            Assert.StartsWith("CG", trip.Number); Assert.Equal(800_000m, trip.PlannedFreight);   // 200.000 + 6.000 × 100 km
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateAsync(DateTime.Today, big.Id, "x", 1, new[] { s1.Id }));   // vận đơn đã thuộc chuyến
            await Assert.ThrowsAsync<BusinessException>(() => svc.CompleteAsync(trip.Id, 700_000, null));   // chưa xuất phát

            await svc.DepartAsync(trip.Id); await db.Entry(s1).ReloadAsync();
            Assert.Equal(ShipmentStatus.InTransit, s1.Status); Assert.Equal(big.Plate, s1.VehicleNo); Assert.Equal("Bác Tư", s1.Driver);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CompleteAsync(trip.Id, 700_000, null));   // còn vận đơn chưa giao
            s1.Status = ShipmentStatus.Delivered; s2.Status = ShipmentStatus.Delivered; await db.SaveChangesAsync();
            await svc.CompleteAsync(trip.Id, 1_000_000, "BK-01");
            await db.Entry(s1).ReloadAsync(); await db.Entry(s2).ReloadAsync();
            Assert.Equal(250_000m, s1.Freight); Assert.Equal(750_000m, s2.Freight);   // chia theo khối lượng 200 : 600
            var row = (await svc.RowsAsync(DateTime.Today, DateTime.Today)).First(r => r.Trip.Id == trip.Id);
            Assert.Equal(200_000m, row.Variance); Assert.Equal(25m, row.VariancePct); Assert.Equal(1250m, row.CostPerKg);

            var s3 = await Ship(3, 10, "3 C, Hà Nội"); var t2 = await svc.CreateAsync(DateTime.Today.AddDays(1), small.Id, "Hà Nội", 0, new[] { s3.Id });
            await svc.RemoveShipmentAsync(t2.Id, s3.Id); await svc.AddShipmentAsync(t2.Id, s3.Id);
            await svc.CancelAsync(t2.Id); await db.Entry(s3).ReloadAsync(); Assert.Null(s3.TripId);
            Assert.Contains((await svc.SuggestAsync()), g => g.Ids.Contains(s3.Id));
            cust.DeliveryRoute = "Tuyến Bắc"; await db.SaveChangesAsync();   // tuyến khai ở khách thay cho tuyến theo địa chỉ
            Assert.Contains(await svc.SuggestAsync(), g => g.Route == "Tuyến Bắc" && g.Ids.Contains(s3.Id));
        }
        finally { await tx.RollbackAsync(); }
        foreach (var u in new[] { "/Trips", "/Trips/Vehicles", "/Trips/Report" })
        { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
    }
}
