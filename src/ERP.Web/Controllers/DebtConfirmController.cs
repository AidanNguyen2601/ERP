using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Biên bản đối chiếu công nợ phải thu cuối kỳ: lập, gửi email, ghi nhận phản hồi và xử lý chênh lệch</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales)]
public class DebtConfirmController : ErpControllerBase
{
    private readonly DebtConfirmService _svc; private readonly MailService _mail;
    public DebtConfirmController(ErpDbContext db, DebtConfirmService svc, MailService mail) : base(db) { _svc = svc; _mail = mail; }
    private bool CanEdit => User.InAny(AppRoles.Accounting);

    public async Task<IActionResult> Index(DateTime? asOf, ConfirmStatus? status)
    {
        var last = await Db.DebtConfirmations.MaxAsync(c => (DateTime?)c.AsOfDate);
        var d = (asOf ?? last ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddDays(-1)).Date;
        var q = Db.DebtConfirmations.AsNoTracking().Include(c => c.Partner).Where(c => c.AsOfDate == d);
        if (status != null) q = q.Where(c => c.Status == status);
        ViewBag.AsOf = d; ViewBag.Status = status; ViewBag.CanEdit = CanEdit; ViewBag.Summary = await _svc.SummaryAsync(d); ViewBag.MailReady = await _mail.ConfiguredAsync();
        return View(await q.OrderBy(c => c.Partner!.Name).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(DateTime asOf, int? partnerId)
    {
        if (!CanEdit) return Denied();
        var made = await _svc.CreateBatchAsync(asOf, partnerId);
        Success(made.Count == 0 ? "Không có khách hàng nào cần lập thêm biên bản (hết số dư hoặc đã có biên bản)." : $"Đã lập {made.Count} biên bản đối chiếu công nợ."); return RedirectToAction(nameof(Index), new { asOf = asOf.Date });
    }

    public async Task<IActionResult> Details(int id)
    {
        var c = await Db.DebtConfirmations.Include(x => x.Partner).FirstOrDefaultAsync(x => x.Id == id); if (c == null) return NotFound();
        ViewBag.CanEdit = CanEdit; ViewBag.Open = await Db.Invoices.Where(i => i.PartnerId == c.PartnerId && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.Date <= c.AsOfDate).OrderBy(i => i.Date).ToListAsync();
        return View(c);
    }

    public async Task<IActionResult> Print(int id)
    {
        var c = await Db.DebtConfirmations.Include(x => x.Partner).FirstOrDefaultAsync(x => x.Id == id); if (c == null) return NotFound();
        ViewBag.Open = await Db.Invoices.Where(i => i.PartnerId == c.PartnerId && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.Date <= c.AsOfDate).OrderBy(i => i.Date).ToListAsync();
        return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(int id) { if (!CanEdit) return Denied(); await _svc.SendAsync(id); Success("Đã gửi email đối chiếu công nợ (nếu chưa cấu hình SMTP, thư nằm trong hộp thư đi)."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SendAll(DateTime asOf)
    {
        if (!CanEdit) return Denied();
        int ok = 0, skip = 0;
        foreach (var c in await Db.DebtConfirmations.Include(x => x.Partner).Where(x => x.AsOfDate == asOf.Date && x.Status == ConfirmStatus.Draft).ToListAsync())
        { if (string.IsNullOrWhiteSpace(c.Partner!.Email)) { skip++; continue; } await _svc.SendAsync(c.Id); ok++; }
        Success($"Đã gửi {ok} thư đối chiếu" + (skip > 0 ? $"; {skip} khách chưa có email (in biên bản gửi trực tiếp)." : ".")); return RedirectToAction(nameof(Index), new { asOf = asOf.Date });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Respond(int id, bool agree, decimal? customerBalance, string? note, string? by)
    {
        if (!CanEdit) return Denied();
        await _svc.RespondAsync(id, agree, customerBalance, note, by, "Nhân viên ghi nhận (" + User.GetFullName() + ")"); Success("Đã ghi nhận phản hồi của khách hàng."); return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Resolve(int id, string? note) { if (!CanEdit) return Denied(); await _svc.ResolveAsync(id, note); Success("Đã ghi nhận xử lý chênh lệch."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id) { if (!CanEdit) return Denied(); await _svc.CancelAsync(id); Success("Đã hủy biên bản."); return RedirectToAction(nameof(Index)); }
}

/// <summary>Trang khách hàng mở từ liên kết trong email để xác nhận số dư công nợ hoặc báo chênh lệch (không cần đăng nhập)</summary>
[AllowAnonymous]
public class DebtConfirmPublicController : Controller
{
    private readonly DebtConfirmService _svc;
    public DebtConfirmPublicController(DebtConfirmService svc) => _svc = svc;

    [HttpGet("DebtConfirmPublic/Respond/{token}")]
    public async Task<IActionResult> Respond(string token) { var c = await _svc.ByTokenAsync(token); return c == null ? NotFound() : View(c); }

    [HttpPost("DebtConfirmPublic/Respond/{token}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(string token, bool agree, decimal? customerBalance, string? note, string? by)
    {
        try { await _svc.RespondByTokenAsync(token, agree, customerBalance, note, by); }
        catch (BusinessException ex) { TempData["Error"] = ex.Message; }
        return RedirectToAction(nameof(Respond), new { token });
    }
}
