using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Xây dựng: tiến độ và lãi lỗ công trình, dự toán BoQ, nghiệm thu theo đợt, thầu phụ, chi phí công trình</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Purchasing + "," + AppRoles.Construction)]
public class ConstructionController : ErpControllerBase
{
    private readonly ConstructionService _svc;
    public ConstructionController(ErpDbContext db, ConstructionService svc) : base(db) { _svc = svc; }
    private bool CanManage => User.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Construction);

    private async Task ProjectsAsync(int? selected)
    {
        ViewBag.Projects = await Db.ServiceProjects.AsNoTracking().OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        ViewBag.ProjectId = selected; ViewBag.CanManage = CanManage;
        ViewBag.Project = selected == null ? null : await Db.ServiceProjects.AsNoTracking().Include(p => p.Customer).FirstOrDefaultAsync(p => p.Id == selected);
    }

    public async Task<IActionResult> Index()
    {
        await ProjectsAsync(null);
        return View(await _svc.ProgressAsync());
    }

    // ------------------------------------------------------------------ BoQ
    public async Task<IActionResult> Boq(int? projectId, int? id)
    {
        await ProjectsAsync(projectId);
        ViewBag.Edit = id == null ? new BoqItem { ProjectId = projectId ?? 0 } : await Db.BoqItems.FindAsync(id) ?? new BoqItem { ProjectId = projectId ?? 0 };
        return View(projectId == null ? new List<BoqProgress>() : await _svc.BoqProgressAsync(projectId.Value));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveBoq(BoqItem m)
    {
        if (!CanManage) return Denied();
        if (!ModelState.IsValid) { Error(ModelState.Values.SelectMany(v => v.Errors).First().ErrorMessage); return RedirectToAction(nameof(Boq), new { projectId = m.ProjectId }); }
        await _svc.SaveBoqAsync(m); Success($"Đã lưu hạng mục {m.Code}."); return RedirectToAction(nameof(Boq), new { projectId = m.ProjectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteBoq(int id, int projectId)
    {
        if (!CanManage) return Denied();
        await _svc.DeleteBoqAsync(id); Success("Đã xóa hạng mục."); return RedirectToAction(nameof(Boq), new { projectId });
    }

    // ------------------------------------------------------------------ nghiệm thu
    public async Task<IActionResult> Acceptances(int? projectId)
    {
        await ProjectsAsync(projectId);
        ViewBag.Held = 0m; ViewBag.Releases = new List<RetentionRelease>();
        if (projectId != null) { ViewBag.Held = await _svc.RetentionHeldAsync(projectId.Value); ViewBag.Releases = await Db.RetentionReleases.AsNoTracking().Where(r => r.ProjectId == projectId).OrderByDescending(r => r.Date).ToListAsync(); }
        var q = Db.SiteAcceptances.AsNoTracking().Include(a => a.Project).Include(a => a.Lines).AsQueryable();
        if (projectId != null) q = q.Where(a => a.ProjectId == projectId);
        return View(await q.OrderByDescending(a => a.Id).Take(200).ToListAsync());
    }

    public async Task<IActionResult> EditAcceptance(int projectId)
    {
        await ProjectsAsync(projectId);
        if (ViewBag.Project == null) return NotFound();
        return View(await _svc.BoqProgressAsync(projectId));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAcceptance(int projectId, DateTime date, decimal retentionPct, string? note, int[] boqId, decimal[] qty)
    {
        if (!CanManage) return Denied();
        var map = new Dictionary<int, decimal>(); for (var i = 0; i < boqId.Length && i < qty.Length; i++) if (qty[i] != 0) map[boqId[i]] = qty[i];
        var a = await _svc.CreateAcceptanceAsync(projectId, date, retentionPct, map, note);
        Success($"Đã lập biên bản nghiệm thu {a.Number} đợt {a.PeriodNo}: giá trị {a.Value:N0}, giữ lại {a.Retention:N0}."); return RedirectToAction(nameof(Acceptances), new { projectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveAcceptance(int id, int projectId) { if (!CanManage) return Denied(); await _svc.ApproveAsync(id); Success("Đã duyệt biên bản nghiệm thu."); return RedirectToAction(nameof(Acceptances), new { projectId }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelAcceptance(int id, int projectId) { if (!CanManage) return Denied(); await _svc.CancelAsync(id); Success("Đã hủy biên bản; khối lượng được trả lại để nghiệm thu đợt khác."); return RedirectToAction(nameof(Acceptances), new { projectId }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> InvoiceAcceptance(int id, int projectId)
    {
        if (!CanManage) return Denied();
        var inv = await _svc.InvoiceAsync(id, DateTime.Today); Success($"Đã lập hóa đơn nháp {inv.Number} cho đợt nghiệm thu."); return RedirectToAction(nameof(Acceptances), new { projectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ReleaseRetention(int projectId, DateTime date, decimal amount, string? note)
    {
        if (!CanManage) return Denied();
        await _svc.ReleaseRetentionAsync(projectId, date, amount, note); Success("Đã ghi nhận hoàn trả tiền giữ lại bảo hành."); return RedirectToAction(nameof(Acceptances), new { projectId });
    }

    // ------------------------------------------------------------------ thầu phụ
    public async Task<IActionResult> Subcontracts(int? projectId, int? id)
    {
        await ProjectsAsync(projectId);
        ViewBag.Vendors = await Db.Partners.AsNoTracking().Where(p => p.IsVendor && p.IsActive).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        ViewBag.Edit = id == null ? new Subcontract { ProjectId = projectId ?? 0, RetentionPct = 5 } : await Db.Subcontracts.FindAsync(id) ?? new Subcontract { ProjectId = projectId ?? 0, RetentionPct = 5 };
        var q = Db.Subcontracts.AsNoTracking().Include(s => s.Project).Include(s => s.Vendor).Include(s => s.Payments).AsQueryable();
        if (projectId != null) q = q.Where(s => s.ProjectId == projectId);
        return View(await q.OrderByDescending(s => s.Id).Take(200).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSubcontract(Subcontract m)
    {
        if (!CanManage) return Denied();
        await _svc.SaveSubcontractAsync(m); Success("Đã lưu hợp đồng thầu phụ."); return RedirectToAction(nameof(Subcontracts), new { projectId = m.ProjectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddSubPayment(int id, int projectId, DateTime date, string? description, decimal certified)
    {
        if (!CanManage) return Denied();
        await _svc.AddSubPaymentAsync(id, date, description ?? "", certified); Success("Đã ghi nhận khối lượng thầu phụ được xác nhận."); return RedirectToAction(nameof(Subcontracts), new { projectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PaySub(int paymentId, int projectId, DateTime date, decimal amount)
    {
        if (!CanManage) return Denied();
        await _svc.PaySubAsync(paymentId, date, amount); Success("Đã ghi nhận thanh toán cho thầu phụ."); return RedirectToAction(nameof(Subcontracts), new { projectId });
    }

    // ------------------------------------------------------------------ chi phí công trình
    public async Task<IActionResult> Costs(int? projectId)
    {
        await ProjectsAsync(projectId);
        ViewBag.Boq = projectId == null ? new List<BoqItem>() : await Db.BoqItems.AsNoTracking().Where(b => b.ProjectId == projectId).OrderBy(b => b.Code).ToListAsync();
        var q = Db.SiteCosts.AsNoTracking().Include(c => c.Project).Include(c => c.BoqItem).AsQueryable();
        if (projectId != null) q = q.Where(c => c.ProjectId == projectId);
        return View(await q.OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCost(SiteCost m)
    {
        await _svc.AddCostAsync(m); Success("Đã ghi chi phí công trình."); return RedirectToAction(nameof(Costs), new { projectId = m.ProjectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCost(int id, int projectId)
    {
        if (!CanManage) return Denied();
        await _svc.DeleteCostAsync(id); Success("Đã xóa chi phí."); return RedirectToAction(nameof(Costs), new { projectId });
    }
}
