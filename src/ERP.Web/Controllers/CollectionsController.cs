using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Thu nợ: khách quá hạn theo thứ tự ưu tiên, ghi nhận liên hệ và hẹn thanh toán, gửi email nhắc nợ, thống kê giữ hẹn</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales)]
public class CollectionsController : ErpControllerBase
{
    private readonly CollectionService _svc; private readonly MailService _mail;
    public CollectionsController(ErpDbContext db, CollectionService svc, MailService mail) : base(db) { _svc = svc; _mail = mail; }
    private bool CanAssign => User.InAny(AppRoles.FinanceView);

    public async Task<IActionResult> Index(int? collectorId, bool mine = false)
    {
        await _svc.EvaluateAsync();
        if (mine) collectorId = Me;
        var list = await _svc.WorklistAsync(collectorId);
        ViewBag.CollectorId = collectorId; ViewBag.CanAssign = CanAssign;
        ViewBag.Users = await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName }).ToListAsync();
        ViewBag.Every = await _svc.ContactEveryDaysAsync();
        return View(list);
    }

    public async Task<IActionResult> Customer(int id)
    {
        await _svc.EvaluateAsync();
        var p = await Db.Partners.FirstOrDefaultAsync(x => x.Id == id); if (p == null) return NotFound();
        ViewBag.MailReady = await _mail.ConfiguredAsync();
        ViewBag.Invoices = await Db.Invoices.Where(i => i.PartnerId == id && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total).OrderBy(i => i.DueDate).ToListAsync();
        ViewBag.History = await Db.DebtFollowUps.Where(f => f.PartnerId == id).OrderByDescending(f => f.Date).ThenByDescending(f => f.Id).Take(100).ToListAsync();
        return View(p);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(int partnerId, FollowUpChannel channel, FollowUpResult result, string? note, DateTime? promiseDate, decimal promiseAmount)
    {
        await _svc.AddAsync(partnerId, channel, result, note, promiseDate, promiseAmount);
        Success(result == FollowUpResult.Promised ? "Đã ghi hẹn thanh toán." : "Đã ghi lần liên hệ.");
        return RedirectToAction(nameof(Customer), new { id = partnerId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Remind(int partnerId)
    {
        await _svc.SendReminderAsync(partnerId);
        Success("Đã gửi email nhắc nợ (nếu chưa cấu hình SMTP, thư nằm trong hộp thư đi).");
        return RedirectToAction(nameof(Customer), new { id = partnerId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Assign(int partnerId, int? userId, string? back)
    {
        if (!CanAssign) return Denied();
        await _svc.AssignCollectorAsync(partnerId, userId);
        Success("Đã cập nhật người phụ trách thu nợ.");
        return RedirectToAction(back == "customer" ? nameof(Customer) : nameof(Index), back == "customer" ? new { id = partnerId } : null);
    }

    public async Task<IActionResult> Report(DateTime? from, DateTime? to)
    {
        await _svc.EvaluateAsync();
        var f = (from ?? DateTime.Today.AddMonths(-3)).Date; var t = (to ?? DateTime.Today).Date;
        ViewBag.From = f; ViewBag.To = t;
        return View(await _svc.StatsAsync(f, t));
    }
}
