using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Dự báo nhu cầu thống kê từ lịch sử bán hàng, làm đầu vào cho kế hoạch tổng thể (MPS)</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Production + "," + AppRoles.Sales + "," + AppRoles.Accountant)]
public class ForecastController : ErpControllerBase
{
    private readonly DemandForecastService _svc;
    public ForecastController(ErpDbContext db, DemandForecastService svc) : base(db) => _svc = svc;

    public async Task<IActionResult> Index(int history = 24, int horizon = 6, string? q = null)
    {
        history = Math.Clamp(history, 6, 60); horizon = Math.Clamp(horizon, 1, 12);
        ViewBag.History = history; ViewBag.Horizon = horizon; ViewBag.Q = q;
        ViewBag.Plans = await Db.MpsPlans.OrderByDescending(p => p.Id).Take(20).ToListAsync();
        ViewBag.CanApply = User.InAny(AppRoles.ProductionTeam);
        return View(await _svc.RunAsync(history, horizon, q));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Apply(int planId, int history = 24)
    {
        if (!User.InAny(AppRoles.ProductionTeam)) return Denied();
        var n = await _svc.ApplyToMpsAsync(planId, Math.Clamp(history, 6, 60));
        Success(n == 0 ? "Kế hoạch này không có dòng nào có lịch sử bán để dự báo." : $"Đã cập nhật dự báo cho {n} dòng kế hoạch (đã trừ đơn hàng đang mở). Vào kế hoạch bấm Đề xuất để tính số lượng sản xuất.");
        return RedirectToAction("Details", "Mps", new { id = planId });
    }
}
