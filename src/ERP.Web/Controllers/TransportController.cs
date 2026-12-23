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
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Sales + "," + AppRoles.Logistics)]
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

    // ------------------------------------------------------------------ phụ phí, giá hợp đồng, giá dầu
    public async Task<IActionResult> Pricing(int? surchargeId, int? rateId)
    {
        ViewBag.EditSurcharge = surchargeId == null ? new SurchargeType() : await Db.SurchargeTypes.FindAsync(surchargeId) ?? new SurchargeType();
        ViewBag.Fuel = await Db.FuelSurcharges.AsNoTracking().OrderByDescending(f => f.FromDate).Take(24).ToListAsync();
        ViewBag.Rates = await Db.FreightRates.AsNoTracking().Include(r => r.Customer).Include(r => r.Breaks).OrderBy(r => r.Name).ToListAsync();
        ViewBag.RateId = rateId;
        return View(await Db.SurchargeTypes.AsNoTracking().OrderBy(s => s.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSurcharge(SurchargeType m, [FromServices] LogisticsOpsService ops) { await ops.SaveSurchargeTypeAsync(m); Success("Đã lưu phụ phí."); return RedirectToAction(nameof(Pricing)); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveFuel(FuelSurcharge m, [FromServices] LogisticsOpsService ops) { await ops.SaveFuelAsync(m); Success("Đã lưu mức phụ phí nhiên liệu."); return RedirectToAction(nameof(Pricing)); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveBreaks(int rateId, List<decimal> fromKg, List<decimal> perKg, [FromServices] LogisticsOpsService ops)
    {
        await ops.SaveBreaksAsync(rateId, fromKg.Zip(perKg)); Success("Đã lưu nấc trọng lượng."); return RedirectToAction(nameof(Pricing), new { rateId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddCharge(int orderId, int? typeId, string? description, decimal qty, decimal? unitPrice, [FromServices] LogisticsOpsService ops)
    {
        var c = await ops.AddChargeAsync(orderId, typeId, description, qty <= 0 ? 1 : qty, unitPrice); Success($"Đã thêm phụ phí {c.Description}: {c.Amount.ToMoney()} đ."); return RedirectToAction("OrderDetails", "Logistics", new { id = orderId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveCharge(int id, int orderId, [FromServices] LogisticsOpsService ops) { await ops.RemoveChargeAsync(id); return RedirectToAction("OrderDetails", "Logistics", new { id = orderId }); }

    // ------------------------------------------------------------------ thu hộ COD
    public async Task<IActionResult> Cod([FromServices] LogisticsOpsService ops)
    {
        ViewBag.ToRemit = await ops.CodToRemitAsync();
        ViewBag.Payable = await ops.CodPayableAsync();
        ViewBag.Cash = await CashAccountsAsync();
        ViewBag.AllCash = new SelectList(await Db.CashAccounts.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Type).ThenBy(c => c.Code).ToListAsync(), "Id", "Name");
        ViewBag.Remits = await Db.CodRemittances.AsNoTracking().OrderByDescending(r => r.Id).Take(20).ToListAsync();
        ViewBag.Payouts = await Db.CodPayouts.AsNoTracking().Include(p => p.Customer).OrderByDescending(p => p.Id).Take(20).ToListAsync();
        ViewBag.Holding = await Db.TransportOrders.AsNoTracking().Include(o => o.Customer).Where(o => o.CodAmount > 0 && o.CodCollected == 0 && o.Status != TransportStatus.Cancelled).OrderBy(o => o.RequiredBy).Take(100).ToListAsync();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Remit(List<int> orderIds, int cashAccountId, string? collector, [FromServices] LogisticsOpsService ops)
    {
        var r = await ops.RemitAsync(orderIds, cashAccountId, collector); Success($"Đã thu {r.Amount.ToMoney()} đ tiền thu hộ ({r.Number})."); return RedirectToAction(nameof(Cod));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Payout(int customerId, int cashAccountId, bool offset, [FromServices] LogisticsOpsService ops)
    {
        if (!User.InAny(AppRoles.FinanceView)) return Denied();
        var p = await ops.PayoutAsync(customerId, cashAccountId, offset);
        Success($"Đã trả chủ hàng {p.Paid.ToMoney()} đ ({p.Number})" + (p.FreightOffset > 0 ? $", cấn trừ cước {p.FreightOffset.ToMoney()} đ." : ".")); return RedirectToAction(nameof(Cod));
    }

    // ------------------------------------------------------------------ lệnh kho 3PL
    public async Task<IActionResult> Tpl(int? ownerId, [FromServices] LogisticsOpsService ops)
    {
        ViewBag.OwnerId = ownerId;
        ViewBag.Owners = await Db.Partners.AsNoTracking().Where(p => Db.ThirdPartyGoods.Any(g => g.OwnerId == p.Id)).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        ViewBag.Goods = await Db.ThirdPartyGoods.AsNoTracking().Where(g => ownerId == null || g.OwnerId == ownerId).OrderBy(g => g.Sku).ToListAsync();
        ViewBag.Lots = await ops.LotsAsync(ownerId);
        ViewBag.Services = await Db.ThirdPartyServices.AsNoTracking().Include(s => s.Owner).Where(s => ownerId == null || s.OwnerId == ownerId).OrderByDescending(s => s.Date).Take(30).ToListAsync();
        return View(await Db.ThirdPartyOrders.AsNoTracking().Include(o => o.Owner).Include(o => o.Lines).Where(o => ownerId == null || o.OwnerId == ownerId).OrderBy(o => o.Status).ThenByDescending(o => o.Id).Take(60).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateTpl(int ownerId, TplOrderKind kind, string? reference, string? note, List<int> goodsId, List<decimal> qty, List<decimal> pallets, List<string?> lot, List<DateTime?> expiry, List<string?> bin, [FromServices] LogisticsOpsService ops)
    {
        var lines = goodsId.Select((g, i) => new ThirdPartyOrderLine { GoodsId = g, Quantity = qty.ElementAtOrDefault(i), Pallets = pallets.ElementAtOrDefault(i), LotNo = lot.ElementAtOrDefault(i), ExpiryDate = expiry.ElementAtOrDefault(i), Bin = bin.ElementAtOrDefault(i) });
        var o = await ops.CreateTplOrderAsync(ownerId, kind, DateTime.Today, reference, note, lines); Success($"Đã lập lệnh {o.Number}."); return RedirectToAction(nameof(TplOrder), new { id = o.Id });
    }

    public async Task<IActionResult> TplOrder(int id)
    {
        var o = await Db.ThirdPartyOrders.AsNoTracking().Include(x => x.Owner).Include(x => x.Lines).ThenInclude(l => l.Goods).FirstOrDefaultAsync(x => x.Id == id);
        return o == null ? NotFound() : View(o);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Scan(int id, string code, decimal qty, [FromServices] LogisticsOpsService ops) { var l = await ops.ScanAsync(id, code, qty <= 0 ? 1 : qty); Success($"{code}: đã quét {l.Scanned:N0} / {l.Quantity:N0}."); return RedirectToAction(nameof(TplOrder), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteTpl(int id, bool useScanned, [FromServices] LogisticsOpsService ops) { var o = await ops.CompleteTplOrderAsync(id, useScanned); Success($"Đã hoàn thành lệnh {o.Number}."); return RedirectToAction(nameof(TplOrder), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelTpl(int id, [FromServices] LogisticsOpsService ops) { await ops.CancelTplOrderAsync(id); return RedirectToAction(nameof(TplOrder), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CountTpl(int goodsId, string? lotNo, decimal counted, string? note, int? ownerId, [FromServices] LogisticsOpsService ops)
    {
        var d = await ops.CountAsync(goodsId, lotNo, counted, note); Success(d == 0 ? "Khớp sổ, không điều chỉnh." : $"Đã điều chỉnh {(d > 0 ? "tăng" : "giảm")} {Math.Abs(d):N0}."); return RedirectToAction(nameof(Tpl), new { ownerId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddService(ThirdPartyService m, [FromServices] LogisticsOpsService ops) { await ops.AddServiceAsync(m); Success("Đã ghi dịch vụ cộng thêm."); return RedirectToAction(nameof(Tpl), new { ownerId = m.OwnerId }); }

    // ------------------------------------------------------------------ khoản thu / chi lô giao nhận
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveJobCharge(JobCharge m, [FromServices] LogisticsOpsService ops) { await ops.SaveJobChargeAsync(m); Success("Đã lưu khoản."); return RedirectToAction(nameof(Job), new { id = m.JobId }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteJobCharge(int id, int jobId, [FromServices] LogisticsOpsService ops) { await ops.DeleteJobChargeAsync(id); return RedirectToAction(nameof(Job), new { id = jobId }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> BillJobCosts(int jobId, int vendorId, [FromServices] LogisticsOpsService ops)
    {
        if (!User.InAny(AppRoles.FinanceView)) return Denied();
        var inv = await ops.BillJobCostsAsync(jobId, vendorId); Success($"Đã lập hóa đơn mua nháp {inv.Number}: nhập số hóa đơn của nhà cung cấp rồi phát hành."); return RedirectToAction("Details", "Invoices", new { id = inv.Id });
    }

    /// <summary>Giấy báo nợ (debit note) gửi khách: các khoản thu của lô, theo nguyên tệ và quy đổi</summary>
    public async Task<IActionResult> DebitNote(int id, [FromServices] Microsoft.Extensions.Options.IOptions<ErpSettings> cfg)
    {
        var j = await Db.ForwardingJobs.AsNoTracking().Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == id);
        if (j == null) return NotFound();
        ViewBag.Charges = await Db.JobCharges.AsNoTracking().Where(c => c.JobId == id && c.IsRevenue).OrderBy(c => c.Id).ToListAsync();
        ViewBag.Company = cfg.Value;
        return View(j);
    }

    // ------------------------------------------------------------------ báo khách tự động
    public async Task<IActionResult> Notices(int? id, [FromServices] SettingsService set)
    {
        ViewBag.Edit = id == null ? new TransportNoticeSetting() : await Db.TransportNoticeSettings.FindAsync(id) ?? new TransportNoticeSetting();
        ViewBag.Customers = await Db.Partners.AsNoTracking().Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name, p.Email }).ToListAsync();
        ViewBag.Log = await Db.EmailOutbox.AsNoTracking().Where(m => m.Source != null && m.Source.StartsWith("VD:")).OrderByDescending(m => m.Id).Take(40).ToListAsync();
        ViewBag.BaseUrl = await set.GetAsync("App.BaseUrl");
        return View(await Db.TransportNoticeSettings.AsNoTracking().Include(s => s.Customer).OrderBy(s => s.Customer!.Name).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveNotice(TransportNoticeSetting m, [FromServices] TransportNoticeService svc) { await svc.SaveAsync(m); Success("Đã lưu cài đặt báo khách."); return RedirectToAction(nameof(Notices)); }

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
        ViewBag.Charges = await Db.JobCharges.AsNoTracking().Include(c => c.Partner).Include(c => c.Job).Where(c => c.JobId == id).OrderBy(c => c.IsRevenue ? 0 : 1).ThenBy(c => c.Id).ToListAsync();
        ViewBag.Vendors = await Db.Partners.AsNoTracking().Where(p => p.IsVendor && p.IsActive).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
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
        if (o != null) ViewBag.Photos = await _db.PodAttachments.AsNoTracking().Where(a => a.OrderId == o.Id && a.Kind == PodKind.Photo).Select(a => a.Id).ToListAsync();
        return View(o);
    }

    /// <summary>Ảnh giao hàng của đơn cho khách xem (đúng mã tra cứu mới xem được)</summary>
    public async Task<IActionResult> Pod(string code, int id)
    {
        var f = await _db.PodAttachments.AsNoTracking().Where(a => a.Id == id && a.Kind == PodKind.Photo && a.Order!.TrackingCode == (code ?? "").Trim().ToUpper()).Select(a => new { a.Data, a.ContentType }).FirstOrDefaultAsync();
        return f == null ? NotFound() : File(f.Data, f.ContentType);
    }
}
