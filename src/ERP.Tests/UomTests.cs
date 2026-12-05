using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.ViewModels;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class UomTests
{
    private readonly ErpFixture _f;
    public UomTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Normalize_ConvertsQtyAndPriceToBaseUnit_AndRejectsUnknownUnit()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..6];
            var it = new Item { Code = "UM" + tag, Name = "Giấy cuộn", Type = ItemType.Material, Unit = "Kg" };
            db.Items.Add(it); await db.SaveChangesAsync();
            db.UomConversions.Add(new UomConversion { ItemId = it.Id, Unit = "Cuộn", Factor = 500 }); await db.SaveChangesAsync();

            var l = new LineInput { ItemId = it.Id, Unit = "Cuộn", Quantity = 3, UnitPrice = 5_000_000 };   // 3 cuộn × 5 triệu/cuộn
            await UomService.NormalizeAsync(db, new[] { l });
            Assert.Equal(1500m, l.Quantity); Assert.Equal(10_000m, l.UnitPrice); Assert.Null(l.Unit);       // 1.500 kg × 10.000 đ/kg
            Assert.Equal(15_000_000m, l.Quantity * l.UnitPrice);

            var same = new LineInput { ItemId = it.Id, Unit = "kg", Quantity = 10, UnitPrice = 9_000 };       // chọn đúng ĐVT cơ bản
            await UomService.NormalizeAsync(db, new[] { same }); Assert.Equal(10m, same.Quantity); Assert.Equal(9_000m, same.UnitPrice);

            var bad = new LineInput { ItemId = it.Id, Unit = "Pallet", Quantity = 1, UnitPrice = 1 };
            await Assert.ThrowsAsync<BusinessException>(() => UomService.NormalizeAsync(db, new[] { bad }));
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task PurchaseOrder_InRolls_IsStoredInKg_AndUnknownUnitIsRefused()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6];
        var (vendorId, whId, itemId) = await _f.WithDbAsync(async db =>
        {
            var v = new Partner { Code = "UV" + tag, Name = "NCC giấy", IsVendor = true }; var it = new Item { Code = "UI" + tag, Name = "Giấy cuộn", Type = ItemType.Material, Unit = "Kg" };
            db.AddRange(v, it); await db.SaveChangesAsync(); db.UomConversions.Add(new UomConversion { ItemId = it.Id, Unit = "Cuộn", Factor = 500 }); await db.SaveChangesAsync();
            return (v.Id, (await db.Warehouses.FirstAsync()).Id, it.Id);
        });
        Task<HttpResponseMessage> Post(string unit) => _f.PostAsync(admin, "/PurchaseOrders/Create", "/PurchaseOrders/Save", ("PartnerId", vendorId.ToString()), ("WarehouseId", whId.ToString()), ("Date", DateTime.Today.ToString("yyyy-MM-dd")), ("DeliveryDate", DateTime.Today.AddDays(7).ToString("yyyy-MM-dd")), ("Note", "UOM " + tag),
            ("Lines[0].ItemId", itemId.ToString()), ("Lines[0].Unit", unit), ("Lines[0].Quantity", "2"), ("Lines[0].UnitPrice", "5000000"), ("Lines[0].VatRate", "10"));
        var bad = await Post("Pallet"); Assert.Equal(HttpStatusCode.OK, bad.StatusCode);   // quay lại form kèm lỗi
        Assert.False(await _f.WithDbAsync(db => db.PurchaseOrders.AnyAsync(p => p.VendorId == vendorId)));
        var ok = await Post("Cuộn"); Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        var po = await _f.WithDbAsync(db => db.PurchaseOrders.Include(p => p.Lines).AsNoTracking().FirstAsync(p => p.VendorId == vendorId));
        var line = Assert.Single(po.Lines); Assert.Equal(1000m, line.Quantity); Assert.Equal(10_000m, line.UnitPrice); Assert.Equal(10_000_000m, po.Subtotal);
    }
}
