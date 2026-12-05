using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Phân tích ABC/XYZ hàng tồn kho và gợi ý chiến lược tồn kho cho từng nhóm</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Production)]
public class AbcXyzController : ErpControllerBase
{
    private readonly AbcXyzService _svc;
    public AbcXyzController(ErpDbContext db, AbcXyzService svc) : base(db) { _svc = svc; }

    public async Task<IActionResult> Index(int months = 12, string? cell = null)
    {
        var rows = await _svc.AnalyzeAsync(months);
        ViewBag.Months = Math.Clamp(months, 3, 36); ViewBag.Cell = cell; ViewBag.Cuts = await _svc.AbcCutsAsync(); ViewBag.Cvs = await _svc.XyzCutsAsync();
        return View(rows);
    }
}
