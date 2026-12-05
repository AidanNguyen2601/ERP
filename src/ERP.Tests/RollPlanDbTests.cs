using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class RollPlanDbTests
{
    private readonly ErpFixture _f;
    public RollPlanDbTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Demand_UsesOpenOrders_MinusStockAndOpenProduction_AndPageRenders()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var rpt = sp.GetRequiredService<MfgReportService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "RC" + tag, Name = "Khách ghép", IsCustomer = true };
            var flute = new PackFlute { Code = "R" + tag, Name = "Sóng thử", MediumLayers = 1, TakeUp = 1.3m };
            var liner = new PackPaper { Code = "RL" + tag, Name = "Mặt", Role = PaperRole.Liner, Gsm = 150, PricePerKg = 10000 }; var medium = new PackPaper { Code = "RM" + tag, Name = "Sóng", Role = PaperRole.Medium, Gsm = 100, PricePerKg = 9000 };
            var fg = new Item { Code = "RF" + tag, Name = "Thùng ghép", Type = ItemType.FinishedGood };
            db.AddRange(cust, flute, liner, medium, fg); await db.SaveChangesAsync();
            var wh = await db.Warehouses.FirstAsync();
            var so = new SalesOrder { Number = "DBH-R" + tag, CustomerId = cust.Id, WarehouseId = wh.Id, Date = DateTime.Today, DeliveryDate = DateTime.Today.AddDays(7), Status = SoStatus.Confirmed };
            so.Lines.Add(new SalesOrderLine { ItemId = fg.Id, Quantity = 1000, UnitPrice = 10000, VatRate = 10, DeliveredQty = 100 });
            db.SalesOrders.Add(so); await db.SaveChangesAsync();
            db.PackQuotes.Add(new PackQuote { Number = "BGB-R" + tag, CustomerId = cust.Id, ProductName = "Thùng ghép", FluteId = flute.Id, LinerPaperId = liner.Id, MediumPaperId = medium.Id, Quantity = 1000, EffectiveWastePct = 10, SheetWidthMm = 550, SheetLengthMm = 1400, ItemId = fg.Id, SalesOrderId = so.Id, Status = PackQuoteStatus.Converted });
            await db.SaveChangesAsync();

            var d = Assert.Single(await rpt.RollDemandsAsync(), x => x.Label.StartsWith("DBH-R" + tag));
            Assert.Equal(990m, d.Sheets);   // (1000 − 100 đã giao) × 1,10 hao hụt, chưa có tồn và lệnh đang mở
            Assert.Equal(550m, d.WidthMm); Assert.Contains(flute.Code, d.Board); Assert.Equal(so.DeliveryDate, d.Due);

            db.StockLevels.Add(new StockLevel { ItemId = fg.Id, WarehouseId = wh.Id, Quantity = 300 }); await db.SaveChangesAsync();
            Assert.Equal(660m, Assert.Single(await rpt.RollDemandsAsync(), x => x.Label.StartsWith("DBH-R" + tag)).Sheets);   // (900 − 300) × 1,10

            so.Status = SoStatus.Cancelled; await db.SaveChangesAsync();
            Assert.DoesNotContain(await rpt.RollDemandsAsync(), x => x.Label.StartsWith("DBH-R" + tag));
        }
        finally { await tx.RollbackAsync(); }
        foreach (var u in new[] { "/MfgWorkflow/RollPlan", "/MfgWorkflow/RollPlan?export=true" })
        { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
    }
}
