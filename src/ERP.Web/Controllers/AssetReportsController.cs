using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>Kế toán tài sản cố định: danh sách giao dịch, bảng tính khấu hao / phân bổ CCDC, sổ và thẻ tài sản, các báo cáo tăng giảm, tổng hợp, đề nghị thanh lý</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class AssetReportsController : ErpControllerBase
{
    private readonly AssetReportService _svc;
    public AssetReportsController(ErpDbContext db, AssetReportService svc) : base(db) => _svc = svc;

    private string Company => HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.CompanyName;

    private IActionResult Show(ReportTable t, bool export)
    {
        if (!export) return View("Table", t);
        var sub = new List<string> { Company }; sub.AddRange(t.Sub);
        var bytes = ReportExport.Xlsx(t.ExportName, t.Title, sub, t.Cols.Select(c => new ReportExport.Col(c.Header, c.Kind)).ToList(), t.Rows, t.Totals);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{t.ExportName}_{DateTime.Now:yyyyMMdd}.xlsx");
    }

    private static AssetQuery Q(DateTime? from, DateTime? to, int? year, int? month, DateTime? at, int? categoryId, string? department, string? type, string? groupBy) =>
        AssetQuery.Create(from, to, year, month, at, categoryId, department, type, groupBy);

    public async Task<IActionResult> Transactions(DateTime? from, DateTime? to, string? type, bool export = false) => Show(await _svc.TransactionsAsync(Q(from ?? DateTime.Today.AddMonths(-3), to, null, null, null, null, null, type, null)), export);
    public async Task<IActionResult> Depreciation(int? year, int? month, int? categoryId, string? department, bool export = false) => Show(await _svc.DepreciationAsync(Q(null, null, year, month, null, categoryId, department, null, null)), export);
    public async Task<IActionResult> DepreciationByGroup(int? year, int? month, int? categoryId, string? department, string? groupBy, bool export = false) => Show(await _svc.DepreciationByGroupAsync(Q(null, null, year, month, null, categoryId, department, null, groupBy)), export);
    public async Task<IActionResult> Ledger(DateTime? from, DateTime? to, int? categoryId, string? department, bool export = false) => Show(await _svc.LedgerAsync(Q(from, to, null, null, null, categoryId, department, null, null)), export);
    public async Task<IActionResult> Info(DateTime? at, int? categoryId, string? department, bool export = false) => Show(await _svc.InfoAsync(Q(null, null, null, null, at, categoryId, department, null, null)), export);
    public async Task<IActionResult> Movement(DateTime? from, DateTime? to, int? categoryId, string? department, bool export = false) => Show(await _svc.MovementAsync(Q(from, to, null, null, null, categoryId, department, null, null)), export);
    public async Task<IActionResult> Overview(DateTime? from, DateTime? to, string? department, bool export = false) => Show(await _svc.OverviewAsync(Q(from, to, null, null, null, null, department, null, null)), export);
    public async Task<IActionResult> Disposals(DateTime? from, DateTime? to, string? department, bool export = false)
    {
        var q = Q(from ?? DateTime.Today.AddYears(-1), to, null, null, null, null, department, null, null);
        ViewBag.CanEdit = User.CanAccounting();
        return Show(await _svc.DisposalsAsync(q), export);
    }
    public async Task<IActionResult> ToolCalc(int? year, int? month, string? department, bool export = false) => Show(await _svc.ToolCalcAsync(Q(null, null, year, month, null, null, department, null, null)), export);
    public async Task<IActionResult> ToolDetail(int? year, string? department, bool export = false) => Show(await _svc.ToolDetailAsync(Q(null, null, year, null, null, null, department, null, null)), export);

    // ------------------------------------------------------------------ Thẻ tài sản
    public async Task<IActionResult> Card(int? id)
    {
        if (id == null)
        {
            ViewBag.Assets = await Db.FixedAssets.Include(a => a.Category).AsNoTracking().OrderBy(a => a.Code).ToListAsync();
            return View("CardPicker");
        }
        var a = await Db.FixedAssets.Include(x => x.Category).ThenInclude(c => c!.AssetAccount).Include(x => x.Category).ThenInclude(c => c!.DepreciationAccount).Include(x => x.Category).ThenInclude(c => c!.ExpenseAccount).FirstOrDefaultAsync(x => x.Id == id);
        if (a == null) return NotFound();
        ViewBag.History = await Db.DepreciationLines.Include(l => l.DepreciationRun).Where(l => l.FixedAssetId == id).OrderBy(l => l.DepreciationRun!.Year).ThenBy(l => l.DepreciationRun!.Month).ToListAsync();
        ViewBag.Transfers = await Db.AssetTransfers.Where(t => t.FixedAssetId == id).OrderBy(t => t.Date).ToListAsync();
        ViewBag.Counts = await Db.AssetCountLines.Include(l => l.AssetCount).Where(l => l.FixedAssetId == id && l.AssetCount!.Status == AssetCountStatus.Completed).OrderBy(l => l.AssetCount!.Date).ToListAsync();
        ViewBag.Company = Company;
        return View(a);
    }

    // ------------------------------------------------------------------ Đề nghị thanh lý
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Propose(int id, string reason, string? returnUrl)
    {
        var a = await Db.FixedAssets.FindAsync(id); if (a == null) return NotFound();
        if (a.Status == AssetStatus.Disposed) { Error("Tài sản đã thanh lý."); return RedirectBack(returnUrl, id); }
        if (string.IsNullOrWhiteSpace(reason)) { Error("Nhập lý do đề nghị thanh lý."); return RedirectBack(returnUrl, id); }
        a.DisposalProposed = true; a.DisposalProposalDate = DateTime.Today; a.DisposalProposalReason = reason.Trim();
        await Db.SaveChangesAsync(); Success($"Đã đề nghị thanh lý {a.Code}.");
        return RedirectBack(returnUrl, id);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Withdraw(int id, string? returnUrl)
    {
        var a = await Db.FixedAssets.FindAsync(id); if (a == null) return NotFound();
        a.DisposalProposed = false; a.DisposalProposalDate = null; a.DisposalProposalReason = null;
        await Db.SaveChangesAsync(); Success($"Đã rút đề nghị thanh lý {a.Code}.");
        return RedirectBack(returnUrl, id);
    }

    private IActionResult RedirectBack(string? returnUrl, int id) => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? Redirect(returnUrl) : RedirectToAction("Details", "Assets", new { id });
}
