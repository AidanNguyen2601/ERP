using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class MarginGuardTests
{
    private readonly ErpFixture _f;
    public MarginGuardTests(ErpFixture f) => _f = f;

    [Fact]
    public void LowMargin_FlagsBelowThreshold_AndSkipsItemsWithoutCost()
    {
        var a = new Item { Id = 1, Code = "A", Name = "A", AvgCost = 100 }; var b = new Item { Id = 2, Code = "B", Name = "B", AvgCost = 0 }; var c = new Item { Id = 3, Code = "C", Name = "C", AvgCost = 100 };
        var items = new Dictionary<int, Item> { [1] = a, [2] = b, [3] = c };
        var lines = new[] { new SalesOrderLine { ItemId = 1, Quantity = 1, UnitPrice = 90 }, new SalesOrderLine { ItemId = 2, Quantity = 1, UnitPrice = 1 }, new SalesOrderLine { ItemId = 3, Quantity = 1, UnitPrice = 120, DiscountPct = 10 } };   // C: giá sau chiết khấu 108
        var below = SalesService.LowMargin(lines, items, 0);
        Assert.Equal("A", Assert.Single(below).ItemCode); Assert.Equal(-11.1m, below[0].MarginPct);
        var under10 = SalesService.LowMargin(lines, items, 10);
        Assert.Equal(new[] { "A", "C" }, under10.Select(x => x.ItemCode).ToArray());   // C lãi 7,4% < 10%
    }

    [Fact]
    public async Task Confirm_WarnMode_Warns_BlockMode_NeedsOverride_OffMode_Silent()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..6]; var set = sp.GetRequiredService<SettingsService>(); var svc = sp.GetRequiredService<SalesService>();
            var cust = new Partner { Code = "MC" + tag, Name = "Khách margin", IsCustomer = true }; var it = new Item { Code = "MI" + tag, Name = "Hàng lỗ", Type = ItemType.Merchandise, AvgCost = 1000, SalePrice = 800 };
            db.AddRange(cust, it); await db.SaveChangesAsync(); var wh = await db.Warehouses.FirstAsync();
            async Task<SalesOrder> NewSo()
            {
                var so = new SalesOrder { Number = "DBH-M" + Guid.NewGuid().ToString("N")[..6], CustomerId = cust.Id, WarehouseId = wh.Id, Date = DateTime.Today, DeliveryDate = DateTime.Today.AddDays(3), Status = SoStatus.Draft };
                so.Lines.Add(new SalesOrderLine { ItemId = it.Id, Quantity = 1, UnitPrice = 800, VatRate = 10 }); SalesService.Recalc(so);
                db.SalesOrders.Add(so); await db.SaveChangesAsync(); return so;
            }
            await set.SetAsync("Sales.MarginGuard", "warn"); await set.SetAsync("Sales.MinMarginPct", "0");
            var w = await svc.ConfirmAsync(await NewSo(), false); Assert.Contains("Bán dưới giá vốn", w);

            await set.SetAsync("Sales.MarginGuard", "block");
            var blocked = await NewSo();
            var ex = await Assert.ThrowsAsync<BusinessException>(() => svc.ConfirmAsync(blocked, false)); Assert.Contains("Ban Giám đốc", ex.Message);
            Assert.Contains("Đã được duyệt", await svc.ConfirmAsync(await NewSo(), true));

            await set.SetAsync("Sales.MarginGuard", "off");
            Assert.Null(await svc.ConfirmAsync(await NewSo(), false));
        }
        finally { await tx.RollbackAsync(); }
    }
}
