using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Controllers;

/// <summary>Bảng giá mua: giá thỏa thuận với nhà cung cấp theo mặt hàng và bậc số lượng, dùng để điền giá và kiểm soát đơn giá đơn mua</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Purchasing)]
public class PurchasePricingController : ErpControllerBase
{
    public PurchasePricingController(ErpDbContext db) : base(db) { }
    private bool CanEdit => User.InAny(AppRoles.PurchaseTeam);

    public async Task<IActionResult> Index(int? vendorId, bool all = false)
    {
        var q = Db.PurchasePriceLists.AsNoTracking().Include(l => l.Vendor).Include(l => l.Lines).AsQueryable();
        if (vendorId != null) q = q.Where(l => l.VendorId == vendorId);
        if (!all) q = q.Where(l => l.IsActive && (l.ValidTo == null || l.ValidTo >= DateTime.Today));
        ViewBag.Vendors = await VendorsAsync(vendorId); ViewBag.All = all; ViewBag.CanEdit = CanEdit;
        return View(await q.OrderByDescending(l => l.IsActive).ThenByDescending(l => l.ValidFrom).ThenBy(l => l.Code).ToListAsync());
    }

    public async Task<IActionResult> Edit(int? id)
    {
        if (!CanEdit) return Denied();
        var l = id == null ? new PurchasePriceList { Code = $"BGM{DateTime.Today:yyMM}-{await Db.PurchasePriceLists.CountAsync() + 1:00}" } : await Db.PurchasePriceLists.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id);
        if (l == null) return NotFound();
        await BagAsync(l); return View(l);
    }

    private async Task BagAsync(PurchasePriceList l)
    {
        ViewBag.Vendors = await VendorsAsync(l.VendorId);
        ViewBag.Items = (await Db.Items.Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name, i.Unit }).ToListAsync()).Select(i => (i.Id, $"{i.Code} – {i.Name} ({i.Unit})")).ToList();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(PurchasePriceList model, int[] itemId, string?[] minQty, string?[] price, string?[] note)
    {
        if (!CanEdit) return Denied();
        ModelState.Clear();
        var lines = new List<PurchasePriceLine>();
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        for (var i = 0; i < itemId.Length; i++)
            if (itemId[i] > 0 && decimal.TryParse(price.ElementAtOrDefault(i), System.Globalization.NumberStyles.Any, ci, out var pr) && pr >= 0)
                lines.Add(new PurchasePriceLine { ItemId = itemId[i], Price = pr, MinQty = decimal.TryParse(minQty.ElementAtOrDefault(i), System.Globalization.NumberStyles.Any, ci, out var mq) ? mq : 0, Note = note.ElementAtOrDefault(i) });
        string? err = null;
        if (string.IsNullOrWhiteSpace(model.Code) || string.IsNullOrWhiteSpace(model.Name)) err = "Nhập mã và tên bảng giá.";
        else if (model.ValidTo != null && model.ValidTo < model.ValidFrom) err = "Ngày kết thúc không trước ngày hiệu lực.";
        else if (lines.Count == 0) err = "Nhập ít nhất một dòng giá (mặt hàng và đơn giá).";
        else if (lines.GroupBy(l => (l.ItemId, l.MinQty)).Any(g => g.Count() > 1)) err = "Trùng mặt hàng và bậc số lượng.";
        else if (await Db.PurchasePriceLists.AnyAsync(x => x.Code == model.Code && x.Id != model.Id)) err = $"Mã {model.Code} đã tồn tại.";
        if (err != null) { ModelState.AddModelError("", err); model.Lines = lines; await BagAsync(model); return View(nameof(Edit), model); }
        PurchasePriceList p;
        if (model.Id == 0) { p = new PurchasePriceList(); Db.PurchasePriceLists.Add(p); }
        else { p = await Db.PurchasePriceLists.Include(x => x.Lines).FirstAsync(x => x.Id == model.Id); Db.PurchasePriceLines.RemoveRange(p.Lines.ToList()); p.Lines.Clear(); }
        p.Code = model.Code.Trim().ToUpperInvariant(); p.Name = model.Name.Trim(); p.VendorId = model.VendorId; p.ValidFrom = model.ValidFrom.Date; p.ValidTo = model.ValidTo?.Date; p.IsActive = model.IsActive; p.Note = model.Note; p.CurrencyCode = "VND";
        foreach (var l in lines) p.Lines.Add(l);
        await Db.SaveChangesAsync(); Success($"Đã lưu bảng giá mua {p.Code} ({lines.Count} dòng).");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        if (!CanEdit) return Denied();
        var p = await Db.PurchasePriceLists.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id); if (p == null) return NotFound();
        Db.PurchasePriceLines.RemoveRange(p.Lines); Db.PurchasePriceLists.Remove(p); await Db.SaveChangesAsync(); Success("Đã xóa bảng giá."); return RedirectToAction(nameof(Index));
    }
}
