using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

/// <summary>Giao diện không dùng hộp thoại của trình duyệt (confirm / alert / prompt) – dùng ERP.confirm / ERP.alert / ERP.prompt</summary>
public class NoBrowserDialogTests
{
    private static string WebRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "src", "ERP.Web"))) d = d.Parent;
        return Path.Combine(d!.FullName, "src", "ERP.Web");
    }

    [Fact]
    public void ViewsAndScripts_DoNotUseBrowserDialogs()
    {
        var root = WebRoot();
        var files = Directory.GetFiles(Path.Combine(root, "Views"), "*.cshtml", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(Path.Combine(root, "wwwroot", "js"), "*.js"));
        var call = new Regex(@"(?<![\w.$])(alert|confirm|prompt)\s*\(");
        var bad = new List<string>();
        foreach (var f in files)
        {
            var lines = File.ReadAllLines(f);
            for (var i = 0; i < lines.Length; i++)
                if (call.IsMatch(lines[i]) && !lines[i].Contains("window.confirm(msg)")) bad.Add($"{Path.GetRelativePath(root, f)}:{i + 1}");
        }
        Assert.True(bad.Count == 0, "Còn dùng hộp thoại trình duyệt:\n" + string.Join("\n", bad));
    }
}

[Collection("erp")]
public class NotificationPrefTests
{
    private readonly ErpFixture _f;
    public NotificationPrefTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task MutedCategory_SkipsNormal_ButKeepsUrgent()
    {
        if (!_f.Enabled) return;
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        var user = await db.Users.FirstAsync(u => u.Username == "sanxuat");
        db.UserPreferences.Add(new UserPreference { UserId = user.Id, Key = NotificationPrefs.AppKey("mes"), Value = "0" });
        await db.SaveChangesAsync();
        try
        {
            var svc = scope.ServiceProvider.GetRequiredService<NotificationService>();
            var tag = Guid.NewGuid().ToString("N")[..8];
            await svc.SendAsync(new[] { user }, "Thường " + tag, null, null, "info", "MES");
            await svc.SendAsync(new[] { user }, "Khẩn " + tag, null, null, "danger", "MES");
            await svc.SendAsync(new[] { user }, "Duyệt " + tag, null, null, "info", "Phê duyệt");
            var got = await db.Notifications.Where(n => n.UserId == user.Id && n.Title.EndsWith(tag)).Select(n => n.Title).ToListAsync();
            Assert.DoesNotContain("Thường " + tag, got);
            Assert.Contains("Khẩn " + tag, got);
            Assert.Contains("Duyệt " + tag, got);
        }
        finally
        {
            db.UserPreferences.RemoveRange(db.UserPreferences.Where(p => p.UserId == user.Id && p.Key.StartsWith("notify.")));
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task SettingsPage_SavesPreferences_AndCountReportsPopup()
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync("ketoan");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Notifications/Settings")).StatusCode);
        var r = await _f.PostAsync(c, "/Notifications/Settings", "/Notifications/SaveSettings", ("app", "approval"), ("email", "approval"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var uid = await _f.WithDbAsync(db => db.Users.Where(u => u.Username == "ketoan").Select(u => u.Id).FirstAsync());
        var off = await _f.WithDbAsync(db => db.UserPreferences.Where(p => p.UserId == uid && p.Value == "0").Select(p => p.Key).ToListAsync());
        Assert.Contains(NotificationPrefs.PopupKey, off);
        Assert.Contains(NotificationPrefs.AppKey("mes"), off);
        Assert.DoesNotContain(NotificationPrefs.AppKey("approval"), off);
        Assert.Contains("\"popup\":false", await c.GetStringAsync("/Notifications/Count"));
        await _f.WithDbAsync(async db => { db.UserPreferences.RemoveRange(db.UserPreferences.Where(p => p.UserId == uid && p.Key.StartsWith("notify."))); await db.SaveChangesAsync(); return 0; });
    }
}
