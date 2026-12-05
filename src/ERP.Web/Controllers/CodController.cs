using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Đối soát tiền thu hộ (COD) với đơn vị vận chuyển: vận đơn chờ đối soát, đợt đối soát, tiền còn thiếu phải đòi</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Warehouse)]
public class CodController : ErpControllerBase
{
    private readonly CodService _svc;
    public CodController(ErpDbContext db, CodService svc) : base(db) { _svc = svc; }
    private bool CanSettle => User.InAny(AppRoles.Accounting);

    public async Task<IActionResult> Index(int? carrierId)
    {
        ViewBag.CarrierId = carrierId; ViewBag.CanSettle = CanSettle;
        var pending = await _svc.Pending(carrierId).Include(s => s.CarrierPartner).Include(s => s.SalesOrder).ThenInclude(o => o!.Customer).OrderBy(s => s.CarrierPartnerId).ThenBy(s => s.DeliveredAt).ToListAsync();
        ViewBag.Pending = pending;
        ViewBag.NoCarrier = await Db.Shipments.CountAsync(s => s.Status == ShipmentStatus.Delivered && s.CodAmount > 0 && s.CodCollected > 0 && s.CodSettlementId == null && s.CarrierPartnerId == null);
        ViewBag.Uncollected = await Db.Shipments.Include(s => s.SalesOrder).ThenInclude(o => o!.Customer).Where(s => s.Status == ShipmentStatus.Delivered && s.CodAmount > s.CodCollected && s.CodSettlementId == null).OrderBy(s => s.DeliveredAt).Take(100).ToListAsync();
        ViewBag.Carriers = await Db.Partners.Where(p => p.IsVendor).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        ViewBag.CashAccounts = await Db.CashAccounts.Where(c => c.CurrencyCode == "VND").OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync();
        ViewBag.History = await Db.CodSettlements.Include(x => x.Carrier).OrderByDescending(x => x.Id).Take(50).ToListAsync();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Settle(int carrierId, int cashAccountId, DateTime? date, int[] ids, decimal received, string? statementRef, string? note)
    {
        if (!CanSettle) return Denied();
        var st = await _svc.SettleAsync(carrierId, cashAccountId, date ?? DateTime.Today, ids, received, statementRef, note);
        Success($"Đã đối soát {st.Number}: thu {st.CollectedTotal.ToMoney()}, phí {st.FeeTotal.ToMoney()}, thực nhận {st.ReceivedAmount.ToMoney()}" + (st.Shortage > 0 ? $", còn thiếu {st.Shortage.ToMoney()} chờ đòi lại." : "."));
        return RedirectToAction(nameof(Details), new { id = st.Id });
    }

    public async Task<IActionResult> Details(int id)
    {
        var st = await Db.CodSettlements.Include(x => x.Carrier).Include(x => x.CashAccount).Include(x => x.Shipments).ThenInclude(s => s.SalesOrder).ThenInclude(o => o!.Customer).FirstOrDefaultAsync(x => x.Id == id);
        if (st == null) return NotFound();
        ViewBag.CanSettle = CanSettle;
        ViewBag.CashAccounts = await Db.CashAccounts.Where(c => c.CurrencyCode == "VND").OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync();
        return View(st);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RecoverShortage(int id, int cashAccountId, DateTime? date, decimal amount)
    {
        if (!CanSettle) return Denied();
        await _svc.RecoverShortageAsync(id, cashAccountId, date ?? DateTime.Today, amount);
        Success("Đã ghi nhận tiền đơn vị vận chuyển chuyển bù.");
        return RedirectToAction(nameof(Details), new { id });
    }
}
