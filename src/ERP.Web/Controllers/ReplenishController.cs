using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Đề xuất đặt hàng thương mại: số lượng theo MOQ / bội số, nhà cung cấp gợi ý, lập đơn mua nháp theo nhà cung cấp</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing)]
public class ReplenishController : ErpControllerBase
{
    private readonly ReplenishmentService _svc;
    public ReplenishController(ErpDbContext db, ReplenishmentService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.Admin + "," + AppRoles.Purchasing);

    public async Task<IActionResult> Index(int days = 90, decimal z = 1.65m, int review = 14)
    {
        days = Math.Clamp(days, 14, 730); review = Math.Clamp(review, 1, 180);
        ViewBag.Days = days; ViewBag.Z = z; ViewBag.Review = review; ViewBag.CanEdit = CanEdit;
        ViewBag.Warehouses = await Db.Warehouses.Where(w => w.IsActive && w.ConsignmentPartnerId == null).OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync();
        return View(await _svc.SuggestAsync(days, z, review));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateOrders(int days, decimal z, int review, int warehouseId, List<int>? itemIds)
    {
        if (!CanEdit) return Denied();
        var ids = (itemIds ?? new()).ToHashSet(); if (ids.Count == 0) throw new BusinessException("Chọn ít nhất một mặt hàng.");
        var rows = (await _svc.SuggestAsync(days, z, review)).Where(r => ids.Contains(r.Base.Item.Id)).ToList();
        var (orders, skipped) = await _svc.CreateOrdersAsync(rows, warehouseId);
        if (orders.Count == 0) { Error("Các mặt hàng chọn chưa có nhà cung cấp gợi ý (khai bảng giá mua có nhà cung cấp)."); return RedirectToAction(nameof(Index), new { days, z, review }); }
        Success($"Đã lập {orders.Count} đơn mua nháp ({string.Join(", ", orders.Select(o => o.Number))})." + (skipped.Count > 0 ? $" {skipped.Count} mặt hàng chưa có nhà cung cấp nên chưa đặt." : ""));
        return RedirectToAction("Index", "PurchaseOrders");
    }
}
