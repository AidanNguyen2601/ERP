using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Chính sách bảo mật: độ mạnh mật khẩu, khóa tạm khi nhập sai, xác thực hai lớp (TOTP – RFC 6238), phân tách nhiệm vụ</summary>
public class SecurityService
{
    public const string MinLengthKey = "Security.PasswordMinLength", ComplexKey = "Security.PasswordComplex", MaxFailKey = "Security.MaxFailedLogins", LockMinKey = "Security.LockoutMinutes", SodKey = "Security.SeparationOfDuties", ExpiryKey = "Security.PasswordExpiryDays";
    private readonly ErpDbContext _db; private readonly SettingsService _set;
    public SecurityService(ErpDbContext db, SettingsService set) { _db = db; _set = set; }

    public async Task<(int MinLength, bool Complex, int MaxFailed, int LockMinutes, bool Sod, int ExpiryDays)> PolicyAsync() =>
        ((int)await _set.DecAsync(MinLengthKey, 8), await _set.BoolAsync(ComplexKey, true), (int)await _set.DecAsync(MaxFailKey, 5), (int)await _set.DecAsync(LockMinKey, 15), await _set.BoolAsync(SodKey, false), (int)await _set.DecAsync(ExpiryKey, 0));

    /// <summary>Trả về thông báo lỗi nếu mật khẩu không đạt chính sách, ngược lại null</summary>
    public async Task<string?> PasswordErrorAsync(string? pw, string? username = null)
    {
        var p = await PolicyAsync(); pw ??= "";
        if (pw.Length < p.MinLength) return $"Mật khẩu tối thiểu {p.MinLength} ký tự.";
        if (p.Complex && !(pw.Any(char.IsUpper) && pw.Any(char.IsLower) && pw.Any(char.IsDigit))) return "Mật khẩu phải có chữ hoa, chữ thường và chữ số.";
        if (!string.IsNullOrEmpty(username) && pw.Contains(username, StringComparison.OrdinalIgnoreCase)) return "Mật khẩu không được chứa tên đăng nhập.";
        return null;
    }

    public static bool IsLocked(AppUser u) => u.LockoutUntil != null && u.LockoutUntil > DateTime.Now;

    /// <summary>Ghi nhận một lần nhập sai; đủ số lần thì khóa tạm. Trả về true nếu tài khoản vừa bị khóa</summary>
    public async Task<bool> RegisterFailureAsync(AppUser u)
    {
        var p = await PolicyAsync();
        if (u.LockoutUntil != null && u.LockoutUntil <= DateTime.Now) { u.LockoutUntil = null; u.FailedLoginCount = 0; }
        u.FailedLoginCount++;
        var locked = p.MaxFailed > 0 && u.FailedLoginCount >= p.MaxFailed;
        if (locked) { u.LockoutUntil = DateTime.Now.AddMinutes(Math.Max(1, p.LockMinutes)); u.FailedLoginCount = 0; }
        await _db.SaveChangesAsync();
        return locked;
    }

    public async Task RegisterSuccessAsync(AppUser u) { u.FailedLoginCount = 0; u.LockoutUntil = null; await Task.CompletedTask; }

    public async Task<bool> PasswordExpiredAsync(AppUser u)
    {
        var p = await PolicyAsync();
        return p.ExpiryDays > 0 && (u.PasswordChangedAt ?? u.LastLoginAt ?? DateTime.Today) < DateTime.Now.AddDays(-p.ExpiryDays);
    }

    // ------------------------------------------------------------------ TOTP
    private const string B32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public static string NewSecret() { var b = RandomNumberGenerator.GetBytes(20); return Base32(b); }
    public static string Base32(byte[] data)
    {
        var sb = new System.Text.StringBuilder(); int buffer = 0, bits = 0;
        foreach (var by in data) { buffer = (buffer << 8) | by; bits += 8; while (bits >= 5) { sb.Append(B32[(buffer >> (bits - 5)) & 31]); bits -= 5; } }
        if (bits > 0) sb.Append(B32[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }
    public static byte[] FromBase32(string s)
    {
        var res = new List<byte>(); int buffer = 0, bits = 0;
        foreach (var c in s.Trim().Replace(" ", "").ToUpperInvariant()) { var v = B32.IndexOf(c); if (v < 0) continue; buffer = (buffer << 5) | v; bits += 5; if (bits >= 8) { res.Add((byte)((buffer >> (bits - 8)) & 0xFF)); bits -= 8; } }
        return res.ToArray();
    }
    public static string Code(string secret, long step)
    {
        var key = FromBase32(secret); var msg = BitConverter.GetBytes(step); if (BitConverter.IsLittleEndian) Array.Reverse(msg);
        using var h = new HMACSHA1(key); var hash = h.ComputeHash(msg); var o = hash[^1] & 0x0F;
        var bin = ((hash[o] & 0x7F) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
        return (bin % 1_000_000).ToString("D6");
    }
    public static bool VerifyCode(string? secret, string? code, DateTime? at = null)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(code)) return false;
        code = code.Trim().Replace(" ", ""); var step = new DateTimeOffset(at ?? DateTime.UtcNow, TimeSpan.Zero).ToUnixTimeSeconds() / 30;
        for (var d = -1; d <= 1; d++) if (Code(secret, step + d) == code) return true;
        return false;
    }
}
