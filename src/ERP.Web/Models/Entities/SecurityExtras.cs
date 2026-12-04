namespace ERP.Web.Models.Entities;

/// <summary>Bảo mật tài khoản: khóa tạm khi nhập sai nhiều lần, xác thực hai lớp (TOTP), ngày đổi mật khẩu</summary>
public partial class AppUser
{
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutUntil { get; set; }
    public bool TwoFactorEnabled { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(64)] public string? TotpSecret { get; set; }
    public DateTime? PasswordChangedAt { get; set; }
}
