using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Chiết khấu doanh số cuối kỳ cho khách hàng / đại lý: chương trình theo bậc, trích trước, chi trả bằng hóa đơn điều chỉnh giảm</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales)]
public class RebatesController : ErpControllerBase
{
    private readonly RebateService _svc;
    public RebatesController(ErpDbContext db, RebateService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.Accounting);

    public async Task<IActionResult> Index(RebateStatus? status)
    {
        ViewBag.CanEdit = CanEdit; ViewBag.Status = status;
        ViewBag.Programs = await Db.RebatePrograms.AsNoTracking().Include(p => p.Partner).Include(p => p.Tiers).OrderByDescending(p => p.IsActive).ThenBy(p => p.Name).ToListAsync();
        var q = Db.RebateAccruals.AsNoTracking().Include(a => a.Partner).Include(a => a.Program).AsQueryable();
        if (status != null) q = q.Where(a => a.Status == status);
        return View(await q.OrderByDescending(a => a.FromDate).ThenBy(a => a.Partner!.Name).Take(300).ToListAsync());
    }

    public async Task<IActionResult> Program(int? id)
    {
        if (!CanEdit) return Denied();
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Name).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        if (id == null) return View(new RebateProgram());
        var m = await Db.RebatePrograms.Include(p => p.Tiers).FirstOrDefaultAsync(p => p.Id == id); return m == null ? NotFound() : View(m);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveProgram(RebateProgram m, decimal[] from, decimal[] rate)
    {
        if (!CanEdit) return Denied();
        var tiers = new List<(decimal, decimal)>();
        for (var i = 0; i < from.Length && i < rate.Length; i++) if (rate[i] > 0) tiers.Add((from[i], rate[i]));
        var p = await _svc.SaveProgramAsync(m, tiers); Success("Đã lưu chương trình chiết khấu."); return RedirectToAction(nameof(Preview), new { id = p.Id });
    }

    public async Task<IActionResult> Preview(int id, DateTime? day)
    {
        var p = await Db.RebatePrograms.Include(x => x.Tiers).Include(x => x.Partner).FirstOrDefaultAsync(x => x.Id == id); if (p == null) return NotFound();
        var d = day ?? DateTime.Today.AddMonths(p.Period == RebatePeriod.Quarter ? -3 : -12);
        if (day == null && DateTime.Today > RebateService.PeriodOf(p.Period, DateTime.Today).To) d = DateTime.Today;
        var (label, from, to, rows) = await _svc.PreviewAsync(id, d);
        ViewBag.Program = p; ViewBag.Label = label; ViewBag.From = from; ViewBag.To = to; ViewBag.Day = d; ViewBag.CanEdit = CanEdit;
        return View(rows);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Accrue(int id, DateTime day)
    {
        if (!CanEdit) return Denied();
        var made = await _svc.AccrueAsync(id, day);
        Success(made.Count == 0 ? "Không có khoản chiết khấu mới để trích trước." : $"Đã trích trước {made.Count} khoản, tổng {made.Sum(x => x.Amount).ToMoney()}."); return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Settle(int id, DateTime? date)
    {
        if (!CanEdit) return Denied();
        var a = await _svc.SettleAsync(id, date ?? DateTime.Today); Success($"Đã chi trả {a.Number}: hóa đơn điều chỉnh giảm {a.CreditNotes}."); return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id) { if (!CanEdit) return Denied(); await _svc.CancelAsync(id); Success("Đã hủy khoản trích trước."); return RedirectToAction(nameof(Index)); }
}
