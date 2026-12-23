using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

/// <summary>Gom phân hệ theo khối nghiệp vụ</summary>
public class MenuAreaTests
{
    [Fact]
    public void EveryGroup_BelongsToExactlyOneArea()
    {
        var inAreas = Menu.Areas.SelectMany(a => a.Groups).ToList();
        Assert.Equal(inAreas.Count, inAreas.Distinct().Count());
        Assert.Equal(Menu.Groups.Select(g => g.Key).OrderBy(k => k), inAreas.OrderBy(k => k));
    }

    [Fact]
    public void EveryGuideModule_BelongsToExactlyOneArea() =>
        Assert.Equal(GuideCatalog.Modules.Select(m => m.Key).OrderBy(k => k), GuideCatalog.ModuleAreas.SelectMany(a => a.Keys).OrderBy(k => k));

    [Fact]
    public void ItemKeys_AreUnique()
    {
        var keys = Menu.Groups.SelectMany(g => g.Items).Select(i => i.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void VisibleAreas_ShowSameItemsAsVisibleGroups_ForEveryRole()
    {
        foreach (var role in AppRoles.All)
        {
            var u = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role) }, "test"));
            Assert.Equal(Menu.VisibleGroups(u).SelectMany(g => g.Items).Select(i => i.Key).OrderBy(k => k),
                Menu.VisibleAreas(u).SelectMany(a => a.Groups).SelectMany(g => g.Items).Select(i => i.Key).OrderBy(k => k));
        }
    }
}

/// <summary>Quyền ở menu phải khớp quyền thật của trang: thấy mục nào thì mở được mục đó, không thấy thì gõ thẳng địa chỉ cũng bị chặn</summary>
[Collection("erp")]
public class MenuPermissionTests
{
    private readonly ErpFixture _f;
    public MenuPermissionTests(ErpFixture f) => _f = f;

    [Theory]
    [InlineData("director", AppRoles.Director), InlineData("ketoan", AppRoles.Accountant), InlineData("kinhdoanh", AppRoles.Sales), InlineData("muahang", AppRoles.Purchasing)]
    [InlineData("thukho", AppRoles.Warehouse), InlineData("sanxuat", AppRoles.Production), InlineData("qc", AppRoles.Quality), InlineData("baotri", AppRoles.Maintenance)]
    [InlineData("nhansu", AppRoles.Hr), InlineData("logistics", AppRoles.Logistics), InlineData("banle", AppRoles.Retail), InlineData("xaydung", AppRoles.Construction)]
    [InlineData("thucpham", AppRoles.Food), InlineData("phanphoi", AppRoles.Distribution), InlineData("dichvu", AppRoles.Services)]
    public async Task MenuVisibility_MatchesPageAccess(string user, string role)
    {
        if (!_f.Enabled) return;
        // Địa chỉ của mọi mục menu lấy từ trang chủ của admin (admin thấy tất cả)
        var admin = await _f.LoginAsync("admin");
        var adminUrls = MenuUrls(await admin.GetStringAsync("/"));
        var c = await _f.LoginAsync(user);
        var mine = MenuUrls(await c.GetStringAsync("/")).ToHashSet();
        Assert.True(adminUrls.Count > 200, "Số mục menu: " + adminUrls.Count);
        var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(adminUrls, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (url, ct) =>
        {
            var r = await c.GetAsync(url, ct);
            var denied = r.StatusCode == HttpStatusCode.Forbidden || r.Headers.Location?.ToString().Contains("AccessDenied") == true;
            if (mine.Contains(url) && (denied || (int)r.StatusCode >= 400)) bad.Add($"THẤY nhưng không mở được: {url} ({(int)r.StatusCode})");
            if (!mine.Contains(url) && !denied) bad.Add($"KHÔNG THẤY nhưng mở được: {url} ({(int)r.StatusCode})");
        });
        Assert.True(bad.Count == 0, $"{AppRoles.DisplayName(role)}:\n" + string.Join("\n", bad.Order()));
    }

    /// <summary>Vai trò theo ngành thấy toàn bộ phân hệ của mình và không thấy phân hệ kế toán</summary>
    [Theory]
    [InlineData("nhansu", "hr"), InlineData("logistics", "logistics"), InlineData("banle", "retail"), InlineData("xaydung", "construction")]
    [InlineData("thucpham", "food"), InlineData("phanphoi", "distribution"), InlineData("dichvu", "services")]
    public async Task IndustryRole_SeesOwnGroup(string user, string group)
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync(user);
        var mine = MenuUrls(await c.GetStringAsync("/")).Select(u => u.Split('?')[0].Trim('/').Split('/')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var ctl in Menu.Groups.Single(g => g.Key == group).Items.Select(i => i.Controller).Distinct())
            Assert.True(mine.Contains(ctl), $"{user} không thấy mục của {ctl} trong phân hệ {group}");
        Assert.DoesNotContain("Journals", mine);
    }

    private static List<string> MenuUrls(string html) =>
        Regex.Matches(html, "<a class=\"nav-item[^\"]*\" href=\"([^\"]+)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();
}
