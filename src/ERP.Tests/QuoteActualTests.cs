using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class QuoteActualTests
{
    private readonly ErpFixture _f;
    public QuoteActualTests(ErpFixture f) => _f = f;

    [Fact]
    public void Record_ComputesVarianceAndMargin()
    {
        var r = new MfgReportService.QuoteActual("L1", 1, "K", "I", "B1", 1000, 6000, 2000, 500, 7000, 2500, 11000);
        Assert.Equal(8500m, r.QuotedCost); Assert.Equal(10000m, r.ActualCost); Assert.Equal(1500m, r.Variance); Assert.Equal(17.6m, r.VariancePct);
        Assert.Equal(9.1m, r.MarginPct); Assert.Equal(1_000_000m, r.ProfitTotal);
        Assert.True(new MfgReportService.QuoteActual("L2", 2, "K", "I", "B", 10, 6000, 2000, 0, 9000, 3000, 10000).MarginPct < 0);
    }

    [Fact]
    public async Task Report_MatchesCompletedOrderToQuote_AndPagesRender()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var rpt = sp.GetRequiredService<MfgReportService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "QA" + tag, Name = "Khách QA" + tag, IsCustomer = true };
            var flute = new PackFlute { Code = "Q" + tag, Name = "Sóng", MediumLayers = 1, TakeUp = 1.3m };
            var liner = new PackPaper { Code = "QL" + tag, Name = "Mặt", Role = PaperRole.Liner, Gsm = 150, PricePerKg = 10000 }; var medium = new PackPaper { Code = "QM" + tag, Name = "Sóng", Role = PaperRole.Medium, Gsm = 100, PricePerKg = 9000 };
            var fg = new Item { Code = "QF" + tag, Name = "Thùng", Type = ItemType.FinishedGood };
            db.AddRange(cust, flute, liner, medium, fg); await db.SaveChangesAsync();
            var wh = await db.Warehouses.FirstAsync();
            var so = new SalesOrder { Number = "DBH-Q" + tag, CustomerId = cust.Id, WarehouseId = wh.Id, Date = DateTime.Today, DeliveryDate = DateTime.Today.AddDays(7), Status = SoStatus.Confirmed };
            so.Lines.Add(new SalesOrderLine { ItemId = fg.Id, Quantity = 1000, UnitPrice = 10000, VatRate = 10 });
            db.SalesOrders.Add(so); await db.SaveChangesAsync();
            db.PackQuotes.Add(new PackQuote { Number = "BGB-Q" + tag, CustomerId = cust.Id, ProductName = "Thùng", FluteId = flute.Id, LinerPaperId = liner.Id, MediumPaperId = medium.Id, Quantity = 1000, ItemId = fg.Id, SalesOrderId = so.Id, Status = PackQuoteStatus.Converted,
                MaterialCost = 5000, InkCost = 500, ConversionCost = 2000, ToolingPerUnit = 0, UnitCost = 7500, UnitPrice = 10000 });
            var bom = new Bom { Code = "BQ" + tag, FinishedItemId = fg.Id, OutputQuantity = 1 }; db.Boms.Add(bom); await db.SaveChangesAsync();
            var po = new ProductionOrder { Number = "SX-Q" + tag, ItemId = fg.Id, Quantity = 1000, CompletedQty = 1000, SalesOrderId = so.Id, BomId = bom.Id, Status = ProductionStatus.Completed, CompletedDate = DateTime.Today,
                MaterialCost = 8_000_000, LaborCost = 2_000_000, OverheadCost = 1_000_000, MaterialWarehouseId = wh.Id, FinishedWarehouseId = wh.Id };
            var other = new ProductionOrder { Number = "SX-X" + tag, ItemId = fg.Id, Quantity = 10, CompletedQty = 10, BomId = bom.Id, Status = ProductionStatus.Completed, CompletedDate = DateTime.Today, MaterialWarehouseId = wh.Id, FinishedWarehouseId = wh.Id };
            db.ProductionOrders.AddRange(po, other); await db.SaveChangesAsync();

            var so2 = new SalesOrder { Number = "DBH-N" + tag, CustomerId = cust.Id, WarehouseId = wh.Id, Date = DateTime.Today, DeliveryDate = DateTime.Today, Status = SoStatus.Confirmed }; so2.Lines.Add(new SalesOrderLine { ItemId = fg.Id, Quantity = 10, UnitPrice = 20_000, VatRate = 10 }); db.SalesOrders.Add(so2); await db.SaveChangesAsync();
            db.ProductionOrders.Add(new ProductionOrder { Number = "SX-N" + tag, ItemId = fg.Id, Quantity = 10, CompletedQty = 10, SalesOrderId = so2.Id, BomId = bom.Id, Status = ProductionStatus.Completed, CompletedDate = DateTime.Today, MaterialCost = 100_000, LaborCost = 20_000, OverheadCost = 10_000, MaterialWarehouseId = wh.Id, FinishedWarehouseId = wh.Id }); await db.SaveChangesAsync();
            var rows = await rpt.QuoteActualsAsync(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));
            var r = Assert.Single(rows, x => x.Order == po.Number);
            Assert.DoesNotContain(rows, x => x.Order == other.Number);   // lệnh không gắn đơn bán thì không so
            Assert.Equal(7500m, r.QuotedCost); Assert.Equal(11000m, r.ActualCost); Assert.Equal(3500m, r.Variance); Assert.Equal(10000m, r.Price);
            var nq = Assert.Single(rows, x => x.Order == "SX-N" + tag); Assert.False(nq.HasQuote); Assert.Equal(13_000m, nq.ActualCost); Assert.Equal(35m, nq.MarginPct); Assert.Equal(0m, nq.Variance);   // lệnh không có báo giá: chỉ có lãi lỗ thực tế
            Assert.Equal(-10.0m, r.MarginPct); Assert.Equal(-1_000_000m, r.ProfitTotal);
        }
        finally { await tx.RollbackAsync(); }
        foreach (var u in new[] { "/MfgWorkflow/QuoteActual", "/MfgWorkflow/QuoteActual?export=true", "/MfgWorkflow/QuoteActualByCustomer", "/MfgWorkflow/QuoteActualByCustomer?export=true" })
        { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
    }
}
