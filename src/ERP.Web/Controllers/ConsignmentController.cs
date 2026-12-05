using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Hàng ký gửi tại khách hàng / đại lý: gửi hàng, nhận lại, ghi nhận khách báo bán và theo dõi tồn tại khách</summary>
[Authorize(Roles = AppRoles.SalesTeam + "," + AppRoles.WarehouseTeam + "," + AppRoles.Accountant + "," + AppRoles.Director)]
public class ConsignmentController : ErpControllerBase
{
    private readonly ConsignmentService _svc;
    public ConsignmentController(ErpDbContext db, ConsignmentService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.SalesTeam + "," + AppRoles.WarehouseTeam);

    private static List<ConsignLine> Lines(int[] itemId, decimal[] qty, decimal[]? price, string[]? serials = null)
    {
        var res = new List<ConsignLine>();
        for (var i = 0; i < itemId.Length && i < qty.Length; i++)
        {
            var sn = serials != null && i < serials.Length ? serials[i].Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null;
            if (itemId[i] > 0 && (qty[i] != 0 || (sn != null && sn.Length > 0))) res.Add(new ConsignLine(itemId[i], qty[i], price != null && i < price.Length ? price[i] : 0, sn is { Length: > 0 } ? sn : null));
        }
        return res;
    }

    public async Task<IActionResult> Index(int? partnerId)
    {
        ViewBag.CanEdit = CanEdit; ViewBag.PartnerId = partnerId; ViewBag.IdleDays = await _svc.IdleDaysAsync();
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Name).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        ViewBag.Warehouses = await Db.Warehouses.Where(w => w.IsActive && w.ConsignmentPartnerId == null).OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync();
        ViewBag.Items = await Db.Items.Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();
        ViewBag.Docs = await Db.InventoryDocs.AsNoTracking().Where(d => d.Origin == DocOrigin.Consignment).OrderByDescending(d => d.Id).Take(30).Select(d => new { d.Id, d.Number, d.Date, d.Reason }).ToListAsync();
        return View(await _svc.PositionAsync(partnerId));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(int partnerId, int warehouseId, DateTime? date, int[] itemId, decimal[] qty, string[]? serials = null)
    {
        if (!CanEdit) return Denied();
        var d = await _svc.SendAsync(partnerId, warehouseId, date ?? DateTime.Today, Lines(itemId, qty, null, serials));
        Success($"Đã gửi hàng ký gửi: phiếu chuyển kho {d.Number}. Giá trị vẫn là tồn kho của mình, chưa ghi doanh thu."); return RedirectToAction(nameof(Index), new { partnerId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Return(int partnerId, int warehouseId, DateTime? date, int[] itemId, decimal[] qty, string[]? serials = null)
    {
        if (!CanEdit) return Denied();
        var d = await _svc.ReturnAsync(partnerId, warehouseId, date ?? DateTime.Today, Lines(itemId, qty, null, serials));
        Success($"Đã nhận lại hàng ký gửi: phiếu chuyển kho {d.Number}."); return RedirectToAction(nameof(Index), new { partnerId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SellOut(int partnerId, DateTime? date, int[] itemId, decimal[] qty, decimal[] price, string[]? serials = null)
    {
        if (!CanEdit) return Denied();
        var (so, inv) = await _svc.SellOutAsync(partnerId, date ?? DateTime.Today, Lines(itemId, qty, price, serials), User.InAny(AppRoles.Approvers));
        Success($"Đã ghi nhận khách bán: đơn {so.Number} xuất từ kho ký gửi, hóa đơn nháp {inv.Number} chờ kế toán phát hành.");
        return RedirectToAction(nameof(Index), new { partnerId });
    }
}
