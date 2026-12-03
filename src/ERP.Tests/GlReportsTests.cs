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
public class GlReportsTests
{
    private readonly ErpFixture _f;
    public GlReportsTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    private async Task CleanEntries(string reference) => await _f.WithDbAsync(async db =>
    {
        var ids = await db.JournalEntries.Where(j => j.SourceRef == reference).Select(j => j.Id).ToListAsync();
        await db.JournalLineCounters.Where(c => ids.Contains(c.JournalEntryId)).ExecuteDeleteAsync();
        await db.JournalLines.Where(l => ids.Contains(l.JournalEntryId)).ExecuteDeleteAsync();
        await db.JournalEntries.Where(j => ids.Contains(j.Id)).ExecuteDeleteAsync();
        return 0;
    });

    [Fact]
    public void Menu_HasAllGeneralLedgerEntries()
    {
        var gl = Menu.Groups.First(g => g.Key == "gl").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "journals", "fx-reval", "periods", "recurring", "counter-split", "gl-journal", "account-balances", "trial-balance", "reports", "deferrals", "budgets", "permissions" })
            if (k != "permissions") Assert.Contains(k, gl);
        Assert.Contains("deposits", Menu.Groups.SelectMany(g => g.Items).Select(i => i.Key));
        Assert.Contains("permissions", Menu.Groups.SelectMany(g => g.Items).Select(i => i.Key));   // phân quyền chức năng (nhóm Hệ thống)
    }

    [Fact]
    public async Task AllNewPages_Render_ForFinance_AndAreBlockedForOthers()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var today = DateTime.Today.ToString("yyyy-MM-dd");
        foreach (var url in new[] { "/FxRevaluation", $"/FxRevaluation?asOf={today}", "/FxRevaluation/Template", "/CounterAccounts", "/CounterAccounts?status=unsplit", "/Reports/FinancialStatements", "/Reports/AccountBalances",
                                    "/Reports/AccountBalances?byPartner=true&level=3", "/Reports/AccountBalances?prefix=131", "/StandardReports/CashFlowIndirect", "/StandardReports/Deferrals", "/Cash/Deposits" })
        {
            var r = await admin.GetAsync(url); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{url} → {r.StatusCode}");
        }
        foreach (var url in new[] { "/Reports/AccountBalances?export=true", "/StandardReports/CashFlowIndirect?export=true", "/StandardReports/Deferrals?export=true" })
        {
            var r = await admin.GetAsync(url); Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType);
        }
        var menu = WebUtility.HtmlDecode(await admin.GetStringAsync("/Reports/FinancialStatements"));
        foreach (var t in new[] { "Đánh giá tỷ giá cuối kỳ", "Tách đối ứng", "Báo cáo số dư tài khoản", "Sổ nhật ký chung", "Bảng cân đối số phát sinh", "Sổ tiền gửi không kỳ hạn", "Kế hoạch chi phí (ngân sách)" })
            Assert.Contains(t, menu);
        foreach (var t in new[] { "Báo cáo tình hình tài chính", "phương pháp trực tiếp", "phương pháp gián tiếp", "Thuyết minh báo cáo tài chính" }) Assert.Contains(t, menu);
        foreach (var u in new[] { "thukho", "kinhdoanh" })
        {
            var c = await _f.LoginAsync(u);
            foreach (var url in new[] { "/FxRevaluation", "/CounterAccounts", "/Reports/AccountBalances", "/StandardReports/CashFlowIndirect", "/StandardReports/Deferrals", "/Cash/Deposits" })
                Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(url)).StatusCode);
        }
    }

    [Fact]
    public async Task CounterAccountsScreen_ShowsUnsplit_AndSplitsThem()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = "TD" + Guid.NewGuid().ToString("N")[..5].ToUpper(); int entryId = 0;
        try
        {
            entryId = await Scoped(async (sp, db) =>
            {
                var acc = sp.GetRequiredService<AccountingService>();
                return (await acc.PostAsync(DateTime.Today, "Tach doi ung " + tag, JournalSource.Allocation, tag, null, new[] { new JLine(await acc.IdAsync("1111"), 900, 0), new JLine(await acc.IdAsync("5111"), 0, 600), new JLine(await acc.IdAsync("5113"), 0, 300) })).Id;
            });
            Assert.Equal(4, await _f.WithDbAsync(db => db.JournalLineCounters.CountAsync(c => c.JournalEntryId == entryId)));   // 1 Nợ × 2 đối ứng + 2 Có × 1
            await _f.WithDbAsync(async db => { await db.JournalLineCounters.Where(c => c.JournalEntryId == entryId).ExecuteDeleteAsync(); return 0; });
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            var list = WebUtility.HtmlDecode(await admin.GetStringAsync($"/CounterAccounts?from={today}&to={today}&status=unsplit"));
            Assert.Contains("Chưa tách", list); Assert.Contains("Tach doi ung " + tag, list);
            var post = await _f.PostAsync(admin, $"/CounterAccounts?from={today}&to={today}", "/CounterAccounts/Split", ("from", today), ("to", today), ("onlyMissing", "true"));
            Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
            Assert.Equal(4, await _f.WithDbAsync(db => db.JournalLineCounters.CountAsync(c => c.JournalEntryId == entryId)));
            Assert.DoesNotContain("Tach doi ung " + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/CounterAccounts?from={today}&to={today}&status=unsplit")));
            var detail = WebUtility.HtmlDecode(await admin.GetStringAsync($"/CounterAccounts?from={today}&to={today}&entryId={entryId}"));
            Assert.Contains("5111", detail); Assert.Contains("600", detail);
            // tách lại tất cả: kết quả giữ nguyên (không nhân đôi)
            await _f.PostAsync(admin, $"/CounterAccounts?from={today}&to={today}", "/CounterAccounts/Split", ("from", today), ("to", today), ("onlyMissing", "false"));
            Assert.Equal(4, await _f.WithDbAsync(db => db.JournalLineCounters.CountAsync(c => c.JournalEntryId == entryId)));
        }
        finally { await CleanEntries(tag); }
    }

    [Fact]
    public async Task IndirectCashFlow_ReconcilesToDirectMethodAndGeneralLedger()
    {
        if (!_f.Enabled) return;
        foreach (var (from, to) in new[] { (new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today), (new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), DateTime.Today), (new DateTime(DateTime.Today.Year - 1, 1, 1), new DateTime(DateTime.Today.Year - 1, 12, 31)) })
        {
            var (ind, dir) = await Scoped(async (sp, db) => (await sp.GetRequiredService<GlReportsService>().IndirectAsync(from, to), await sp.GetRequiredService<StandardReportService>().CashFlowAsync(from, to)));
            Assert.Equal(dir.Net, ind.Net); Assert.Equal(dir.Closing, ind.Closing); Assert.Equal(dir.Opening + dir.OpeningInPeriod, ind.Opening);
            Assert.Equal(ind.Section("I"), ind.Lines.Single(l => l.Section == "I" && l.IsTotal && l.Label.StartsWith("Lưu chuyển tiền thuần")).Amount);
            // diễn giải gián tiếp cộng đúng bằng tiền thuần hoạt động kinh doanh
        }
        var html = WebUtility.HtmlDecode(await (await _f.LoginAsync("admin")).GetStringAsync("/StandardReports/CashFlowIndirect"));
        Assert.Contains("Lợi nhuận trước thuế", html); Assert.Contains("Khấu hao tài sản cố định", html); Assert.Contains("Tăng, giảm hàng tồn kho", html); Assert.Contains("khớp", html);
    }

    [Fact]
    public async Task Deferrals_ShowPrepaidAllocation_AndUnearnedRevenue()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = "PB" + Guid.NewGuid().ToString("N")[..5].ToUpper(); var year = DateTime.Today.Year + 8;
        try
        {
            await Scoped(async (sp, db) =>
            {
                var acc = sp.GetRequiredService<AccountingService>();
                var cash = await acc.IdAsync("1111"); var prepaid = await db.Accounts.Where(a => a.Code.StartsWith("242") && a.IsPostable).OrderBy(a => a.Code).Select(a => a.Id).FirstAsync();
                var unearned = await db.Accounts.Where(a => a.Code.StartsWith("3387") && a.IsPostable).OrderBy(a => a.Code).Select(a => a.Id).FirstAsync();
                var exp = await acc.IdAsync("6427"); var rev = await acc.IdAsync("5113");
                await acc.PostAsync(new DateTime(year, 3, 2), "Tra truoc " + tag, JournalSource.Allocation, tag, null, new[] { new JLine(prepaid, 1_200_000, 0), new JLine(cash, 0, 1_200_000) });
                await acc.PostAsync(new DateTime(year, 3, 28), "Phan bo " + tag, JournalSource.Allocation, tag, null, new[] { new JLine(exp, 300_000, 0), new JLine(prepaid, 0, 300_000) });
                await acc.PostAsync(new DateTime(year, 3, 5), "Nhan truoc " + tag, JournalSource.Allocation, tag, null, new[] { new JLine(cash, 800_000, 0), new JLine(unearned, 0, 800_000) });
                await acc.PostAsync(new DateTime(year, 3, 30), "Ghi nhan " + tag, JournalSource.Allocation, tag, null, new[] { new JLine(unearned, 200_000, 0), new JLine(rev, 0, 200_000) });
                return 0;
            });
            var (rows, plans) = await Scoped(async (sp, db) => await sp.GetRequiredService<GlReportsService>().DeferralsAsync(new DateTime(year, 3, 1), new DateTime(year, 3, 31)));
            var p = rows.Single(r => r.Code.StartsWith("242")); Assert.Equal(1_200_000m, p.Added); Assert.Equal(300_000m, p.Allocated); Assert.Equal(p.Opening + 900_000m, p.Closing);
            var u = rows.Single(r => r.Code.StartsWith("3387")); Assert.Equal(800_000m, u.Added); Assert.Equal(200_000m, u.Allocated); Assert.Equal(u.Opening + 600_000m, u.Closing);
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/StandardReports/Deferrals?from={year}-03-01&to={year}-03-31"));
            Assert.Contains("chi phí trả trước", html); Assert.Contains("doanh thu chưa thực hiện", html); Assert.Contains("1.200.000", html); Assert.Contains("Kế hoạch phân bổ đang áp dụng", html);
        }
        finally { await CleanEntries(tag); }
    }

    [Fact]
    public async Task AccountBalances_Deposits_AndFxList_UseLedgerData()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = "FX" + Guid.NewGuid().ToString("N")[..5].ToUpper();
        try
        {
            // số dư tài khoản khớp cân đối số phát sinh
            var (tbClose, rows) = await Scoped(async (sp, db) => (await sp.GetRequiredService<ReportService>().TrialBalanceAsync(DateTime.Today, DateTime.Today), 0));
            var bal = WebUtility.HtmlDecode(await admin.GetStringAsync("/Reports/AccountBalances?level=3&hideZero=true"));
            var some = tbClose.First(r => !r.IsGroup && r.Account.Code.Length == 3 && (r.CloseDebit != 0 || r.CloseCredit != 0));
            Assert.Contains(some.Account.Code, bal);
            Assert.Contains("Chi tiết theo đối tượng", WebUtility.HtmlDecode(await admin.GetStringAsync("/Reports/AccountBalances?byPartner=true")));

            // sổ tiền gửi: số dư cuối kỳ từng ngân hàng bằng số dư TK kế toán
            var deposits = await Scoped(async (sp, db) => await sp.GetRequiredService<GlReportsService>().DepositsAsync(new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today));
            Assert.NotEmpty(deposits);
            foreach (var d in deposits.Take(3))
            {
                var gl = await _f.WithDbAsync(db => db.JournalLines.Where(l => l.AccountId == d.Account.AccountId && l.JournalEntry!.Status == DocStatus.Posted && l.JournalEntry.Date <= DateTime.Today).SumAsync(l => (decimal?)(l.Debit - l.Credit)));
                Assert.Equal(gl ?? 0, d.Closing);
            }
            Assert.Contains("Sổ chi tiết", WebUtility.HtmlDecode(await admin.GetStringAsync("/Cash/Deposits")));

            // danh sách đánh giá tỷ giá liệt kê bút toán nguồn Fx và tổng lãi / lỗ
            await Scoped(async (sp, db) =>
            {
                var acc = sp.GetRequiredService<AccountingService>();
                await acc.PostAsync(DateTime.Today, "Danh gia lai " + tag, JournalSource.Fx, tag, null, new[] { new JLine(await acc.IdAsync("11211"), 5_000, 0), new JLine(await acc.IdAsync("515"), 0, 5_000) });
                return 0;
            });
            var list = WebUtility.HtmlDecode(await admin.GetStringAsync("/FxRevaluation"));
            Assert.Contains("Danh gia lai " + tag, list); Assert.Contains("Đánh giá lại", list);
            var tmpl = WebUtility.HtmlDecode(await admin.GetStringAsync("/FxRevaluation/Template"));
            Assert.Contains("515", tmpl); Assert.Contains("635", tmpl); Assert.Contains("Mẫu định khoản", tmpl);
        }
        finally { await CleanEntries(tag); }
    }
}
