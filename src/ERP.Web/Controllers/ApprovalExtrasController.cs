using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Ủy quyền duyệt khi vắng mặt, thời hạn xử lý (SLA) và leo thang yêu cầu duyệt quá hạn</summary>
[Authorize]
public class ApprovalExtrasController : ErpControllerBase
{
    private readonly WorkflowService _wf; private readonly SettingsService _set;
    public ApprovalExtrasController(ErpDbContext db, WorkflowService wf, SettingsService set) : base(db) { _wf = wf; _set = set; }
    private bool IsAdm => User.InAny(AppRoles.Admin);

    public async Task<IActionResult> Index()
    {
        var me = User.GetUserId();
        ViewBag.Delegations = await Db.ApprovalDelegations.Include(d => d.FromUser).Include(d => d.ToUser).Where(d => IsAdm || d.FromUserId == me || d.ToUserId == me).OrderByDescending(d => d.ToDate).Take(100).ToListAsync();
        ViewBag.Users = await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).ToListAsync();
        ViewBag.Me = me; ViewBag.IsAdmin = IsAdm;
        ViewBag.Sla = (int)await _set.DecAsync(WorkflowService.SlaHoursKey, 0); ViewBag.Role = await _set.GetAsync(WorkflowService.EscalateRoleKey);
        var sla = (int)await _set.DecAsync(WorkflowService.SlaHoursKey, 0);
        ViewBag.Overdue = sla <= 0 ? new List<ApprovalRequest>() : (await Db.ApprovalRequests.Where(r => r.Status == ApprovalStatus.Pending).OrderBy(r => r.RequestedAt).ToListAsync()).Where(r => (DateTime.Now - r.RequestedAt).TotalHours >= sla).ToList();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDelegation(int toUserId, DateTime fromDate, DateTime toDate, string? note, int? fromUserId)
    {
        var from = IsAdm && fromUserId != null ? fromUserId.Value : User.GetUserId();
        if (toUserId == from) { Error("Không thể ủy quyền cho chính mình."); return RedirectToAction(nameof(Index)); }
        if (toDate.Date < fromDate.Date) { Error("Ngày kết thúc không trước ngày bắt đầu."); return RedirectToAction(nameof(Index)); }
        if (!await Db.Users.AnyAsync(u => u.Id == toUserId && u.IsActive)) { Error("Chọn người được ủy quyền."); return RedirectToAction(nameof(Index)); }
        Db.ApprovalDelegations.Add(new ApprovalDelegation { FromUserId = from, ToUserId = toUserId, FromDate = fromDate.Date, ToDate = toDate.Date, Note = note });
        await Db.SaveChangesAsync(); Success("Đã lưu ủy quyền duyệt.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteDelegation(int id)
    {
        var d = await Db.ApprovalDelegations.FindAsync(id); if (d == null) return NotFound();
        if (!IsAdm && d.FromUserId != User.GetUserId()) return Denied();
        Db.ApprovalDelegations.Remove(d); await Db.SaveChangesAsync(); Success("Đã hủy ủy quyền.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> SaveSla(int hours, string? role)
    {
        if (hours is < 0 or > 720) { Error("Số giờ từ 0 đến 720 (0 = tắt)."); return RedirectToAction(nameof(Index)); }
        if (!string.IsNullOrEmpty(role) && !AppRoles.All.Contains(role)) { Error("Vai trò không hợp lệ."); return RedirectToAction(nameof(Index)); }
        await _set.SetAsync(WorkflowService.SlaHoursKey, hours.ToString()); await _set.SetAsync(WorkflowService.EscalateRoleKey, role ?? "");
        Success(hours == 0 ? "Đã tắt nhắc hạn duyệt." : $"Đã lưu: nhắc sau {hours} giờ" + (string.IsNullOrEmpty(role) ? "." : $", leo thang tới {AppRoles.DisplayName(role)}."));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> RunSla()
    {
        var (r, e) = await _wf.RunSlaAsync(); Success($"Đã nhắc {r} yêu cầu, leo thang {e} yêu cầu.");
        return RedirectToAction(nameof(Index));
    }
}
