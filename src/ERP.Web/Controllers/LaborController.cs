using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>MES – nhân công: phân công theo chuyền và ca, kỹ năng và chứng chỉ, thời gian làm việc theo lệnh việc, lương sản phẩm</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Quality + "," + AppRoles.Maintenance)]
public class LaborController : ErpControllerBase
{
    private readonly RosterService _roster; private readonly SkillService _skills; private readonly LaborService _labor;
    public LaborController(ErpDbContext db, RosterService roster, SkillService skills, LaborService labor) : base(db) { _roster = roster; _skills = skills; _labor = labor; }
    private bool CanEdit => User.InAny(AppRoles.ProductionTeam);

    private async Task<SelectList> CentersAsync() => new(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, N = w.Code + " – " + w.Name }).ToListAsync(), "Id", "N");
    private async Task<SelectList> EmployeesAsync() => new(await Db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Select(e => new { e.Id, N = e.Code + " – " + e.FullName }).ToListAsync(), "Id", "N");

    // ------------------------------------------------------------------ phân công theo chuyền, ca
    public async Task<IActionResult> Roster(DateTime? from)
    {
        var start = (from ?? DateTime.Today).Date;
        ViewBag.CanEdit = CanEdit; ViewBag.Start = start;
        ViewBag.Shifts = (await Db.Shifts.Where(s => s.IsActive).OrderBy(s => s.StartMinute).Select(s => s.Name).ToListAsync()) is { Count: > 0 } l ? l.Select(n => n.Length > 20 ? n[..20] : n).ToList() : DispatchService.DefaultShifts.Select(s => s.Name).ToList();
        ViewBag.Centers = await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).ToListAsync();
        if (await HttpContext.RequestServices.GetRequiredService<WorkshopScope>().AllowedCentersAsync() is { } al) ViewBag.Centers = ((List<WorkCenter>)ViewBag.Centers).Where(w => al.Contains(w.Id)).ToList();
        ViewBag.CenterList = await CentersAsync(); ViewBag.Employees = await EmployeesAsync();
        ViewBag.Standard = await _roster.StandardCrewAsync();
        var end = start.AddDays(7);
        return View(await Db.ShiftAssignments.Include(a => a.Employee).Where(a => a.Date >= start && a.Date < end).OrderBy(a => a.Employee!.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Assign(int employeeId, int workCenterId, DateTime date, string shift, string? operationName, string? note, bool overrideSkill)
    {
        await _roster.AssignAsync(employeeId, workCenterId, date, shift, operationName, note, overrideSkill);
        Success("Đã phân công.");
        return RedirectToAction(nameof(Roster), new { from = date.Date });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> RemoveAssignment(int id, DateTime from)
    {
        await _roster.RemoveAsync(id);
        return RedirectToAction(nameof(Roster), new { from });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> CopyDay(DateTime fromDay, DateTime toDay)
    {
        var (n, skipped) = await _roster.CopyDayAsync(fromDay, toDay);
        Success($"Đã sao chép {n} phân công." + (skipped.Count > 0 ? $" Bỏ qua {skipped.Count}: {string.Join(" | ", skipped.Take(3))}" : ""));
        return RedirectToAction(nameof(Roster), new { from = toDay.Date });
    }

    // ------------------------------------------------------------------ kỹ năng & chứng chỉ
    public async Task<IActionResult> Skills()
    {
        ViewBag.CanEdit = CanEdit; ViewBag.Employees = await EmployeesAsync(); ViewBag.Centers = await CentersAsync();
        ViewBag.Skills = await Db.Skills.OrderBy(s => s.Code).ToListAsync();
        ViewBag.Reqs = await Db.SkillRequirements.Include(r => r.Skill).Include(r => r.WorkCenter).OrderBy(r => r.Skill!.Code).ToListAsync();
        ViewBag.Emps = await Db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).ToListAsync();
        ViewBag.SkillList = new SelectList(await Db.Skills.Where(s => s.IsActive).OrderBy(s => s.Code).Select(s => new { s.Id, N = s.Code + " – " + s.Name }).ToListAsync(), "Id", "N");
        return View(await Db.EmployeeSkills.Include(e => e.Employee).Include(e => e.Skill).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveSkill(string code, string name)
    {
        code = (code ?? "").Trim().ToUpperInvariant(); name = (name ?? "").Trim();
        if (code.Length == 0 || name.Length == 0) throw new BusinessException("Nhập mã và tên kỹ năng.");
        if (await Db.Skills.AnyAsync(s => s.Code == code)) throw new BusinessException("Mã kỹ năng đã tồn tại.");
        Db.Skills.Add(new Skill { Code = code, Name = name }); await Db.SaveChangesAsync();
        Success("Đã lưu kỹ năng.");
        return RedirectToAction(nameof(Skills));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveEmployeeSkill(int employeeId, int skillId, int level, string? certNo, DateTime? issuedDate, DateTime? expiryDate, string? note)
    {
        await _skills.SaveEmployeeSkillAsync(employeeId, skillId, level, certNo, issuedDate, expiryDate, note);
        Success("Đã lưu kỹ năng của nhân viên.");
        return RedirectToAction(nameof(Skills));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> DeleteEmployeeSkill(int id) { await Db.EmployeeSkills.Where(x => x.Id == id).ExecuteDeleteAsync(); return RedirectToAction(nameof(Skills)); }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveRequirement(int skillId, int? workCenterId, string? operationName, int minLevel)
    {
        if (workCenterId == null && string.IsNullOrWhiteSpace(operationName)) throw new BusinessException("Chọn chuyền / máy hoặc nhập tên công đoạn áp dụng.");
        if (minLevel < 1 || minLevel > 5) throw new BusinessException("Cấp tối thiểu từ 1 đến 5.");
        Db.SkillRequirements.Add(new SkillRequirement { SkillId = skillId, WorkCenterId = workCenterId, OperationName = string.IsNullOrWhiteSpace(operationName) ? null : operationName.Trim(), MinLevel = minLevel });
        await Db.SaveChangesAsync();
        Success("Đã lưu điều kiện tay nghề.");
        return RedirectToAction(nameof(Skills));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> DeleteRequirement(int id) { await Db.SkillRequirements.Where(x => x.Id == id).ExecuteDeleteAsync(); return RedirectToAction(nameof(Skills)); }

    // ------------------------------------------------------------------ thời gian làm việc & năng suất
    public async Task<IActionResult> Times(DateTime? from, DateTime? to, int? workCenterId)
    {
        var f = from ?? DateTime.Today.AddDays(-7); var t = to ?? DateTime.Today;
        ViewBag.From = f; ViewBag.To = t; ViewBag.WorkCenterId = workCenterId; ViewBag.Centers = await CentersAsync();
        ViewBag.Productivity = await _labor.ProductivityAsync(f, t, workCenterId);
        var end = t.Date.AddDays(1);
        var q = Db.WorkTimeEntries.Include(w => w.Employee).Include(w => w.WorkJob).Include(w => w.WorkCenter).Where(w => w.StartAt >= f.Date && w.StartAt < end);
        if (workCenterId != null) q = q.Where(w => w.WorkCenterId == workCenterId);
        return View(await q.OrderByDescending(w => w.StartAt).Take(300).ToListAsync());
    }

    // ------------------------------------------------------------------ lương sản phẩm
    public async Task<IActionResult> PieceRates(int? year, int? month)
    {
        ViewBag.CanEdit = CanEdit;
        ViewBag.Year = year ?? DateTime.Today.Year; ViewBag.Month = month ?? DateTime.Today.Month;
        ViewBag.Items = new SelectList(await Db.Items.Where(i => i.IsActive && i.Type == ItemType.FinishedGood).OrderBy(i => i.Code).Select(i => new { i.Id, N = i.Code + " – " + i.Name }).ToListAsync(), "Id", "N");
        ViewBag.Ops = await Db.ProductionOperations.Select(o => o.Name).Distinct().OrderBy(x => x).ToListAsync();
        var from = new DateTime((int)ViewBag.Year, (int)ViewBag.Month, 1);
        ViewBag.Entries = await Db.PieceRateEntries.Include(p => p.Employee).Where(p => p.WorkTimeEntryId != null && p.Date >= from && p.Date < from.AddMonths(1)).OrderBy(p => p.Employee!.Code).ThenBy(p => p.Date).ToListAsync();
        ViewBag.Pending = await Db.WorkTimeEntries.CountAsync(w => w.StartAt >= from && w.StartAt < from.AddMonths(1) && w.EndAt != null && w.GoodQty > 0 && !Db.PieceRateEntries.Any(p => p.WorkTimeEntryId == w.Id));
        return View(await Db.PieceRateRules.Include(r => r.Item).OrderByDescending(r => r.IsActive).ThenBy(r => r.Item!.Code).ThenBy(r => r.OperationName).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveRate(int? itemId, string? operationName, decimal rate, DateTime? effectiveFrom, string? note)
    {
        if (rate <= 0) throw new BusinessException("Đơn giá phải lớn hơn 0.");
        if (itemId == null && string.IsNullOrWhiteSpace(operationName)) throw new BusinessException("Chọn sản phẩm hoặc nhập công đoạn áp dụng.");
        Db.PieceRateRules.Add(new PieceRateRule { ItemId = itemId, OperationName = string.IsNullOrWhiteSpace(operationName) ? null : operationName.Trim(), Rate = rate, EffectiveFrom = (effectiveFrom ?? DateTime.Today).Date, Note = note });
        await Db.SaveChangesAsync();
        Success("Đã lưu đơn giá.");
        return RedirectToAction(nameof(PieceRates));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> ToggleRate(int id)
    {
        var r = await Db.PieceRateRules.FindAsync(id) ?? throw new BusinessException("Không tìm thấy đơn giá.");
        r.IsActive = !r.IsActive; await Db.SaveChangesAsync();
        return RedirectToAction(nameof(PieceRates));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> GeneratePiece(int year, int month)
    {
        var r = await _labor.GeneratePieceEntriesAsync(year, month);
        Success($"Đã sinh {r.Created} dòng lương sản phẩm, tổng {r.Amount.ToMoney()} đ." + (r.Skipped > 0 ? $" Bỏ qua {r.Skipped} dòng chưa có đơn giá ({string.Join("; ", r.NoRate.Take(3))})." : ""));
        return RedirectToAction(nameof(PieceRates), new { year, month });
    }
}
