using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class DashboardWidgetTests
{
    private readonly ErpFixture _f;
    public DashboardWidgetTests(ErpFixture f) => _f = f;

    [Fact]
    public void Tone_FollowsDirection()
    {
        var hi = new DashWidget { Dir = "high", Warn = 80, Bad = 50 };
        Assert.Equal("good", DashboardService.Tone(80, hi)); Assert.Equal("warn", DashboardService.Tone(79.9m, hi)); Assert.Equal("warn", DashboardService.Tone(50, hi)); Assert.Equal("bad", DashboardService.Tone(49, hi));
        var lo = new DashWidget { Dir = "low", Warn = 5, Bad = 10 };
        Assert.Equal("good", DashboardService.Tone(5, lo)); Assert.Equal("warn", DashboardService.Tone(6, lo)); Assert.Equal("warn", DashboardService.Tone(10, lo)); Assert.Equal("bad", DashboardService.Tone(11, lo));
        Assert.Equal("good", DashboardService.Tone(1, new DashWidget { Dir = "low", Warn = 5 }));   // chỉ đặt một ngưỡng
        Assert.Equal("bad", DashboardService.Tone(1, new DashWidget { Dir = "high", Bad = 2 }));
    }

    [Fact]
    public void Normalize_KeepsTargetsAndWorkshop()
    {
        var u = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, AppRoles.Admin) }, "t"));
        var l = DashboardService.Normalize(new DashLayout { Widgets = new() { new() { Id = "a", Key = "mes.oee", Warn = 85, Bad = 60, Dir = "low", Workshop = 7 }, new() { Id = "b", Key = "fin.cash", Warn = 7_000_000_000_000_000_000m, Dir = "zzz", Workshop = -3 } } }, u);
        Assert.Equal(85, l.Widgets[0].Warn); Assert.Equal(60, l.Widgets[0].Bad); Assert.Equal("low", l.Widgets[0].Dir); Assert.Equal(7, l.Widgets[0].Workshop);
        Assert.Null(l.Widgets[1].Warn); Assert.Equal("high", l.Widgets[1].Dir); Assert.Equal(0, l.Widgets[1].Workshop);
    }

    private static async Task<JsonElement> Get(HttpClient c, string url)
    {
        var r = await c.GetAsync(url); Assert.True(r.StatusCode == HttpStatusCode.OK, url + " → " + r.StatusCode);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    [Fact]
    public async Task Thresholds_OverrideTone_ForKpiAndGauge()
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync("admin");
        var baseKpi = await Get(c, "/Dashboard/Widget?key=hr.headcount");
        var raw = baseKpi.GetProperty("raw").GetDecimal(); Assert.True(raw >= 0);
        Assert.Equal("warn", (await Get(c, $"/Dashboard/Widget?key=hr.headcount&dir=high&warn={raw + 1}")).GetProperty("tone").GetString());
        Assert.Equal("bad", (await Get(c, $"/Dashboard/Widget?key=hr.headcount&dir=high&warn={raw + 5}&bad={raw + 1}")).GetProperty("tone").GetString());
        Assert.Equal("good", (await Get(c, $"/Dashboard/Widget?key=hr.headcount&dir=high&warn={raw}&bad={raw - 1}")).GetProperty("tone").GetString());
        Assert.Equal("bad", (await Get(c, $"/Dashboard/Widget?key=hr.headcount&dir=low&warn={raw - 2}&bad={raw - 1}")).GetProperty("tone").GetString());
        Assert.Equal("good", (await Get(c, $"/Dashboard/Widget?key=hr.headcount&dir=low&warn={raw + 5}&bad={raw + 9}")).GetProperty("tone").GetString());
        var oee = await Get(c, "/Dashboard/Widget?key=mes.oee&warn=101&bad=100.5"); Assert.Equal("bad", oee.GetProperty("tone").GetString()); Assert.True(oee.TryGetProperty("raw", out _));
        // tiền: raw số thật, không phải chuỗi rút gọn
        Assert.True((await Get(c, "/Dashboard/Widget?key=fin.cash")).GetProperty("raw").ValueKind == JsonValueKind.Number);
        // xem chi tiết: tham số expand được chấp nhận
        Assert.Equal(JsonValueKind.Array, (await Get(c, "/Dashboard/Widget?key=alerts.list&top=60&expand=true")).GetProperty("items").ValueKind);
    }

    [Fact]
    public async Task WorkshopFilter_AndPermissions_ApplyToMesWidgets()
    {
        if (!_f.Enabled) return;
        var tag = "DW" + Guid.NewGuid().ToString("N")[..5];
        int sxId = 0, accessId = 0;
        string codeA = "LA" + tag, codeB = "LB" + tag;
        await _f.WithDbAsync(async db =>
        {
            var a = new WorkCenter { Code = "SA" + tag, Name = "Xuong A", Kind = ResourceKind.Workshop }; var b = new WorkCenter { Code = "SB" + tag, Name = "Xuong B", Kind = ResourceKind.Workshop };
            db.WorkCenters.AddRange(a, b); await db.SaveChangesAsync();
            db.WorkCenters.Add(new WorkCenter { Code = codeA, Name = "Line A", Kind = ResourceKind.Line, ParentId = a.Id, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 10, Workers = 1 });
            db.WorkCenters.Add(new WorkCenter { Code = codeB, Name = "Line B", Kind = ResourceKind.Line, ParentId = b.Id, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 10, Workers = 1 });
            await db.SaveChangesAsync();
            sxId = (await db.Users.FirstAsync(u => u.Username == "sanxuat")).Id;
            var acc = new WorkshopAccess { UserId = sxId, WorkCenterId = a.Id }; db.WorkshopAccesses.Add(acc); await db.SaveChangesAsync(); accessId = acc.Id;
            return 0;
        });
        try
        {
            var admin = await _f.LoginAsync("admin");
            var shopA = await _f.WithDbAsync(db => db.WorkCenters.Where(w => w.Code == "SA" + tag).Select(w => w.Id).FirstAsync());
            var shopB = await _f.WithDbAsync(db => db.WorkCenters.Where(w => w.Code == "SB" + tag).Select(w => w.Id).FirstAsync());
            string Codes(JsonElement e) => string.Join(",", e.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));
            var all = Codes(await Get(admin, "/Dashboard/Widget?key=mes.lines")); Assert.Contains(codeA, all); Assert.Contains(codeB, all);
            var onlyB = Codes(await Get(admin, $"/Dashboard/Widget?key=mes.lines&workshop={shopB}")); Assert.Contains(codeB, onlyB); Assert.DoesNotContain(codeA, onlyB);
            // người dùng bị giới hạn xưởng A chỉ thấy xưởng A, kể cả khi chọn lọc xưởng B
            var sx = await _f.LoginAsync("sanxuat");
            var sxAll = Codes(await Get(sx, "/Dashboard/Widget?key=mes.lines")); Assert.Contains(codeA, sxAll); Assert.DoesNotContain(codeB, sxAll);
            Assert.Equal("", Codes(await Get(sx, $"/Dashboard/Widget?key=mes.lines&workshop={shopB}")));
            Assert.Equal(JsonValueKind.Array, (await Get(sx, $"/Dashboard/Widget?key=mes.andon&workshop={shopB}")).GetProperty("items").ValueKind);
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.WorkshopAccesses.Where(a => a.Id == accessId).ExecuteDeleteAsync();
                await db.WorkCenters.Where(w => w.Code == codeA || w.Code == codeB).ExecuteDeleteAsync();
                await db.WorkCenters.Where(w => w.Code == "SA" + tag || w.Code == "SB" + tag).ExecuteDeleteAsync();
                return 0;
            });
        }
    }

    private static HttpRequestMessage Post(string url, string tok, object? body = null)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, url) { Content = body == null ? new StringContent("") : JsonContent.Create(body) };
        r.Headers.Add("RequestVerificationToken", tok); return r;
    }
    private static async Task<string> Tok(HttpClient c) => System.Text.RegularExpressions.Regex.Match(await c.GetStringAsync("/Dashboard"), "name=\"csrf-token\" content=\"([^\"]+)\"").Groups[1].Value;

    [Fact]
    public async Task RoleDefault_AppliesToUsersWithoutPersonalLayout_AndCanOverwriteThem()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var at = await Tok(admin);
        var wh = await _f.LoginAsync("thukho"); var wt = await Tok(wh);
        try
        {
            await wh.SendAsync(Post("/Dashboard/Reset", wt));
            // chỉ Admin / Giám đốc được đặt mặc định vai trò
            var denied = await wh.SendAsync(Post("/Dashboard/SetRoleDefault?role=Warehouse", wt));
            Assert.NotEqual(HttpStatusCode.OK, denied.StatusCode);

            // Admin dựng bố cục riêng: một widget kho, đặt làm mặc định cho vai trò Kho
            await admin.SendAsync(Post("/Dashboard/Save", at, new DashLayout { Widgets = new() { new() { Id = "rd1", Key = "inv.value", W = 6 } } }));
            var set = await admin.SendAsync(Post("/Dashboard/SetRoleDefault?role=Warehouse&apply=false", at));
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
            Assert.Contains("\"id\":\"rd1\"", System.Net.WebUtility.HtmlDecode(await wh.GetStringAsync("/Dashboard")));   // thủ kho chưa tự chỉnh → dùng mặc định vai trò

            // thủ kho tự chỉnh → giữ bố cục riêng khi chỉ "đặt mặc định"
            await wh.SendAsync(Post("/Dashboard/Save", wt, new DashLayout { Widgets = new() { new() { Id = "mine", Key = "alerts.count", W = 3 } } }));
            var page = System.Net.WebUtility.HtmlDecode(await wh.GetStringAsync("/Dashboard"));
            Assert.Contains("\"id\":\"mine\"", page); Assert.DoesNotContain("\"id\":\"rd1\"", page);

            // áp ngay: ghi đè bố cục cá nhân
            var apply = await admin.SendAsync(Post("/Dashboard/SetRoleDefault?role=Warehouse&apply=true", at));
            Assert.True(JsonDocument.Parse(await apply.Content.ReadAsStringAsync()).RootElement.GetProperty("affected").GetInt32() >= 1);
            var after = System.Net.WebUtility.HtmlDecode(await wh.GetStringAsync("/Dashboard"));
            Assert.Contains("\"id\":\"rd1\"", after); Assert.DoesNotContain("\"id\":\"mine\"", after);

            // bỏ mặc định → quay về bố cục theo vai trò có sẵn
            Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(Post("/Dashboard/ClearRoleDefault?role=Warehouse", at))).StatusCode);
            Assert.DoesNotContain("\"id\":\"rd1\"", System.Net.WebUtility.HtmlDecode(await wh.GetStringAsync("/Dashboard")));
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.SendAsync(Post("/Dashboard/SetRoleDefault?role=Hacker", at))).StatusCode);
        }
        finally
        {
            await admin.SendAsync(Post("/Dashboard/ClearRoleDefault?role=Warehouse", at));
            await admin.SendAsync(Post("/Dashboard/Reset", at)); await wh.SendAsync(Post("/Dashboard/Reset", wt));
        }
    }

    [Fact]
    public async Task Page_ShowsShareControlsOnlyForApprovers_AndRendersInEnglish()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var html = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync("/Dashboard"));
        Assert.Contains("dash-share", html); Assert.Contains("dash-print", html); Assert.Contains("dash-detail", html);
        Assert.DoesNotContain("dash-share", System.Net.WebUtility.HtmlDecode(await (await _f.LoginAsync("thukho")).GetStringAsync("/Dashboard")));
        try
        {
            await _f.PostAsync(admin, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
            var en = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync("/Dashboard"));
            Assert.Contains("Set as role default", en); Assert.Contains("Colour thresholds", en); Assert.Contains("Open full page", en); Assert.Contains("Print / PDF", en);
        }
        finally { await _f.PostAsync(admin, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/")); }
    }
}
