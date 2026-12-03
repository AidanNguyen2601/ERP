using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Bút toán theo giao dịch: xem trước bút toán dự kiến trước khi ghi sổ và xem mọi bút toán của một chứng từ</summary>
[Authorize]
public class PostingController : ErpControllerBase
{
    private readonly PostingPreviewService _preview; private readonly JournalLookupService _lookup;
    public PostingController(ErpDbContext db, PostingPreviewService preview, JournalLookupService lookup) : base(db) { _preview = preview; _lookup = lookup; }

    /// <summary>Vai trò được xem trước bút toán theo loại chứng từ (người ghi sổ chứng từ đó và khối tài chính)</summary>
    public static bool CanPreview(System.Security.Claims.ClaimsPrincipal u, string type) => u.InAny(AppRoles.FinanceView) || type switch
    {
        "invoice" => u.InAny(AppRoles.Sales + "," + AppRoles.Purchasing),
        "sales-delivery" => u.InAny(AppRoles.Sales + "," + AppRoles.Warehouse),
        "purchase-receipt" => u.InAny(AppRoles.Purchasing + "," + AppRoles.Warehouse),
        "inventory" => u.InAny(AppRoles.Warehouse + "," + AppRoles.Production + "," + AppRoles.Purchasing),
        _ => false
    };

    [NoTransaction]
    public async Task<IActionResult> Preview(string type, int id)
    {
        if (!PostingPreviewService.Types.Contains(type) || !CanPreview(User, type)) return Forbid();
        PreviewResult res;
        try { res = await _preview.PreviewAsync(type, id); }
        catch (BusinessException ex) { res = new PreviewResult("Xem trước bút toán", new(), ex.Message, null, false); }
        return PartialView("_PreviewResult", res);
    }

    /// <summary>Xem trước bút toán cuối kỳ: khấu hao, kết chuyển, phân bổ chi phí, bút toán định kỳ, đánh giá lại tỷ giá</summary>
    [Authorize(Roles = AppRoles.FinanceView), NoTransaction]
    public async Task<IActionResult> Period(string? type, int? year, int? month, DateTime? date, string? basis, decimal? amount, bool run = false)
    {
        var prev = DateTime.Today.AddMonths(-1);
        type ??= PostingPreviewService.PeriodTypes[0].Key;
        ViewBag.Type = type; ViewBag.Year = year ?? prev.Year; ViewBag.Month = month ?? prev.Month; ViewBag.Date = date ?? DateTime.Today; ViewBag.Basis = basis ?? "material"; ViewBag.Amount = amount;
        PreviewResult? res = null;
        if (run && PostingPreviewService.PeriodTypes.Any(t => t.Key == type))
        {
            try { res = await _preview.PreviewPeriodAsync(type, (int)ViewBag.Year, (int)ViewBag.Month, (DateTime)ViewBag.Date, (string)ViewBag.Basis, amount); }
            catch (BusinessException ex) { res = new PreviewResult(PostingPreviewService.PeriodTypes.First(t => t.Key == type).Title, new(), ex.Message, null, false); }
        }
        ViewBag.Result = res;
        return View();
    }

    /// <summary>Mọi bút toán của một chứng từ (gồm chứng từ liên quan và bút toán đảo)</summary>
    [Authorize(Roles = AppRoles.FinanceView)]
    public async Task<IActionResult> Journals(string kind, int id)
    {
        if (!JournalLookupService.Kinds.Contains(kind)) return NotFound();
        var (title, groups) = await _lookup.ForDocumentAsync(kind, id);
        if (title == "") return NotFound();
        ViewBag.Title2 = title;
        return View(groups);
    }
}
