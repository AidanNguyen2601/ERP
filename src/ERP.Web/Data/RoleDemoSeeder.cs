using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;

namespace ERP.Web.Data;

/// <summary>
/// Tài khoản mẫu cho các vai trò theo ngành (mật khẩu Abc@123, như các tài khoản mẫu khác).
/// Chạy cùng dữ liệu mẫu (Database:SeedOnStartup); vai trò nào đã có người dùng thì bỏ qua.
/// </summary>
public static class RoleDemoSeeder
{
    public static readonly (string Username, string FullName, string Role, string Department)[] Users =
    {
        ("nhansu", "Ngô Thị Hạnh", AppRoles.Hr, "Phòng Nhân sự"),
        ("logistics", "Trương Văn Hải", AppRoles.Logistics, "Phòng Logistics"),
        ("banle", "Lý Thị Ngọc", AppRoles.Retail, "Chuỗi cửa hàng"),
        ("xaydung", "Huỳnh Văn Long", AppRoles.Construction, "Ban Quản lý công trình"),
        ("thucpham", "Mai Thị Thu", AppRoles.Food, "Xưởng thực phẩm"),
        ("phanphoi", "Đinh Văn Toàn", AppRoles.Distribution, "Phòng Phân phối"),
        ("dichvu", "Bùi Thị Yến", AppRoles.Services, "Phòng Dịch vụ & dự án"),
    };

    public static async Task SeedAsync(IServiceProvider sp, ErpDbContext db, ILogger log)
    {
        var hasher = sp.GetRequiredService<IPasswordHasher<AppUser>>();
        var added = new List<string>();
        foreach (var (username, name, role, dept) in Users)
        {
            if (await db.Users.AnyAsync(u => u.Role == role || u.Username == username)) continue;
            var u = new AppUser { Username = username, FullName = name, Role = role, Department = dept, Email = $"{username}@noithatdemo.vn" };
            u.PasswordHash = hasher.HashPassword(u, "Abc@123");
            db.Users.Add(u);
            added.Add(username);
        }
        if (added.Count == 0) return;
        await db.SaveChangesAsync();
        log.LogInformation("Đã thêm tài khoản mẫu cho vai trò theo ngành: {Users}", string.Join(", ", added));
    }
}
