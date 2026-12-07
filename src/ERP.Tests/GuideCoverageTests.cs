using ERP.Web.Infrastructure;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

public class GuideCoverageTests
{
    /// <summary>Thêm mục menu mới mà quên viết hướng dẫn thì test này hỏng</summary>
    [Fact]
    public void EveryMenuItem_HasAGuideTopic()
    {
        var covered = GuideCatalog.Modules.SelectMany(m => m.Topics).SelectMany(t => (t.Also ?? Array.Empty<string>()).Append(t.MenuKey ?? "")).ToHashSet();
        var all = Menu.Groups.SelectMany(g => g.Items).Select(i => i.Key).ToList();
        var missing = all.Where(k => k is not ("help" or "scenarios") && !covered.Contains(k)).ToList();
        Assert.True(missing.Count == 0, "Mục menu chưa có hướng dẫn: " + string.Join(", ", missing));
        var unknown = covered.Where(k => k != "" && k != "home" && !all.Contains(k)).ToList();
        Assert.True(unknown.Count == 0, "Hướng dẫn trỏ tới mục menu không tồn tại: " + string.Join(", ", unknown));
    }
}
