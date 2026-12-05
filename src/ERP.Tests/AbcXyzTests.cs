using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class AbcXyzTests
{
    private readonly ErpFixture _f;
    public AbcXyzTests(ErpFixture f) => _f = f;

    [Fact]
    public void Cv_AndClasses_FollowTheCumulativeValueAndVariability()
    {
        Assert.Equal(0m, AbcXyzService.CvOf(new decimal[] { 10, 10, 10, 10 }));
        Assert.Equal(0m, AbcXyzService.CvOf(new decimal[] { 0, 0 }));
        Assert.True(AbcXyzService.CvOf(new decimal[] { 0, 0, 0, 40 }) > 1.5m);
        Assert.Equal("X", AbcXyzService.XyzOf(0.5m, 0.5m, 1m)); Assert.Equal("Y", AbcXyzService.XyzOf(0.51m, 0.5m, 1m)); Assert.Equal("Z", AbcXyzService.XyzOf(1.01m, 0.5m, 1m));

        var steady = new decimal[] { 10, 10, 10, 10 }; var spiky = new decimal[] { 0, 0, 0, 40 }; var none = new decimal[] { 0, 0, 0, 0 };
        var r = AbcXyzService.Classify(new[] { new AbcInput(1, 800, steady), new AbcInput(2, 100, steady), new AbcInput(3, 50, spiky), new AbcInput(4, 30, steady), new AbcInput(5, 20, none) }, 80, 95, 0.5m, 1m);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, r.Select(x => x.ItemId));
        Assert.Equal(new[] { "A", "B", "B", "C", "C" }, r.Select(x => x.Abc));    // hạng theo giá trị lũy kế trước mặt hàng
        Assert.Equal(100m, r.Last().CumPct);
        Assert.Equal("X", r[0].Xyz); Assert.Equal("Z", r[2].Xyz); Assert.Equal("Z", r[4].Xyz); Assert.Equal(0, r[4].Months);
        Assert.All(AbcXyzService.Strategies, s => Assert.False(string.IsNullOrWhiteSpace(s.Policy))); Assert.Equal(9, AbcXyzService.Strategies.Select(s => s.Cell).Distinct().Count());
    }

    [Fact]
    public async Task Analyze_ReadsPostedIssuesIntoMonthlyDemand()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<AbcXyzService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var wh = new Warehouse { Code = "AB" + tag, Name = "Kho thử ABC" }; db.Warehouses.Add(wh);
            var big = new Item { Code = "AB1" + tag, Name = "Hàng giá trị lớn", Type = ItemType.Merchandise, AvgCost = 1_000_000_000 }; var small = new Item { Code = "AB2" + tag, Name = "Hàng nhỏ", Type = ItemType.Merchandise, AvgCost = 100 };
            db.Items.AddRange(big, small); await db.SaveChangesAsync();
            db.StockLevels.Add(new StockLevel { ItemId = big.Id, WarehouseId = wh.Id, Quantity = 3 });
            for (var m = 0; m < 4; m++)
            {
                var doc = new InventoryDoc { Number = $"AB{tag}{m}", Type = InvDocType.Issue, Status = DocStatus.Posted, Date = DateTime.Today.AddMonths(-m), WarehouseId = wh.Id, Reason = "thử" };
                doc.Lines.Add(new InventoryDocLine { ItemId = big.Id, Quantity = 10, UnitCost = 1_000_000_000, Amount = 10_000_000_000 });
                if (m == 0) doc.Lines.Add(new InventoryDocLine { ItemId = small.Id, Quantity = 40, UnitCost = 100, Amount = 4_000 });
                db.InventoryDocs.Add(doc);
            }
            await db.SaveChangesAsync();
            var rows = await svc.AnalyzeAsync(12);
            var rb = rows.Single(x => x.Item.Id == big.Id); var rs = rows.Single(x => x.Item.Id == small.Id);
            Assert.Equal(40_000_000_000m, rb.Value); Assert.Equal(4, rb.MonthsWithDemand); Assert.Equal(3m, rb.OnHand); Assert.Equal(3_000_000_000m, rb.StockValue);
            Assert.Equal("A", rb.Abc); Assert.Equal("C", rs.Abc); Assert.Equal("Z", rs.Xyz);
            Assert.True(rb.Cv > 0.5m);   // 4 tháng có nhu cầu trong 12 tháng → biến động
        }
        finally { await tx.RollbackAsync(); }
    }
}
