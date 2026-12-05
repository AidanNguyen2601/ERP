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
public class ConsignmentTests
{
    private readonly ErpFixture _f;
    public ConsignmentTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Flow_SendSellOutReturn_MovesStockAndOnlySalePostsRevenue()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<ConsignmentService>(); var inv = sp.GetRequiredService<InventoryService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "KG" + tag, Name = "Đại lý ký gửi", IsCustomer = true };
            var item = new Item { Code = "KI" + tag, Name = "Hàng ký gửi", Type = ItemType.Merchandise, SalePrice = 100_000, AvgCost = 60_000 };
            var lotItem = new Item { Code = "KL" + tag, Name = "Hàng theo serial", Type = ItemType.Merchandise, TrackMode = TrackMode.Serial }; var batchItem = new Item { Code = "KB" + tag, Name = "Hàng theo lô", Type = ItemType.Merchandise, TrackMode = TrackMode.Lot, AvgCost = 1000 };
            db.AddRange(cust, item, lotItem, batchItem); await db.SaveChangesAsync();
            var main = new Warehouse { Code = "KM" + tag, Name = "Kho chính thử" }; db.Warehouses.Add(main); await db.SaveChangesAsync();
            db.StockLevels.Add(new StockLevel { ItemId = item.Id, WarehouseId = main.Id, Quantity = 100 }); await db.SaveChangesAsync();

            // hàng theo serial: phải nhập đúng các số serial đang có ở kho xuất
            await Assert.ThrowsAsync<BusinessException>(() => svc.SendAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(lotItem.Id, 1) }));   // thiếu serial
            foreach (var sn in new[] { "S1", "S2", "S3" }) db.StockLots.Add(new StockLot { ItemId = lotItem.Id, WarehouseId = main.Id, LotNo = tag + sn, Quantity = 1, UnitCost = 500 });
            db.StockLevels.Add(new StockLevel { ItemId = lotItem.Id, WarehouseId = main.Id, Quantity = 3 }); lotItem.AvgCost = 500; lotItem.SalePrice = 900; await db.SaveChangesAsync();
            await Assert.ThrowsAsync<BusinessException>(() => svc.SendAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(lotItem.Id, 0, 0, new[] { tag + "S9" }) }));   // serial không có
            await Assert.ThrowsAsync<BusinessException>(() => svc.SendAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(lotItem.Id, 0, 0, new[] { tag + "S1", tag + "s1" }) }));   // nhập trùng
            await svc.SendAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(lotItem.Id, 99, 0, new[] { tag + "S1", tag + "S2" }) });   // số lượng lấy theo số serial
            var cwS = await db.Warehouses.FirstAsync(w => w.ConsignmentPartnerId == cust.Id);
            Assert.Equal(2m, await db.StockLots.Where(l => l.WarehouseId == cwS.Id && l.ItemId == lotItem.Id).SumAsync(l => l.Quantity)); Assert.Equal(1m, await db.StockLots.Where(l => l.WarehouseId == main.Id && l.ItemId == lotItem.Id).SumAsync(l => l.Quantity));
            Assert.Equal(new[] { tag + "S1", tag + "S2" }, (await svc.PositionAsync(cust.Id)).Single(x => x.Item.Id == lotItem.Id).Serials);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SellOutAsync(cust.Id, DateTime.Today, new[] { new ConsignLine(lotItem.Id, 0, 0, new[] { tag + "S3" }) }, true));   // S3 còn ở kho mình, không ở khách
            var (soS, _) = await svc.SellOutAsync(cust.Id, DateTime.Today, new[] { new ConsignLine(lotItem.Id, 0, 900, new[] { tag + "S1" }) }, true);
            Assert.Equal(0m, await db.StockLots.Where(l => l.WarehouseId == cwS.Id && l.LotNo == tag + "S1").SumAsync(l => l.Quantity)); Assert.Equal(1m, await db.StockLots.Where(l => l.WarehouseId == cwS.Id && l.LotNo == tag + "S2").SumAsync(l => l.Quantity));
            await svc.ReturnAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(lotItem.Id, 0, 0, new[] { tag + "S2" }) });
            Assert.Equal(2m, await db.StockLots.Where(l => l.WarehouseId == main.Id && l.ItemId == lotItem.Id).SumAsync(l => l.Quantity)); Assert.Empty((await svc.PositionAsync(cust.Id)).Single(x => x.Item.Id == lotItem.Id).Serials ?? new List<string>());
            db.StockLevels.Add(new StockLevel { ItemId = batchItem.Id, WarehouseId = main.Id, Quantity = 20 }); db.StockLots.Add(new StockLot { ItemId = batchItem.Id, WarehouseId = main.Id, LotNo = "L1", Quantity = 20, UnitCost = 1000, ExpiryDate = DateTime.Today.AddDays(200) }); await db.SaveChangesAsync();
            await svc.SendAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(batchItem.Id, 5) });   // hàng theo lô gửi được, lô đi theo
            var cwLot = await db.Warehouses.FirstAsync(w => w.ConsignmentPartnerId == cust.Id); Assert.Equal(5m, await db.StockLots.Where(l => l.WarehouseId == cwLot.Id && l.ItemId == batchItem.Id && l.LotNo == "L1").SumAsync(l => l.Quantity)); Assert.Equal(15m, await db.StockLots.Where(l => l.WarehouseId == main.Id && l.ItemId == batchItem.Id).SumAsync(l => l.Quantity));
            await Assert.ThrowsAsync<BusinessException>(() => svc.SendAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(item.Id, 500) }));      // không đủ tồn
            await svc.SendAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(item.Id, 40) });
            var cw = await db.Warehouses.FirstAsync(w => w.ConsignmentPartnerId == cust.Id);
            var on = await inv.OnHandAsync(main.Id, new[] { item.Id }); var onC = await inv.OnHandAsync(cw.Id, new[] { item.Id });
            Assert.Equal(60m, on[item.Id]); Assert.Equal(40m, onC[item.Id]);

            var rev0 = await RevenueAsync(db);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SellOutAsync(cust.Id, DateTime.Today, new[] { new ConsignLine(item.Id, 41) }, true));   // báo bán quá số ký gửi
            var (so, invoice) = await svc.SellOutAsync(cust.Id, DateTime.Today, new[] { new ConsignLine(item.Id, 10, 120_000) }, true);
            Assert.Equal(cw.Id, so.WarehouseId); Assert.Equal(InvoiceStatus.Draft, invoice.Status); Assert.Equal(1_200_000m, invoice.Subtotal);
            Assert.Equal(30m, (await inv.OnHandAsync(cw.Id, new[] { item.Id }))[item.Id]);
            Assert.Equal(rev0, await RevenueAsync(db));   // hóa đơn nháp chưa ghi doanh thu

            var row = Assert.Single(await svc.PositionAsync(cust.Id), x => x.Item.Id == item.Id);
            Assert.Equal(40m, row.Sent); Assert.Equal(10m, row.Sold); Assert.Equal(30m, row.OnHand); Assert.Equal(1_800_000m, row.Value); Assert.Equal(0, row.IdleDays); Assert.False(row.Idle);
            var later = Assert.Single(await svc.PositionAsync(cust.Id, DateTime.Today.AddDays(70)), x => x.Item.Id == item.Id); Assert.True(later.Idle);   // 70 ngày không bán ≥ 60

            await svc.ReturnAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(item.Id, 30) });
            Assert.Equal(90m, (await inv.OnHandAsync(main.Id, new[] { item.Id }))[item.Id]);
            await Assert.ThrowsAsync<BusinessException>(() => svc.ReturnAsync(cust.Id, main.Id, DateTime.Today, new[] { new ConsignLine(item.Id, 1) }));   // hết hàng tại khách
            Assert.Equal(30m, Assert.Single(await svc.PositionAsync(cust.Id), x => x.Item.Id == item.Id).Returned);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SendAsync(cust.Id, cw.Id, DateTime.Today, new[] { new ConsignLine(item.Id, 1) }));   // kho xuất không được là kho ký gửi
        }
        finally { await tx.RollbackAsync(); }
        foreach (var u in new[] { "/Consignment" })
        { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
    }

    private static async Task<decimal> RevenueAsync(ErpDbContext db) =>
        await db.JournalLines.Where(l => l.JournalEntry!.Status == DocStatus.Posted && l.Account!.Code.StartsWith("511")).SumAsync(l => (decimal?)(l.Credit - l.Debit)) ?? 0;
}
