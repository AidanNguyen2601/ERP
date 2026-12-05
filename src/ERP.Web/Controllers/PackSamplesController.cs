using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Mẫu và chạy thử gửi khách duyệt trước khi sản xuất hàng loạt</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production + "," + AppRoles.Quality)]
public class PackSamplesController : ErpControllerBase
{
    private readonly PackSampleService _svc;
    public PackSamplesController(ErpDbContext db, PackSampleService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.Admin + "," + AppRoles.Sales + "," + AppRoles.Production + "," + AppRoles.Quality);

    public async Task<IActionResult> Index(string? q, SampleStatus? status, DateTime? from, DateTime? to)
    {
        var f = (from ?? DateTime.Today.AddMonths(-6)).Date; var t = (to ?? DateTime.Today).Date;
        var qry = Db.PackSamples.Include(s => s.Customer).Include(s => s.Quote).AsNoTracking().Where(s => s.Date >= f && s.Date <= t);
        if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(s => s.Number.Contains(q) || s.ProductName.Contains(q) || s.Customer!.Name.Contains(q));
        if (status != null) qry = qry.Where(s => s.Status == status);
        ViewBag.Q = q; ViewBag.Status = status; ViewBag.From = f; ViewBag.To = t; ViewBag.CanEdit = CanEdit; ViewBag.Stats = await _svc.StatsAsync(f, t);
        return View(await qry.OrderByDescending(s => s.Date).ThenByDescending(s => s.Id).Take(500).ToListAsync());
    }

    public async Task<IActionResult> Edit()
    {
        if (!CanEdit) return Denied();
        await FillAsync(); return View(new PackSample());
    }

    private async Task FillAsync()
    {
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer).OrderBy(p => p.Name).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        ViewBag.Quotes = await Db.PackQuotes.Where(x => x.Status != PackQuoteStatus.Converted && x.Status != PackQuoteStatus.Lost).OrderByDescending(x => x.Id).Take(300).Select(x => new { x.Id, x.Number, x.CustomerId, x.ProductName }).ToListAsync();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(PackSample m)
    {
        if (!CanEdit) return Denied();
        try
        {
            ModelState.Remove(nameof(PackSample.ProductName));
            if (!ModelState.IsValid) throw new BusinessException(string.Join("; ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Where(e => !string.IsNullOrEmpty(e))));
            var s = await _svc.CreateAsync(m);
            Success($"Đã tạo phiếu mẫu {s.Number}.");
            return RedirectToAction(nameof(Details), new { id = s.Id });
        }
        catch (BusinessException ex) { Error(ex.Message); await FillAsync(); return View(nameof(Edit), m); }
    }

    public async Task<IActionResult> Details(int id)
    {
        var s = await Db.PackSamples.Include(x => x.Customer).Include(x => x.Quote).FirstOrDefaultAsync(x => x.Id == id);
        if (s == null) return NotFound();
        ViewBag.CanEdit = CanEdit;
        ViewBag.Chain = await Db.PackSamples.AsNoTracking().Where(x => x.CustomerId == s.CustomerId && x.ProductName == s.ProductName && x.QuoteId == s.QuoteId).OrderBy(x => x.Revision).ToListAsync();
        return View(s);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Made(int id, DateTime? date, decimal cost) { if (!CanEdit) return Denied(); await _svc.MadeAsync(id, date ?? DateTime.Today, cost); Success("Đã ghi mẫu làm xong."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(int id, DateTime? date) { if (!CanEdit) return Denied(); await _svc.SendAsync(id, date ?? DateTime.Today); Success("Đã ghi gửi mẫu cho khách."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, DateTime? date, string? approvedBy, string? specNote, decimal fee)
    {
        if (!CanEdit) return Denied();
        var s = await _svc.ApproveAsync(id, date ?? DateTime.Today, approvedBy, specNote);
        if (fee > 0) { s.Fee = Math.Round(fee, 0); await Db.SaveChangesAsync(); }
        Success("Đã ghi khách duyệt mẫu. Báo giá liên quan có thể chuyển thành đơn bán."); return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, DateTime? date, string reason, bool remake = true)
    {
        if (!CanEdit) return Denied();
        var next = await _svc.RejectAsync(id, date ?? DateTime.Today, reason, remake);
        Success(next == null ? "Đã ghi khách không duyệt." : $"Đã ghi khách không duyệt; lập lần làm mẫu {next.Number}.");
        return RedirectToAction(nameof(Details), new { id = next?.Id ?? id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id) { if (!CanEdit) return Denied(); await _svc.CancelAsync(id); Success("Đã hủy phiếu mẫu."); return RedirectToAction(nameof(Details), new { id }); }
}
