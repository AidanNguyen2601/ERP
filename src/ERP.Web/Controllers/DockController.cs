using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Đặt lịch nhận / giao hàng tại cửa kho: lịch theo ngày, xe đến, bốc dỡ, theo dõi xe đến muộn</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Sales)]
public class DockController : ErpControllerBase
{
    private readonly DockService _svc;
    public DockController(ErpDbContext db, DockService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.Admin + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Sales);
    private bool CanManage => User.InAny(AppRoles.Admin + "," + AppRoles.Warehouse);

    public async Task<IActionResult> Index(DateTime? day, int? warehouseId, DockDirection dir = DockDirection.Inbound)
    {
        await _svc.EvaluateAsync();
        var d = (day ?? DateTime.Today).Date;
        var q = Db.DockAppointments.AsNoTracking().Include(a => a.Door).ThenInclude(x => x!.Warehouse).Include(a => a.Partner).Include(a => a.PurchaseOrder).Where(a => a.Start >= d && a.Start < d.AddDays(1));
        if (warehouseId != null) q = q.Where(a => a.Door!.WarehouseId == warehouseId);
        ViewBag.Day = d; ViewBag.WarehouseId = warehouseId; ViewBag.Dir = dir; ViewBag.CanEdit = CanEdit; ViewBag.Grace = await _svc.GraceMinutesAsync();
        ViewBag.Slots = await _svc.FreeSlotsAsync(d, dir, warehouseId);
        ViewBag.Doors = await Db.DockDoors.AsNoTracking().Include(x => x.Warehouse).Where(x => x.IsActive).OrderBy(x => x.Warehouse!.Code).ThenBy(x => x.Code).ToListAsync();
        ViewBag.Warehouses = await Db.Warehouses.Where(w => w.IsActive && w.ConsignmentPartnerId == null).OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync();
        ViewBag.Partners = await Db.Partners.Where(p => p.IsActive && (p.IsVendor || p.IsCustomer)).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        ViewBag.Orders = await Db.PurchaseOrders.Include(p => p.Vendor).Where(p => p.Status == PoStatus.Approved || p.Status == PoStatus.PartiallyReceived).OrderByDescending(p => p.Id).Take(100).Select(p => new { p.Id, p.Number, Vendor = p.Vendor!.Name }).ToListAsync();
        return View(await q.OrderBy(a => a.Start).ThenBy(a => a.Door!.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Book(DockAppointment m, DateTime day, string startTime, int minutes)
    {
        if (!CanEdit) return Denied();
        if (!TimeSpan.TryParse(startTime, out var t)) { Error("Chọn giờ bắt đầu."); return RedirectToAction(nameof(Index), new { day }); }
        if (minutes <= 0) minutes = await _svc.SlotMinutesAsync();
        m.Start = day.Date + t; m.End = m.Start.AddMinutes(minutes);
        var a = await _svc.BookAsync(m); Success($"Đã đặt lịch {a.Number} lúc {a.Start:HH:mm}."); return RedirectToAction(nameof(Index), new { day = day.Date, dir = m.Direction });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Action(int id, string what, DateTime? day)
    {
        if (!CanEdit) return Denied();
        switch (what)
        {
            case "checkin": await _svc.CheckInAsync(id); Success("Đã ghi xe đến."); break;
            case "start": await _svc.StartAsync(id); Success("Đã bắt đầu bốc dỡ."); break;
            case "done": await _svc.CompleteAsync(id); Success("Đã hoàn thành."); break;
            case "cancel": await _svc.CancelAsync(id); Success("Đã hủy lịch."); break;
        }
        return RedirectToAction(nameof(Index), new { day });
    }

    public async Task<IActionResult> Doors()
    {
        ViewBag.CanManage = CanManage;
        ViewBag.Warehouses = await Db.Warehouses.Where(w => w.IsActive && w.ConsignmentPartnerId == null).OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync();
        return View(await Db.DockDoors.AsNoTracking().Include(d => d.Warehouse).OrderBy(d => d.Warehouse!.Code).ThenBy(d => d.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDoor(DockDoor m) { if (!CanManage) return Denied(); await _svc.SaveDoorAsync(m); Success("Đã lưu cửa kho."); return RedirectToAction(nameof(Doors)); }

    public async Task<IActionResult> Report(DateTime? from, DateTime? to)
    {
        var f = (from ?? DateTime.Today.AddDays(-30)).Date; var t = (to ?? DateTime.Today).Date; ViewBag.From = f; ViewBag.To = t;
        return View(await _svc.PerformanceAsync(f, t));
    }
}
