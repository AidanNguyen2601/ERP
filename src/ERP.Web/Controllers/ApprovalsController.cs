using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Hộp duyệt chứng từ và cấu hình quy tắc phê duyệt</summary>
public class ApprovalsController : ErpControllerBase
{
    private readonly WorkflowService _wf;
    public ApprovalsController(ErpDbContext db, WorkflowService wf) : base(db) => _wf = wf;

    public static string? DocUrl(IUrlHelper url, ApprovalDocType t, int id) => t switch
    {
        ApprovalDocType.PurchaseOrder => url.Action("Details", "PurchaseOrders", new { id }),
        ApprovalDocType.SalesOrder => url.Action("Details", "SalesOrders", new { id }),
        ApprovalDocType.JournalEntry => url.Action("Details", "Journals", new { id }),
        ApprovalDocType.Payroll => url.Action("Details", "Payroll", new { id }),
        ApprovalDocType.PurchaseRequisition => url.Action("Details", "Requisitions", new { id }),
        ApprovalDocType.ProductionOrder => url.Action("Details", "Production", new { id }),
        ApprovalDocType.MaintenanceOrder => url.Action("Details", "MaintenanceOrders", new { id }),
        ApprovalDocType.MaintenancePlan => url.Action("Index", "MaintenancePlans"),
        ApprovalDocType.CashPayment => url.Action("Details", "Cash", new { id }),
        ApprovalDocType.PurchaseInvoiceVariance => url.Action("Details", "Invoices", new { id }),
        _ => null
    };

    public async Task<IActionResult> Index()
    {
        ViewBag.Inbox = await _wf.InboxAsync(User);
        var me = Me;
        ViewBag.Mine = await Db.ApprovalRequests.Include(r => r.Steps).Where(r => r.RequestedById == me).OrderByDescending(r => r.Id).Take(30).ToListAsync();
        ViewBag.Recent = await Db.ApprovalRequests.Include(r => r.Steps).Include(r => r.RequestedBy).Where(r => r.Status != ApprovalStatus.Pending).OrderByDescending(r => r.CompletedAt).Take(30).ToListAsync();
        ViewBag.AllPending = User.InAny(AppRoles.Approvers + "," + AppRoles.Accountant)
            ? await Db.ApprovalRequests.Include(r => r.Steps).Include(r => r.RequestedBy).Where(r => r.Status == ApprovalStatus.Pending).OrderBy(r => r.RequestedAt).ToListAsync()
            : new List<ApprovalRequest>();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Act(int id, bool approve, string? comment, string? returnUrl)
    {
        var msg = await HttpContext.RequestServices.GetRequiredService<ApprovalActionService>().ActAsync(id, approve, comment, User);
        if (msg == null) return NotFound();
        Success(msg);
        return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? Redirect(returnUrl) : RedirectToAction(nameof(Index));
    }

    // ------------------------------------------------------------------ Cấu hình quy tắc
    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director)]
    public async Task<IActionResult> Rules()
    {
        ViewBag.Users = new SelectList(await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => new { u.Id, Name = u.FullName + " (" + u.Username + ")" }).ToListAsync(), "Id", "Name");
        ViewBag.Branches = new SelectList(await Db.Branches.OrderBy(b => b.Code).Select(b => new { b.Id, Name = b.Code + " – " + b.Name }).ToListAsync(), "Id", "Name");
        return View(await Db.ApprovalRules.Include(r => r.ApproverUser).Include(r => r.Branch).OrderBy(r => r.DocType).ThenBy(r => r.Level).ThenBy(r => r.MinAmount).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director)]
    public async Task<IActionResult> SaveRule(ApprovalRule model)
    {
        if (string.IsNullOrWhiteSpace(model.ApproverRole) && model.ApproverUserId == null) { Error("Chọn vai trò hoặc người duyệt."); return RedirectToAction(nameof(Rules)); }
        if (model.ApproverUserId != null) model.ApproverRole = null;
        var r = model.Id == 0 ? new ApprovalRule() : await Db.ApprovalRules.FindAsync(model.Id);
        if (r == null) return NotFound();
        r.DocType = model.DocType; r.Name = (model.Name ?? "").Trim(); r.Level = Math.Clamp(model.Level, 1, 9); r.MinAmount = Math.Max(0, model.MinAmount);
        r.BranchId = model.BranchId; r.ApproverRole = model.ApproverRole; r.ApproverUserId = model.ApproverUserId; r.IsActive = model.IsActive;
        if (r.Id == 0) Db.ApprovalRules.Add(r);
        await Db.SaveChangesAsync();
        Success($"Đã lưu quy tắc \"{r.Name}\". Áp dụng cho chứng từ gửi duyệt từ bây giờ.");
        return RedirectToAction(nameof(Rules));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director)]
    public async Task<IActionResult> DeleteRule(int id)
    {
        var r = await Db.ApprovalRules.FindAsync(id);
        if (r != null) { Db.ApprovalRules.Remove(r); await Db.SaveChangesAsync(); Success($"Đã xóa quy tắc \"{r.Name}\"."); }
        return RedirectToAction(nameof(Rules));
    }
}
