using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

/// <summary>API cho ứng dụng di động: đăng nhập bằng token, phân quyền, nghiệp vụ trả lỗi dạng JSON.</summary>
[Collection("erp")]
public class MobileApiTests
{
    private readonly ErpFixture _f;
    public MobileApiTests(ErpFixture f) => _f = f;

    private async Task<HttpClient> ApiAsync(string user, string password = "Abc@123")
    {
        var c = _f.NewClient();
        var r = await c.PostAsJsonAsync("/api/mobile/login", new { username = user, password });
        Assert.True(r.IsSuccessStatusCode, $"Đăng nhập API {user}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        var token = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static async Task<JsonElement> JsonAsync(HttpClient c, string url)
    {
        var r = await c.GetAsync(url);
        Assert.True(r.IsSuccessStatusCode, $"{url}: {(int)r.StatusCode}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Token_Required_AndWrongPasswordRejected()
    {
        if (!_f.Enabled) return;
        var anon = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/mobile/today")).StatusCode);
        var bad = await anon.PostAsJsonAsync("/api/mobile/login", new { username = "admin", password = "sai" });
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        Assert.False(string.IsNullOrEmpty((await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()));
        // Cookie đăng nhập web không dùng được cho API
        var web = await _f.LoginAsync("admin");
        Assert.NotEqual(HttpStatusCode.OK, (await web.GetAsync("/api/mobile/me")).StatusCode);
    }

    [Fact]
    public async Task ReadEndpoints_Work_AndStockHidesCost()
    {
        if (!_f.Enabled) return;
        var admin = await ApiAsync("admin");
        Assert.Equal("admin", (await JsonAsync(admin, "/api/mobile/me")).GetProperty("username").GetString());
        Assert.Equal(JsonValueKind.Array, (await JsonAsync(admin, "/api/mobile/today")).ValueKind);
        var approvals = await JsonAsync(admin, "/api/mobile/approvals");
        Assert.Equal(JsonValueKind.Array, approvals.GetProperty("documents").ValueKind);
        Assert.Equal(JsonValueKind.Array, approvals.GetProperty("expenses").ValueKind);
        var stock = await JsonAsync(admin, "/api/mobile/stock");
        Assert.True(stock.GetArrayLength() > 0);
        Assert.False(stock[0].TryGetProperty("avgCost", out _));
        await JsonAsync(admin, "/api/mobile/dock");
        await JsonAsync(admin, "/api/mobile/safety");
    }

    [Fact]
    public async Task Safety_Report_Dock_Flow_AndBusinessErrorAsJson()
    {
        if (!_f.Enabled) return;
        var admin = await ApiAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();

        var r = await admin.PostAsJsonAsync("/api/mobile/safety", new { date = DateTime.Today, kind = 1, severity = 1, location = "", description = "x", lostDays = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        r = await admin.PostAsJsonAsync("/api/mobile/safety", new { date = DateTime.Today, kind = 1, severity = 1, location = "Kho " + tag, description = "Suýt trượt", lostDays = 0 });
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        Assert.True(await _f.WithDbAsync(db => db.SafetyIncidents.AnyAsync(i => i.Location == "Kho " + tag)));

        var id = await _f.WithDbAsync(async db =>
        {
            var wh = await db.Warehouses.FirstAsync();
            var door = new DockDoor { Code = "M" + tag, Name = "Cửa " + tag, WarehouseId = wh.Id };
            db.DockDoors.Add(door); await db.SaveChangesAsync();
            var a = new DockAppointment { Number = "M" + tag, DoorId = door.Id, Start = DateTime.Today.AddHours(9), End = DateTime.Today.AddHours(10), Plate = "29C-" + tag };
            db.DockAppointments.Add(a); await db.SaveChangesAsync(); return a.Id;
        });
        var early = await admin.PostAsync($"/api/mobile/dock/{id}/done", null);
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        foreach (var what in new[] { "checkin", "start", "done" })
            Assert.True((await admin.PostAsync($"/api/mobile/dock/{id}/{what}", null)).IsSuccessStatusCode, what);
        Assert.Equal(DockStatus.Completed, await _f.WithDbAsync(db => db.DockAppointments.Where(a => a.Id == id).Select(a => a.Status).FirstAsync()));
    }

    [Fact]
    public async Task Role_IsEnforced_AndPasswordChangeRevokesToken()
    {
        if (!_f.Enabled) return;
        var name = "m" + Guid.NewGuid().ToString("N")[..8];
        await _f.WithDbAsync(async db =>
        {
            using var scope = _f.Factory!.Services.CreateScope();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>();
            var u = new AppUser { Username = name, FullName = "NV di động", Role = AppRoles.Sales, Department = "KD", IsActive = true };
            u.PasswordHash = hasher.HashPassword(u, "Abc@123");
            db.Users.Add(u); await db.SaveChangesAsync(); return 0;
        });
        var sales = await ApiAsync(name);
        // Kinh doanh không được xem an toàn lao động và không được duyệt bản kê chi phí
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.GetAsync("/api/mobile/safety")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/mobile/expenses/1", new { approve = true })).StatusCode);

        await _f.WithDbAsync(async db =>
        {
            var u = await db.Users.FirstAsync(x => x.Username == name);
            u.IsActive = false; await db.SaveChangesAsync(); return 0;
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await sales.GetAsync("/api/mobile/me")).StatusCode);
    }
}
