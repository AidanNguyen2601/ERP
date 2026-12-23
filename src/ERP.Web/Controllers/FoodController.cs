using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Thực phẩm và đồ uống: thu hồi theo lô, kho lạnh và yêu cầu bảo quản, hiệu suất sản xuất kèm sản phẩm phụ</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.QcInspectors + "," + AppRoles.Food)]
public class FoodController : ErpControllerBase
{
    private readonly FoodSafetyService _svc;
    public FoodController(ErpDbContext db, FoodSafetyService svc) : base(db) { _svc = svc; }
    private bool CanWrite => User.InAny(AppRoles.QcInspectors + "," + AppRoles.Food);

    private async Task<object> ItemsAsync() => await Db.Items.AsNoTracking().Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();

    // ------------------------------------------------------------------ thu hồi
    public async Task<IActionResult> Recalls()
    {
        ViewBag.Items = await ItemsAsync(); ViewBag.CanWrite = CanWrite;
        ViewBag.Lots = await Db.StockLots.AsNoTracking().Where(l => l.Quantity > 0).Select(l => l.LotNo).Distinct().OrderBy(l => l).Take(300).ToListAsync();
        return View(await Db.RecallCases.AsNoTracking().Include(r => r.Item).Include(r => r.Lines).OrderByDescending(r => r.Id).Take(100).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenRecall(int itemId, string lotNo, string reason, RecallClass cls)
    {
        if (!CanWrite) return Denied();
        var c = await _svc.OpenRecallAsync(itemId, lotNo, reason, cls);
        Success($"Đã mở vụ thu hồi {c.Number}: lô {c.LotNo} bị giữ, {c.Lines.Count(l => l.Kind == RecallLineKind.Shipped)} lượt giao khách cần thông báo."); return RedirectToAction(nameof(RecallDetails), new { id = c.Id });
    }

    public async Task<IActionResult> RecallDetails(int id)
    {
        var c = await Db.RecallCases.Include(x => x.Item).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        ViewBag.CanWrite = CanWrite; return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkLine(int lineId, int caseId, bool notified, decimal returnedQty, string? note)
    {
        if (!CanWrite) return Denied();
        await _svc.MarkLineAsync(lineId, notified, returnedQty, note); return RedirectToAction(nameof(RecallDetails), new { id = caseId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseRecall(int id, bool release, string outcome)
    {
        if (!CanWrite) return Denied();
        await _svc.CloseRecallAsync(id, release, outcome); Success("Đã đóng vụ thu hồi."); return RedirectToAction(nameof(RecallDetails), new { id });
    }

    // ------------------------------------------------------------------ kho lạnh
    public async Task<IActionResult> ColdChain(int? zoneId)
    {
        ViewBag.CanWrite = CanWrite; ViewBag.Zones = await _svc.ZonesAsync(); ViewBag.Mismatch = await _svc.MismatchesAsync();
        ViewBag.Whs = await WarehousesAsync();
        ViewBag.Edit = zoneId == null ? new StorageZone { MinTemp = 0, MaxTemp = 8 } : await Db.StorageZones.FindAsync(zoneId) ?? new StorageZone();
        return View(await Db.TempLogs.AsNoTracking().Include(l => l.Zone).ThenInclude(z => z!.Warehouse).OrderByDescending(l => l.At).Take(60).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveZone(StorageZone m)
    {
        if (!CanWrite) return Denied();
        await _svc.SaveZoneAsync(m); Success("Đã lưu khu bảo quản."); return RedirectToAction(nameof(ColdChain));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> LogTemp(int zoneId, decimal temperature)
    {
        if (!CanWrite) return Denied();
        var l = await _svc.LogTempAsync(zoneId, temperature, null);
        if (l.InRange) Success($"Đã ghi {temperature:0.#}°C, trong giới hạn."); else Error($"{temperature:0.#}°C vượt giới hạn của khu: cần xử lý sai lệch bên dưới."); return RedirectToAction(nameof(ColdChain));
    }

    public async Task<IActionResult> Excursion(int id)
    {
        var l = await Db.TempLogs.Include(x => x.Zone).ThenInclude(z => z!.Warehouse).FirstOrDefaultAsync(x => x.Id == id);
        if (l == null) return NotFound();
        ViewBag.Affected = await _svc.AffectedLotsAsync(id); ViewBag.CanWrite = CanWrite; return View(l);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> HoldAffected(int id)
    {
        if (!CanWrite) return Denied();
        var n = await _svc.HoldAffectedAsync(id); Success($"Đã giữ {n} lô bị ảnh hưởng."); return RedirectToAction(nameof(Excursion), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ResolveTemp(int id, string action, bool release)
    {
        if (!CanWrite) return Denied();
        await _svc.ResolveTempAsync(id, action, release); Success("Đã ghi nhận xử lý sai lệch nhiệt độ."); return RedirectToAction(nameof(ColdChain));
    }

    // ------------------------------------------------------------------ yêu cầu bảo quản của hàng
    public async Task<IActionResult> StorageSpecs(int? itemId)
    {
        ViewBag.CanWrite = CanWrite; ViewBag.Items = await ItemsAsync();
        ViewBag.Edit = itemId == null ? null : await Db.ItemStorages.FirstOrDefaultAsync(s => s.ItemId == itemId);
        ViewBag.ItemId = itemId;
        return View(await Db.ItemStorages.AsNoTracking().Include(s => s.Item).OrderBy(s => s.Item!.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveItemStorage(ItemStorage m)
    {
        if (!CanWrite) return Denied();
        await _svc.SaveItemStorageAsync(m); Success("Đã lưu yêu cầu bảo quản."); return RedirectToAction(nameof(StorageSpecs));
    }

    // ------------------------------------------------------------------ hiệu suất
    public async Task<IActionResult> Yield(DateTime? from, DateTime? to)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddDays(-30)).Date;
        var (rows, sum) = await _svc.YieldReportAsync(f, t);
        ViewBag.From = f; ViewBag.To = t; ViewBag.CanWrite = CanWrite; ViewBag.Rows = rows; ViewBag.Items = await ItemsAsync();
        ViewBag.Standards = await Db.YieldStandards.AsNoTracking().Include(s => s.Item).Include(s => s.ByProductItem).OrderBy(s => s.Item!.Code).ToListAsync();
        var done = Db.YieldRecords.Select(y => y.ProductionOrderId);
        ViewBag.Orders = await Db.ProductionOrders.AsNoTracking().Include(p => p.Item).Where(p => !done.Contains(p.Id) && (p.Status == ProductionStatus.InProgress || p.Status == ProductionStatus.Completed))
            .OrderByDescending(p => p.Id).Take(100).Select(p => new { p.Id, p.Number, Item = p.Item!.Name }).ToListAsync();
        return View(sum);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveStandard(YieldStandard m)
    {
        if (!CanWrite) return Denied();
        await _svc.SaveStandardAsync(m); Success("Đã lưu định mức hiệu suất."); return RedirectToAction(nameof(Yield));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordYield(int orderId, decimal input, decimal output, decimal byProduct, string? note)
    {
        if (!CanWrite) return Denied();
        var y = await _svc.RecordYieldAsync(orderId, input, output, byProduct, note);
        Success($"Đã ghi hiệu suất {y.YieldPct:0.#}%." + (y.ReceiptDocId != null ? " Phiếu nhập sản phẩm phụ đã tạo ở trạng thái nháp." : "")); return RedirectToAction(nameof(Yield));
    }
}
