using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class PackagingTests
{
    private readonly ErpFixture _f;
    public PackagingTests(ErpFixture f) => _f = f;

    private static (PackQuote Q, PackPaper Liner, PackPaper Medium, PackFlute Flute) Sample() => (
        new PackQuote { LengthMm = 400, WidthMm = 300, HeightMm = 250, Colors = 2, DieCut = false, Glued = true, Quantity = 1000, WastePct = 5, MarginPct = 20, ToolingCost = 500_000 },
        new PackPaper { Role = PaperRole.Liner, Gsm = 150, PricePerKg = 14_000 }, new PackPaper { Role = PaperRole.Medium, Gsm = 100, PricePerKg = 9_500 },
        new PackFlute { MediumLayers = 1, TakeUp = 1.42m });

    [Fact]
    public void Calc_SheetSize_Weight_AndCost_FollowTheFormula()
    {
        var (q, liner, medium, flute) = Sample();
        var c = PackagingService.Calc(q, liner, medium, flute, PackRates.Default);
        Assert.Equal(1435m, c.SheetLengthMm);   // 2×(400+300) + 35
        Assert.Equal(560m, c.SheetWidthMm);     // 300 + 250 + 10
        Assert.Equal(0.8036m, c.AreaM2);
        Assert.InRange(c.LinerKg, 0.2410m, 0.2411m);    // 0,8036 × 2 lớp × 150 g
        Assert.InRange(c.MediumKg, 0.1141m, 0.1142m);   // 0,8036 × 1 lớp × 100 g × 1,42
        var material = (0.8036m * 2 * 150 / 1000 * 14_000 + 0.8036m * 100 * 1.42m / 1000 * 9_500) * 1.05m;
        Assert.InRange(c.MaterialCost, Math.Round(material, 0) - 1, Math.Round(material, 0) + 1);
        Assert.Equal(Math.Round(2 * 0.8036m * 1500, 0), c.InkCost);                                  // 2 màu
        Assert.Equal(Math.Round(0.8036m * 2500 + 200, 0), c.ConversionCost);                        // chạy sóng + dán, không bế
        Assert.Equal(500m, c.ToolingPerUnit);                                                         // 500.000 / 1.000
        Assert.Equal(Math.Round(c.UnitCost * 1.2m, 0), c.UnitPrice);
    }

    [Fact]
    public void Calc_MoreLayers_DieCut_AndMargin_RaiseCost()
    {
        var (q, liner, medium, flute) = Sample();
        var baseCost = PackagingService.Calc(q, liner, medium, flute, PackRates.Default);
        var five = PackagingService.Calc(q, liner, medium, new PackFlute { MediumLayers = 2, TakeUp = 1.37m }, PackRates.Default);
        Assert.True(five.UnitCost > baseCost.UnitCost && five.WeightKg > baseCost.WeightKg);
        q.DieCut = true; Assert.True(PackagingService.Calc(q, liner, medium, flute, PackRates.Default).ConversionCost > baseCost.ConversionCost);
        q.DieCut = false; q.Colors = 0; Assert.Equal(0m, PackagingService.Calc(q, liner, medium, flute, PackRates.Default).InkCost);
        q.Quantity = 10_000; Assert.True(PackagingService.Calc(q, liner, medium, flute, PackRates.Default).ToolingPerUnit < baseCost.ToolingPerUnit);   // số lượng lớn thì khuôn phân bổ ít hơn
    }

    [Fact]
    public void StageWaste_CompoundsStages_AndSmallOrdersWasteMore()
    {
        var (q, liner, medium, flute) = Sample();
        var w = PackagingService.StageWaste(q, PackRates.Default);   // chạy sóng + in + dán, 1.000 thùng
        Assert.InRange(w, 13.0m, 13.2m);
        q.Quantity = 100_000; Assert.InRange(PackagingService.StageWaste(q, PackRates.Default), 4.1m, 4.3m);
        q.Quantity = 1000; q.Colors = 0; q.Glued = false; Assert.InRange(PackagingService.StageWaste(q, PackRates.Default), 5.0m, 5.1m);   // chỉ chạy sóng: 2,04% + 30 tấm / 1.000 = 3%
        q = Sample().Q; q.UseStageWaste = true;
        var staged = PackagingService.Calc(q, liner, medium, flute, PackRates.Default); var manual = PackagingService.Calc(Sample().Q, liner, medium, flute, PackRates.Default);
        Assert.True(staged.WastePctUsed > manual.WastePctUsed && staged.MaterialCost > manual.MaterialCost);   // 13% so với 5% nhập tay
    }

    [Fact]
    public void Requirement_ScalesWithQuantityAndWaste_AndUsesRollWidth()
    {
        var (q, liner, medium, flute) = Sample(); q.UseStageWaste = true;
        var c = PackagingService.Calc(q, liner, medium, flute, PackRates.Default);
        var r = PackagingService.Requirement(q, c, flute);
        Assert.Equal(Math.Ceiling(1000 * (1 + c.WastePctUsed / 100m)), r.Sheets);
        Assert.Equal(560m, r.RollWidthMm);
        Assert.True(r.LinerKg > c.LinerKg * 1000 && r.MediumMeters > r.Sheets * 1.435m);   // giấy sóng dài hơn tấm nhờ cuốn sóng
        Assert.Equal(Math.Round(1.435m * r.Sheets * 2, 0), r.LinerMeters);                      // 2 lớp giấy mặt
    }

    [Fact]
    public async Task Pages_Render_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var p in new[] { "/PackQuotes", "/PackQuotes/Edit", "/PackQuotes/Config", "/PackSetup/Crud?key=papers", "/PackSetup/Crud?key=flutes" })
        { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        var c = await _f.LoginAsync("thukho");
        foreach (var p in new[] { "/PackQuotes", "/PackQuotes/Config" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
    }

    [Fact]
    public async Task Save_ComputesAndPersists_ThenConvertCreatesItemBomAndOrder()
    {
        if (!_f.Enabled) return;
        var sales = await _f.LoginAsync("kinhdoanh");
        var (cust, liner, medium, flute) = await _f.WithDbAsync(async db => (
            await db.Partners.FirstAsync(p => p.IsCustomer), await db.PackPapers.FirstAsync(p => p.Role == PaperRole.Liner), await db.PackPapers.FirstAsync(p => p.Role == PaperRole.Medium), await db.PackFlutes.FirstAsync()));
        // gắn mặt hàng kho cho giấy để định mức có dòng
        var mat = await _f.WithDbAsync(async db =>
        {
            var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
            var a = new Item { Code = "GL" + tag, Name = "Giấy mặt thử", Type = ItemType.Material, Unit = "Kg" }; var b = new Item { Code = "GS" + tag, Name = "Giấy sóng thử", Type = ItemType.Material, Unit = "Kg" };
            db.Items.AddRange(a, b); await db.SaveChangesAsync();
            (await db.PackPapers.FindAsync(liner.Id))!.ItemId = a.Id; (await db.PackPapers.FindAsync(medium.Id))!.ItemId = b.Id; await db.SaveChangesAsync();
            return (a.Id, b.Id);
        });
        var name = "Thùng thử " + Guid.NewGuid().ToString("N")[..5];
        var save = await _f.PostAsync(sales, "/PackQuotes/Edit", "/PackQuotes/Save", ("Id", "0"), ("Status", "1"), ("CustomerId", cust.Id.ToString()), ("Date", DateTime.Today.ToString("yyyy-MM-dd")), ("ValidUntil", DateTime.Today.AddDays(10).ToString("yyyy-MM-dd")),
            ("ProductName", name), ("LengthMm", "400"), ("WidthMm", "300"), ("HeightMm", "250"), ("FluteId", flute.Id.ToString()), ("LinerPaperId", liner.Id.ToString()), ("MediumPaperId", medium.Id.ToString()),
            ("Colors", "2"), ("DieCut", "false"), ("Glued", "true"), ("Quantity", "1000"), ("UseStageWaste", "true"), ("WastePct", "5"), ("MarginPct", "20"), ("ToolingCost", "2000000"));
        Assert.True(save.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK, ErpFixture.ErrorText(await save.Content.ReadAsStringAsync()));
        var q = await _f.WithDbAsync(db => db.PackQuotes.FirstOrDefaultAsync(x => x.ProductName == name));
        Assert.NotNull(q); Assert.StartsWith("BGB", q!.Number); Assert.True(q.UnitPrice > q.UnitCost && q.UnitCost > 0); Assert.True(q.AreaM2 > 0);
        Assert.InRange(q.EffectiveWastePct, 13.0m, 13.2m);

        var conv = await _f.PostAsync(sales, $"/PackQuotes/Edit/{q.Id}", "/PackQuotes/Convert", ("id", q.Id.ToString()));
        Assert.True(conv.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK, conv.StatusCode + " " + ErpFixture.ErrorText(await conv.Content.ReadAsStringAsync()));
        await _f.WithDbAsync(async db =>
        {
            var done = await db.PackQuotes.FirstAsync(x => x.Id == q.Id);
            Assert.Equal(PackQuoteStatus.Converted, done.Status); Assert.NotNull(done.ItemId); Assert.NotNull(done.SalesOrderId);
            var bom = await db.Boms.Include(b => b.Lines).FirstAsync(b => b.FinishedItemId == done.ItemId);
            Assert.Equal(2, bom.Lines.Count); Assert.All(bom.Lines, l => Assert.InRange(l.ScrapPct, 13.0m, 13.2m)); Assert.Contains(bom.Lines, l => l.ItemId == mat.Item1 && l.Quantity > 0);
            var so = await db.SalesOrders.Include(s => s.Lines).FirstAsync(s => s.Id == done.SalesOrderId);
            Assert.Equal(PackQuoteStatus.Converted, done.Status); Assert.Equal(1000m, so.Lines.Single().Quantity); Assert.Equal(done.UnitPrice, so.Lines.Single().UnitPrice);
            var tool = await db.PackTools.FirstAsync(t => t.QuoteId == done.Id); Assert.Equal(done.ToolId, tool.Id); Assert.Equal(2_000_000m, tool.Cost); Assert.Equal(done.ItemId, tool.ItemId); Assert.Equal(PackToolStatus.Planned, tool.Status); Assert.Equal(cust.Id, tool.CustomerId);
            return 0;
        });
        // đã chuyển đơn thì chuyển lần hai bị từ chối (không tạo thêm đơn)
        await _f.PostAsync(sales, $"/PackQuotes/Edit/{q.Id}", "/PackQuotes/Convert", ("id", q.Id.ToString()));
        Assert.Equal(1, await _f.WithDbAsync(db => db.SalesOrders.CountAsync(s => s.Note != null && s.Note.Contains(q.Number))));
    }

    private async Task<PackDrift> DriftOf(int quoteId)
    {
        using var sc = _f.Factory!.Services.CreateScope();
        return (await sc.ServiceProvider.GetRequiredService<PackagingPriceWatch>().DriftAsync()).First(d => d.Quote.Id == quoteId);
    }

    [Fact]
    public async Task PaperPriceChange_IsLogged_AndOpenQuotesDriftThenReprice()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var (paper, quoteId, number) = await _f.WithDbAsync(async db =>
        {
            var liner = await db.PackPapers.AsNoTracking().FirstAsync(p => p.Role == PaperRole.Liner); var medium = await db.PackPapers.FirstAsync(p => p.Role == PaperRole.Medium);
            var q = new PackQuote
            {
                Number = "BGB-T" + Guid.NewGuid().ToString("N")[..6], CustomerId = (await db.Partners.FirstAsync(p => p.IsCustomer)).Id, ProductName = "Thùng theo dõi giá", LengthMm = 400, WidthMm = 300, HeightMm = 250,
                FluteId = (await db.PackFlutes.FirstAsync()).Id, LinerPaperId = liner.Id, MediumPaperId = medium.Id, Colors = 1, Glued = true, Quantity = 2000, WastePct = 5, MarginPct = 20
            };
            db.PackQuotes.Add(q); await db.SaveChangesAsync();
            using var sc = _f.Factory!.Services.CreateScope();
            await sc.ServiceProvider.GetRequiredService<PackagingService>().ComputeAsync(q); await db.SaveChangesAsync();   // lưu giá thành theo giá giấy hiện tại
            return (liner, q.Id, q.Number);
        });
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var newPrice = Math.Round(paper.PricePerKg * 1.10m, 0);
        var save = await _f.PostAsync(admin, "/PackSetup/Crud?key=papers", "/PackSetup/CrudSave", ("key", "papers"), ("id", paper.Id.ToString()), ("Code", paper.Code), ("Name", paper.Name), ("Role", ((int)paper.Role).ToString()),
            ("Gsm", paper.Gsm.ToString(inv)), ("PricePerKg", newPrice.ToString(inv)), ("PriceDate", DateTime.Today.ToString("yyyy-MM-dd")), ("IsActive", "true"));
        Assert.True(save.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK, ErpFixture.ErrorText(await save.Content.ReadAsStringAsync()));
        try
        {
            Assert.Equal(1, await _f.WithDbAsync(db => db.PackPaperPrices.CountAsync(h => h.PaperId == paper.Id && h.NewPrice == newPrice && h.OldPrice == paper.PricePerKg)));
            var drift = await DriftOf(quoteId);
            Assert.True(drift.CostChangePct > 0 && drift.MarginNowPct < 20);   // giá giấy tăng → giá thành tăng, lợi nhuận còn lại thấp hơn mục tiêu
            Assert.Contains(number, await admin.GetStringAsync("/PackQuotes/PriceWatch"));

            var re = await _f.PostAsync(admin, "/PackQuotes/PriceWatch", "/PackQuotes/Reprice", ("id", quoteId.ToString()));
            Assert.True(re.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK);
            var after = await _f.WithDbAsync(async db => (await db.PackQuotes.FirstAsync(x => x.Id == quoteId)).UnitCost);
            Assert.Equal(drift.NewCost, after);
            Assert.Equal(0m, (await DriftOf(quoteId)).CostChangePct);
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                (await db.PackPapers.FindAsync(paper.Id))!.PricePerKg = paper.PricePerKg;
                db.PackQuotes.RemoveRange(db.PackQuotes.Where(x => x.Id == quoteId)); db.PackPaperPrices.RemoveRange(db.PackPaperPrices.Where(h => h.PaperId == paper.Id));
                await db.SaveChangesAsync(); return 0;
            });
        }
    }
}
