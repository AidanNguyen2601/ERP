using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Khuôn bế và bản in theo khách hàng: tuổi thọ, lịch sử dùng, cảnh báo, tiền khuôn chưa thu</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales + "," + AppRoles.Production)]
public class PackToolsController : ErpControllerBase
{
    private readonly PackToolService _svc;
    public PackToolsController(ErpDbContext db, PackToolService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.SalesTeam);

    public async Task<IActionResult> Index(string? q, int? customerId, PackToolStatus? status, PackToolKind? kind)
    {
        var qry = Db.PackTools.Include(t => t.Customer).Include(t => t.Item).AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(t => t.Code.Contains(q) || t.Name.Contains(q) || (t.Location ?? "").Contains(q));
        if (customerId != null) qry = qry.Where(t => t.CustomerId == customerId);
        if (status != null) qry = qry.Where(t => t.Status == status);
        if (kind != null) qry = qry.Where(t => t.Kind == kind);
        ViewBag.Q = q; ViewBag.CustomerId = customerId; ViewBag.Status = status; ViewBag.Kind = kind; ViewBag.CanEdit = CanEdit;
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        ViewBag.Alerts = await _svc.AlertsAsync();
        return View(await qry.OrderBy(t => t.Code).ToListAsync());
    }

    private async Task FillAsync()
    {
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer).OrderBy(p => p.Name).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        ViewBag.Items = await Db.Items.Where(i => i.IsActive && i.Type == ItemType.FinishedGood).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();
    }

    public async Task<IActionResult> Edit(int id = 0)
    {
        if (!CanEdit) return Denied();
        var t = id == 0 ? new PackTool() : await Db.PackTools.FindAsync(id);
        if (t == null) return NotFound();
        await FillAsync(); return View(t);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(PackTool m)
    {
        if (!CanEdit) return Denied();
        try
        {
            if (!ModelState.IsValid) throw new BusinessException(string.Join("; ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Where(e => !string.IsNullOrEmpty(e))));
            m.Code = m.Code.Trim();
            if (await Db.PackTools.AnyAsync(x => x.Code == m.Code && x.Id != m.Id)) throw new BusinessException("Mã khuôn đã tồn tại.");
            if (m.ChargedToCustomer > m.Cost) throw new BusinessException("Số tiền khách đã trả không được lớn hơn giá trị khuôn.");
            var t = m.Id == 0 ? new PackTool() : await Db.PackTools.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy khuôn.");
            t.Code = m.Code; t.Name = m.Name.Trim(); t.Kind = m.Kind; t.CustomerId = m.CustomerId; t.ItemId = m.ItemId; t.Cost = m.Cost; t.ChargedToCustomer = m.ChargedToCustomer;
            t.LifeQty = m.LifeQty; t.Location = m.Location; t.Status = m.Status; t.MadeDate = m.MadeDate; t.Note = m.Note;
            if (t.Id == 0) Db.PackTools.Add(t);
            await Db.SaveChangesAsync();
            Success($"Đã lưu khuôn {t.Code}.");
            return RedirectToAction(nameof(Details), new { id = t.Id });
        }
        catch (BusinessException ex) { Error(ex.Message); await FillAsync(); return View(nameof(Edit), m); }
    }

    public async Task<IActionResult> Details(int id)
    {
        var t = await Db.PackTools.Include(x => x.Customer).Include(x => x.Item).FirstOrDefaultAsync(x => x.Id == id);
        if (t == null) return NotFound();
        ViewBag.Uses = await Db.PackToolUses.Where(u => u.ToolId == id).OrderByDescending(u => u.Date).ThenByDescending(u => u.Id).Take(200).ToListAsync();
        ViewBag.CanEdit = CanEdit; ViewBag.Warning = PackToolService.Warning(t);
        return View(t);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddUse(int id, DateTime? date, decimal qty, string? note)
    {
        if (!CanEdit) return Denied();
        try
        {
            var w = await _svc.LogUseAsync(id, date ?? DateTime.Today, qty, null, null, note);
            if (w != null) Error(w); else Success("Đã ghi nhận số tấm đã chạy.");
        }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(int id, PackToolStatus status)
    {
        if (!CanEdit) return Denied();
        var t = await Db.PackTools.FindAsync(id); if (t == null) return NotFound();
        t.Status = status; if (status == PackToolStatus.Active && t.MadeDate == null) t.MadeDate = DateTime.Today;
        await Db.SaveChangesAsync(); Success($"Khuôn {t.Code}: {status.GetDisplayName()}.");
        return RedirectToAction(nameof(Details), new { id });
    }
}
