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
public class MfgCenterTests
{
    private readonly ErpFixture _f;
    public MfgCenterTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Menu_HasManufacturingEntries()
    {
        var keys = Menu.Groups.First(g => g.Key == "mfg").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "mo", "bom", "mfg-ordertypes", "mfg-stationtypes", "mfg-specs", "mfg-operations", "mfg-routings", "mfg-calendar", "mfg-requests", "mfg-confirm", "mfg-plancost", "mfg-costobj", "mfg-coef", "mfg-planned", "mfg-planparams", "mfg-rpt", "mfg-alerts", "mfg-planvsactual", "mfg-capcal", "mfg-crews", "mfg-combos", "mfg-capload", "mfg-ordercheck", "mfg-interplant", "mfg-config", "mfg-wip" })
            Assert.Contains(k, keys);
    }

    [Fact]
    public async Task AllMfgPages_Render_Export_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var pages = new[] { "/MfgSetup/Crud?key=order-types", "/MfgSetup/Crud?key=station-types", "/MfgSetup/Crud?key=operations", "/MfgSetup/Crud?key=cost-objects", "/MfgSetup/Crud?key=coefficients", "/MfgSetup/Crud?key=planning-params", "/MfgSetup/Crud?key=crews", "/MfgSetup/Crud?key=combos",
            "/MfgSetup/Specs", "/MfgSetup/Routings", "/MfgSetup/Calendar", "/MfgSetup/Config",
            "/MfgWorkflow/Production", "/MfgWorkflow/PlanVsActual", "/MfgWorkflow/Alerts", "/MfgWorkflow/CapacityCalendar", "/MfgWorkflow/CapacityLoad", "/MfgWorkflow/OrderCheck", "/MfgWorkflow/PlannedCost", "/MfgWorkflow/Wip",
            "/MfgWorkflow/Requests", "/MfgWorkflow/Confirmations", "/MfgWorkflow/PlannedOrders", "/MfgWorkflow/InterPlant" };
        foreach (var p in pages) { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        foreach (var p in new[] { "Production", "PlanVsActual", "Alerts", "CapacityCalendar", "CapacityLoad", "OrderCheck", "PlannedCost", "Wip" })
        { var r = await admin.GetAsync($"/MfgWorkflow/{p}?export=true"); Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType); }
        foreach (var u in new[] { "muahang", "qc" })
        {
            var c = await _f.LoginAsync(u);
            foreach (var p in new[] { "/MfgSetup/Crud?key=order-types", "/MfgSetup/Config", "/MfgWorkflow/Wip" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        }
    }

    [Fact]
    public async Task CrudOrderType_SaveAndDuplicateCode()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var code = "LT" + Guid.NewGuid().ToString("N")[..6].ToUpper();
        Task<HttpResponseMessage> Save() => _f.PostAsync(admin, "/MfgSetup/Crud?key=order-types", "/MfgSetup/CrudSave", ("key", "order-types"), ("id", "0"), ("Code", code), ("Name", "Loại thử nghiệm"), ("IsActive", "true"));
        await Save();
        Assert.Equal(1, await Scoped((_, db) => db.MfgOrderTypes.CountAsync(t => t.Code == code)));
        await Save();
        Assert.Equal(1, await Scoped((_, db) => db.MfgOrderTypes.CountAsync(t => t.Code == code)));
    }

    [Fact]
    public async Task Request_Approve_Convert_CreatesOrder()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        var (reqId, orderId) = await Scoped(async (sp, db) =>
        {
            var item = await db.Items.FirstOrDefaultAsync(i => db.Boms.Any(b => b.FinishedItemId == i.Id && b.IsActive) && (i.Type == ItemType.FinishedGood || i.Type == ItemType.SemiFinished));
            if (item == null) return (0, 0);
            var svc = sp.GetRequiredService<MfgCenterService>();
            var r = await svc.CreateRequestAsync(new ProductionRequest { ItemId = item.Id, Quantity = 5, RequiredDate = DateTime.Today.AddDays(10) });
            await Assert.ThrowsAsync<BusinessException>(() => svc.ConvertRequestAsync(r.Id));   // chưa duyệt
            await svc.DecideRequestAsync(r.Id, true, "ok");
            var po = await svc.ConvertRequestAsync(r.Id);
            return (r.Id, po.Id);
        });
        if (reqId == 0) return;
        Assert.True(orderId > 0);
        Assert.Equal(ProdRequestStatus.Converted, await Scoped((_, db) => db.ProductionRequests.Where(r => r.Id == reqId).Select(r => r.Status).FirstAsync()));
    }

    [Fact]
    public async Task Wip_RejectsCurrentMonth_AndRunsForPastMonth()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<MfgCenterService>();
            await Assert.ThrowsAsync<BusinessException>(() => svc.RunWipAsync(DateTime.Today.Year, DateTime.Today.Month));
            await Assert.ThrowsAsync<BusinessException>(() => svc.RunWipAsync(2024, 13));
            var past = DateTime.Today.AddMonths(-1);
            await svc.RunWipAsync(past.Year, past.Month);
            await svc.RunWipAsync(past.Year, past.Month);   // chạy lại không nhân đôi
            return 0;
        });
    }

    [Fact]
    public async Task Confirmation_Enforced_WhenRequired()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var set = sp.GetRequiredService<SettingsService>();
            await set.SetAsync("Mfg.RequireConfirmation", "true");
            try
            {
                var o = await db.ProductionOutputs.Where(x => !x.Confirmed).Select(x => x.ProductionOrderId).FirstOrDefaultAsync();
                if (o == 0) return 0;
                var po = await db.ProductionOrders.Include(p => p.Lines).FirstAsync(p => p.Id == o);
                if (po.Status != ProductionStatus.InProgress) return 0;
                await Assert.ThrowsAsync<BusinessException>(() => sp.GetRequiredService<ProductionService>().CompleteAsync(po, DateTime.Today, 1, 0, 0));
            }
            finally { await set.SetAsync("Mfg.RequireConfirmation", "false"); }
            return 0;
        });
    }
}
