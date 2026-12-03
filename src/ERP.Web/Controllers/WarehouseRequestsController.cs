using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Quản lý yêu cầu kho: yêu cầu nhập, xuất, điều chuyển, kiểm kê → duyệt → kho thực hiện thành phiếu kho / đợt kiểm kê</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales + "," + AppRoles.Purchasing + "," + AppRoles.Warehouse + "," + AppRoles.Production)]
public class WarehouseRequestsController : ErpControllerBase
{
    private readonly StockCenterService _svc;
    public WarehouseRequestsController(ErpDbContext db, StockCenterService svc) : base(db) => _svc = svc;
    private bool CanDecide => User.InAny(AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Warehouse);
    private bool CanFulfill => User.InAny(AppRoles.WarehouseTeam + "," + AppRoles.Accountant);

    public async Task<IActionResult> Index(WhRequestType type = WhRequestType.Receipt, WhRequestStatus? status = null, DateTime? from = null, DateTime? to = null)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-3)).Date;
        var q = Db.WarehouseRequests.Include(r => r.Warehouse).Include(r => r.ToWarehouse).Include(r => r.Lines).Where(r => r.Type == type && r.Date >= f && r.Date <= t);
        if (status != null) q = q.Where(r => r.Status == status);
        ViewBag.Type = type; ViewBag.Status = status; ViewBag.From = f; ViewBag.To = t;
        return View(await q.OrderByDescending(r => r.Date).ThenByDescending(r => r.Id).Take(300).ToListAsync());
    }

    public async Task<IActionResult> Create(WhRequestType type = WhRequestType.Receipt)
    {
        await BagAsync(); return View(new WarehouseRequest { Type = type, WarehouseId = (await Db.Warehouses.Where(w => w.IsActive).OrderBy(w => w.Code).Select(w => w.Id).FirstOrDefaultAsync()) });
    }

    private async Task BagAsync()
    {
        ViewBag.Whs = await WarehousesAsync(); ViewBag.Partners = await PartnersAsync();
        ViewBag.Items = (await Db.Items.Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name, i.Unit }).ToListAsync()).Select(i => (i.Id, $"{i.Code} – {i.Name} ({i.Unit})")).ToList();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(WarehouseRequest model, int[] itemId, string?[] qty, string?[] lot, string?[] note)
    {
        ModelState.Clear();
        var lines = new List<StockCenterService.RequestLineInput>();
        for (var i = 0; i < itemId.Length; i++)
            if (itemId[i] > 0 && decimal.TryParse(qty.ElementAtOrDefault(i), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var q) && q != 0)
                lines.Add(new(itemId[i], q, lot.ElementAtOrDefault(i), note.ElementAtOrDefault(i)));
        try
        {
            var r = await _svc.CreateRequestAsync(new WarehouseRequest { Type = model.Type, Date = model.Date, RequiredDate = model.RequiredDate, WarehouseId = model.WarehouseId, ToWarehouseId = model.ToWarehouseId, PartnerId = model.PartnerId, Reason = model.Reason }, lines);
            Success($"Đã gửi {r.Type.GetDisplayName().ToLowerInvariant()} {r.Number}" + (r.Status == WhRequestStatus.Approved ? " (đã tự duyệt)." : ", chờ duyệt."));
            return RedirectToAction(nameof(Details), new { id = r.Id });
        }
        catch (BusinessException ex) { ModelState.AddModelError("", ex.Message); await BagAsync(); return View(nameof(Create), model); }
    }

    public async Task<IActionResult> Details(int id)
    {
        var r = await Db.WarehouseRequests.Include(x => x.Warehouse).Include(x => x.ToWarehouse).Include(x => x.Partner).Include(x => x.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(x => x.Id == id);
        if (r == null) return NotFound();
        ViewBag.CanDecide = CanDecide; ViewBag.CanFulfill = CanFulfill;
        ViewBag.DocNumber = r.ResultDocId == null ? null : await Db.InventoryDocs.Where(d => d.Id == r.ResultDocId).Select(d => d.Number).FirstOrDefaultAsync();
        ViewBag.StocktakeNumber = r.ResultStocktakeId == null ? null : await Db.Stocktakes.Where(s => s.Id == r.ResultStocktakeId).Select(s => s.Number).FirstOrDefaultAsync();
        return View(r);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(int id, bool approve, string? note)
    {
        if (!CanDecide) return Denied();
        try { await _svc.DecideAsync(id, approve, note); Success(approve ? "Đã duyệt yêu cầu." : "Đã từ chối yêu cầu."); } catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Fulfill(int id)
    {
        if (!CanFulfill) return Denied();
        try
        {
            var r = await _svc.FulfillAsync(id);
            if (r.ResultDocId != null) { Success("Đã tạo phiếu kho nháp từ yêu cầu – hoàn thiện (tài khoản đối ứng, đơn giá…) rồi ghi sổ."); return RedirectToAction("Edit", "Inventory", new { id = r.ResultDocId }); }
            Success("Đã lập đợt kiểm kê theo yêu cầu."); return RedirectToAction("Stocktake", "Stock", new { id = r.ResultStocktakeId });
        }
        catch (BusinessException ex) { Error(ex.Message); return RedirectToAction(nameof(Details), new { id }); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id)
    {
        var r = await Db.WarehouseRequests.FindAsync(id); if (r == null) return NotFound();
        if (!CanFulfill && !(r.RequestedBy == User.Identity?.Name)) return Denied();
        try { await _svc.CancelRequestAsync(id); Success("Đã hủy yêu cầu."); } catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }
}
