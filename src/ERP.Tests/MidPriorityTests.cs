using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.ViewModels;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class MidPriorityTests
{
    private readonly ErpFixture _f;
    public MidPriorityTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Forecast_Methods_BehaveSensibly()
    {
        var flat = Enumerable.Repeat(100m, 12).ToArray();
        Assert.All(DemandForecastService.MovingAverage(flat, 3), v => Assert.Equal(100m, v));
        Assert.Equal(100m, DemandForecastService.Exponential(flat, 1, 0.5m)[0]);
        var rising = Enumerable.Range(1, 12).Select(i => (decimal)i * 10).ToArray();
        var r = DemandForecastService.Build(1, "X", "x", rising, new DateTime(2024, 1, 1), 3);
        Assert.NotEqual("Chưa đủ dữ liệu", r.Method); Assert.True(r.Forecast[0] > 0);
        Assert.Equal("Chưa đủ dữ liệu", DemandForecastService.Build(1, "X", "x", new decimal[12], new DateTime(2024, 1, 1), 3).Method);
        // mùa: 3 năm, quý 4 gấp đôi → dự báo tháng 12 cao hơn tháng 6
        var seasonal = Enumerable.Range(0, 36).Select(i => (i % 12) >= 9 ? 200m : 100m).ToArray();
        var s = DemandForecastService.Seasonal(seasonal, 12, new DateTime(2022, 1, 1))!;
        Assert.True(s[11] > s[5]);
        Assert.Null(DemandForecastService.Seasonal(flat, 3, new DateTime(2024, 1, 1)));
    }

    [Fact]
    public async Task AllMidPages_Render_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var p in new[] { "/ApprovalExtras", "/InvoiceCenter/Outbox", "/MidSetup/Crud?key=bank-rules", "/FxPosition", "/Forecast", "/Contracts" })
        { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        var x = await admin.GetAsync("/FxPosition?export=true"); Assert.Equal(HttpStatusCode.OK, x.StatusCode); Assert.Contains("spreadsheetml", x.Content.Headers.ContentType!.MediaType);
        foreach (var u in new[] { "qc", "thukho" })
        { var c = await _f.LoginAsync(u); foreach (var p in new[] { "/InvoiceCenter/Outbox", "/MidSetup/Crud?key=bank-rules", "/FxPosition" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode); }
    }

    [Fact]
    public async Task Delegation_AllowsActingForApprover_AndEscalationOpensToRole()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var kt = await db.Users.FirstAsync(u => u.Username == "ketoan"); var gd = await db.Users.FirstAsync(u => u.Username == "director"); var kd = await db.Users.FirstAsync(u => u.Username == "kinhdoanh");
            var step = new ApprovalStep { Level = 1, Name = "Giám đốc duyệt", ApproverUserId = gd.Id, Status = ApprovalStatus.Pending };
            var wf = sp.GetRequiredService<WorkflowService>();
            System.Security.Claims.ClaimsPrincipal P(AppUser u) => new(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, u.Id.ToString()), new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, u.Role) }, "t"));
            Assert.False(await wf.CanActAsync(step, P(kd)));
            db.ApprovalDelegations.Add(new ApprovalDelegation { FromUserId = gd.Id, ToUserId = kd.Id, FromDate = DateTime.Today.AddDays(-1), ToDate = DateTime.Today.AddDays(1), IsActive = true });
            await db.SaveChangesAsync();
            Assert.True(await wf.CanActAsync(step, P(kd)));
            db.ApprovalDelegations.RemoveRange(db.ApprovalDelegations.Where(d => d.ToUserId == kd.Id)); await db.SaveChangesAsync();
            Assert.False(await wf.CanActAsync(step, P(kd)));
            // hết hạn ủy quyền thì không còn hiệu lực
            db.ApprovalDelegations.Add(new ApprovalDelegation { FromUserId = gd.Id, ToUserId = kd.Id, FromDate = DateTime.Today.AddDays(-10), ToDate = DateTime.Today.AddDays(-5) }); await db.SaveChangesAsync();
            Assert.False(await wf.CanActAsync(step, P(kd)));
            db.ApprovalDelegations.RemoveRange(db.ApprovalDelegations.Where(d => d.ToUserId == kd.Id)); await db.SaveChangesAsync();
            // leo thang: vai trò kế toán được duyệt khi bước đã leo thang
            var set = sp.GetRequiredService<SettingsService>(); await set.SetAsync(WorkflowService.EscalateRoleKey, kt.Role);
            try { Assert.False(await wf.CanActAsync(step, P(kt))); step.EscalatedAt = DateTime.Now; Assert.True(await wf.CanActAsync(step, P(kt))); }
            finally { await set.SetAsync(WorkflowService.EscalateRoleKey, ""); }
            return 0;
        });
    }

    [Fact]
    public async Task BankRules_PostLinesByKeyword()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var ca = await db.CashAccounts.FirstOrDefaultAsync(c => c.CurrencyCode == "VND" && c.IsActive && c.Type == CashAccountType.Bank);
            var acc = await db.Accounts.FirstOrDefaultAsync(a => a.Code == "6427") ?? await db.Accounts.FirstAsync(a => a.Code.StartsWith("642"));
            Assert.NotNull(ca);
            var kw = "PHITEST" + Guid.NewGuid().ToString("N")[..4].ToUpper();
            db.BankMatchRules.Add(new BankMatchRule { Name = "Phí test", Keyword = kw, Direction = BankRuleDirection.Out, Purpose = CashPurpose.Other, CounterAccountId = acc.Id, Priority = 1 });
            var st = new BankStatement { CashAccountId = ca!.Id, FromDate = DateTime.Today.AddDays(-2), ToDate = DateTime.Today, Name = "Sao kê test" };
            st.Lines.Add(new BankStatementLine { Date = DateTime.Today, Description = "Thu " + kw + " phi dich vu", Amount = -55_000 });
            st.Lines.Add(new BankStatementLine { Date = DateTime.Today, Description = "Khoan khac khong khop", Amount = -77_000 });
            db.BankStatements.Add(st); await db.SaveChangesAsync();
            var n = await sp.GetRequiredService<BankService>().ApplyRulesAsync(st.Id);
            Assert.Equal(1, n);
            var lines = await db.BankStatementLines.Where(l => l.BankStatementId == st.Id).ToListAsync();
            Assert.Single(lines.Where(l => l.MatchType == "rule" && l.CashVoucherId != null));
            Assert.Single(lines.Where(l => l.CashVoucherId == null));
            return 0;
        });
    }

    [Fact]
    public async Task ContractTerms_FillPrice_AndBlockOverLimit()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var c = await db.Contracts.FirstOrDefaultAsync(x => x.Type == ContractType.Sale);
            var item = await db.Items.FirstAsync(i => i.IsActive);
            Assert.NotNull(c);
            db.ContractLines.RemoveRange(db.ContractLines.Where(t => t.ContractId == c.Id)); await db.SaveChangesAsync();
            db.ContractLines.Add(new ContractLine { ContractId = c!.Id, ItemId = item.Id, UnitPrice = 12_345, MaxQty = 10 }); await db.SaveChangesAsync();
            var svc = sp.GetRequiredService<ContractTermsService>();
            var ok = new List<LineInput> { new() { ItemId = item.Id, Quantity = 4, UnitPrice = 0 } };
            Assert.Null(await svc.ApplyAsync(c.Id, false, 0, ok)); Assert.Equal(12_345m, ok[0].UnitPrice);
            Assert.Contains("giá khung", await svc.ApplyAsync(c.Id, false, 0, new List<LineInput> { new() { ItemId = item.Id, Quantity = 1, UnitPrice = 999 } }));
            Assert.Contains("hạn mức", await svc.ApplyAsync(c.Id, false, 0, new List<LineInput> { new() { ItemId = item.Id, Quantity = 11, UnitPrice = 12_345 } }));
            Assert.Null(await svc.ApplyAsync(null, false, 0, ok));
            db.ContractLines.RemoveRange(db.ContractLines.Where(t => t.ContractId == c.Id)); await db.SaveChangesAsync();
            return 0;
        });
    }

    [Fact]
    public async Task MpsForecast_Apply_DoesNotThrow()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var plan = await db.MpsPlans.FirstOrDefaultAsync(); if (plan == null) return 0;
            var n = await sp.GetRequiredService<DemandForecastService>().ApplyToMpsAsync(plan.Id);
            Assert.True(n >= 0);
            return 0;
        });
    }
}
