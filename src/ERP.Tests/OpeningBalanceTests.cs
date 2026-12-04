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
public class OpeningBalanceTests
{
    private readonly ErpFixture _f;
    public OpeningBalanceTests(ErpFixture f) => _f = f;

    private static readonly DateTime Early = new(2000, 1, 1);
    private static Dictionary<string, string> R(params (string K, string V)[] kv) => kv.ToDictionary(x => TabularReader.Key(x.K), x => x.V);

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public async Task Pages_Render_Template_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var p in new[] { "/OpeningBalance", "/OpeningBalance/Template?kind=gl", "/OpeningBalance/Template?kind=stock" })
        { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        var c = await _f.LoginAsync("thukho");
        Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync("/OpeningBalance")).StatusCode);
    }

    [Fact]
    public async Task Stock_Upload_Preview_ThenCommit_WorksOverHttp()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        await _f.WithDbAsync(async db => { db.Warehouses.Add(new Warehouse { Code = "KU" + tag, Name = "Kho thử tải lên" }); db.Items.Add(new Item { Code = "HU" + tag, Name = "Hàng thử tải lên", Type = ItemType.Material }); await db.SaveChangesAsync(); return 0; });
        var csv = "Mã kho,Mã hàng,Số lượng,Đơn giá\n" + $"KU{tag},HU{tag},12,3000\n";
        var tok = ErpFixture.Token(await admin.GetStringAsync("/OpeningBalance"));
        var form = new MultipartFormDataContent { { new StringContent(tok), "__RequestVerificationToken" }, { new StringContent("stock"), "kind" }, { new StringContent("2000-01-01"), "date" }, { new StringContent("4111"), "account" },
            { new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(csv)), "file", "ton.csv" } };
        var prev = await admin.PostAsync("/OpeningBalance/Preview", form); var html = await prev.Content.ReadAsStringAsync();
        Assert.True(prev.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(html)); Assert.Contains("Ghi sổ 1 dòng", html);
        var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"token\" value=\"(\\w+)\"").Groups[1].Value; Assert.NotEmpty(token);
        var commit = await _f.PostAsync(admin, "/OpeningBalance", "/OpeningBalance/Commit", ("token", token));
        Assert.True(commit.StatusCode is HttpStatusCode.OK or HttpStatusCode.Redirect, ErpFixture.ErrorText(await commit.Content.ReadAsStringAsync()));
        Assert.Equal(12m, await _f.WithDbAsync(db => db.StockLevels.Where(s => s.Item!.Code == "HU" + tag).SumAsync(s => s.Quantity)));
    }

    [Fact]
    public async Task Gl_Check_CatchesUnbalancedUnknownAndMissingPartner()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<OpeningBalanceService>();
            var chk = await svc.CheckGlAsync(new() { R(("Số hiệu TK", "1111"), ("Dư Nợ", "1000")), R(("Số hiệu TK", "4111"), ("Dư Có", "900")) }, Early, null);
            Assert.False(chk.Ok); Assert.Contains(chk.Problems, p => p.Contains("không cân"));
            // có TK cân đối thì chấp nhận
            Assert.True((await svc.CheckGlAsync(new() { R(("Số hiệu TK", "1111"), ("Dư Nợ", "1000")), R(("Số hiệu TK", "4111"), ("Dư Có", "900")) }, Early, "4111")).Ok);

            var bad = await svc.CheckGlAsync(new() { R(("Số hiệu TK", "999999"), ("Dư Nợ", "5")), R(("Số hiệu TK", "131"), ("Dư Nợ", "100")), R(("Số hiệu TK", "1111"), ("Dư Nợ", "5"), ("Dư Có", "5")) }, Early, "4111");
            Assert.False(bad.Ok);
            Assert.Contains("không có trong hệ thống", string.Join(" ", bad.Rows[0].Errors));
            Assert.Contains("Mã đối tượng", string.Join(" ", bad.Rows[1].Errors) + string.Join(" ", bad.Rows[1].Errors));   // 131 là TK tổng hợp hoặc cần đối tượng
            Assert.NotEmpty(bad.Rows[2].Errors);   // vừa Nợ vừa Có

            Assert.False((await svc.CheckGlAsync(new(), Early, null)).Ok);
            return 0;
        });
    }

    [Fact]
    public async Task Gl_Check_RejectsDateAfterExistingActivity_AndDuplicateLoad()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<OpeningBalanceService>();
            var rows = new List<Dictionary<string, string>> { R(("Số hiệu TK", "1111"), ("Dư Nợ", "1000")), R(("Số hiệu TK", "4111"), ("Dư Có", "1000")) };
            var late = await svc.CheckGlAsync(rows, DateTime.Today.AddYears(1), null);
            Assert.Contains(late.Problems, p => p.Contains("phát sinh trước"));

            await using var tx = await db.Database.BeginTransactionAsync();
            var j = await svc.PostGlAsync(rows, Early, null);
            Assert.Equal(JournalSource.Opening, j.Source);
            var again = await svc.CheckGlAsync(rows, Early, null);
            Assert.Contains(again.Problems, p => p.Contains("Đã nạp số dư"));
            await tx.RollbackAsync();
            return 0;
        });
    }

    [Fact]
    public async Task Stock_Check_AndPost_CreateLevelsAndReconcile()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<OpeningBalanceService>();
            await using var tx = await db.Database.BeginTransactionAsync();
            var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
            var wh = new Warehouse { Code = "KT" + tag, Name = "Kho thử nạp" }; var it = new Item { Code = "HT" + tag, Name = "Hàng thử nạp", Type = ItemType.Material };
            db.Warehouses.Add(wh); db.Items.Add(it); await db.SaveChangesAsync();

            var good = new List<Dictionary<string, string>> { R(("Mã kho", wh.Code), ("Mã hàng", it.Code), ("Số lượng", "10"), ("Đơn giá", "2000")) };
            var chk = await svc.CheckStockAsync(good, Early, "4111");
            Assert.True(chk.Ok, string.Join("; ", chk.Problems.Concat(chk.Rows.SelectMany(r => r.Errors))));
            Assert.Equal(20000m, chk.Totals.First(t => t.Label == "Tổng giá trị tồn").Value);
            Assert.Contains(chk.Recon, r => r.Account == "152" && r.Stock == 20000m);

            var dup = await svc.CheckStockAsync(good.Concat(good).ToList(), Early, "4111");
            Assert.False(dup.Ok);
            Assert.False((await svc.CheckStockAsync(new() { R(("Mã kho", "NOPE"), ("Mã hàng", it.Code), ("Số lượng", "1")) }, Early, "4111")).Ok);
            Assert.False((await svc.CheckStockAsync(new() { R(("Mã kho", wh.Code), ("Mã hàng", it.Code), ("Số lượng", "0")) }, Early, "4111")).Ok);
            Assert.False((await svc.CheckStockAsync(good, Early, "131")).Ok);   // TK đối ứng công nợ không hợp lệ

            Assert.Equal(1, await svc.PostStockAsync(good, Early, "4111"));
            Assert.Equal(10m, await db.StockLevels.Where(s => s.ItemId == it.Id && s.WarehouseId == wh.Id).SumAsync(s => s.Quantity));
            // nạp lần hai bị chặn vì kho đã có tồn
            Assert.False((await svc.CheckStockAsync(good, Early, "4111")).Ok);
            await tx.RollbackAsync();
            return 0;
        });
    }
}
