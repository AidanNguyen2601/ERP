using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class DashboardTests
{
    private readonly ErpFixture _f;
    public DashboardTests(ErpFixture f) => _f = f;

    private static ClaimsPrincipal P(string role) => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "u"), new Claim(ClaimTypes.Role, role) }, "t"));

    [Fact]
    public void Catalog_HasUniqueKeys_AndIsRoleFiltered()
    {
        Assert.Equal(DashboardService.Catalog.Length, DashboardService.Catalog.Select(c => c.Key).Distinct().Count());
        var admin = DashboardService.Allowed(P(AppRoles.Admin)).Select(c => c.Key).ToHashSet();
        var wh = DashboardService.Allowed(P(AppRoles.Warehouse)).Select(c => c.Key).ToHashSet();
        Assert.Contains("fin.revenue", admin); Assert.DoesNotContain("fin.revenue", wh);
        Assert.Contains("inv.lowstock", wh); Assert.Contains("alerts.list", wh);
    }

    [Fact]
    public void Normalize_DropsUnknownAndForbidden_AndClampsValues()
    {
        var l = new DashLayout
        {
            Refresh = 7,
            Widgets = new()
            {
                new() { Id = "a", Key = "fin.revenue", W = 5, H = 9, Days = 3, Top = 99, Chart = "pie", Title = new string('x', 100) },
                new() { Id = "a", Key = "inv.lowstock", W = 4 },
                new() { Id = "z", Key = "nope" }
            }
        };
        var n = DashboardService.Normalize(l, P(AppRoles.Warehouse));
        Assert.Single(n.Widgets); Assert.Equal("inv.lowstock", n.Widgets[0].Key); Assert.Equal(60, n.Refresh);
        var n2 = DashboardService.Normalize(l, P(AppRoles.Admin));
        Assert.Equal(2, n2.Widgets.Count); Assert.NotEqual(n2.Widgets[0].Id, n2.Widgets[1].Id);
        var w = n2.Widgets[0]; Assert.Equal(DashboardService.Find("fin.revenue")!.DefaultW, w.W); Assert.Equal(3, w.H); Assert.Equal(30, w.Days); Assert.Equal(20, w.Top); Assert.Equal("auto", w.Chart); Assert.Equal(60, w.Title!.Length);
    }

    [Fact]
    public void Presets_AreValid_ForAdmin()
    {
        foreach (var p in DashboardService.Presets)
        {
            var l = DashboardService.ApplyPreset(p.Key, P(AppRoles.Admin));
            Assert.NotEmpty(l.Widgets); Assert.All(l.Widgets, w => Assert.NotNull(DashboardService.Find(w.Key)));
        }
        Assert.Throws<BusinessException>(() => DashboardService.ApplyPreset("zzz", P(AppRoles.Admin)));
        Assert.NotEmpty(DashboardService.DefaultFor(P(AppRoles.Sales)).Widgets);
    }

    private async Task<(HttpClient C, string Tok)> LoginTokAsync(string user)
    {
        var c = await _f.LoginAsync(user);
        var page = await c.GetStringAsync("/Dashboard");
        return (c, Regex.Match(page, "name=\"csrf-token\" content=\"([^\"]+)\"").Groups[1].Value);
    }
    private static HttpRequestMessage Post(string url, string tok, object? body = null)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, url); if (body != null) r.Content = JsonContent.Create(body); else r.Content = new StringContent("");
        r.Headers.Add("RequestVerificationToken", tok); return r;
    }

    [Fact]
    public async Task EveryWidget_ReturnsData_ForAdmin()
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync("admin");
        foreach (var d in DashboardService.Catalog)
        {
            var r = await c.GetAsync($"/Dashboard/Widget?key={d.Key}&days=30&top=5");
            var txt = await r.Content.ReadAsStringAsync();
            Assert.True(r.StatusCode == HttpStatusCode.OK, $"{d.Key}: {r.StatusCode} {ErpFixture.ErrorText(txt)}");
            Assert.Equal(d.Kind == "multi" || d.Kind == "table" || d.Kind == "bars" || d.Kind == "list" || d.Kind == "kpi" || d.Kind == "gauge" || d.Kind == "tiles", true);
            Assert.Equal(d.Kind, JsonDocument.Parse(txt).RootElement.GetProperty("kind").GetString());
        }
    }

    [Fact]
    public async Task Widget_RespectsRole_AndLayoutIsPerUser()
    {
        if (!_f.Enabled) return;
        var (wh, tok) = await LoginTokAsync("thukho");
        Assert.Equal(HttpStatusCode.Forbidden, (await wh.GetAsync("/Dashboard/Widget?key=fin.revenue")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await wh.GetAsync("/Dashboard/Widget?key=inv.lowstock")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await wh.SendAsync(Post("/Dashboard/Save", "bad", new DashLayout()))).StatusCode);

        var body = new DashLayout { Refresh = 30, Widgets = new() { new() { Id = "x1", Key = "inv.lowstock", W = 6, H = 2, Top = 8, Days = 7, Chart = "bar" }, new() { Id = "x2", Key = "fin.revenue" } } };
        var ok = await wh.SendAsync(Post("/Dashboard/Save", tok, body));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var saved = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()).RootElement.GetProperty("layout");
        Assert.Equal(1, saved.GetProperty("widgets").GetArrayLength()); Assert.Equal(30, saved.GetProperty("refresh").GetInt32());

        var page = WebUtility.HtmlDecode(await wh.GetStringAsync("/Dashboard"));
        Assert.Contains("inv.lowstock", page); Assert.DoesNotContain("data-layout='{\"v\":1,\"refresh\":30,\"widgets\":[{\"id\":\"x2\"", page);

        var other = await _f.LoginAsync("director");
        Assert.DoesNotContain("\"id\":\"x1\"", WebUtility.HtmlDecode(await other.GetStringAsync("/Dashboard")));

        var reset = await wh.SendAsync(Post("/Dashboard/Reset", tok));
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.DoesNotContain("\"id\":\"x1\"", WebUtility.HtmlDecode(await wh.GetStringAsync("/Dashboard")));

        var pr = await wh.SendAsync(Post("/Dashboard/Preset?key=warehouse", tok));
        Assert.Equal(HttpStatusCode.OK, pr.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await wh.SendAsync(Post("/Dashboard/Preset?key=zzz", tok))).StatusCode);
        await wh.SendAsync(Post("/Dashboard/Reset", tok));
    }

    [Fact]
    public async Task Dashboard_RendersInEnglish_AndMenuListsIt()
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync("admin");
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
        var page = WebUtility.HtmlDecode(await c.GetStringAsync("/Dashboard"));
        Assert.Contains("Customize", page); Assert.Contains("Add widget", page); Assert.Contains("Widget dashboard", page);
        var w = await c.GetStringAsync("/Dashboard/Widget?key=fin.aging");
        Assert.Contains("\"label\":\"Current\"", w);
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/"));
    }
}
