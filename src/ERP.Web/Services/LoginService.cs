using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record LoginResult(AppUser? User, string? Error, bool NeedTwoFactor = false);

/// <summary>Kiểm tra đăng nhập dùng chung cho web (cookie) và ứng dụng di động (token): khóa tạm, xác thực hai lớp, nhật ký.</summary>
public class LoginService
{
    private readonly ErpDbContext _db; private readonly IPasswordHasher<AppUser> _hasher; private readonly SecurityService _sec;
    public LoginService(ErpDbContext db, IPasswordHasher<AppUser> hasher, SecurityService sec) { _db = db; _hasher = hasher; _sec = sec; }

    public async Task<LoginResult> CheckAsync(string username, string password, string? code, string? ip)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Username == username);
        _db.AuditUserName = username; _db.AuditIp = ip;

        if (user != null && user.IsActive && SecurityService.IsLocked(user))
        {
            await _db.LogAsync("Đăng nhập bị chặn (khóa tạm)", "AppUser", "Người dùng", user.Id, username);
            return new(null, $"Tài khoản bị khóa tạm đến {user.LockoutUntil:HH:mm dd/MM} do nhập sai nhiều lần. Liên hệ quản trị viên để mở khóa ngay.");
        }

        if (user == null || !user.IsActive || _hasher.VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed)
        {
            await _db.LogAsync("Đăng nhập thất bại", "AppUser", "Người dùng", user?.Id, username);
            var locked = user != null && user.IsActive && await _sec.RegisterFailureAsync(user);
            return new(null, locked ? "Nhập sai quá số lần cho phép — tài khoản bị khóa tạm." : "Tên đăng nhập hoặc mật khẩu không đúng, hoặc tài khoản đã bị khóa.");
        }

        if (user.TwoFactorEnabled)
        {
            if (string.IsNullOrWhiteSpace(code)) return new(null, "Nhập mã xác thực 6 số từ ứng dụng xác thực.", true);
            if (!SecurityService.VerifyCode(user.TotpSecret, code))
            {
                await _db.LogAsync("Đăng nhập thất bại (mã xác thực sai)", "AppUser", "Người dùng", user.Id, username);
                var locked = await _sec.RegisterFailureAsync(user);
                return new(null, locked ? "Nhập sai quá số lần cho phép — tài khoản bị khóa tạm." : "Mã xác thực không đúng hoặc đã hết hạn.", true);
            }
        }
        await _sec.RegisterSuccessAsync(user);
        return new(user, null);
    }

    public static List<Claim> ClaimsFor(AppUser user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role),
            new(ClaimsExtensions.FullNameClaim, user.FullName),
            new(ClaimsExtensions.DepartmentClaim, user.Department)
        };
        claims.AddRange(BranchScope.ClaimsFor(user));
        return claims;
    }

    /// <summary>Ghi thời điểm và nhật ký đăng nhập thành công</summary>
    public async Task RecordAsync(AppUser user, string action, string? ip)
    {
        user.LastLoginAt = DateTime.Now;
        _db.AuditUserId = user.Id; _db.AuditUserName = user.FullName; _db.AuditIp = ip;
        await _db.LogAsync(action, "AppUser", "Người dùng", user.Id, user.Username);
        _db.AuditUserId = null;
        await _db.SaveChangesAsync();
    }
}
