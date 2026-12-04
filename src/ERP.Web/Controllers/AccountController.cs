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


        var user = await _db.Users.FirstOrDefaultAsync(u => u.Username == vm.Username);
        var sec = HttpContext.RequestServices.GetRequiredService<SecurityService>();
        _db.AuditUserName = vm.Username; _db.AuditIp = HttpContext.Connection.RemoteIpAddress?.ToString();

        if (user != null && user.IsActive && SecurityService.IsLocked(user))
        {
            await _db.LogAsync("Đăng nhập bị chặn (khóa tạm)", "AppUser", "Người dùng", user.Id, vm.Username);
            ModelState.AddModelError(string.Empty, $"Tài khoản bị khóa tạm đến {user.LockoutUntil:HH:mm dd/MM} do nhập sai nhiều lần. Liên hệ quản trị viên để mở khóa ngay.");
            return View(vm);
        }

        if (user == null || !user.IsActive ||
            _hasher.VerifyHashedPassword(user, user.PasswordHash, vm.Password) == PasswordVerificationResult.Failed)
        {
            await _db.LogAsync("Đăng nhập thất bại", "AppUser", "Người dùng", user?.Id, vm.Username);
            var locked = user != null && user.IsActive && await sec.RegisterFailureAsync(user);
            ModelState.AddModelError(string.Empty, locked ? "Nhập sai quá số lần cho phép — tài khoản bị khóa tạm." : "Tên đăng nhập hoặc mật khẩu không đúng, hoặc tài khoản đã bị khóa.");
            return View(vm);
        }

        if (user.TwoFactorEnabled)
        {
            if (string.IsNullOrWhiteSpace(vm.TwoFactorCode)) { vm.NeedTwoFactor = true; ModelState.AddModelError(string.Empty, "Nhập mã xác thực 6 số từ ứng dụng xác thực."); return View(vm); }
            if (!SecurityService.VerifyCode(user.TotpSecret, vm.TwoFactorCode))
            {
                await _db.LogAsync("Đăng nhập thất bại (mã xác thực sai)", "AppUser", "Người dùng", user.Id, vm.Username);
                var locked2 = await sec.RegisterFailureAsync(user); vm.NeedTwoFactor = true;
                ModelState.AddModelError(string.Empty, locked2 ? "Nhập sai quá số lần cho phép — tài khoản bị khóa tạm." : "Mã xác thực không đúng hoặc đã hết hạn.");
                return View(vm);
            }
        }
        await sec.RegisterSuccessAsync(user);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role),
            new(ClaimsExtensions.FullNameClaim, user.FullName),
            new(ClaimsExtensions.DepartmentClaim, user.Department)
        };

        claims.AddRange(ERP.Web.Services.BranchScope.ClaimsFor(user));
        Response.Cookies.Append(ERP.Web.Infrastructure.Lang.Cookie, user.Language == "en" ? "en" : "vi", new CookieOptions { IsEssential = true, SameSite = SameSiteMode.Lax, Expires = DateTimeOffset.Now.AddYears(1) });
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal,
            new AuthenticationProperties { IsPersistent = vm.RememberMe });

        user.LastLoginAt = DateTime.Now;
        _db.AuditUserId = user.Id; _db.AuditUserName = user.FullName; _db.AuditIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        await _db.LogAsync("Đăng nhập", "AppUser", "Người dùng", user.Id, user.Username);
        _db.AuditUserId = null;
        await _db.SaveChangesAsync();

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
