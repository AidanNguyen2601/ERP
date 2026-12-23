using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Logistics: đơn vận chuyển, bảng cước, đội xe, kho 3PL và phí kho, lô giao nhận, báo cáo</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Sales + "," + AppRoles.Logistics)]
public class LogisticsController : ErpControllerBase
{
    private readonly LogisticsService _svc;
    public LogisticsController(ErpDbContext db, LogisticsService svc) : base(db) { _svc = svc; }

    private async Task CustomersAsync() =>
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();

    // ------------------------------------------------------------------ Đơn vận chuyển
    public async Task<IActionResult> Index(TransportStatus? status, int? customerId)
    {
        var q = Db.TransportOrders.AsNoTracking().Include(o => o.Customer).Include(o => o.Trip).AsQueryable();
        if (status != null) q = q.Where(o => o.Status == status);
        if (customerId != null) q = q.Where(o => o.CustomerId == customerId);
        ViewBag.Status = status; ViewBag.CustomerId = customerId;
        await CustomersAsync();
        return View(await q.OrderByDescending(o => o.Date).ThenByDescending(o => o.Id).Take(300).ToListAsync());
    }

    public async Task<IActionResult> EditOrder(int? id)
    {
        await CustomersAsync();
        ViewBag.Rates = await Db.FreightRates.Where(r => r.IsActive).OrderBy(r => r.Name).ToListAsync();
        if (id == null) return View(new TransportOrder());
        var o = await Db.TransportOrders.FindAsync(id);
        if (o == null) return NotFound();
        if (o.Status != TransportStatus.Booked) { Error("Chỉ sửa được đơn mới nhận, chưa xếp xe."); return RedirectToAction(nameof(OrderDetails), new { id }); }
        return View(o);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveOrder(TransportOrder m)
    {
        if (!ModelState.IsValid) { await CustomersAsync(); ViewBag.Rates = await Db.FreightRates.Where(r => r.IsActive).OrderBy(r => r.Name).ToListAsync(); return View("EditOrder", m); }
        var o = await _svc.SaveOrderAsync(m);
        Success($"Đã lưu đơn vận chuyển {o.Number}, cước {o.Freight.ToMoney()}.");
        return RedirectToAction(nameof(OrderDetails), new { id = o.Id });
    }

    public async Task<IActionResult> OrderDetails(int id, [FromServices] LogisticsPlusService plus)
    {
        var o = await Db.TransportOrders.Include(x => x.Customer).Include(x => x.Carrier).Include(x => x.Trip).ThenInclude(t => t!.Vehicle).Include(x => x.FreightRate).Include(x => x.Events).FirstOrDefaultAsync(x => x.Id == id);
        if (o == null) return NotFound();
        ViewBag.Trips = await Db.DeliveryTrips.Include(t => t.Vehicle).Where(t => t.Status == TripStatus.Planned).OrderBy(t => t.Date).ToListAsync();
        if (o.TrackingCode == null) { o.TrackingCode = LogisticsPlusService.NewTrackingCode(); await Db.SaveChangesAsync(); }
        ViewBag.Quotes = await plus.CarrierQuotesAsync(o);
        ViewBag.PodFiles = await Db.PodAttachments.AsNoTracking().Where(a => a.OrderId == id).OrderBy(a => a.Id).Select(a => new PodAttachment { Id = a.Id, Kind = a.Kind, At = a.At, Latitude = a.Latitude, Longitude = a.Longitude, SizeBytes = a.SizeBytes }).ToListAsync();
        ViewBag.Charges = await Db.TransportCharges.AsNoTracking().Where(c => c.OrderId == id).OrderBy(c => c.Id).ToListAsync();
        ViewBag.SurchargeTypes = await Db.SurchargeTypes.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Code).ToListAsync();
        ViewBag.Notices = await Db.EmailOutbox.AsNoTracking().Where(m => m.Source == TransportNoticeService.SourceOf(id)).OrderByDescending(m => m.Id).Take(20).ToListAsync();
        ViewBag.Carriers = await Db.Partners.AsNoTracking().Where(p => p.IsVendor && p.IsActive).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        return View(o);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Assign(int id, int tripId) { await _svc.AssignAsync(id, tripId); Success("Đã xếp đơn lên chuyến."); return RedirectToAction(nameof(OrderDetails), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Unassign(int id) { await _svc.UnassignAsync(id); Success("Đã gỡ đơn khỏi chuyến."); return RedirectToAction(nameof(OrderDetails), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Track(int id, TransportStatus status, string? location, string? note) { await _svc.TrackAsync(id, status, location, note); Success("Đã ghi mốc hành trình."); return RedirectToAction(nameof(OrderDetails), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Pod(int id, string receiver, string? note, decimal? codCollected, IFormFile? photo, [FromServices] LogisticsOpsService ops)
    {
        byte[]? data = null;
        if (photo is { Length: > 0 })
        {
            if (photo.Length > LogisticsOpsService.MaxFileBytes) throw new BusinessException("Ảnh quá lớn (tối đa 3 MB).");
            using var ms = new MemoryStream(); await photo.CopyToAsync(ms); data = ms.ToArray();
        }
        await ops.ConfirmPodAsync(id, new PodInput(receiver, note, null, null, codCollected, data, null));
        Success("Đã xác nhận giao hàng (POD)."); return RedirectToAction(nameof(OrderDetails), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPodPhoto(int id, IFormFile photo, [FromServices] LogisticsOpsService ops)
    {
        if (photo == null || photo.Length == 0) throw new BusinessException("Chọn ảnh.");
        if (photo.Length > LogisticsOpsService.MaxFileBytes) throw new BusinessException("Ảnh quá lớn (tối đa 3 MB).");
        using var ms = new MemoryStream(); await photo.CopyToAsync(ms);
        await ops.AddPodPhotoAsync(id, ms.ToArray()); Success("Đã thêm ảnh giao hàng."); return RedirectToAction(nameof(OrderDetails), new { id });
    }

    public async Task<IActionResult> PodFile(int id)
    {
        var f = await Db.PodAttachments.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.Data, a.ContentType }).FirstOrDefaultAsync();
        return f == null ? NotFound() : File(f.Data, f.ContentType);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelOrder(int id, string? reason) { await _svc.CancelOrderAsync(id, reason); Success("Đã hủy đơn."); return RedirectToAction(nameof(OrderDetails), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> InvoiceOrders(int customerId)
    {
        var inv = await _svc.InvoiceOrdersAsync(customerId, DateTime.Today);
        Success($"Đã lập hóa đơn nháp {inv.Number} ({inv.Total.ToMoney()}). Kiểm tra rồi phát hành ở mục Hóa đơn.");
        return RedirectToAction("Details", "Invoices", new { id = inv.Id });
    }

    // ------------------------------------------------------------------ Bảng cước
    public async Task<IActionResult> Rates(int? id)
    {
        ViewBag.Edit = id == null ? new FreightRate() : await Db.FreightRates.FindAsync(id) ?? new FreightRate();
        await CustomersAsync();
        return View(await Db.FreightRates.AsNoTracking().Include(r => r.Customer).OrderBy(r => r.Name).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRate(FreightRate m)
    {
        if (!ModelState.IsValid) { Error(string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage))); return RedirectToAction(nameof(Rates), new { id = m.Id == 0 ? (int?)null : m.Id }); }
        if (m.PerKg <= 0 && m.PerCbm <= 0 && m.MinCharge <= 0) throw new BusinessException("Nhập giá theo kg, theo m³ hoặc cước tối thiểu.");
        if (m.Id == 0) Db.FreightRates.Add(m);
        else { var r = await Db.FreightRates.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy bảng cước."); r.Name = m.Name; r.Origin = m.Origin; r.Destination = m.Destination; r.CustomerId = m.CustomerId; r.UseFuelIndex = m.UseFuelIndex; r.PerKg = m.PerKg; r.PerCbm = m.PerCbm; r.MinCharge = m.MinCharge; r.FuelPct = m.FuelPct; r.IsActive = m.IsActive; }
        await Db.SaveChangesAsync();
        Success("Đã lưu bảng cước.");
        return RedirectToAction(nameof(Rates));
    }

    // ------------------------------------------------------------------ Đội xe
    public async Task<IActionResult> Fleet()
    {
        ViewBag.Alerts = await _svc.FleetAlertsAsync();
        ViewBag.Profiles = await Db.VehicleProfiles.AsNoTracking().ToDictionaryAsync(p => p.VehicleId);
        ViewBag.Employees = await Db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).Select(e => new { e.Id, e.FullName }).ToListAsync();
        return View(await Db.DeliveryVehicles.AsNoTracking().OrderBy(v => v.Plate).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveProfile(int vehicleId, decimal maxCbm, DateTime? inspectionExpiry, DateTime? insuranceExpiry, string? note, int? driverEmployeeId, decimal tripPayFixed, decimal tripPayPerKm)
    {
        if (maxCbm < 0) throw new BusinessException("Thể tích thùng không âm.");
        var p = await Db.VehicleProfiles.FirstOrDefaultAsync(x => x.VehicleId == vehicleId);
        if (p == null) { p = new VehicleProfile { VehicleId = vehicleId }; Db.VehicleProfiles.Add(p); }
        if (tripPayFixed < 0 || tripPayPerKm < 0) throw new BusinessException("Lương chuyến không âm.");
        p.MaxCbm = maxCbm; p.InspectionExpiry = inspectionExpiry; p.InsuranceExpiry = insuranceExpiry; p.Note = note; p.DriverEmployeeId = driverEmployeeId; p.TripPayFixed = tripPayFixed; p.TripPayPerKm = tripPayPerKm;
        await Db.SaveChangesAsync();
        Success("Đã lưu thông tin xe.");
        return RedirectToAction(nameof(Fleet));
    }

    // ------------------------------------------------------------------ Kho 3PL
    public async Task<IActionResult> Stock(int? ownerId)
    {
        await CustomersAsync();
        ViewBag.OwnerId = ownerId;
        ViewBag.Moves = await Db.ThirdPartyMoves.AsNoTracking().Include(m => m.Goods).ThenInclude(g => g!.Owner).Where(m => ownerId == null || m.Goods!.OwnerId == ownerId).OrderByDescending(m => m.Date).ThenByDescending(m => m.Id).Take(40).ToListAsync();
        var rows = await _svc.StockAsync(ownerId);
        var pallets = new Dictionary<int, decimal>(); foreach (var o in rows.Select(r => r.Goods.OwnerId!.Value).Distinct()) pallets[o] = await _svc.PalletsAsync(o, DateTime.Today);
        ViewBag.Pallets = pallets;
        return View(rows);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveGoods(ThirdPartyGoods m)
    {
        if (!ModelState.IsValid) throw new BusinessException(string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage)));
        if (await Db.ThirdPartyGoods.AnyAsync(g => g.OwnerId == m.OwnerId && g.Sku == m.Sku)) throw new BusinessException($"Mã hàng {m.Sku} đã có ở chủ hàng này.");
        Db.ThirdPartyGoods.Add(m); await Db.SaveChangesAsync();
        Success($"Đã thêm hàng {m.Sku}.");
        return RedirectToAction(nameof(Stock), new { ownerId = m.OwnerId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Move(int goodsId, StockMoveKind kind, DateTime? date, decimal quantity, decimal pallets, string? reference, string? note)
    {
        await _svc.MoveAsync(goodsId, kind, date ?? DateTime.Today, quantity, pallets, reference, note);
        Success(kind == StockMoveKind.In ? "Đã ghi nhập kho." : "Đã ghi xuất kho.");
        var owner = await Db.ThirdPartyGoods.Where(g => g.Id == goodsId).Select(g => g.OwnerId).FirstAsync();
        return RedirectToAction(nameof(Stock), new { ownerId = owner });
    }

    // ------------------------------------------------------------------ Phí kho
    public async Task<IActionResult> Storage(int? id)
    {
        await CustomersAsync();
        ViewBag.Edit = id == null ? new StorageContract { Code = await DocNumbers.NextAsync(Db.StorageContracts.Select(c => c.Code), "LK", DateTime.Today) } : await Db.StorageContracts.FindAsync(id) ?? new StorageContract();
        var list = await Db.StorageContracts.AsNoTracking().Include(c => c.Customer).OrderBy(c => c.Code).ToListAsync();
        var fees = new Dictionary<int, FeeCalc?>();
        var yesterday = DateTime.Today.AddDays(-1);
        foreach (var c in list)
        {
            var from = await _svc.NextFromAsync(c); var to = c.EndDate != null && c.EndDate < yesterday ? c.EndDate.Value : yesterday;
            fees[c.Id] = c.IsActive && to >= from ? await _svc.CalcFeeAsync(c, from, to) : null;
        }
        ViewBag.Fees = fees;
        ViewBag.Bills = await Db.StorageBills.AsNoTracking().Include(b => b.Contract).OrderByDescending(b => b.Id).Take(20).ToListAsync();
        return View(list);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveContract(StorageContract m)
    {
        if (!ModelState.IsValid) throw new BusinessException(string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage)));
        if (m.PalletDayRate <= 0 && m.CbmDayRate <= 0 && m.InRate <= 0 && m.OutRate <= 0) throw new BusinessException("Nhập ít nhất một mức phí.");
        if (m.EndDate != null && m.EndDate < m.StartDate) throw new BusinessException("Ngày kết thúc phải sau ngày bắt đầu.");
        if (await Db.StorageContracts.AnyAsync(c => c.Code == m.Code && c.Id != m.Id)) throw new BusinessException($"Mã {m.Code} đã tồn tại.");
        var c = m.Id == 0 ? new StorageContract() : await Db.StorageContracts.FirstAsync(x => x.Id == m.Id);
        if (m.Id != 0 && await Db.StorageBills.AnyAsync(b => b.ContractId == c.Id) && (c.StartDate != m.StartDate || c.PalletDayRate != m.PalletDayRate || c.InRate != m.InRate || c.OutRate != m.OutRate))
            throw new BusinessException("Hợp đồng đã tính phí: không đổi ngày bắt đầu và đơn giá. Hãy kết thúc hợp đồng và lập hợp đồng mới.");
        if (m.Id != 0 && c.CbmDayRate != m.CbmDayRate && await Db.StorageBills.AnyAsync(b => b.ContractId == c.Id)) throw new BusinessException("Hợp đồng đã tính phí: không đổi đơn giá.");
        c.Code = m.Code; c.CustomerId = m.CustomerId; c.PalletDayRate = m.PalletDayRate; c.CbmDayRate = m.CbmDayRate; c.InRate = m.InRate; c.OutRate = m.OutRate; c.VatRate = m.VatRate; c.StartDate = m.StartDate; c.EndDate = m.EndDate; c.IsActive = m.IsActive; c.Note = m.Note;
        if (m.Id == 0) Db.StorageContracts.Add(c);
        await Db.SaveChangesAsync();
        Success($"Đã lưu hợp đồng lưu kho {c.Code}.");
        return RedirectToAction(nameof(Storage));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> InvoiceStorage(int id)
    {
        var inv = await _svc.InvoiceStorageAsync(id, DateTime.Today.AddDays(-1));
        Success($"Đã lập hóa đơn nháp {inv.Number} ({inv.Total.ToMoney()}) cho phí kho.");
        return RedirectToAction("Details", "Invoices", new { id = inv.Id });
    }

    // ------------------------------------------------------------------ Lô giao nhận
    public async Task<IActionResult> Forwarding(ForwardStatus? status)
    {
        var q = Db.ForwardingJobs.AsNoTracking().Include(j => j.Customer).AsQueryable();
        if (status != null) q = q.Where(j => j.Status == status);
        ViewBag.Status = status;
        return View(await q.OrderByDescending(j => j.Date).ThenByDescending(j => j.Id).Take(300).ToListAsync());
    }

    public async Task<IActionResult> EditJob(int? id)
    {
        await CustomersAsync();
        if (id == null) return View(new ForwardingJob());
        var j = await Db.ForwardingJobs.FindAsync(id);
        return j == null ? NotFound() : View(j);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveJob(ForwardingJob m)
    {
        if (!ModelState.IsValid) { await CustomersAsync(); return View("EditJob", m); }
        if (m.Eta != null && m.Etd != null && m.Eta < m.Etd) throw new BusinessException("Ngày đến dự kiến phải sau ngày đi.");
        var j = m.Id == 0 ? new ForwardingJob() : await Db.ForwardingJobs.FirstAsync(x => x.Id == m.Id);
        if (m.Id != 0 && j.InvoiceId != null && j.Revenue != m.Revenue) throw new BusinessException("Lô đã lập hóa đơn: không đổi doanh thu.");
        j.Date = m.Date; j.CustomerId = m.CustomerId; j.Mode = m.Mode; j.Incoterm = m.Incoterm; j.Origin = m.Origin; j.Destination = m.Destination; j.BillNo = m.BillNo; j.ContainerNo = m.ContainerNo;
        j.Vessel = m.Vessel; j.Etd = m.Etd; j.Eta = m.Eta; j.CustomsNo = m.CustomsNo; j.Status = m.Status; j.Revenue = m.Revenue; j.VatRate = m.VatRate; j.Cost = m.Cost; j.Note = m.Note;
        if (m.Id == 0) { j.Number = await DocNumbers.NextAsync(Db.ForwardingJobs.Select(x => x.Number), "GN", j.Date); Db.ForwardingJobs.Add(j); }
        await Db.SaveChangesAsync();
        Success($"Đã lưu lô giao nhận {j.Number}.");
        return RedirectToAction(nameof(Forwarding));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> InvoiceJob(int id)
    {
        var inv = await _svc.InvoiceForwardingAsync(id, DateTime.Today);
        Success($"Đã lập hóa đơn nháp {inv.Number} ({inv.Total.ToMoney()}).");
        return RedirectToAction("Details", "Invoices", new { id = inv.Id });
    }

    // ------------------------------------------------------------------ Báo cáo
    public async Task<IActionResult> Reports(DateTime? from, DateTime? to)
    {
        var f = (from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date; var t = (to ?? f.AddMonths(1).AddDays(-1)).Date;
        ViewBag.From = f; ViewBag.To = t;
        ViewBag.Trips = await _svc.TripProfitAsync(f, t);
        ViewBag.OnTime = await _svc.OnTimeAsync(f, t);
        ViewBag.Alerts = await _svc.FleetAlertsAsync();
        ViewBag.Jobs = await Db.ForwardingJobs.AsNoTracking().Include(j => j.Customer).Where(j => j.Date >= f && j.Date <= t && j.Status != ForwardStatus.Cancelled).OrderBy(j => j.Date).ToListAsync();
        return View();
    }
}
