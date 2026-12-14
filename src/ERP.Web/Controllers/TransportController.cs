using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Logistics nâng cao: điều phối xe, chi phí xe & tài xế, nhà xe thuê ngoài, container & hải quan</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Sales)]
public class TransportController : ErpControllerBase
{
    private readonly LogisticsPlusService _svc; private readonly LogisticsService _logi;
    public TransportController(ErpDbContext db, LogisticsPlusService svc, LogisticsService logi) : base(db) { _svc = svc; _logi = logi; }

    private async Task<SelectList> CashAccountsAsync() => new(await Db.CashAccounts.AsNoTracking().Where(c => c.IsActive && c.Type == CashAccountType.Cash).OrderBy(c => c.Code).ToListAsync(), "Id", "Name");
    private async Task VehiclesAsync() => ViewBag.Vehicles = await Db.DeliveryVehicles.AsNoTracking().Where(v => v.IsActive).OrderBy(v => v.Plate).ToListAsync();

    // ------------------------------------------------------------------ điều phối
    public async Task<IActionResult> Dispatch(DateTime? date)
    {
        var d = (date ?? DateTime.Today).Date;
        var (open, trips) = await _svc.BoardAsync(d);
        ViewBag.Date = d; ViewBag.Trips = trips; ViewBag.Suggestions = await _svc.SuggestAsync(d);
        await VehiclesAsync();
        return View(open);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Move(int orderId, int? tripId, DateTime date)
    {
        if (tripId == null) await _logi.UnassignAsync(orderId); else await _logi.AssignAsync(orderId, tripId.Value);
        return RedirectToAction(nameof(Dispatch), new { date = date.ToString("yyyy-MM-dd") });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateTrip(DateTime date, int vehicleId, List<int> orderIds, string? route, decimal km)
    {
        var t = await _svc.CreateTripAsync(date, vehicleId, orderIds, route, km);
        Success($"Đã lập chuyến {t.Number} với {orderIds.Distinct().Count()} đơn.");
        return RedirectToAction(nameof(Dispatch), new { date = date.ToString("yyyy-MM-dd") });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> StartTrip(int id, DateTime date) { var t = await _svc.StartTripAsync(id); Success($"Chuyến {t.Number} đã xuất phát."); return RedirectToAction(nameof(Dispatch), new { date = date.ToString("yyyy-MM-dd") }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> FinishTrip(int id, DateTime date, decimal km, decimal freight) { var t = await _svc.FinishTripAsync(id, km, freight); Success($"Chuyến {t.Number} đã hoàn thành."); return RedirectToAction(nameof(Dispatch), new { date = date.ToString("yyyy-MM-dd") }); }

    // ------------------------------------------------------------------ chi phí xe & tài xế
    public async Task<IActionResult> Costs(int? vehicleId, DateTime? from, DateTime? to)
    {
        var f = from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); var t = to ?? DateTime.Today;
        ViewBag.From = f; ViewBag.To = t; ViewBag.VehicleId = vehicleId; await VehiclesAsync(); ViewBag.Cash = await CashAccountsAsync();
        ViewBag.Trips = await Db.DeliveryTrips.AsNoTracking().Include(x => x.Vehicle).Where(x => x.Status != TripStatus.Cancelled && x.Date >= f.AddDays(-30)).OrderByDescending(x => x.Date).Take(200).ToListAsync();
        ViewBag.Profit = await _svc.VehicleProfitAsync(f, t);
        ViewBag.DriverPay = await _svc.DriverPayAsync(f, t);
        ViewBag.ToSettle = await Db.VehicleCosts.AsNoTracking().Include(c => c.Trip).ThenInclude(x => x!.Vehicle).Where(c => c.PaidBy == CostPaidBy.Driver && c.ClaimId == null)
            .GroupBy(c => c.TripId).Select(g => new { TripId = g.Key, Trip = g.First().Trip!.Number, Plate = g.First().Trip!.Vehicle!.Plate, N = g.Count(), Amount = g.Sum(x => x.Amount) }).ToListAsync();
        var q = Db.VehicleCosts.AsNoTracking().Include(c => c.Vehicle).Include(c => c.Trip).Where(c => c.Date >= f && c.Date <= t);
        if (vehicleId != null) q = q.Where(c => c.VehicleId == vehicleId);
        return View(await q.OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).Take(500).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCost(VehicleCost m, int? cashAccountId)
    {
        var c = await _svc.SaveCostAsync(m, cashAccountId); Success($"Đã ghi {c.Kind.GetDisplayName().ToLowerInvariant()} {c.Amount.ToMoney()} đ."); return RedirectToAction(nameof(Costs), new { vehicleId = c.VehicleId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCost(int id) { await _svc.DeleteCostAsync(id); Success("Đã xóa chi phí."); return RedirectToAction(nameof(Costs)); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Advance(int tripId, decimal amount, int cashAccountId)
    {
        var a = await _svc.AdvanceAsync(tripId, amount, cashAccountId); Success($"Đã tạm ứng {a.Amount.ToMoney()} đ cho tài xế (phiếu {a.Number})."); return RedirectToAction(nameof(Costs));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Settle(int tripId)
    {
        var c = await _svc.SettleTripAsync(tripId); Success($"Đã lập bản kê quyết toán {c.Number} ({c.Total.ToMoney()} đ) và gửi duyệt. Kế toán duyệt và thanh toán ở mục Chi phí & hoàn ứng nhân viên."); return RedirectToAction(nameof(Costs));
    }

    // ------------------------------------------------------------------ nhà xe thuê ngoài
    public async Task<IActionResult> Carriers(int? id, DateTime? to, DateTime? from)
    {
        var t = to ?? DateTime.Today; var f = from ?? new DateTime(t.Year, t.Month, 1);
        ViewBag.To = t; ViewBag.From = f;
        ViewBag.Edit = id == null ? new CarrierRate() : await Db.CarrierRates.FindAsync(id) ?? new CarrierRate();
        ViewBag.Vendors = await Db.Partners.AsNoTracking().Where(p => p.IsVendor && p.IsActive).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        ViewBag.Due = await _svc.CarrierDueAsync(t);
        ViewBag.Bills = await Db.CarrierBills.AsNoTracking().Include(b => b.Carrier).OrderByDescending(b => b.Id).Take(30).ToListAsync();
        ViewBag.Modes = await _svc.ModeMarginAsync(f, t);
        ViewBag.Active = await Db.TransportOrders.AsNoTracking().Include(o => o.Carrier).Include(o => o.Customer).Where(o => o.CarrierId != null && o.Status != TransportStatus.Delivered && o.Status != TransportStatus.Cancelled).OrderBy(o => o.RequiredBy).ToListAsync();
        return View(await Db.CarrierRates.AsNoTracking().Include(r => r.Carrier).OrderBy(r => r.Carrier!.Name).ThenBy(r => r.Origin).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRate(CarrierRate m) { await _svc.SaveCarrierRateAsync(m); Success("Đã lưu giá cước nhà xe."); return RedirectToAction(nameof(Carriers)); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Subcontract(int id, int carrierId, decimal? buyCost)
    {
        var o = await _svc.SubcontractAsync(id, carrierId, buyCost); Success($"Đã giao đơn {o.Number} cho nhà xe, cước {o.BuyCost.ToMoney()} đ."); return RedirectToAction("OrderDetails", "Logistics", new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> BillCarrier(int carrierId, DateTime to)
    {
        if (!User.InAny(AppRoles.FinanceView)) return Denied();
        var b = await _svc.BillCarrierAsync(carrierId, to);
        Success($"Đã lập bảng kê {b.Number} ({b.Amount.ToMoney()} đ chưa VAT) và hóa đơn mua nháp. Nhập số hóa đơn của nhà xe rồi phát hành ở mục Hóa đơn.");
        return RedirectToAction("Details", "Invoices", new { id = b.InvoiceId });
    }

    // ------------------------------------------------------------------ container & hải quan
    public async Task<IActionResult> Containers(bool all = false)
    {
        ViewBag.All = all;
        ViewBag.Jobs = await Db.ForwardingJobs.AsNoTracking().Include(j => j.Customer).Where(j => j.Status != ForwardStatus.Cancelled).OrderByDescending(j => j.Date).Take(100).ToListAsync();
        return View(await _svc.ContainersAsync(null, !all));
    }

    public async Task<IActionResult> Job(int id)
    {
        var j = await Db.ForwardingJobs.Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == id);
        if (j == null) return NotFound();
        ViewBag.Containers = await _svc.ContainersAsync(id);
        ViewBag.Declarations = await Db.CustomsDeclarations.AsNoTracking().Where(d => d.JobId == id).OrderBy(d => d.RegisteredAt).ToListAsync();
        ViewBag.Documents = await _svc.DocumentsAsync(id);
        return View(j);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveContainer(ContainerUnit m) { var c = await _svc.SaveContainerAsync(m); Success($"Đã lưu container {c.ContainerNo}."); return RedirectToAction(nameof(Job), new { id = c.JobId }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ContainerEvent(int id, ContainerStatus status, DateTime? at)
    {
        var c = await _svc.ContainerEventAsync(id, status, at ?? DateTime.Now); Success($"{c.ContainerNo}: {status.GetDisplayName()}."); return RedirectToAction(nameof(Job), new { id = c.JobId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDeclaration(CustomsDeclaration m) { await _svc.SaveDeclarationAsync(m); Success($"Đã lưu tờ khai {m.DeclarationNo}."); return RedirectToAction(nameof(Job), new { id = m.JobId }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetDocument(int id, int jobId, bool received, string? reference) { await _svc.SetDocumentAsync(id, received, reference); return RedirectToAction(nameof(Job), new { id = jobId }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDocument(int jobId, string name) { await _svc.AddDocumentAsync(jobId, name); return RedirectToAction(nameof(Job), new { id = jobId }); }
}

/// <summary>Trang công khai cho khách tra cứu hành trình bằng mã tra cứu (không cần đăng nhập, không hiện giá)</summary>
[AllowAnonymous]
public class TrackController : Controller
{
    private readonly ErpDbContext _db; private readonly ErpSettings _cfg;
    public TrackController(ErpDbContext db, Microsoft.Extensions.Options.IOptions<ErpSettings> cfg) { _db = db; _cfg = cfg.Value; }

    public async Task<IActionResult> Index(string? code)
    {
        ViewBag.Code = code;
        var c = (code ?? "").Trim().ToUpperInvariant();
        if (c.Length < 8 || c.Length > 12) return View((TransportOrder?)null);
        var o = await _db.TransportOrders.AsNoTracking().Include(x => x.Events).Include(x => x.Customer).Include(x => x.Trip).FirstOrDefaultAsync(x => x.TrackingCode == c);
        if (o != null && o.TripId != null && o.Status is TransportStatus.PickedUp or TransportStatus.InTransit)
            ViewBag.Position = await _db.VehiclePositions.AsNoTracking().Where(p => p.TripId == o.TripId && p.At > DateTime.Now.AddHours(-6)).OrderByDescending(p => p.At).FirstOrDefaultAsync();
        ViewBag.Company = _cfg.CompanyName;
        return View(o);
    }
}
