using System.Net;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class NewPagesTests
{
    private readonly ErpFixture _f;
    public NewPagesTests(ErpFixture f) => _f = f;

    [Theory]
    [InlineData("/Expenses"), InlineData("/Expenses/Edit"), InlineData("/Expenses/Advances"), InlineData("/Expenses/Report")]
    [InlineData("/Rebates"), InlineData("/Rebates/Program"), InlineData("/DebtConfirm"), InlineData("/AbcXyz"), InlineData("/AbcXyz?cell=AX")]
    [InlineData("/Safety"), InlineData("/Safety/Incidents"), InlineData("/Safety/Equipment"), InlineData("/Safety/Ppe"), InlineData("/Safety/Training")]
    [InlineData("/Licenses"), InlineData("/Licenses/Edit"), InlineData("/Dock"), InlineData("/Dock/Doors"), InlineData("/Dock/Report")]
    public async Task Pages_RenderForAdmin(string url)
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var r = await admin.GetAsync(url);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{url} → {(int)r.StatusCode}: {(await r.Content.ReadAsStringAsync())[..Math.Min(400, (await r.Content.ReadAsStringAsync()).Length)]}");
    }

    [Fact]
    public async Task PublicConfirmPage_UnknownToken_IsNotFound_AndNeedsNoLogin()
    {
        if (!_f.Enabled) return;
        var anon = _f.Factory!.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var r = await anon.GetAsync("/DebtConfirmPublic/Respond/khong-co-token");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Theory]
    [InlineData("thukho", "/Licenses"), InlineData("thukho", "/Rebates"), InlineData("kinhdoanh", "/Expenses/Report")]
    public async Task Restricted_Roles(string user, string url)
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync(user);
        var r = await c.GetAsync(url);
        if (url == "/Expenses/Report") Assert.Equal(HttpStatusCode.OK, r.StatusCode);   // bản kê chi phí mở cho mọi người dùng đăng nhập
        else Assert.True(r.StatusCode == HttpStatusCode.Forbidden || r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location?.ToString().Contains("AccessDenied") == true || r.RequestMessage!.RequestUri!.AbsolutePath.Contains("AccessDenied"), $"{user} {url} → {(int)r.StatusCode}");
    }
}
