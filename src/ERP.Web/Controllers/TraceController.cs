using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>MES – truy xuất nguồn gốc: truy xuôi / ngược theo lô, bán thành phẩm theo lô, quy tắc đặt mã, đóng pallet và in tem</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance + "," + AppRoles.Sales)]
public class TraceController : ErpControllerBase
{
    private readonly TraceService _trace; private readonly LotCodeService _codes; private readonly PalletService _pallets;
    public TraceController(ErpDbContext db, TraceService trace, LotCodeService codes, PalletService pallets) : base(db) { _trace = trace; _codes = codes; _pallets = pallets; }
    private bool CanEdit => User.InAny(AppRoles.ProductionTeam + "," + AppRoles.Warehouse);

    public async Task<IActionResult> Index(string? lot)
    {
        ViewBag.Lot = lot;
        return View(string.IsNullOrWhiteSpace(lot) ? null : await _trace.TraceAsync(lot));
    }

    public async Task<IActionResult> SemiFinished(int? itemId, bool all = false)
    {
        ViewBag.ItemId = itemId; ViewBag.All = all;
        ViewBag.Items = await Db.Items.Where(i => i.Type == ItemType.SemiFinished && i.IsActive).OrderBy(i => i.Code).ToListAsync();
        return View(await _trace.SemiFinishedLotsAsync(itemId, !all));
    }

    // ------------------------------------------------------------------ lô thành phẩm: đóng pallet, in tem
    public async Task<IActionResult> Lots()
    {
        ViewBag.CanEdit = CanEdit;
        var jobs = await Db.WorkJobs.Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Include(j => j.ProductionOrder).ThenInclude(p => p!.Operations).Include(j => j.WorkCenter)
            .Where(j => j.LotNo != null && j.Status != WorkJobStatus.Cancelled && j.GoodQty > 0).OrderByDescending(j => j.StartedAt ?? j.PlannedStart).Take(300).ToListAsync();
        jobs = jobs.Where(j => j.ProductionOrder!.Operations.OrderBy(o => o.Seq).LastOrDefault()?.Id == j.ProductionOperationId).ToList();
        var lots = jobs.Select(j => j.LotNo!).Distinct().ToList();
        ViewBag.Packed = (await Db.PalletItems.Where(i => i.LotNo != null && lots.Contains(i.LotNo)).GroupBy(i => new { i.LotNo, i.ItemId }).Select(g => new { g.Key.LotNo, g.Key.ItemId, Q = g.Sum(x => x.Quantity) }).ToListAsync())
            .ToDictionary(x => (x.LotNo!, x.ItemId), x => x.Q);
        return View(jobs);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Palletize(int jobId, decimal qty, string? note)
    {
        if (!CanEdit) return Denied();
        var p = await _pallets.CreateAsync(jobId, qty, note);
        Success($"Đã tạo pallet {p.Code}.");
        return RedirectToAction(nameof(PalletLabel), new { id = p.Id });
    }

    /// <summary>Tem lô thành phẩm: mã chứa số lô; chia theo số bao / kiện (mỗi tem ghi số lượng trên bao)</summary>
    public async Task<IActionResult> JobLabel(int id, int copies = 1, decimal perPack = 0)
    {
        var j = await Db.WorkJobs.Include(x => x.ProductionOrder).ThenInclude(p => p!.Item).Include(x => x.WorkCenter).FirstOrDefaultAsync(x => x.Id == id);
        if (j == null || string.IsNullOrEmpty(j.LotNo)) return NotFound();
        var it = j.ProductionOrder!.Item!;
        var sub = $"Lô {j.LotNo} · {(j.PlannedDate == default ? DateTime.Today : j.PlannedDate):dd/MM/yyyy}{(perPack > 0 ? $" · {perPack:0.###} {it.Unit}/bao" : "")} · {j.WorkCenter?.Code}";
        ViewBag.Copies = Math.Clamp(copies, 1, 200);
        return View("~/Views/Stock/LabelSheet.cshtml", new List<(string Title, string Sub, string Code)> { (it.Name, sub, j.LotNo) });
    }

    public async Task<IActionResult> PalletLabel(int id, int copies = 1)
    {
        var p = await Db.Pallets.Include(x => x.Items).ThenInclude(i => i.Item).FirstOrDefaultAsync(x => x.Id == id);
        if (p == null) return NotFound();
        ViewBag.Copies = Math.Clamp(copies, 1, 50);
        return View("~/Views/Stock/LabelSheet.cshtml", new List<(string Title, string Sub, string Code)> { ("Pallet " + p.Code, string.Join(", ", p.Items.Select(i => $"{i.Item?.Name} · lô {i.LotNo} · {i.Quantity:0.###}")), p.Code) });
    }

    // ------------------------------------------------------------------ quy tắc đặt mã
    public async Task<IActionResult> Codes()
    {
        ViewBag.CanEdit = CanEdit;
        var rules = new Dictionary<LotCodeKind, string>();
        foreach (var k in Enum.GetValues<LotCodeKind>()) rules[k] = await _codes.PatternAsync(k);
        ViewBag.Rules = rules;
        ViewBag.Counters = await Db.LotCodeCounters.OrderByDescending(c => c.Id).Take(20).ToListAsync();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCode(LotCodeKind kind, string pattern)
    {
        if (!CanEdit) return Denied();
        await _codes.SaveRuleAsync(kind, pattern);
        Success("Đã lưu quy tắc đặt mã. Áp dụng cho các lô / pallet sinh từ bây giờ.");
        return RedirectToAction(nameof(Codes));
    }
}
