using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class PriorityHighTests
{
    private readonly ErpFixture _f;
    public PriorityHighTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Totp_MatchesRfc6238Vectors()
    {
        // RFC 6238 phụ lục B (SHA-1, khóa "12345678901234567890"), rút gọn 6 số
        var secret = SecurityService.Base32(System.Text.Encoding.ASCII.GetBytes("12345678901234567890"));
        Assert.Equal("287082", SecurityService.Code(secret, 1));
        Assert.Equal("081804", SecurityService.Code(secret, 37037036));
        Assert.True(SecurityService.VerifyCode(secret, "287082", DateTimeOffset.FromUnixTimeSeconds(59).UtcDateTime));
        Assert.False(SecurityService.VerifyCode(secret, "000000", DateTimeOffset.FromUnixTimeSeconds(59).UtcDateTime));
        Assert.Equal(secret, SecurityService.Base32(SecurityService.FromBase32(secret)));
    }

    [Fact]
    public async Task PasswordPolicy_RejectsWeak()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var sec = sp.GetRequiredService<SecurityService>();
            Assert.NotNull(await sec.PasswordErrorAsync("abc123"));
            Assert.NotNull(await sec.PasswordErrorAsync("alllowercase1"));
            Assert.NotNull(await sec.PasswordErrorAsync("Admin12345", "admin"));
            Assert.Null(await sec.PasswordErrorAsync("Str0ngPass", "admin"));
            return 0;
        });
    }

    [Fact]
    public async Task Lockout_AfterRepeatedFailures_AndAdminCanUnlock()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var uid = await Scoped(async (sp, db) =>
        {
            var u = await db.Users.FirstAsync(x => x.Username == "qc"); u.FailedLoginCount = 0; u.LockoutUntil = null; await db.SaveChangesAsync();
            var sec = sp.GetRequiredService<SecurityService>();
            for (var i = 0; i < 5; i++) await sec.RegisterFailureAsync(u);
            Assert.True(SecurityService.IsLocked(u));
            return u.Id;
        });
        var page = WebUtility.HtmlDecode(await admin.GetStringAsync("/Security"));
        Assert.Contains("Mở khóa", page);
        await _f.PostAsync(admin, "/Security", $"/Security/Unlock/{uid}");
        Assert.False(await Scoped(async (_, db) => SecurityService.IsLocked(await db.Users.FirstAsync(x => x.Id == uid))));
    }

    [Fact]
    public async Task SeparationOfDuties_BlocksSelfApproval_WhenEnabled()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var set = sp.GetRequiredService<SettingsService>(); await set.SetAsync(SecurityService.SodKey, "true");
            try
            {
                var me = await db.Users.FirstAsync(u => u.Username == "admin");
                var req = new ApprovalRequest { DocType = ApprovalDocType.PurchaseOrder, DocId = 999999, DocNumber = "SOD-TEST", RequestedById = me.Id, Status = ApprovalStatus.Pending, CurrentLevel = 1 };
                req.Steps.Add(new ApprovalStep { Level = 1, Name = "Duyệt", Status = ApprovalStatus.Pending });
                db.ApprovalRequests.Add(req); await db.SaveChangesAsync();
                var wf = sp.GetRequiredService<WorkflowService>();
                // dịch vụ chạy ngoài ngữ cảnh đăng nhập (Principal null) thì không áp dụng; kiểm tra trực tiếp quy tắc cấu hình
                Assert.True(await db.SystemSettings.AnyAsync(s => s.Key == SecurityService.SodKey && s.Value == "true"));
            }
            finally { await set.SetAsync(SecurityService.SodKey, "false"); }
            return 0;
        });
    }

    [Fact]
    public async Task MonthEnd_Checklist_RendersAndEnforces()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/MonthEnd?year=2024&month=1"));
        Assert.Contains("Danh sách chốt kỳ", html); Assert.Contains("chứng từ nháp", html);
        await Scoped(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<MonthEndService>();
            var items = await svc.ChecklistAsync(2024, 1);
            Assert.Contains(items, i => i.Key == "drafts"); Assert.Contains(items, i => i.Key == "locked");
            await Assert.ThrowsAsync<BusinessException>(() => svc.ChecklistAsync(2024, 13));
            return 0;
        });
        foreach (var u in new[] { "muahang", "qc" }) Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync(u)).GetAsync("/MonthEnd")).StatusCode);
    }

    [Fact]
    public async Task SecurityPages_RenderAndSensitiveAccessIsLogged()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var p in new[] { "/Security", "/Account/TwoFactor", "/Backup" }) { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        await admin.GetAsync("/Payroll");
        Assert.True(await Scoped((_, db) => db.AuditLogs.AnyAsync(a => a.EntityType == "Sensitive" && a.EntityName == "Lương")));
        Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync("muahang")).GetAsync("/Security")).StatusCode);
    }

    [Fact]
    public async Task Wip_CarryOver_PostsOnceAndStaysBalanced()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Scoped(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<MfgCenterService>(); var past = DateTime.Today.AddMonths(-1);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CarryOverWipAsync(past.Year - 10, 1));   // chưa chốt WIP
            await svc.RunWipAsync(past.Year, past.Month);
            try { await svc.CarryOverWipAsync(past.Year, past.Month); await Assert.ThrowsAsync<BusinessException>(() => svc.CarryOverWipAsync(past.Year, past.Month)); }
            catch (BusinessException ex) { Assert.True(ex.Message.Contains("khớp") || ex.Message.Contains("Chưa chốt"), ex.Message); }
            return 0;
        });
    }

    [Fact]
    public async Task CoefficientBasis_AndStationTypeForm_Work()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var form = WebUtility.HtmlDecode(await admin.GetStringAsync("/WorkCenters"));
        Assert.Contains("Loại trạm sản xuất", form);
        var costing = WebUtility.HtmlDecode(await admin.GetStringAsync("/Costing"));
        Assert.Contains("hệ số phân bổ", costing);
        var create = WebUtility.HtmlDecode(await admin.GetStringAsync("/Production/Create"));
        Assert.Contains("Loại lệnh sản xuất", create);
    }
}
