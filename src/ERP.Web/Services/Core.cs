using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;

namespace ERP.Web.Services;

/// <summary>Lỗi nghiệp vụ: hiển thị thông báo cho người dùng, không phải lỗi hệ thống</summary>
public class BusinessException : Exception
{
    public BusinessException(string message) : base(message) { }
}

/// <summary>Chứng từ đã được gửi duyệt (không phải lỗi): thông báo dạng cảnh báo, dữ liệu vẫn được lưu</summary>
public class PendingApprovalException : BusinessException
{
    public PendingApprovalException(string message) : base(message) { }
}

/// <summary>Cấu hình nghiệp vụ (appsettings.json → "Erp")</summary>
public class ErpSettings
{
    public string CompanyName { get; set; } = "Công ty Cổ phần Demo ERP";
    public string CompanyTaxCode { get; set; } = "0312345678";
    public string CompanyAddress { get; set; } = "TP. Hồ Chí Minh";
    /// <summary>Ký hiệu hóa đơn điện tử bán ra</summary>
    public string InvoiceSeries { get; set; } = "1C26TAA";
    /// <summary>Đơn mua có tổng tiền từ ngưỡng này phải được Ban Giám đốc duyệt</summary>
    public decimal PoApprovalThreshold { get; set; } = 100_000_000;
}

/// <summary>Sinh số chứng từ dạng PREFIX + yyMM + "-" + 4 chữ số, tăng dần theo tháng</summary>
public static class DocNumbers
{
    public static async Task<string> NextAsync(IQueryable<string> existing, string prefix, DateTime date)
    {
        var head = $"{prefix}{date:yyMM}-";
        var numbers = await existing.IgnoreQueryFilters().Where(n => n.StartsWith(head)).ToListAsync();   // số chứng từ duy nhất trên mọi chi nhánh
        var max = numbers.Select(n => int.TryParse(n[head.Length..], out var k) ? k : 0).DefaultIfEmpty(0).Max();
        return $"{head}{max + 1:0000}";
    }
}

/// <summary>Người dùng hiện tại (dùng trong service)</summary>
public class CurrentUser
{
    private readonly IHttpContextAccessor _http;
    public CurrentUser(IHttpContextAccessor http) => _http = http;
    public int? Id => _http.HttpContext?.User.Identity?.IsAuthenticated == true ? _http.HttpContext.User.GetUserId() : null;
    public string Name => _http.HttpContext?.User.GetFullName() ?? "Hệ thống";
    public System.Security.Claims.ClaimsPrincipal? Principal => _http.HttpContext?.User.Identity?.IsAuthenticated == true ? _http.HttpContext.User : null;
}

/// <summary>
/// Thông tin công ty dùng trên mọi màn hình, chứng từ in, báo cáo, tờ khai và hóa đơn điện tử: lấy từ công ty mẹ khai báo ở “Công ty &amp; chi nhánh”
/// (đổi tên / MST / địa chỉ ở đó là có hiệu lực ngay, không phải sửa cấu hình). Chưa có công ty nào thì dùng giá trị trong appsettings.json → "Erp".
/// </summary>
public sealed class CompanyAwareOptions : Microsoft.Extensions.Options.IOptions<ErpSettings>
{
    private static (string Name, string Tax, string Address)? _cache; private static DateTime _at;
    private static readonly object Lock = new();
    private readonly Microsoft.Extensions.Options.IOptionsMonitor<ErpSettings> _base; private readonly IServiceScopeFactory _scopes;
    public CompanyAwareOptions(Microsoft.Extensions.Options.IOptionsMonitor<ErpSettings> baseCfg, IServiceScopeFactory scopes) { _base = baseCfg; _scopes = scopes; }

    /// <summary>Gọi sau khi sửa công ty để các màn hình lấy thông tin mới ngay</summary>
    public static void Invalidate() { lock (Lock) _cache = null; }

    public ErpSettings Value
    {
        get
        {
            var b = _base.CurrentValue; var p = Profile();
            return new ErpSettings
            {
                CompanyName = p?.Name ?? b.CompanyName, CompanyTaxCode = p?.Tax ?? b.CompanyTaxCode, CompanyAddress = p?.Address ?? b.CompanyAddress,
                InvoiceSeries = b.InvoiceSeries, PoApprovalThreshold = b.PoApprovalThreshold
            };
        }
    }

    private (string Name, string Tax, string Address)? Profile()
    {
        lock (Lock)
        {
            if (_cache != null && (DateTime.UtcNow - _at).TotalSeconds < 30) return _cache;
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ERP.Web.Data.ErpDbContext>();
                var c = db.Companies.AsNoTracking().Where(x => x.IsActive).OrderByDescending(x => x.IsParent).ThenBy(x => x.Id).FirstOrDefault();
                if (c != null) { _cache = (c.Name, c.TaxCode ?? "", c.Address ?? ""); _at = DateTime.UtcNow; return _cache; }
            }
            catch { /* chưa có bảng / lỗi kết nối: dùng cấu hình */ }
            return null;
        }
    }
}

/// <summary>Chế độ xem trước bút toán: mọi thay đổi trong cơ sở dữ liệu bị hoàn tác, đồng thời chặn các tác vụ ra bên ngoài (email, webhook, hóa đơn điện tử)</summary>
public static class PreviewScope
{
    private static readonly AsyncLocal<bool> Flag = new();
    public static bool Active { get => Flag.Value; set => Flag.Value = value; }
}
