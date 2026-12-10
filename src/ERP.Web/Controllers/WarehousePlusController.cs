using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Kho nâng cao: lấy hàng theo đợt, cross-dock, đóng gói kiện và in tem SSCC</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Warehouse)]
public class WarehousePlusController : ErpControllerBase
{
    private readonly WarehousePlusService _svc;
    public WarehousePlusController(ErpDbContext db, WarehousePlusService svc) : base(db) { _svc = svc; }
    private bool CanWrite => User.InAny(AppRoles.WarehouseTeam + "," + AppRoles.Accountant);

    // ------------------------------------------------------------------ đợt lấy hàng
    public async Task<IActionResult> Waves(int? warehouseId)
    {
        var inWave = Db.PickWaveDocs.Where(w => w.PickWave!.Status == WaveStatus.Open).Select(w => w.InventoryDocId);
        ViewBag.Docs = await Db.InventoryDocs.AsNoTracking().Include(d => d.Warehouse).Include(d => d.Partner)
            .Where(d => d.Status == DocStatus.Draft && (d.Type == InvDocType.Issue || d.Type == InvDocType.Transfer) && !inWave.Contains(d.Id) && (warehouseId == null || d.WarehouseId == warehouseId))
            .OrderBy(d => d.Date).Take(100).ToListAsync();
        ViewBag.Whs = await WarehousesAsync(warehouseId); ViewBag.WarehouseId = warehouseId; ViewBag.CanWrite = CanWrite;
        return View(await Db.PickWaves.AsNoTracking().Include(w => w.Warehouse).Include(w => w.Docs).OrderByDescending(w => w.Id).Take(100).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateWave(int warehouseId, int[] docIds, string? note)
    {
        if (!CanWrite) return Denied();
        var w = await _svc.CreateWaveAsync(warehouseId, docIds ?? Array.Empty<int>(), note);
        Success($"Đã tạo đợt lấy hàng {w.Number} gồm {w.Docs.Count} phiếu xuất.");
        return RedirectToAction(nameof(WaveDetails), new { id = w.Id });
    }

    public async Task<IActionResult> WaveDetails(int id)
    {
        var w = await Db.PickWaves.Include(x => x.Warehouse).Include(x => x.Docs).ThenInclude(d => d.InventoryDoc).FirstOrDefaultAsync(x => x.Id == id);
        if (w == null) return NotFound();
        ViewBag.Rows = await _svc.PickListAsync(id); ViewBag.CanWrite = CanWrite;
        return View(w);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteWave(int id)
    {
        if (!CanWrite) return Denied();
        await _svc.CompleteWaveAsync(id); Success("Đã xác nhận lấy xong cả đợt; vị trí và lô đã ghi vào các phiếu xuất."); return RedirectToAction(nameof(WaveDetails), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelWave(int id)
    {
        if (!CanWrite) return Denied();
        await _svc.CancelWaveAsync(id); Success("Đã hủy đợt lấy hàng."); return RedirectToAction(nameof(Waves));
    }

    // ------------------------------------------------------------------ cross-dock
    public async Task<IActionResult> CrossDock()
    {
        var since = DateTime.Today.AddDays(-30);
        var receipts = await Db.InventoryDocLines.AsNoTracking().Include(l => l.Item).Include(l => l.InventoryDoc)
            .Where(l => l.InventoryDoc!.Type == InvDocType.Receipt && l.InventoryDoc.Status == DocStatus.Posted && l.InventoryDoc.Date >= since && l.Item!.Type != ItemType.Service).ToListAsync();
        var issues = await Db.InventoryDocLines.AsNoTracking().Include(l => l.InventoryDoc).ThenInclude(d => d!.Partner)
            .Where(l => l.InventoryDoc!.Type == InvDocType.Issue && l.InventoryDoc.Status == DocStatus.Draft).ToListAsync();
        var used = await Db.CrossDocks.AsNoTracking().Where(c => c.Status != CrossDockStatus.Cancelled).ToListAsync();
        var cands = new List<(InventoryDocLine Rc, InventoryDocLine Iss, decimal Max)>();
        foreach (var r in receipts)
            foreach (var i in issues.Where(i => i.ItemId == r.ItemId && i.InventoryDoc!.WarehouseId == r.InventoryDoc!.WarehouseId))
            {
                var max = Math.Min(r.Quantity - used.Where(c => c.ReceiptDocId == r.InventoryDocId && c.ItemId == r.ItemId).Sum(c => c.Quantity), i.Quantity - used.Where(c => c.IssueDocId == i.InventoryDocId && c.ItemId == i.ItemId).Sum(c => c.Quantity));
                if (max > 0) cands.Add((r, i, max));
            }
        ViewBag.Cands = cands.OrderBy(c => c.Iss.InventoryDoc!.Date).Take(60).ToList(); ViewBag.CanWrite = CanWrite;
        return View(await Db.CrossDocks.AsNoTracking().Include(c => c.Item).Include(c => c.ReceiptDoc).Include(c => c.IssueDoc).OrderByDescending(c => c.Id).Take(100).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCrossDock(int receiptDocId, int issueDocId, int itemId, decimal qty, string? note)
    {
        if (!CanWrite) return Denied();
        var c = await _svc.CreateCrossDockAsync(receiptDocId, issueDocId, itemId, qty, note);
        Success($"Đã lập lệnh cross-dock {c.Number}: hàng này sẽ không được tạo công việc cất hàng / lấy hàng."); return RedirectToAction(nameof(CrossDock));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteCrossDock(int id)
    {
        if (!CanWrite) return Denied();
        await _svc.CompleteCrossDockAsync(id); Success("Đã hoàn tất cross-dock."); return RedirectToAction(nameof(CrossDock));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelCrossDock(int id)
    {
        if (!CanWrite) return Denied();
        await _svc.CancelCrossDockAsync(id); Success("Đã hủy lệnh cross-dock."); return RedirectToAction(nameof(CrossDock));
    }

    // ------------------------------------------------------------------ đóng gói
    public async Task<IActionResult> Pack()
    {
        var since = DateTime.Today.AddDays(-30);
        ViewBag.Docs = await Db.InventoryDocs.AsNoTracking().Include(d => d.Partner).Where(d => d.Type == InvDocType.Issue && d.Status != DocStatus.Cancelled && d.Date >= since).OrderByDescending(d => d.Date).Take(100).ToListAsync();
        ViewBag.CanWrite = CanWrite;
        return View(await Db.PackUnits.AsNoTracking().Include(p => p.InventoryDoc).Include(p => p.Lines).OrderByDescending(p => p.Id).Take(150).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePack(int docId, PackKind kind, decimal weightKg, string? note)
    {
        if (!CanWrite) return Denied();
        var p = await _svc.CreatePackAsync(docId, kind, weightKg, note);
        Success($"Đã tạo kiện {p.Code}."); return RedirectToAction(nameof(PackDetails), new { id = p.Id });
    }

    public async Task<IActionResult> PackDetails(int id)
    {
        var p = await Db.PackUnits.Include(x => x.InventoryDoc).ThenInclude(d => d!.Partner).Include(x => x.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(x => x.Id == id);
        if (p == null) return NotFound();
        ViewBag.Progress = await _svc.ProgressAsync(p.InventoryDocId); ViewBag.CanWrite = CanWrite;
        return View(p);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPackLine(int id, int itemId, decimal qty)
    {
        if (!CanWrite) return Denied();
        await _svc.AddPackLineAsync(id, itemId, qty); return RedirectToAction(nameof(PackDetails), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RemovePackLine(int id, int lineId)
    {
        if (!CanWrite) return Denied();
        await _svc.RemovePackLineAsync(lineId); return RedirectToAction(nameof(PackDetails), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SealPack(int id)
    {
        if (!CanWrite) return Denied();
        await _svc.SealPackAsync(id); Success("Đã niêm phong kiện. Bấm In tem để in nhãn."); return RedirectToAction(nameof(PackDetails), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelPack(int id)
    {
        if (!CanWrite) return Denied();
        await _svc.CancelPackAsync(id); Success("Đã hủy kiện hàng."); return RedirectToAction(nameof(Pack));
    }

    /// <summary>Tem kiện: mã vạch Code 128 và QR của mã SSCC, in từ trang tem dùng chung</summary>
    public async Task<IActionResult> PackLabel(int id, int copies = 1)
    {
        var p = await Db.PackUnits.Include(x => x.InventoryDoc).ThenInclude(d => d!.Partner).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id);
        if (p == null) return NotFound();
        var to = p.InventoryDoc!.Partner?.Name;
        var labels = new List<(string Title, string Sub, string Code)> { ($"{p.Kind.GetDisplayName()} · {p.InventoryDoc.Number}", $"{(to == null ? "" : to + " · ")}{p.Lines.Count} mặt hàng{(p.WeightKg > 0 ? " · " + p.WeightKg.ToString("0.##") + " kg" : "")}", p.Code) };
        ViewBag.Copies = Math.Clamp(copies, 1, 20);
        return View("~/Views/Stock/LabelSheet.cshtml", labels);
    }
}
