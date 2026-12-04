using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Chính sách bảo mật: mật khẩu, khóa tạm khi nhập sai, phân tách nhiệm vụ; mở khóa tài khoản và đặt lại xác thực hai lớp</summary>
[Authorize(Roles = AppRoles.Admin)]
public class SecurityController : ErpControllerBase
{
    private readonly SecurityService _sec; private readonly SettingsService _set;
    public SecurityController(ErpDbContext db, SecurityService sec, SettingsService set) : base(db) { _sec = sec; _set = set; }

    public async Task<IActionResult> Index()
    {
        ViewBag.Policy = await _sec.PolicyAsync();
        ViewBag.Users = await Db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync();
        var since = DateTime.Now.AddDays(-30);
        ViewBag.Sensitive = await Db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "Sensitive" && a.At >= since).OrderByDescending(a => a.At).Take(30).ToListAsync();
        ViewBag.Failures = await Db.AuditLogs.CountAsync(a => a.Action.StartsWith("Đăng nhập thất bại") && a.At >= since);
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int minLength, bool complex, int maxFailed, int lockMinutes, bool sod, int expiryDays)
    {
        if (minLength is < 6 or > 64 || maxFailed is < 0 or > 20 || lockMinutes is < 1 or > 1440 || expiryDays is < 0 or > 3650) { Error("Giá trị không hợp lệ (mật khẩu tối thiểu 6–64, số lần sai 0–20, thời gian khóa 1–1440 phút, hạn mật khẩu 0–3650 ngày)."); return RedirectToAction(nameof(Index)); }
        await _set.SetAsync(SecurityService.MinLengthKey, minLength.ToString()); await _set.SetAsync(SecurityService.ComplexKey, complex ? "true" : "false");
        await _set.SetAsync(SecurityService.MaxFailKey, maxFailed.ToString()); await _set.SetAsync(SecurityService.LockMinKey, lockMinutes.ToString());
        await _set.SetAsync(SecurityService.SodKey, sod ? "true" : "false"); await _set.SetAsync(SecurityService.ExpiryKey, expiryDays.ToString());
        Success("Đã lưu chính sách bảo mật.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Unlock(int id)
    {
        var u = await Db.Users.FindAsync(id); if (u == null) return NotFound();
        u.FailedLoginCount = 0; u.LockoutUntil = null; await Db.SaveChangesAsync(); Success($"Đã mở khóa tài khoản {u.Username}.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetTwoFactor(int id)
    {
        var u = await Db.Users.FindAsync(id); if (u == null) return NotFound();
        u.TwoFactorEnabled = false; u.TotpSecret = null; await Db.SaveChangesAsync();
        await Db.LogAsync("Đặt lại xác thực hai lớp", "AppUser", "Người dùng", u.Id, u.Username);
        Success($"Đã tắt xác thực hai lớp của {u.Username}; người dùng tự bật lại khi cần.");
        return RedirectToAction(nameof(Index));
    }
}
