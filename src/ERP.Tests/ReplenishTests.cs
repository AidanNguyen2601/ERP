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
public class ReplenishTests
{
    private readonly ErpFixture _f;
    public ReplenishTests(ErpFixture f) => _f = f;

    [Fact]
    public void RoundOrder_AppliesMoqThenMultiple()
    {
        Assert.Equal(0m, ReplenishmentService.RoundOrder(0, 50, 12));
        Assert.Equal(60m, ReplenishmentService.RoundOrder(10, 50, 12));     // MOQ 50 → bội số 12 → 60
        Assert.Equal(72m, ReplenishmentService.RoundOrder(61, 50, 12));
        Assert.Equal(35m, ReplenishmentService.RoundOrder(35, 0, 0));
        Assert.Equal(50m, ReplenishmentService.RoundOrder(20, 50, 0));
    }

    [Fact]
    public void Pick_PrefersCheapest_ThenGrade_ThenLead_AndDropsGradeD()
    {
        VendorOption O(int id, decimal price, int lead, string? g) => new(id, "V" + id, price, lead, g, "");
        Assert.Null(ReplenishmentService.Pick(new List<VendorOption>()));
        Assert.Equal(2, ReplenishmentService.Pick(new[] { O(1, 10_000, 3, "B"), O(2, 9_000, 7, "C") })!.VendorId);        // rẻ hơn rõ rệt
        Assert.Equal(1, ReplenishmentService.Pick(new[] { O(1, 10_000, 5, "A"), O(2, 9_900, 3, "C") })!.VendorId);       // chênh dưới 2% → xếp hạng A
        Assert.Equal(2, ReplenishmentService.Pick(new[] { O(1, 10_000, 9, "B"), O(2, 10_000, 3, "B") })!.VendorId);      // bằng giá, bằng hạng → giao nhanh
        Assert.Equal(1, ReplenishmentService.Pick(new[] { O(1, 12_000, 5, "B"), O(2, 5_000, 3, "D") })!.VendorId);       // hạng D bị loại
        Assert.Equal(2, ReplenishmentService.Pick(new[] { O(1, 12_000, 5, "D"), O(2, 5_000, 3, "D") })!.VendorId);       // chỉ còn hạng D thì vẫn chọn
    }

    [Fact]
    public async Task Suggest_RoundsAndPicksVendor_AndCreatesDraftOrdersPerVendor()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<ReplenishmentService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var va = new Partner { Code = "RA" + tag, Name = "NCC A " + tag, IsVendor = true, Grade = "B" }; var vb = new Partner { Code = "RB" + tag, Name = "NCC B " + tag, IsVendor = true, Grade = "A" };
            var item = new Item { Code = "RI" + tag, Name = "Hàng đặt lại", Type = ItemType.Merchandise, VatRate = 10, MinOrderQty = 50, OrderMultiple = 12 }; var noVendor = new Item { Code = "RN" + tag, Name = "Hàng chưa có NCC", Type = ItemType.Merchandise };
            db.AddRange(va, vb, item, noVendor); await db.SaveChangesAsync();
            var wh = new Warehouse { Code = "RW" + tag, Name = "Kho đặt hàng" }; db.Warehouses.Add(wh); await db.SaveChangesAsync();
            foreach (var it in new[] { item, noVendor })
                for (var k = 1; k <= 3; k++)
                {
                    var doc = new InventoryDoc { Type = InvDocType.Issue, Date = DateTime.Today.AddDays(-10 * k), WarehouseId = wh.Id, Origin = DocOrigin.Manual, Reason = "Xuất thử", Number = $"PX-{it.Code}-{k}", Status = DocStatus.Posted };
                    doc.Lines.Add(new InventoryDocLine { ItemId = it.Id, Quantity = 30 }); db.InventoryDocs.Add(doc);
                }
            db.PurchasePriceLists.AddRange(
                new PurchasePriceList { Code = "PA" + tag, Name = "Giá A", VendorId = va.Id, Lines = { new PurchasePriceLine { ItemId = item.Id, Price = 10_000 } } },
                new PurchasePriceList { Code = "PB" + tag, Name = "Giá B", VendorId = vb.Id, Lines = { new PurchasePriceLine { ItemId = item.Id, Price = 9_000 } } });
            await db.SaveChangesAsync();

            var rows = await svc.SuggestAsync(90, 1.65m, 14);
            var r = Assert.Single(rows, x => x.Base.Item.Id == item.Id);
            Assert.True(r.Base.SuggestQty > 0); Assert.Equal(0m, r.OrderQty % 12); Assert.True(r.OrderQty >= 50 && r.OrderQty >= r.Base.SuggestQty);
            Assert.Equal(vb.Id, r.Best!.VendorId); Assert.Equal(9_000m, r.Best.Price); Assert.Equal(2, r.Options.Count); Assert.Equal(r.OrderQty * 9_000, r.Amount);
            var rn = Assert.Single(rows, x => x.Base.Item.Id == noVendor.Id); Assert.Null(rn.Best);

            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateOrdersAsync(new[] { r }, 0));
            var (orders, skipped) = await svc.CreateOrdersAsync(new[] { r, rn }, wh.Id);
            var po = Assert.Single(orders); Assert.Equal(PoStatus.Draft, po.Status); Assert.Equal(vb.Id, po.VendorId); Assert.Equal(wh.Id, po.WarehouseId);
            var line = Assert.Single(po.Lines); Assert.Equal(r.OrderQty, line.Quantity); Assert.Equal(9_000m, line.UnitPrice); Assert.Equal(r.OrderQty * 9_000 * 1.1m, po.Total);
            Assert.Single(skipped); Assert.Equal(noVendor.Id, skipped[0].Base.Item.Id);
        }
        finally { await tx.RollbackAsync(); }
        var resp = await admin.GetAsync("/Replenish"); Assert.True(resp.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await resp.Content.ReadAsStringAsync()));
    }
}
