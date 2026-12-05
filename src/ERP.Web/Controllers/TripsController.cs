using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Chuyến giao hàng: xe, gợi ý gom vận đơn theo tuyến và tải trọng, xuất phát, hoàn thành và đối chiếu cước</summary>
[Authorize(Roles = AppRoles.SalesTeam + "," + AppRoles.WarehouseTeam + "," + AppRoles.Accountant + "," + AppRoles.Director)]
public class TripsController : ErpControllerBase
{
    private readonly TripService _svc;
    public TripsController(ErpDbContext db, TripService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.SalesTeam + "," + AppRoles.WarehouseTeam);

    public async Task<IActionResult> Index()
    {
        ViewBag.CanEdit = CanEdit;
        var open = await Db.DeliveryTrips.Include(t => t.Vehicle).Include(t => t.Shipments).Where(t => t.Status == TripStatus.Planned || t.Status == TripStatus.OnRoad).OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync();
        ViewBag.Weights = await _svc.WeightsAsync(open.SelectMany(t => t.Shipments.Select(s => s.Id)));
        var wait = await _svc.Unassigned().Include(s => s.SalesOrder).ThenInclude(o => o!.Customer).OrderBy(s => s.Id).ToListAsync();
        var w2 = await _svc.WeightsAsync(wait.Select(s => s.Id));
        ViewBag.Wait = wait; ViewBag.WaitW = w2;
        ViewBag.Plan = await _svc.SuggestAsync();
        ViewBag.Vehicles = await Db.DeliveryVehicles.Where(v => v.IsActive).OrderBy(v => v.Plate).ToListAsync();
        return View(open);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(DateTime? date, int? vehicleId, string? route, decimal km, int[] ids, bool allowOverload = false)
    {
        if (!CanEdit) return Denied();
        var t = await _svc.CreateAsync(date ?? DateTime.Today, vehicleId, route, km, ids, allowOverload);
        Success($"Đã lập chuyến {t.Number} với {ids.Length} vận đơn." + (t.PlannedFreight > 0 ? $" Cước dự kiến {t.PlannedFreight.ToMoney()}." : ""));
        return RedirectToAction(nameof(Details), new { id = t.Id });
    }

    public async Task<IActionResult> Details(int id)
    {
        var t = await Db.DeliveryTrips.Include(x => x.Vehicle).ThenInclude(v => v!.Carrier).Include(x => x.Shipments).ThenInclude(s => s.SalesOrder).ThenInclude(o => o!.Customer).FirstOrDefaultAsync(x => x.Id == id);
        if (t == null) return NotFound();
        ViewBag.CanEdit = CanEdit; ViewBag.Weights = await _svc.WeightsAsync(t.Shipments.Select(s => s.Id));
        ViewBag.Wait = await _svc.Unassigned().OrderBy(s => s.Id).Take(100).ToListAsync();
        return View(t);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddShipment(int id, int shipmentId, bool allowOverload = false) { if (!CanEdit) return Denied(); await _svc.AddShipmentAsync(id, shipmentId, allowOverload); Success("Đã thêm vận đơn vào chuyến."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveShipment(int id, int shipmentId) { if (!CanEdit) return Denied(); await _svc.RemoveShipmentAsync(id, shipmentId); Success("Đã bỏ vận đơn khỏi chuyến."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Depart(int id) { if (!CanEdit) return Denied(); await _svc.DepartAsync(id); Success("Chuyến đã xuất phát; các vận đơn chuyển sang đang vận chuyển."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Complete(int id, decimal actualFreight, string? statementRef) { if (!CanEdit) return Denied(); await _svc.CompleteAsync(id, actualFreight, statementRef); Success("Đã hoàn thành chuyến và chia cước vào từng vận đơn."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id) { if (!CanEdit) return Denied(); await _svc.CancelAsync(id); Success("Đã hủy chuyến."); return RedirectToAction(nameof(Index)); }

    public async Task<IActionResult> Vehicles()
    {
        ViewBag.CanEdit = CanEdit;
        ViewBag.Carriers = await Db.Partners.Where(p => p.IsVendor).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        return View(await Db.DeliveryVehicles.Include(v => v.Carrier).OrderBy(v => v.Plate).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveVehicle(DeliveryVehicle m)
    {
        if (!CanEdit) return Denied();
        if (string.IsNullOrWhiteSpace(m.Plate)) throw new BusinessException("Nhập biển số xe.");
        if (m.CapacityKg <= 0) throw new BusinessException("Tải trọng phải lớn hơn 0.");
        var plate = m.Plate.Trim().ToUpperInvariant();
        if (await Db.DeliveryVehicles.AnyAsync(v => v.Plate == plate && v.Id != m.Id)) throw new BusinessException("Biển số đã có.");
        var v = m.Id == 0 ? new DeliveryVehicle() : await Db.DeliveryVehicles.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy xe.");
        v.Plate = plate; v.Driver = m.Driver; v.CapacityKg = m.CapacityKg; v.IsHired = m.IsHired; v.CarrierId = m.IsHired ? m.CarrierId : null; v.RatePerTrip = Math.Max(0, m.RatePerTrip); v.RatePerKm = Math.Max(0, m.RatePerKm); v.IsActive = m.Id == 0 || m.IsActive;
        if (m.Id == 0) Db.DeliveryVehicles.Add(v);
        await Db.SaveChangesAsync(); Success($"Đã lưu xe {v.Plate}."); return RedirectToAction(nameof(Vehicles));
    }

    public async Task<IActionResult> Report(DateTime? from, DateTime? to)
    {
        var f = (from ?? DateTime.Today.AddMonths(-1)).Date; var t = (to ?? DateTime.Today).Date; ViewBag.From = f; ViewBag.To = t;
        return View(await _svc.RowsAsync(f, t));
    }
}
