using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>An toàn lao động và PCCC: sổ sự cố, thiết bị chữa cháy và lịch kiểm tra, trang bị bảo hộ, huấn luyện</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Hr)]
public class SafetyController : ErpControllerBase
{
    private readonly SafetyService _svc;
    public SafetyController(ErpDbContext db, SafetyService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Quality + "," + AppRoles.Hr);

    private async Task EmployeesAsync() => ViewBag.Employees = await Db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Select(e => new { e.Id, e.Code, e.FullName }).ToListAsync();

    public async Task<IActionResult> Index()
    {
        ViewBag.Stats = await _svc.StatsAsync(DateTime.Today.Year); ViewBag.Warn = await _svc.WarnDaysAsync();
        return View(await _svc.DueAsync(DateTime.Today));
    }

    public async Task<IActionResult> Incidents(IncidentStatus? status)
    {
        var q = Db.SafetyIncidents.AsNoTracking().Include(i => i.Employee).AsQueryable(); if (status != null) q = q.Where(i => i.Status == status);
        ViewBag.CanEdit = CanEdit; ViewBag.Status = status; await EmployeesAsync();
        return View(await q.OrderByDescending(i => i.Date).ThenByDescending(i => i.Id).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Report(SafetyIncident m) { if (!CanEdit) return Denied(); var i = await _svc.ReportAsync(m); Success($"Đã ghi sự cố {i.Number}."); return RedirectToAction(nameof(Incidents)); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseIncident(int id, string? cause, string? corrective) { if (!CanEdit) return Denied(); await _svc.CloseIncidentAsync(id, cause, corrective); Success("Đã đóng sự cố."); return RedirectToAction(nameof(Incidents)); }

    public async Task<IActionResult> Equipment()
    {
        ViewBag.CanEdit = CanEdit;
        ViewBag.History = await Db.FireInspections.AsNoTracking().Include(i => i.Equipment).OrderByDescending(i => i.Date).ThenByDescending(i => i.Id).Take(30).ToListAsync();
        return View(await Db.FireEquipments.AsNoTracking().OrderBy(e => e.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveEquipment(FireEquipment m) { if (!CanEdit) return Denied(); await _svc.SaveEquipmentAsync(m); Success("Đã lưu thiết bị."); return RedirectToAction(nameof(Equipment)); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Inspect(int id, DateTime? date, bool passed, string? note, DateTime? newExpiry)
    { if (!CanEdit) return Denied(); await _svc.InspectAsync(id, date ?? DateTime.Today, passed, note, newExpiry); Success(passed ? "Đã ghi kiểm tra đạt." : "Đã ghi kiểm tra không đạt."); return RedirectToAction(nameof(Equipment)); }

    public async Task<IActionResult> Ppe()
    {
        ViewBag.CanEdit = CanEdit; await EmployeesAsync();
        return View(await Db.PpeIssues.AsNoTracking().Include(p => p.Employee).OrderByDescending(p => p.IssuedDate).ThenByDescending(p => p.Id).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> IssuePpe(PpeIssue m) { if (!CanEdit) return Denied(); await _svc.IssuePpeAsync(m); Success("Đã ghi cấp trang bị bảo hộ."); return RedirectToAction(nameof(Ppe)); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ReturnPpe(int id) { if (!CanEdit) return Denied(); await _svc.ReturnPpeAsync(id, DateTime.Today); Success("Đã thu hồi trang bị."); return RedirectToAction(nameof(Ppe)); }

    public async Task<IActionResult> Training()
    {
        ViewBag.CanEdit = CanEdit; await EmployeesAsync();
        return View(await Db.SafetyTrainings.AsNoTracking().Include(p => p.Employee).OrderByDescending(p => p.TrainedDate).ThenByDescending(p => p.Id).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddTraining(SafetyTraining m) { if (!CanEdit) return Denied(); await _svc.AddTrainingAsync(m); Success("Đã ghi huấn luyện."); return RedirectToAction(nameof(Training)); }
}

/// <summary>Hồ sơ pháp lý và giấy phép của công ty, nhắc gia hạn trước hạn</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class LicensesController : ErpControllerBase
{
    private readonly LicenseService _svc;
    public LicensesController(ErpDbContext db, LicenseService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.Accounting);

    public async Task<IActionResult> Index(LicenseKind? kind)
    {
        var q = Db.CompanyLicenses.AsNoTracking().Include(l => l.Owner).AsQueryable(); if (kind != null) q = q.Where(l => l.Kind == kind);
        ViewBag.CanEdit = CanEdit; ViewBag.Kind = kind;
        return View((await q.ToListAsync()).OrderBy(l => l.ExpiryDate ?? DateTime.MaxValue).ThenBy(l => l.Name).ToList());
    }

    public async Task<IActionResult> Edit(int? id)
    {
        if (!CanEdit) return Denied();
        ViewBag.Users = await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName }).ToListAsync();
        if (id == null) return View(new CompanyLicense()); var m = await Db.CompanyLicenses.FindAsync(id); return m == null ? NotFound() : View(m);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(CompanyLicense m) { if (!CanEdit) return Denied(); await _svc.SaveAsync(m); Success("Đã lưu giấy phép."); return RedirectToAction(nameof(Index)); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Renew(int id, DateTime issued, DateTime? newExpiry, string? number) { if (!CanEdit) return Denied(); await _svc.RenewAsync(id, issued, newExpiry, number); Success("Đã gia hạn giấy phép."); return RedirectToAction(nameof(Index)); }
}
