using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Kiểm kê tài sản cố định: lập biên bản từ sổ tài sản, ghi nhận kết quả, đề nghị thanh lý tài sản hỏng / mất</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class AssetCountsController : ErpControllerBase
{
    public AssetCountsController(ErpDbContext db) : base(db) { }

    public async Task<IActionResult> Index()
    {
        ViewBag.CanEdit = User.CanAccounting();
        ViewBag.Departments = await Db.FixedAssets.Where(a => a.Department != null && a.Department != "" && a.Status != AssetStatus.Disposed).Select(a => a.Department!).Distinct().OrderBy(x => x).ToListAsync();
        return View(await Db.AssetCounts.Include(c => c.Lines).OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).Take(200).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Create(string title, DateTime? date, string? department)
    {
        if (string.IsNullOrWhiteSpace(title)) { Error("Nhập nội dung kiểm kê."); return RedirectToAction(nameof(Index)); }
        var d = (date ?? DateTime.Today).Date;
        var assets = Db.FixedAssets.Where(a => a.Status != AssetStatus.Disposed && a.AcquisitionDate <= d);
        if (!string.IsNullOrWhiteSpace(department)) assets = assets.Where(a => a.Department == department);
        var list = await assets.OrderBy(a => a.Code).ToListAsync();
        if (list.Count == 0) { Error("Không có tài sản nào trong phạm vi kiểm kê."); return RedirectToAction(nameof(Index)); }
        var c = new AssetCount { Title = title.Trim(), Date = d, Department = string.IsNullOrWhiteSpace(department) ? null : department, CreatedBy = User.Identity?.Name, Number = await DocNumbers.NextAsync(Db.AssetCounts.Select(x => x.Number), "KK", d) };
        foreach (var a in list) c.Lines.Add(new AssetCountLine { FixedAssetId = a.Id, BookDepartment = a.Department, BookCost = a.OriginalCost, BookNetValue = a.NetBookValue, Result = AssetCountResult.Found });
        Db.AssetCounts.Add(c); await Db.SaveChangesAsync();
        Success($"Đã lập biên bản kiểm kê {c.Number} với {list.Count} tài sản.");
        return RedirectToAction(nameof(Details), new { id = c.Id });
    }

    public async Task<IActionResult> Details(int id)
    {
        var c = await Db.AssetCounts.Include(x => x.Lines).ThenInclude(l => l.FixedAsset).FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        ViewBag.CanEdit = User.CanAccounting() && c.Status == AssetCountStatus.Draft;
        ViewBag.Departments = await Db.CatalogItems.Where(x => x.Type == CatalogType.Department).OrderBy(x => x.Name).Select(x => x.Name).ToListAsync();
        return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Save(int id, [Bind(Prefix = "result")] Dictionary<int, AssetCountResult>? result, [Bind(Prefix = "actual")] Dictionary<int, string?>? actual, [Bind(Prefix = "note")] Dictionary<int, string?>? note, bool complete = false)
    {
        var c = await Db.AssetCounts.Include(x => x.Lines).ThenInclude(l => l.FixedAsset).FirstOrDefaultAsync(x => x.Id == id); if (c == null) return NotFound();
        if (c.Status != AssetCountStatus.Draft) { Error("Biên bản đã hoàn tất, không sửa được."); return RedirectToAction(nameof(Details), new { id }); }
        foreach (var l in c.Lines)
        {
            result ??= new(); actual ??= new(); note ??= new();
            if (result.TryGetValue(l.Id, out var r)) l.Result = r;
            l.ActualDepartment = l.Result == AssetCountResult.Relocated ? (actual.GetValueOrDefault(l.Id) is { Length: > 0 } ad ? ad.Trim() : null) : null;
            l.Note = note.GetValueOrDefault(l.Id) is { Length: > 0 } n ? n.Trim() : null;
            if (l.Result == AssetCountResult.Relocated && l.ActualDepartment == null) { Error($"Tài sản {l.FixedAsset?.Code}: chọn bộ phận thực tế."); return RedirectToAction(nameof(Details), new { id }); }
        }
        if (complete)
        {
            c.Status = AssetCountStatus.Completed;
            foreach (var l in c.Lines.Where(l => l.Result is AssetCountResult.Missing or AssetCountResult.Damaged && l.FixedAsset is { DisposalProposed: false, Status: not AssetStatus.Disposed }))
            {
                l.FixedAsset!.DisposalProposed = true; l.FixedAsset.DisposalProposalDate = c.Date;
                l.FixedAsset.DisposalProposalReason = $"Kiểm kê {c.Number}: {(l.Result == AssetCountResult.Missing ? "mất / không tìm thấy" : "hư hỏng")}" + (l.Note != null ? " – " + l.Note : "");
            }
        }
        await Db.SaveChangesAsync();
        Success(complete ? $"Đã hoàn tất kiểm kê {c.Number}. Tài sản hư hỏng / mất đã được đưa vào danh sách đề nghị thanh lý." : "Đã lưu kết quả kiểm kê.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Delete(int id)
    {
        var c = await Db.AssetCounts.FindAsync(id); if (c == null) return NotFound();
        if (c.Status != AssetCountStatus.Draft) { Error("Chỉ xóa được biên bản đang kiểm kê."); return RedirectToAction(nameof(Index)); }
        await Db.AssetCountLines.Where(l => l.AssetCountId == id).ExecuteDeleteAsync(); Db.AssetCounts.Remove(c); await Db.SaveChangesAsync();
        Success("Đã xóa biên bản kiểm kê."); return RedirectToAction(nameof(Index));
    }
}
