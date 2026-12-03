using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Thực thi kho: cất hàng (đưa hàng đã nhập vào vị trí) và lấy hàng (soạn hàng theo phiếu xuất, gợi ý vị trí / lô theo FEFO hoặc FIFO)</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Warehouse)]
public class WarehouseTasksController : ErpControllerBase
{
    private readonly StockCenterService _svc;
    public WarehouseTasksController(ErpDbContext db, StockCenterService svc) : base(db) => _svc = svc;
    private bool CanWrite => User.InAny(AppRoles.WarehouseTeam + "," + AppRoles.Accountant);

    public async Task<IActionResult> Putaway(int? warehouseId, bool all = false) => await ListAsync(WhTaskKind.Putaway, warehouseId, all);
    public async Task<IActionResult> Pick(int? warehouseId, bool all = false) => await ListAsync(WhTaskKind.Pick, warehouseId, all);

    private async Task<IActionResult> ListAsync(WhTaskKind kind, int? warehouseId, bool all)
    {
        var q = Db.WarehouseTasks.Include(t => t.Item).Include(t => t.Warehouse).Include(t => t.ToBin).Include(t => t.FromBin).Include(t => t.InventoryDoc).Where(t => t.Kind == kind);
        if (warehouseId != null) q = q.Where(t => t.WarehouseId == warehouseId);
        if (!all) q = q.Where(t => t.Status == WhTaskStatus.Open || t.DoneAt >= DateTime.Today.AddDays(-7));
        ViewBag.Kind = kind; ViewBag.WarehouseId = warehouseId; ViewBag.All = all; ViewBag.CanWrite = CanWrite; ViewBag.Whs = await WarehousesAsync(warehouseId);
        ViewBag.Strategy = await _svc.PickStrategyAsync();
        // phiếu có thể tạo công việc
        var since = DateTime.Today.AddDays(-30);
        var docs = kind == WhTaskKind.Putaway
            ? await Db.InventoryDocs.Where(d => d.Status == DocStatus.Posted && (d.Type == InvDocType.Receipt || d.Type == InvDocType.Transfer) && d.Date >= since).OrderByDescending(d => d.Date).Take(60).ToListAsync()
            : await Db.InventoryDocs.Where(d => d.Status == DocStatus.Draft && (d.Type == InvDocType.Issue || d.Type == InvDocType.Transfer)).OrderByDescending(d => d.Date).Take(60).ToListAsync();
        ViewBag.Docs = docs.Select(d => (d.Id, $"{d.Number} · {d.Date:dd/MM/yyyy} · {d.Type.GetDisplayName()}")).ToList();
        ViewBag.Bins = (await Db.BinLocations.Include(b => b.Warehouse).Where(b => b.IsActive).OrderBy(b => b.WarehouseId).ThenBy(b => b.Code).ToListAsync()).Select(b => (b.Id, b.WarehouseId, $"{b.Code}{(string.IsNullOrWhiteSpace(b.Name) ? "" : " – " + b.Name)}")).ToList();
        return View("List", await q.OrderBy(t => t.Status).ThenByDescending(t => t.CreatedAt).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Generate(int docId, WhTaskKind kind)
    {
        if (!CanWrite) return Denied();
        try
        {
            var n = await _svc.GenerateTasksAsync(docId);
            if (n > 0) Success($"Đã tạo {n} công việc {(kind == WhTaskKind.Putaway ? "cất hàng" : "lấy hàng")}."); else Error("Không có dòng nào cần tạo công việc (đã tạo trước đó, đã có vị trí hoặc đã gán hết vị trí).");
        }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(kind == WhTaskKind.Putaway ? nameof(Putaway) : nameof(Pick));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(int id, int? binId, string? note)
    {
        if (!CanWrite) return Denied();
        var kind = await Db.WarehouseTasks.Where(t => t.Id == id).Select(t => t.Kind).FirstOrDefaultAsync();
        try { await _svc.ConfirmTaskAsync(id, binId, note); Success("Đã xác nhận hoàn thành công việc."); } catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(kind == WhTaskKind.Putaway ? nameof(Putaway) : nameof(Pick));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id)
    {
        if (!CanWrite) return Denied();
        var kind = await Db.WarehouseTasks.Where(t => t.Id == id).Select(t => t.Kind).FirstOrDefaultAsync();
        try { await _svc.CancelTaskAsync(id); Success("Đã hủy công việc."); } catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(kind == WhTaskKind.Putaway ? nameof(Putaway) : nameof(Pick));
    }
}
