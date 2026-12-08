using ERP.Web.Services;
using System.Security.Claims;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ERP.Web.Controllers;

public class AccountController : Controller
{
    private readonly ErpDbContext _db;
    private readonly IPasswordHasher<AppUser> _hasher;

    public AccountController(ErpDbContext db, IPasswordHasher<AppUser> hasher)
    {
        _db = db;
        _hasher = hasher;
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true) return RedirectToAction("Index", "Home");
        return View(new LoginViewModel { ReturnUrl = returnUrl });
    }

    [AllowAnonymous]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel vm)
    {
        if (!ModelState.IsValid) return View(vm);

        var login = HttpContext.RequestServices.GetRequiredService<LoginService>();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var res = await login.CheckAsync(vm.Username, vm.Password, vm.TwoFactorCode, ip);
        if (res.User is not { } user)
        {
            vm.NeedTwoFactor = res.NeedTwoFactor;
            ModelState.AddModelError(string.Empty, res.Error!);
            return View(vm);
        }

        Response.Cookies.Append(ERP.Web.Infrastructure.Lang.Cookie, user.Language == "en" ? "en" : "vi", new CookieOptions { IsEssential = true, SameSite = SameSiteMode.Lax, Expires = DateTimeOffset.Now.AddYears(1) });
        var principal = new ClaimsPrincipal(new ClaimsIdentity(LoginService.ClaimsFor(user), CookieAuthenticationDefaults.AuthenticationScheme));
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal,
            new AuthenticationProperties { IsPersistent = vm.RememberMe });

        await login.RecordAsync(user, "Đăng nhập", ip);

        var sec = HttpContext.RequestServices.GetRequiredService<SecurityService>();
        if (await sec.PasswordExpiredAsync(user)) { TempData["Warning"] = "Mật khẩu đã hết hạn theo chính sách bảo mật — vui lòng đổi mật khẩu."; return RedirectToAction(nameof(ChangePassword)); }
        if (!string.IsNullOrEmpty(vm.ReturnUrl) && Url.IsLocalUrl(vm.ReturnUrl))
            return Redirect(vm.ReturnUrl);
        return RedirectToAction("Index", "Home");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    public IActionResult ChangePassword() => View(new ChangePasswordViewModel());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel vm)
    {
        if (!ModelState.IsValid) return View(vm);

        var user = await _db.Users.FindAsync(User.GetUserId());
        if (user == null) return NotFound();

        if (_hasher.VerifyHashedPassword(user, user.PasswordHash, vm.CurrentPassword) == PasswordVerificationResult.Failed)
        {
            ModelState.AddModelError(nameof(vm.CurrentPassword), "Mật khẩu hiện tại không đúng");
            return View(vm);
        }

        var pwErr = await HttpContext.RequestServices.GetRequiredService<SecurityService>().PasswordErrorAsync(vm.NewPassword, user.Username);
        if (pwErr != null) { ModelState.AddModelError(nameof(vm.NewPassword), pwErr); return View(vm); }
        if (_hasher.VerifyHashedPassword(user, user.PasswordHash, vm.NewPassword) != PasswordVerificationResult.Failed) { ModelState.AddModelError(nameof(vm.NewPassword), "Mật khẩu mới phải khác mật khẩu hiện tại."); return View(vm); }
        user.PasswordChangedAt = DateTime.Now;
        user.PasswordHash = _hasher.HashPassword(user, vm.NewPassword);
        await _db.SaveChangesAsync();
        TempData["Success"] = "Đổi mật khẩu thành công.";
        return RedirectToAction("Index", "Home");
    }


    // ------------------------------------------------------------------ Xác thực hai lớp (TOTP)
    [HttpGet]
    public async Task<IActionResult> TwoFactor()
    {
        var u = await _db.Users.FindAsync(User.GetUserId()); if (u == null) return NotFound();
        if (!u.TwoFactorEnabled)
        {
            var secret = TempData.Peek("TotpPending") as string ?? SecurityService.NewSecret(); TempData["TotpPending"] = secret;
            ViewBag.Secret = secret; ViewBag.Uri = $"otpauth://totp/ERP%20Suite:{Uri.EscapeDataString(u.Username)}?secret={secret}&issuer=ERP%20Suite&digits=6&period=30";
        }
        ViewBag.Enabled = u.TwoFactorEnabled;
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EnableTwoFactor(string code)
    {
        var u = await _db.Users.FindAsync(User.GetUserId()); if (u == null) return NotFound();
        var secret = TempData["TotpPending"] as string;
        if (secret == null || !SecurityService.VerifyCode(secret, code)) { TempData["Error"] = "Mã xác thực không đúng — kiểm tra đồng hồ điện thoại và thử lại."; return RedirectToAction(nameof(TwoFactor)); }
        u.TotpSecret = secret; u.TwoFactorEnabled = true; await _db.SaveChangesAsync();
        _db.AuditUserId = u.Id; _db.AuditUserName = u.FullName; await _db.LogAsync("Bật xác thực hai lớp", "AppUser", "Người dùng", u.Id, u.Username);
        TempData["Success"] = "Đã bật xác thực hai lớp. Từ lần đăng nhập sau cần nhập mã 6 số.";
        return RedirectToAction(nameof(TwoFactor));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DisableTwoFactor(string password, string code)
    {
        var u = await _db.Users.FindAsync(User.GetUserId()); if (u == null) return NotFound();
        if (_hasher.VerifyHashedPassword(u, u.PasswordHash, password ?? "") == PasswordVerificationResult.Failed || !SecurityService.VerifyCode(u.TotpSecret, code))
        { TempData["Error"] = "Mật khẩu hoặc mã xác thực không đúng."; return RedirectToAction(nameof(TwoFactor)); }
        u.TwoFactorEnabled = false; u.TotpSecret = null; await _db.SaveChangesAsync();
        _db.AuditUserId = u.Id; _db.AuditUserName = u.FullName; await _db.LogAsync("Tắt xác thực hai lớp", "AppUser", "Người dùng", u.Id, u.Username);
        TempData["Success"] = "Đã tắt xác thực hai lớp.";
        return RedirectToAction(nameof(TwoFactor));
    }
    [AllowAnonymous]
    public IActionResult AccessDenied(string? reason) { ViewBag.Reason = reason; return View(); }
}
