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
public class EscalationTests
{
    private readonly ErpFixture _f;
    public EscalationTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task PaperPriceRise_ProposesFrameworkPriceDelta_ApplyMovesBasis_AndOldOrdersKeepPrice()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var pack = sp.GetRequiredService<PackagingService>(); var esc = sp.GetRequiredService<ContractEscalationService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "TC" + tag, Name = "Khách trượt giá", IsCustomer = true }; var other = new Partner { Code = "TD" + tag, Name = "Khách khác", IsCustomer = true };
            var flute = new PackFlute { Code = "T" + tag, Name = "Sóng", MediumLayers = 1, TakeUp = 1.4m };
            var liner = new PackPaper { Code = "TL" + tag, Name = "Mặt", Role = PaperRole.Liner, Gsm = 150, PricePerKg = 10_000 }; var medium = new PackPaper { Code = "TM" + tag, Name = "Sóng", Role = PaperRole.Medium, Gsm = 100, PricePerKg = 9_000 };
            var fg = new Item { Code = "TF" + tag, Name = "Thùng", Type = ItemType.FinishedGood };
            db.AddRange(cust, other, flute, liner, medium, fg); await db.SaveChangesAsync();
            var q = new PackQuote { Number = "BGB-T" + tag, CustomerId = cust.Id, ProductName = "Thùng trượt giá", LengthMm = 400, WidthMm = 300, HeightMm = 250, FluteId = flute.Id, LinerPaperId = liner.Id, MediumPaperId = medium.Id, Colors = 0, Glued = true, Quantity = 1000, WastePct = 5, MarginPct = 20, Status = PackQuoteStatus.Converted, ItemId = fg.Id };
            await pack.ComputeAsync(q); db.PackQuotes.Add(q); await db.SaveChangesAsync();
            var ct = new Contract { Number = "HD-T" + tag, Type = ContractType.Sale, PartnerId = cust.Id, Title = "HĐ khung", Status = ContractStatus.Active };
            db.Contracts.Add(ct); await db.SaveChangesAsync();
            var line = new ContractLine { ContractId = ct.Id, ItemId = fg.Id, UnitPrice = q.UnitPrice + 500 };   // giá khung cao hơn giá chào 500 (thương lượng)
            db.ContractLines.Add(line); await db.SaveChangesAsync();

            await Assert.ThrowsAsync<BusinessException>(() => esc.LinkQuoteAsync(line.Id, q.Id + 999999));
            var quoteOther = new PackQuote { Number = "BGB-U" + tag, CustomerId = other.Id, ProductName = "X", FluteId = flute.Id, LinerPaperId = liner.Id, MediumPaperId = medium.Id, ItemId = fg.Id }; db.PackQuotes.Add(quoteOther); await db.SaveChangesAsync();
            await Assert.ThrowsAsync<BusinessException>(() => esc.LinkQuoteAsync(line.Id, quoteOther.Id));   // báo giá của khách khác
            await esc.LinkQuoteAsync(line.Id, q.Id);
            Assert.Equal(q.UnitPrice, line.BasisPrice);
            Assert.DoesNotContain(await esc.ProposalsAsync(), p => p.Line.Id == line.Id);   // giá giấy chưa đổi

            liner.PricePerKg = 12_000; await db.SaveChangesAsync();                         // giấy mặt tăng 20%
            var prop = Assert.Single(await esc.ProposalsAsync(), p => p.Line.Id == line.Id);
            Assert.True(prop.Delta > 0 && prop.ChangePct >= 3); Assert.Equal(line.UnitPrice + prop.Delta, prop.NewPrice);
            var oldPrice = line.UnitPrice; var delta = prop.Delta;

            var ch = await esc.ApplyAsync(line.Id);
            Assert.Equal(oldPrice, ch.OldPrice); Assert.Equal(oldPrice + delta, line.UnitPrice); Assert.Equal(prop.NewBasis, line.BasisPrice);
            Assert.DoesNotContain(await esc.ProposalsAsync(), p => p.Line.Id == line.Id);   // mốc đã dịch chuyển, không đề xuất lại
            await Assert.ThrowsAsync<BusinessException>(() => esc.ApplyAsync(line.Id));      // không còn chênh lệch

            medium.PricePerKg = 9_100; await db.SaveChangesAsync();                          // đổi nhỏ dưới ngưỡng
            Assert.DoesNotContain(await esc.ProposalsAsync(), p => p.Line.Id == line.Id);
            Assert.Contains(await esc.ProposalsAsync(all: true), p => p.Line.Id == line.Id);
            Assert.Equal(1, await db.ContractPriceChanges.CountAsync(c => c.ContractLineId == line.Id));
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Pages_Render_AndOnlyApproversCanApply()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var r = await admin.GetAsync("/Contracts/Escalation"); Assert.True(r.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await r.Content.ReadAsStringAsync()));
        var all = await admin.GetAsync("/Contracts/Escalation?all=true"); Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        var id = await _f.WithDbAsync(db => db.Contracts.Where(c => c.Type == ContractType.Sale).Select(c => (int?)c.Id).FirstOrDefaultAsync());
        if (id != null) { var d = await admin.GetAsync("/Contracts/Details/" + id); Assert.True(d.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await d.Content.ReadAsStringAsync())); }
        var sales = await _f.LoginAsync("kinhdoanh");
        var post = await _f.PostAsync(sales, "/Contracts/Escalation", "/Contracts/ApplyEscalation", ("lineId", "1"));
        Assert.True(post.StatusCode == HttpStatusCode.Redirect && post.Headers.Location?.ToString().Contains("AccessDenied") == true || post.StatusCode == HttpStatusCode.Forbidden, "Nhân viên kinh doanh không được áp dụng điều chỉnh giá khung");
    }
}
