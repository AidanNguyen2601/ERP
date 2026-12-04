using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Danh sách việc cuối tháng: theo dõi các bước chốt kỳ ở mọi phân hệ và chặn khóa kỳ khi còn việc bắt buộc</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class MonthEndController : ErpControllerBase
{
    private readonly MonthEndService _svc; private readonly SettingsService _set;
    public MonthEndController(ErpDbContext db, MonthEndService svc, SettingsService set) : base(db) { _svc = svc; _set = set; }

    public async Task<IActionResult> Index(int? year, int? month)
    {
        var d = DateTime.Today.AddMonths(-1);
        var y = year ?? d.Year; var m = month ?? d.Month;
        if (m is < 1 or > 12) m = d.Month;
        ViewBag.Year = y; ViewBag.Month = m; ViewBag.Enforced = await _svc.EnforcedAsync(); ViewBag.CanSet = User.InAny(AppRoles.Admin + "," + AppRoles.Accountant);
        return View(await _svc.ChecklistAsync(y, m));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant)]
    public async Task<IActionResult> Enforce(bool enforce, int year, int month)
    {
        await _set.SetAsync(MonthEndService.EnforceKey, enforce ? "true" : "false");
        Success(enforce ? "Đã bật: không khóa kỳ được khi còn việc bắt buộc." : "Đã tắt chế độ bắt buộc; danh sách chỉ mang tính nhắc việc.");
        return RedirectToAction(nameof(Index), new { year, month });
    }
}
