using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class PostingPeriodTests
{
    private readonly ErpFixture _f;
    public PostingPeriodTests(ErpFixture f) => _f = f;

    // ------------------------------------------------------------------ tách đối ứng (thuần thuật toán)
    [Fact]
    public void CounterSplit_OneToMany_ManyToOne_ManyToMany_AreExact()
    {
        // 1 Nợ – 3 Có: Nợ 111 = Có 511 + Có 33311 + Có 515
        var p1 = CounterSplit.Compute(new[] { (1, 111, 1100m, 0m), (2, 511, 0m, 1000m), (3, 333, 0m, 80m), (4, 515, 0m, 20m) });
        Assert.Equal(1100m, p1.Where(p => p.JournalLineId == 1).Sum(p => p.Amount));
        Assert.Equal(1000m, p1.Single(p => p.JournalLineId == 1 && p.CounterAccountId == 511).Amount);
        Assert.Equal(new[] { 111 }, p1.Where(p => p.JournalLineId == 2).Select(p => p.CounterAccountId).ToArray());
        // n – m: tổng đối ứng của mỗi dòng luôn bằng đúng số tiền dòng đó
        var lines = new[] { (1, 6421, 700m, 0m), (2, 6422, 300m, 0m), (3, 3341, 0m, 450m), (4, 3383, 0m, 350m), (5, 3335, 0m, 200m) };
        var p2 = CounterSplit.Compute(lines);
        foreach (var l in lines) Assert.Equal(Math.Max(l.Item3, l.Item4), p2.Where(p => p.JournalLineId == l.Item1).Sum(p => p.Amount));
        Assert.Equal(p2.Where(p => lines.First(l => l.Item1 == p.JournalLineId).Item3 > 0).Sum(p => p.Amount), p2.Where(p => lines.First(l => l.Item1 == p.JournalLineId).Item4 > 0).Sum(p => p.Amount));
        // hai dòng cùng TK đối ứng được cộng gộp; bút toán rỗng / một phía không sinh dòng
        var p3 = CounterSplit.Compute(new[] { (1, 131, 500m, 0m), (2, 511, 0m, 200m), (3, 511, 0m, 300m) });
        Assert.Equal(500m, Assert.Single(p3, p => p.JournalLineId == 1).Amount);
        Assert.Empty(CounterSplit.Compute(new[] { (1, 131, 500m, 0m) }));
    }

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
    public async Task Posting_StoresSplitCounters_LedgerAndDetailsShowThem_AndBackfillIsIdempotent()
    {
        if (!_f.Enabled) return;
        var tag = "DU" + Guid.NewGuid().ToString("N")[..5].ToUpper(); var admin = await _f.LoginAsync("admin");
        int entryId = 0, legacyId = 0;
        try
        {
            entryId = await Scoped(async (sp, db) =>
            {
                var acc = sp.GetRequiredService<AccountingService>();
                var je = await acc.PostAsync(DateTime.Today, "Thu tien ban hang " + tag, JournalSource.Allocation, tag, null, new[]
                {
                    new JLine(await acc.IdAsync("1111"), 1_100_000, 0), new JLine(await acc.IdAsync("5111"), 0, 1_000_000), new JLine(await acc.IdAsync("33311"), 0, 80_000), new JLine(await acc.IdAsync("5113"), 0, 20_000)
                });
                return je.Id;
            });
            var (counters, accs) = await _f.WithDbAsync(async db => (await db.JournalLineCounters.Where(c => c.JournalEntryId == entryId).ToListAsync(), await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Code)));
            Assert.Equal(6, counters.Count);   // 1 dòng Nợ × 3 đối ứng + 3 dòng Có × 1 đối ứng
            Assert.Equal(1_100_000m, counters.Where(c => accs[c.AccountId] == "1111").Sum(c => c.Amount));
            Assert.Equal(1_000_000m, counters.Single(c => accs[c.AccountId] == "1111" && accs[c.CounterAccountId] == "5111").Amount);

            // sổ cái hiển thị TK đối ứng kèm số tiền khi tách nhiều TK
            var rows = await Scoped(async (sp, db) => (await sp.GetRequiredService<ReportService>().LedgerAsync("1111", DateTime.Today, DateTime.Today)).Rows.Where(r => r.EntryId == entryId).ToList());
            var row = Assert.Single(rows);
            Assert.Contains("5111 (1.000.000)", row.CounterAccounts); Assert.Contains("33311 (80.000)", row.CounterAccounts);
            // trang bút toán có cột TK đối ứng
            var det = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Journals/Details/{entryId}"));
            Assert.Contains("TK đối ứng", det); Assert.Contains("5111 (1.000.000)", det);

            // bút toán cũ chưa có đối ứng: nạp bù đúng một lần
            legacyId = await _f.WithDbAsync(async db =>
            {
                var cash = await db.Accounts.FirstAsync(a => a.Code == "1111"); var rev = await db.Accounts.FirstAsync(a => a.Code == "5111");
                var je = new JournalEntry { Number = "BT-" + tag, Date = DateTime.Today, Description = "Cu " + tag, Source = JournalSource.Allocation, SourceRef = tag, Status = DocStatus.Posted, PostedAt = DateTime.Now };
                je.Lines.Add(new JournalLine { AccountId = cash.Id, Debit = 50_000 }); je.Lines.Add(new JournalLine { AccountId = rev.Id, Credit = 50_000 });
                db.JournalEntries.Add(je); await db.SaveChangesAsync(); return je.Id;
            });
            Assert.Equal(0, await _f.WithDbAsync(db => db.JournalLineCounters.CountAsync(c => c.JournalEntryId == legacyId)));
            await Scoped(async (sp, db) => await CounterBackfill.RunAsync(db, NullLogger.Instance));
            Assert.Equal(2, await _f.WithDbAsync(db => db.JournalLineCounters.CountAsync(c => c.JournalEntryId == legacyId)));
            await Scoped(async (sp, db) => await CounterBackfill.RunAsync(db, NullLogger.Instance));
            Assert.Equal(2, await _f.WithDbAsync(db => db.JournalLineCounters.CountAsync(c => c.JournalEntryId == legacyId)));   // chạy lại không nhân đôi
        }
        finally { await CleanEntries(tag); }
    }

    // ------------------------------------------------------------------ điều kiện cho khấu hao và kết chuyển
    [Fact]
    public async Task Depreciation_BranchCondition_OverridesCategoryAccounts_InPreviewOnly()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
        var year = DateTime.Today.Year + 4; int brId = 0, assetId = 0, expId = 0, accId = 0, catId = 0;
        var expCode = "6424" + Random.Shared.Next(100, 999); var accCode = "2141" + Random.Shared.Next(100, 999);
        await _f.WithDbAsync(async db =>
        {
            var e = new Account { Code = expCode, Name = "KH thu " + tag, Type = AccountType.Expense, IsPostable = true, IsActive = true };
            var a = new Account { Code = accCode, Name = "HM thu " + tag, Type = AccountType.Asset, IsPostable = true, IsActive = true }; db.Accounts.AddRange(e, a); await db.SaveChangesAsync(); expId = e.Id; accId = a.Id;
            var co = await db.Companies.FirstAsync(); var br = new Branch { CompanyId = co.Id, Code = "DB" + tag, Name = "CN " + tag, IsActive = true }; db.Branches.Add(br); await db.SaveChangesAsync(); brId = br.Id;
            var cat = await db.AssetCategories.FirstAsync(); catId = cat.Id;
            var fa = new FixedAsset { Code = "TS" + tag, Name = "May thu " + tag, CategoryId = cat.Id, AcquisitionDate = new DateTime(year, 1, 1), DepreciationStartDate = new DateTime(year, 1, 1), OriginalCost = 120_000_000, UsefulLifeMonths = 60, Status = AssetStatus.InUse, BranchId = br.Id };
            db.FixedAssets.Add(fa); await db.SaveChangesAsync(); assetId = fa.Id;
            db.PostingRuleConditions.Add(new PostingRuleCondition { Key = PostingCatalog.DepExpense, Scope = PostingScope.Branch, ScopeId = br.Id, AccountId = e.Id });
            db.PostingRuleConditions.Add(new PostingRuleCondition { Key = PostingCatalog.DepAccum, Scope = PostingScope.Branch, ScopeId = br.Id, AccountId = a.Id });
            await db.SaveChangesAsync(); return 0;
        });
        try
        {
            var before = await _f.WithDbAsync(async db => (await db.JournalEntries.CountAsync(), await db.DepreciationRuns.CountAsync(), (await db.FixedAssets.FirstAsync(x => x.Id == assetId)).AccumulatedDepreciation));
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Period?type=depreciation&year={year}&month=3&run=true"));
            Assert.Contains("Dự kiến", html); Assert.Contains(expCode, html); Assert.Contains(accCode, html);   // tài sản của chi nhánh dùng TK điều kiện
            Assert.Contains("2.000.000", html);                                                               // 120.000.000 / 60 tháng
            var after = await _f.WithDbAsync(async db => (await db.JournalEntries.CountAsync(), await db.DepreciationRuns.CountAsync(), (await db.FixedAssets.FirstAsync(x => x.Id == assetId)).AccumulatedDepreciation));
            Assert.Equal(before, after);   // xem trước hoàn tác: không có bút toán / đợt khấu hao / hao mòn lũy kế
            // các tài sản khác (không thuộc chi nhánh có điều kiện) vẫn dùng tài khoản của nhóm
            Assert.Contains("6424", html);
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.PostingRuleConditions.Where(c => c.ScopeId == brId && c.Scope == PostingScope.Branch).ExecuteDeleteAsync();
                await db.FixedAssets.Where(x => x.Id == assetId).ExecuteDeleteAsync(); await db.Branches.Where(b => b.Id == brId).ExecuteDeleteAsync();
                await db.Accounts.Where(a => a.Id == expId || a.Id == accId).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task PeriodClose_UsesBranchCondition_AndPreviewShowsClosingEntries()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = "KC" + Guid.NewGuid().ToString("N")[..4].ToUpper();
        var year = DateTime.Today.Year + 5; var altCode = "9119" + Random.Shared.Next(10, 99); int brId = 0, altId = 0;
        await _f.WithDbAsync(async db =>
        {
            var a = new Account { Code = altCode, Name = "XDKQ thu", Type = AccountType.Equity, IsPostable = true, IsActive = true }; db.Accounts.Add(a);
            var co = await db.Companies.FirstAsync(); var br = new Branch { CompanyId = co.Id, Code = "KB" + tag, Name = "CN " + tag, IsActive = true }; db.Branches.Add(br); await db.SaveChangesAsync(); altId = a.Id; brId = br.Id;
            db.PostingRuleConditions.Add(new PostingRuleCondition { Key = PostingCatalog.PcSummary, Scope = PostingScope.Branch, ScopeId = br.Id, AccountId = a.Id }); await db.SaveChangesAsync(); return 0;
        });
        try
        {
            // điều kiện theo chi nhánh áp dụng cho TK xác định kết quả
            var code = await Scoped(async (sp, db) => { var acc = sp.GetRequiredService<AccountingService>(); using var _ = acc.Context(brId); return (await acc.RuleAccountAsync(PostingCatalog.PcSummary)).Code; });
            Assert.Equal(altCode, code);
            Assert.Equal("911", (await Scoped(async (sp, db) => (await sp.GetRequiredService<AccountingService>().RuleAccountAsync(PostingCatalog.PcSummary)).Code))[..3]);

            // kỳ tương lai có doanh thu: xem trước kết chuyển thấy 511 → 911 → 4212; không lưu bút toán
            await Scoped(async (sp, db) =>
            {
                var acc = sp.GetRequiredService<AccountingService>();
                await acc.PostAsync(new DateTime(year, 2, 10), "Doanh thu thu " + tag, JournalSource.Allocation, tag, null, new[] { new JLine(await acc.IdAsync("1111"), 700_000, 0), new JLine(await acc.IdAsync("5111"), 0, 700_000) });
                return 0;
            });
            var before = await _f.WithDbAsync(db => db.JournalEntries.CountAsync());
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Period?type=period-close&year={year}&month=2&run=true"));
            Assert.Contains("5111", html); Assert.Contains("911", html); Assert.Contains("4212", html); Assert.Contains("700.000", html);
            Assert.Equal(before, await _f.WithDbAsync(db => db.JournalEntries.CountAsync()));
            // kỳ không có phát sinh: thông báo rõ ràng
            Assert.Contains("Không có doanh thu", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Period?type=period-close&year={year}&month=7&run=true")));
        }
        finally
        {
            await CleanEntries(tag);
            await _f.WithDbAsync(async db => { await db.PostingRuleConditions.Where(c => c.ScopeId == brId && c.Scope == PostingScope.Branch).ExecuteDeleteAsync(); await db.Branches.Where(b => b.Id == brId).ExecuteDeleteAsync(); await db.Accounts.Where(a => a.Id == altId).ExecuteDeleteAsync(); return 0; });
        }
    }

    [Fact]
    public async Task PeriodPreviewPage_AllTypesRender_AndAreRestrictedToFinance()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var year = DateTime.Today.Year + 6;
        foreach (var t in PostingPreviewService.PeriodTypes)
        {
            var r = await admin.GetAsync($"/Posting/Period?type={t.Key}&year={year}&month=4&date={year}-04-30&run=true");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var html = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
            Assert.Contains(t.Title, html);
        }
        var form = WebUtility.HtmlDecode(await admin.GetStringAsync("/Posting/Period"));
        Assert.Contains("Xem bút toán", form); Assert.Contains("Đánh giá lại tỷ giá", form);
        // các trang nghiệp vụ có liên kết xem trước
        Assert.Contains("/Posting/Period?run=true&amp;type=depreciation", await admin.GetStringAsync("/Assets").ContinueWith(t => t.Result.Replace("&amp;", "&amp;")) ) ;
        Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync("thukho")).GetAsync("/Posting/Period?run=true")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync("kinhdoanh")).GetAsync("/Posting/Period?run=true")).StatusCode);
    }
}
