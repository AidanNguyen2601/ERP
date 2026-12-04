using Microsoft.AspNetCore.Mvc.Filters;
using ERP.Web.Data;

namespace ERP.Web.Infrastructure;

/// <summary>Ghi nhật ký mỗi lần người dùng mở màn hình chứa dữ liệu nhạy cảm (lương, giá vốn, hồ sơ nhân sự)</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class SensitiveAccessAttribute : ActionFilterAttribute
{
    private readonly string _area;
    public SensitiveAccessAttribute(string area) => _area = area;

    public override async Task OnActionExecutionAsync(ActionExecutingContext ctx, ActionExecutionDelegate next)
    {
        var http = ctx.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method) && http.User.Identity?.IsAuthenticated == true)
        {
            try
            {
                var db = http.RequestServices.GetRequiredService<ErpDbContext>();
                db.AuditUserId = http.User.GetUserId(); db.AuditUserName = http.User.Identity?.Name; db.AuditIp = http.Connection.RemoteIpAddress?.ToString();
                var act = ctx.RouteData.Values["action"]?.ToString(); var ctl = ctx.RouteData.Values["controller"]?.ToString();
                await db.LogAsync("Xem dữ liệu nhạy cảm", "Sensitive", _area, null, $"{ctl}/{act}");
            }
            catch { /* không để lỗi ghi nhật ký làm hỏng màn hình */ }
        }
        await next();
    }
}
