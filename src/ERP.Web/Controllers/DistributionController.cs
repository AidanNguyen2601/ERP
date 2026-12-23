using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Phân phối: tuyến bán hàng, lịch viếng thăm, khuyến mại mua X tặng Y, độ phủ và công nợ theo tuyến</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Distribution)]
public class DistributionController : ErpControllerBase
{
    private readonly DistributionService _svc;
    public DistributionController(ErpDbContext db, DistributionService svc) : base(db) { _svc = svc; }
    private bool CanManage => User.InAny(AppRoles.FinanceView + "," + AppRoles.SalesTeam + "," + AppRoles.Distribution);

    private async Task UsersAsync() => ViewBag.Users = await Db.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName }).ToListAsync();

    // ------------------------------------------------------------------ tuyến
    public async Task<IActionResult> Routes(int? id)
    {
        await UsersAsync(); ViewBag.CanManage = CanManage;
        ViewBag.Edit = id == null ? new SalesRoute() : await Db.SalesRoutes.FindAsync(id) ?? new SalesRoute();
        return View(await Db.SalesRoutes.AsNoTracking().Include(r => r.RepUser).Include(r => r.Customers).OrderBy(r => r.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRoute(SalesRoute m)
    {
        if (!CanManage) return Denied();
        var r = await _svc.SaveRouteAsync(m); Success($"Đã lưu tuyến {r.Code}."); return RedirectToAction(nameof(RouteDetails), new { id = r.Id });
    }

    public async Task<IActionResult> RouteDetails(int id)
    {
        var r = await Db.SalesRoutes.Include(x => x.RepUser).Include(x => x.Customers).ThenInclude(c => c.Customer).FirstOrDefaultAsync(x => x.Id == id);
        if (r == null) return NotFound();
        ViewBag.Customers = await Db.Partners.AsNoTracking().Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync(); ViewBag.CanManage = CanManage;
        return View(r);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddRouteCustomer(int routeId, int customerId, DayOfWeek weekday, int sequence)
    {
        if (!CanManage) return Denied();
        await _svc.AddRouteCustomerAsync(routeId, customerId, weekday, sequence); return RedirectToAction(nameof(RouteDetails), new { id = routeId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveRouteCustomer(int id, int routeId)
    {
        if (!CanManage) return Denied();
        await _svc.RemoveRouteCustomerAsync(id); return RedirectToAction(nameof(RouteDetails), new { id = routeId });
    }

    // ------------------------------------------------------------------ lịch viếng thăm
    public async Task<IActionResult> Visits(DateTime? date, int? userId)
    {
        var d = (date ?? DateTime.Today).Date; await UsersAsync();
        var q = Db.CustomerVisits.AsNoTracking().Include(v => v.Customer).Include(v => v.Route).Include(v => v.User).Include(v => v.SalesOrder).Where(v => v.Date == d);
        if (userId != null) q = q.Where(v => v.UserId == userId);
        ViewBag.Date = d; ViewBag.UserId = userId; ViewBag.CanManage = CanManage;
        return View(await q.OrderBy(v => v.User!.FullName).ThenBy(v => v.Sequence).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PlanVisits(DateTime date)
    {
        if (!CanManage) return Denied();
        var n = await _svc.PlanVisitsAsync(date);
        if (n > 0) Success($"Đã tạo {n} lượt viếng thăm cho ngày {date:dd/MM/yyyy}."); else Error("Không có lượt nào cần tạo: các tuyến chưa có khách vào thứ này hoặc lịch ngày đã được tạo.");
        return RedirectToAction(nameof(Visits), new { date });
    }

    // ------------------------------------------------------------------ khuyến mại mua X tặng Y
    public async Task<IActionResult> FreeGoods(int? id)
    {
        ViewBag.CanManage = CanManage;
        ViewBag.Items = await Db.Items.AsNoTracking().Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();
        ViewBag.Edit = id == null ? new FreeGoodsPromo() : await Db.FreeGoodsPromos.FindAsync(id) ?? new FreeGoodsPromo();
        return View(await Db.FreeGoodsPromos.AsNoTracking().Include(p => p.Item).Include(p => p.FreeItem).OrderByDescending(p => p.IsActive).ThenByDescending(p => p.FromDate).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveFreeGoods(FreeGoodsPromo m)
    {
        if (!CanManage) return Denied();
        await _svc.SaveFreeGoodsAsync(m); Success("Đã lưu chương trình khuyến mại."); return RedirectToAction(nameof(FreeGoods));
    }

    // ------------------------------------------------------------------ báo cáo
    public async Task<IActionResult> Reports(DateTime? from, DateTime? to)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddDays(-6)).Date;
        ViewBag.From = f; ViewBag.To = t;
        ViewBag.Coverage = await _svc.CoverageAsync(f, t); ViewBag.Sales = await _svc.RouteSalesAsync(f, t); ViewBag.Debt = await _svc.RouteDebtAsync();
        return View();
    }
}
