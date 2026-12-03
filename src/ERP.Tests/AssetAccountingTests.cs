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
public class AssetAccountingTests
{
    private readonly ErpFixture _f;
    public AssetAccountingTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Menu_HasFixedAssetEntries()
    {
        var keys = Menu.Groups.First(g => g.Key == "fa").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "fa-transactions", "assets", "fa-depreciation", "tools", "fa-count", "asset-transfer", "fa-card", "fa-ledger", "fa-info", "fa-toolcalc", "fa-depcalc", "fa-depgroup", "fa-disposal", "fa-tooldetail", "fa-movement", "fa-overview", "fa-permissions" }) Assert.Contains(k, keys);
    }

    [Fact]
    public async Task AllFixedAssetPages_Render_Export_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var pages = new[] { "Transactions", "Transactions?type=increase", "Depreciation", "DepreciationByGroup", "DepreciationByGroup?groupBy=category", "Ledger", "Info", "Movement", "Overview", "Disposals", "ToolCalc", "ToolDetail", "Card" };
        foreach (var p in pages) { var r = await admin.GetAsync("/AssetReports/" + p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        foreach (var p in new[] { "Transactions", "Depreciation", "DepreciationByGroup", "Ledger", "Info", "Movement", "Overview", "Disposals", "ToolCalc", "ToolDetail" })
        { var r = await admin.GetAsync($"/AssetReports/{p}?export=true"); Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType); }
        foreach (var p in new[] { "/AssetCounts", "/Assets/Depreciation" }) { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/AssetReports/Overview"));
        foreach (var t in new[] { "BÁO CÁO TỔNG HỢP TÀI SẢN CỐ ĐỊNH", "Nguyên giá đầu kỳ" }) Assert.Contains(t, html);
        foreach (var u in new[] { "thukho", "kinhdoanh" })
        {
            var c = await _f.LoginAsync(u);
            foreach (var p in new[] { "/AssetReports/Transactions", "/AssetReports/Overview", "/AssetCounts", "/Assets/Depreciation" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        }
    }

    [Fact]
    public async Task Depreciation_Table_Cancel_Proposal_AndCount_Flow()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..5].ToUpper(); var year = DateTime.Today.Year + 9; var dept = "BPK" + tag;
        int assetId = 0; int runId = 0;
        await _f.WithDbAsync(async db =>
        {
            var cat = await db.AssetCategories.FirstAsync();
            var a = new FixedAsset { Code = "TK" + tag, Name = "May kiem ke " + tag, CategoryId = cat.Id, Department = dept, AcquisitionDate = new DateTime(year, 1, 1), DepreciationStartDate = new DateTime(year, 1, 1), OriginalCost = 12_000_000, UsefulLifeMonths = 12, Status = AssetStatus.InUse };
            db.FixedAssets.Add(a); await db.SaveChangesAsync(); assetId = a.Id; return 0;
        });
        try
        {
            // bảng tính dự kiến khi chưa trích
            var t1 = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Depreciation?year={year}&month=1&department={dept}"));
            Assert.Contains("TK" + tag, t1); Assert.Contains("Dự kiến", t1); Assert.Contains("1.000.000", t1);
            // trích khấu hao qua dịch vụ, rồi bảng tính / sổ / giao dịch phản ánh đã ghi sổ
            runId = await Scoped(async (sp, db) => (await sp.GetRequiredService<AssetService>().RunDepreciationAsync(year, 1)).Id);
            var t2 = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Depreciation?year={year}&month=1&department={dept}"));
            Assert.Contains("Đã trích khấu hao", t2); Assert.Contains("1.000.000", t2);
            var grp = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/DepreciationByGroup?year={year}&month=1"));
            Assert.Contains(dept, grp);
            var ledger = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Ledger?from={year}-01-01&to={year}-12-31&department={dept}"));
            Assert.Contains("TK" + tag, ledger); Assert.Contains("12.000.000", ledger); Assert.Contains("11.000.000", ledger);   // giá trị còn lại sau 1 tháng
            var mv = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Movement?from={year}-01-01&to={year}-12-31&department={dept}"));
            Assert.Contains("TK" + tag, mv); Assert.Contains("TĂNG TRONG KỲ", mv);
            var tx = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Transactions?from={year}-01-01&to={year}-12-31"));
            Assert.Contains("Trích khấu hao", tx); Assert.Contains("Ghi tăng tài sản", tx);
            Assert.Contains("Khấu hao tài sản cố định", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Assets/Depreciation?year={year}")));

            // không hủy được khi không có lý do; hủy kỳ gần nhất trả lại hao mòn
            await _f.PostAsync(admin, $"/Assets/Depreciation?year={year}", $"/Assets/CancelDepreciation/{runId}", ("reason", ""));
            Assert.True(await _f.WithDbAsync(db => db.DepreciationRuns.AnyAsync(r => r.Id == runId)));
            await _f.PostAsync(admin, $"/Assets/Depreciation?year={year}", $"/Assets/CancelDepreciation/{runId}", ("reason", "test huy"));
            Assert.False(await _f.WithDbAsync(db => db.DepreciationRuns.AnyAsync(r => r.Id == runId)));
            Assert.Equal(0m, (await _f.WithDbAsync(db => db.FixedAssets.AsNoTracking().FirstAsync(a => a.Id == assetId))).AccumulatedDepreciation);

            // đề nghị thanh lý: cần lý do; xuất hiện trong bảng kê; rút đề nghị
            await _f.PostAsync(admin, $"/Assets/Details/{assetId}", $"/AssetReports/Propose/{assetId}", ("reason", ""));
            Assert.False((await _f.WithDbAsync(db => db.FixedAssets.AsNoTracking().FirstAsync(a => a.Id == assetId))).DisposalProposed);
            await _f.PostAsync(admin, $"/Assets/Details/{assetId}", $"/AssetReports/Propose/{assetId}", ("reason", "Lac hau " + tag));
            var dis = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Disposals?department={dept}"));
            Assert.Contains("TK" + tag, dis); Assert.Contains("Lac hau " + tag, dis); Assert.Contains("Chờ thanh lý", dis);
            await _f.PostAsync(admin, $"/Assets/Details/{assetId}", $"/AssetReports/Withdraw/{assetId}");
            Assert.DoesNotContain("May kiem ke " + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Disposals?department={dept}")));

            await _f.WithDbAsync(async db => { await db.FixedAssets.Where(a => a.Id == assetId).ExecuteUpdateAsync(s => s.SetProperty(a => a.AcquisitionDate, DateTime.Today.AddDays(-30))); return 0; });
            // kiểm kê: lập biên bản theo bộ phận, ghi mất, hoàn tất → tài sản tự vào danh sách đề nghị thanh lý
            var create = await _f.PostAsync(admin, "/AssetCounts", "/AssetCounts/Create", ("title", "Kiem ke " + tag), ("date", DateTime.Today.ToString("yyyy-MM-dd")), ("department", dept));
            Assert.Equal(HttpStatusCode.Redirect, create.StatusCode);
            var count = await _f.WithDbAsync(db => db.AssetCounts.Include(c => c.Lines).AsNoTracking().FirstAsync(c => c.Title == "Kiem ke " + tag));
            var line = Assert.Single(count.Lines); Assert.StartsWith("KK", count.Number);
            Assert.Contains("TK" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetCounts/Details/{count.Id}")));
            var sv = await _f.PostAsync(admin, $"/AssetCounts/Details/{count.Id}", $"/AssetCounts/Save/{count.Id}", ($"result[{line.Id}]", ((int)AssetCountResult.Missing).ToString()), ($"note[{line.Id}]", "Khong thay"), ("complete", "true"));
            Assert.True(sv.StatusCode == HttpStatusCode.Redirect, sv.StatusCode + " " + ErpFixture.ErrorText(await sv.Content.ReadAsStringAsync()));
            var done = await _f.WithDbAsync(db => db.AssetCounts.AsNoTracking().FirstAsync(c => c.Id == count.Id));
            Assert.Equal(AssetCountStatus.Completed, done.Status);
            var fa = await _f.WithDbAsync(db => db.FixedAssets.AsNoTracking().FirstAsync(a => a.Id == assetId));
            Assert.True(fa.DisposalProposed); Assert.Contains(count.Number, fa.DisposalProposalReason);
            Assert.Contains("TK" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Disposals?department={dept}")));
            // biên bản đã hoàn tất không sửa được
            await _f.PostAsync(admin, $"/AssetCounts/Details/{count.Id}", $"/AssetCounts/Save/{count.Id}", ($"result[{line.Id}]", ((int)AssetCountResult.Found).ToString()));
            Assert.Equal(AssetCountResult.Missing, (await _f.WithDbAsync(db => db.AssetCountLines.AsNoTracking().FirstAsync(l => l.Id == line.Id))).Result);
            Assert.Contains("Kiểm kê", WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Transactions?type=count")));
            var card = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Card/{assetId}"));
            Assert.Contains("THẺ TÀI SẢN CỐ ĐỊNH", card); Assert.Contains("TK" + tag, card); Assert.Contains(count.Number, card);
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                var revTag = $"Hủy khấu hao 01/{year}"; var jes = await db.JournalEntries.Where(j => j.Date.Year == year || j.Description.Contains(revTag)).Select(j => j.Id).ToListAsync();   // gồm bút toán đảo ghi ngày hôm nay
                await db.JournalLineCounters.Where(c => jes.Contains(c.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalLines.Where(l => jes.Contains(l.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalEntries.Where(j => jes.Contains(j.Id)).ExecuteDeleteAsync();
                var runs = await db.DepreciationRuns.Where(r => r.Year == year).Select(r => r.Id).ToListAsync();
                await db.DepreciationLines.Where(l => runs.Contains(l.DepreciationRunId)).ExecuteDeleteAsync(); await db.DepreciationRuns.Where(r => runs.Contains(r.Id)).ExecuteDeleteAsync();
                var counts = await db.AssetCounts.Where(c => c.Title == "Kiem ke " + tag).Select(c => c.Id).ToListAsync();
                await db.AssetCountLines.Where(l => counts.Contains(l.AssetCountId)).ExecuteDeleteAsync(); await db.AssetCounts.Where(c => counts.Contains(c.Id)).ExecuteDeleteAsync();
                await db.FixedAssets.Where(a => a.Id == assetId).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task ToolAllocation_Reports_ShowMonthlyDetail()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..5].ToUpper(); var year = DateTime.Today.Year + 12; var dept = "BPC" + tag;
        int toolId = 0, runId = 0;
        await _f.WithDbAsync(async db =>
        {
            var exp = await db.Accounts.Where(a => a.IsPostable && a.Code.StartsWith("642")).OrderBy(a => a.Code).Select(a => a.Id).FirstAsync();
            var t = new ToolItem { Code = "CC" + tag, Name = "Bo dung cu " + tag, Department = dept, Quantity = 3, Cost = 1_200_000, Months = 12, StartDate = new DateTime(year, 1, 1), ExpenseAccountId = exp, Allocated = 200_000 };
            db.ToolItems.Add(t); await db.SaveChangesAsync(); toolId = t.Id;
            var r1 = new ToolAllocationRun { Year = year, Month = 1, Total = 100_000 }; var r2 = new ToolAllocationRun { Year = year, Month = 2, Total = 100_000 }; db.ToolAllocationRuns.AddRange(r1, r2); await db.SaveChangesAsync(); runId = r1.Id;
            db.ToolAllocationLines.AddRange(new ToolAllocationLine { ToolAllocationRunId = r1.Id, ToolItemId = t.Id, Amount = 100_000 }, new ToolAllocationLine { ToolAllocationRunId = r2.Id, ToolItemId = t.Id, Amount = 100_000 });
            await db.SaveChangesAsync(); return 0;
        });
        try
        {
            var calc = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/ToolCalc?year={year}&month=2&department={dept}"));
            Assert.Contains("CC" + tag, calc); Assert.Contains("Đã phân bổ và ghi sổ", calc);
            Assert.Contains("100.000", calc); Assert.Contains("1.000.000", calc);   // còn lại sau tháng 2 = 1.200.000 − 200.000
            var detail = WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/ToolDetail?year={year}&department={dept}"));
            Assert.Contains("CC" + tag, detail); Assert.Contains("Tháng 12", detail); Assert.Contains("200.000", detail);
            Assert.Contains("Phân bổ CCDC", WebUtility.HtmlDecode(await admin.GetStringAsync($"/AssetReports/Transactions?from={year}-01-01&to={year}-12-31&type=tool-alloc")));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                var runs = await db.ToolAllocationRuns.Where(r => r.Year == year).Select(r => r.Id).ToListAsync();
                await db.ToolAllocationLines.Where(l => runs.Contains(l.ToolAllocationRunId) || l.ToolItemId == toolId).ExecuteDeleteAsync(); await db.ToolAllocationRuns.Where(r => runs.Contains(r.Id)).ExecuteDeleteAsync();
                await db.ToolItems.Where(t => t.Id == toolId).ExecuteDeleteAsync(); return 0;
            });
        }
    }
}
