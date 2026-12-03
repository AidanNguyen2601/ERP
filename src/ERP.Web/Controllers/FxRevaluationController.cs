using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Đánh giá tỷ giá cuối kỳ: danh sách các lần đánh giá, xem trước và ghi sổ, khai báo bút toán (tài khoản lãi / lỗ, phải thu, phải trả, tiền ngoại tệ)</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class FxRevaluationController : ErpControllerBase
{
    private readonly FxService _fx; private readonly AccountingService _acc;
    public FxRevaluationController(ErpDbContext db, FxService fx, AccountingService acc) : base(db) { _fx = fx; _acc = acc; }

    public async Task<IActionResult> Index(DateTime? from, DateTime? to, DateTime? asOf)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? new DateTime(t.Year, 1, 1)).Date;
        var entries = await Db.JournalEntries.AsNoTracking().Include(j => j.Lines).Where(j => j.Source == JournalSource.Fx && j.Date >= f && j.Date <= t).OrderByDescending(j => j.Date).ThenByDescending(j => j.Id).ToListAsync();
        var gainLoss = await Db.JournalLines.AsNoTracking().Where(l => l.JournalEntry!.Source == JournalSource.Fx && l.JournalEntry.Date >= f && l.JournalEntry.Date <= t && l.JournalEntry.ReversalOfId == null && (l.Account!.Code.StartsWith("515") || l.Account.Code.StartsWith("635")))
            .Select(l => new { l.Account!.Code, l.Debit, l.Credit }).ToListAsync();
        ViewBag.From = f; ViewBag.To = t; ViewBag.AsOf = asOf ?? PeriodService.MonthEnd(DateTime.Today.AddMonths(-1).Year, DateTime.Today.AddMonths(-1).Month);
        ViewBag.Gain = gainLoss.Where(x => x.Code.StartsWith("515")).Sum(x => x.Credit - x.Debit); ViewBag.Loss = gainLoss.Where(x => x.Code.StartsWith("635")).Sum(x => x.Debit - x.Credit);
        ViewBag.Preview = asOf == null ? null : await _fx.PreviewAsync(asOf.Value.Date);
        ViewBag.CanPost = User.InAny(AppRoles.Admin + "," + AppRoles.Accountant);
        return View(entries);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant)]
    public async Task<IActionResult> Revalue(DateTime date)
    {
        var (je, n) = await _fx.RevalueAsync(date.Date);
        if (je == null) Success("Không có khoản mục nào cần đánh giá lại.");
        else Success($"Đã đánh giá lại {n} khoản mục ngoại tệ tại {date:dd/MM/yyyy} (bút toán {je.Number}); hệ thống tự lập bút toán đảo vào ngày đầu kỳ sau nếu kỳ đó còn mở.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Khai báo bút toán đánh giá lại: các tài khoản và định khoản đang áp dụng</summary>
    public async Task<IActionResult> Template()
    {
        ViewBag.Gain = await _acc.RuleAccountAsync(PostingCatalog.FxGain); ViewBag.Loss = await _acc.RuleAccountAsync(PostingCatalog.FxLoss);
        ViewBag.Receivable = await _acc.RuleAccountAsync(PostingCatalog.SiReceivable); ViewBag.Payable = await _acc.RuleAccountAsync(PostingCatalog.PiPayable);
        ViewBag.CashAccounts = await Db.CashAccounts.AsNoTracking().Include(c => c.Account).Where(c => c.IsActive && c.CurrencyCode != "VND").OrderBy(c => c.Code).ToListAsync();
        ViewBag.Rates = await Db.ExchangeRates.AsNoTracking().OrderByDescending(r => r.Date).Take(10).ToListAsync();
        ViewBag.CanEdit = User.CanAccounting();
        return View();
    }
}
