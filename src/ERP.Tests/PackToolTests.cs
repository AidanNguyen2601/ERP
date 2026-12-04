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
public class PackToolTests
{
    private readonly ErpFixture _f;
    public PackToolTests(ErpFixture f) => _f = f;

    private async Task Run(Func<IServiceProvider, ErpDbContext, Task> body)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try { await body(scope.ServiceProvider, db); } finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task LogUse_TracksLife_WarnsAndRefusesInactive()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<PackToolService>();
            var t = new PackTool { Code = "T" + Guid.NewGuid().ToString("N")[..6], Name = "Khuôn thử", Cost = 10_000_000, LifeQty = 1000, Status = PackToolStatus.Planned };
            db.PackTools.Add(t); await db.SaveChangesAsync();
            await Assert.ThrowsAsync<BusinessException>(() => svc.LogUseAsync(t.Id, DateTime.Today, 100));   // chưa làm xong
            t.Status = PackToolStatus.Active; await db.SaveChangesAsync();
            Assert.Null(await svc.LogUseAsync(t.Id, DateTime.Today, 500));
            Assert.Contains("tuổi thọ", await svc.LogUseAsync(t.Id, DateTime.Today, 350));        // 85%
            Assert.Contains("vượt", await svc.LogUseAsync(t.Id, DateTime.Today, 200));            // 105%
            Assert.Equal(1050m, t.UsedQty); Assert.Equal(3, await db.PackToolUses.CountAsync(u => u.ToolId == t.Id));
            await Assert.ThrowsAsync<BusinessException>(() => svc.LogUseAsync(t.Id, DateTime.Today, 0));
            var alerts = await svc.AlertsAsync(); Assert.Contains(alerts, a => a.Tool.Id == t.Id);
        });
    }

    [Fact]
    public void Quote_WithExistingTool_ExcludesToolingFromCost()
    {
        var q = new PackQuote { LengthMm = 400, WidthMm = 300, HeightMm = 250, Quantity = 1000, WastePct = 5, MarginPct = 20, ToolingCost = 500_000 };
        var l = new PackPaper { Role = PaperRole.Liner, Gsm = 150, PricePerKg = 14_000 }; var m = new PackPaper { Role = PaperRole.Medium, Gsm = 100, PricePerKg = 9_500 }; var fl = new PackFlute { MediumLayers = 1, TakeUp = 1.42m };
        var a = PackagingService.Calc(q, l, m, fl, PackRates.Default);
        q.ToolId = 1;
        var b = PackagingService.Calc(q, l, m, fl, PackRates.Default);
        Assert.Equal(500m, a.ToolingPerUnit); Assert.Equal(0m, b.ToolingPerUnit);
        Assert.Equal(a.UnitCost - 500m, b.UnitCost);
    }

    [Fact]
    public async Task Pages_Render_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var u in new[] { "/PackTools", "/PackTools/Edit" }) { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
        var id = await _f.WithDbAsync(async db => { var t = new PackTool { Code = "PG" + Guid.NewGuid().ToString("N")[..6], Name = "Trang thử", Status = PackToolStatus.Active }; db.PackTools.Add(t); await db.SaveChangesAsync(); return t.Id; });
        var d = await admin.GetAsync("/PackTools/Details/" + id); Assert.True(d.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await d.Content.ReadAsStringAsync()));
        Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync("thukho")).GetAsync("/PackTools")).StatusCode);
    }
}
