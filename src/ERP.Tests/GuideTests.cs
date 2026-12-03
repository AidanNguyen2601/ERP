using System.Net;
using ERP.Web.Infrastructure;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class GuideTests
{
    private readonly ErpFixture _f;
    public GuideTests(ErpFixture f) => _f = f;

    [Fact]
    public void Catalog_IsConsistent()
    {
        var items = Menu.Groups.SelectMany(g => g.Items).Append(Menu.Home).Select(i => i.Key).ToHashSet();
        var ids = GuideCatalog.Modules.SelectMany(m => m.Topics).Select(t => t.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(GuideCatalog.Modules.Length, GuideCatalog.Modules.Select(m => m.Key).Distinct().Count());
        foreach (var m in GuideCatalog.Modules)
        {
            Assert.NotEmpty(m.Topics); Assert.True(m.Count(GuideLevel.Critical) >= 1, m.Key + " cần ít nhất một nghiệp vụ quan trọng");
            foreach (var t in m.Topics)
            {
                Assert.True(t.Steps.Length >= 3, t.Id + " cần ít nhất 3 bước"); Assert.False(string.IsNullOrWhiteSpace(t.Summary));
                if (t.MenuKey != null) Assert.True(items.Contains(t.MenuKey), $"{t.Id}: menu '{t.MenuKey}' không tồn tại");
            }
        }
    }

    [Fact]
    public async Task Page_ShowsModules_Counts_AndPermissionAwareLinks()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/Help"));
        Assert.Contains("Theo phân hệ", html); Assert.Contains("Sổ tay đầy đủ", html); Assert.Contains("Kịch bản nghiệp vụ", html);
        foreach (var m in GuideCatalog.Modules) { Assert.Contains($"id=\"m-{m.Key}\"", html); Assert.Contains($"{m.Count(GuideLevel.Critical)} quan trọng", html); }
        Assert.Contains("id=\"mua-hang\"", html);   // sổ tay cũ vẫn còn nguyên các neo
        Assert.Contains("href=\"/PurchaseOrders\"", html);
        // thủ kho không có quyền kế toán: chủ đề chứng từ kế toán không có liên kết mở
        var wh = WebUtility.HtmlDecode(await (await _f.LoginAsync("thukho")).GetStringAsync("/Help"));
        Assert.Contains("Bạn chưa có quyền mở chức năng này", wh);
        Assert.DoesNotContain("href=\"/Journals\"", wh);
    }

    [Fact]
    public async Task ScenarioLinks_PointToExistingFlows()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var sc = await admin.GetStringAsync("/Scenarios");
        foreach (var s in GuideCatalog.Scenarios) Assert.Contains($"id=\"flow-{s.Key}\"", sc);
        var help = await admin.GetStringAsync("/Help");
        foreach (var s in GuideCatalog.Scenarios) Assert.Contains($"/Scenarios#flow-{s.Key}", help);
    }
}
