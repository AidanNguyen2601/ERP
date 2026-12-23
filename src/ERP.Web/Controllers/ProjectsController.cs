using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Dịch vụ & dự án: dự án, chấm giờ, mốc nghiệm thu, hợp đồng thuê bao, báo cáo lãi lỗ và công suất nhân sự</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Services)]
public class ProjectsController : ErpControllerBase
{
    private readonly ProjectService _svc;
    public ProjectsController(ErpDbContext db, ProjectService svc) : base(db) { _svc = svc; }
    private bool CanManage => User.InAny(AppRoles.FinanceView + "," + AppRoles.Services);

    private async Task FillAsync()
    {
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        ViewBag.Employees = await Db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Select(e => new { e.Id, e.Code, e.FullName }).ToListAsync();
    }

    // ------------------------------------------------------------------ Dự án
    public async Task<IActionResult> Index(ProjectStatus? status)
    {
        var rows = await _svc.ProfitAsync();
        if (status != null) rows = rows.Where(r => r.Project.Status == status).ToList();
        ViewBag.Status = status;
        return View(rows);
    }

    public async Task<IActionResult> Edit(int? id)
    {
        if (!CanManage) return Denied();
        await FillAsync();
        if (id == null) return View(new ServiceProject { Code = await DocNumbers.NextAsync(Db.ServiceProjects.Select(p => p.Code), "DA", DateTime.Today) });
        var p = await Db.ServiceProjects.Include(x => x.Members).Include(x => x.Milestones).FirstOrDefaultAsync(x => x.Id == id);
        return p == null ? NotFound() : View(p);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(ServiceProject m, int[] memberId, decimal[] billRate, decimal[] costRate, string[] msName, DateTime?[] msDue, decimal[] msAmount)
    {
        if (!CanManage) return Denied();
        if (!ModelState.IsValid) { await FillAsync(); m.Members = new List<ProjectMember>(); return View("Edit", m); }
        if (await Db.ServiceProjects.AnyAsync(x => x.Code == m.Code && x.Id != m.Id)) throw new BusinessException($"Mã dự án {m.Code} đã tồn tại.");
        var p = m.Id == 0 ? new ServiceProject() : await Db.ServiceProjects.Include(x => x.Members).Include(x => x.Milestones).FirstAsync(x => x.Id == m.Id);
        p.Code = m.Code; p.Name = m.Name; p.CustomerId = m.CustomerId; p.Billing = m.Billing; p.Status = m.Status; p.StartDate = m.StartDate; p.EndDate = m.EndDate;
        p.Budget = m.Budget; p.DefaultRate = m.DefaultRate; p.VatRate = m.VatRate; p.ManagerId = m.ManagerId; p.Note = m.Note;
        if (m.Id == 0) Db.ServiceProjects.Add(p);

        // Thành viên: thêm / sửa đơn giá; chỉ xóa người chưa có giờ công
        var wanted = new Dictionary<int, (decimal Bill, decimal Cost)>();
        for (var i = 0; i < memberId.Length; i++) if (memberId[i] > 0) wanted[memberId[i]] = (i < billRate.Length ? billRate[i] : 0, i < costRate.Length ? costRate[i] : 0);
        var used = m.Id == 0 ? new HashSet<int>() : (await Db.ProjectTimes.Where(t => t.ProjectId == p.Id).Select(t => t.EmployeeId).Distinct().ToListAsync()).ToHashSet();
        foreach (var old in p.Members.ToList())
        {
            if (wanted.TryGetValue(old.EmployeeId, out var r)) { old.BillRate = r.Bill; old.CostRate = r.Cost; wanted.Remove(old.EmployeeId); }
            else if (used.Contains(old.EmployeeId)) throw new BusinessException("Không bỏ được nhân viên đã có giờ công trong dự án.");
            else Db.ProjectMembers.Remove(old);
        }
        foreach (var (eid, r) in wanted) p.Members.Add(new ProjectMember { EmployeeId = eid, BillRate = r.Bill, CostRate = r.Cost });

        // Mốc: chỉ thay các mốc chưa nghiệm thu
        foreach (var old in p.Milestones.Where(x => x.Status == MilestoneStatus.Planned).ToList()) Db.ProjectMilestones.Remove(old);
        for (var i = 0; i < msName.Length; i++)
            if (!string.IsNullOrWhiteSpace(msName[i]))
                p.Milestones.Add(new ProjectMilestone { Name = msName[i].Trim(), DueDate = i < msDue.Length ? msDue[i] : null, Amount = i < msAmount.Length ? msAmount[i] : 0 });
        await Db.SaveChangesAsync();
        Success($"Đã lưu dự án {p.Code}.");
        return RedirectToAction(nameof(Details), new { id = p.Id });
    }

    public async Task<IActionResult> Details(int id)
    {
        var p = await Db.ServiceProjects.Include(x => x.Customer).Include(x => x.Manager).Include(x => x.Members).ThenInclude(m => m.Employee).Include(x => x.Milestones).FirstOrDefaultAsync(x => x.Id == id);
        if (p == null) return NotFound();
        ViewBag.Times = await Db.ProjectTimes.AsNoTracking().Include(t => t.Employee).Where(t => t.ProjectId == id).OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).Take(300).ToListAsync();
        ViewBag.Profit = (await _svc.ProfitAsync(id)).First();
        ViewBag.CanManage = CanManage;
        var ids = p.Milestones.Where(m => m.InvoiceId != null).Select(m => m.InvoiceId!.Value).ToList();
        ViewBag.Invoices = await Db.Invoices.AsNoTracking().Where(i => ids.Contains(i.Id) || Db.ProjectTimes.Any(t => t.ProjectId == id && t.InvoiceId == i.Id)).OrderByDescending(i => i.Date).ToListAsync();
        return View(p);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> LogTime(ProjectTime t)
    {
        await _svc.LogTimeAsync(t);
        Success("Đã ghi giờ công, chờ duyệt.");
        return RedirectToAction(nameof(Details), new { id = t.ProjectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteTime(int id, int projectId)
    {
        await _svc.DeleteTimeAsync(id); Success("Đã xóa dòng giờ công.");
        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptMilestone(int id, int projectId)
    {
        if (!CanManage) return Denied();
        await _svc.AcceptMilestoneAsync(id); Success("Đã nghiệm thu mốc.");
        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateInvoice(int id, DateTime? date)
    {
        if (!CanManage) return Denied();
        var inv = await _svc.CreateInvoiceAsync(id, date ?? DateTime.Today);
        Success($"Đã lập hóa đơn nháp {inv.Number} ({inv.Total.ToMoney()}). Kiểm tra rồi phát hành ở mục Hóa đơn.");
        return RedirectToAction("Details", "Invoices", new { id = inv.Id });
    }

    // ------------------------------------------------------------------ Chấm giờ
    public async Task<IActionResult> Timesheets(TimeStatus? status, int? employeeId, int? projectId)
    {
        var q = Db.ProjectTimes.AsNoTracking().Include(t => t.Employee).Include(t => t.Project).AsQueryable();
        status ??= TimeStatus.Draft;
        q = q.Where(t => t.Status == status);
        if (employeeId != null) q = q.Where(t => t.EmployeeId == employeeId);
        if (projectId != null) q = q.Where(t => t.ProjectId == projectId);
        ViewBag.Status = status; ViewBag.EmployeeId = employeeId; ViewBag.ProjectId = projectId; ViewBag.CanManage = CanManage;
        ViewBag.Projects = await Db.ServiceProjects.OrderBy(p => p.Code).Select(p => new { p.Id, p.Code }).ToListAsync();
        await FillAsync();
        return View(await q.OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).Take(500).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveTimes(int[] ids, bool approve = true)
    {
        if (!CanManage) return Denied();
        var n = await _svc.ApproveTimesAsync(ids, approve);
        Success(approve ? $"Đã duyệt {n} dòng giờ công." : $"Đã từ chối {n} dòng giờ công.");
        return RedirectToAction(nameof(Timesheets));
    }

    // ------------------------------------------------------------------ Thuê bao
    public async Task<IActionResult> Subscriptions()
    {
        ViewBag.CanManage = CanManage;
        ViewBag.Billed = await Db.SubscriptionBills.GroupBy(b => b.SubscriptionId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        return View(await Db.Subscriptions.AsNoTracking().Include(s => s.Customer).OrderBy(s => s.Code).ToListAsync());
    }

    public async Task<IActionResult> EditSubscription(int? id)
    {
        if (!CanManage) return Denied();
        await FillAsync();
        ViewBag.Items = await Db.Items.Where(i => i.IsActive && i.Type == ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();
        if (id == null) return View(new Subscription { Code = await DocNumbers.NextAsync(Db.Subscriptions.Select(s => s.Code), "TB", DateTime.Today) });
        var s = await Db.Subscriptions.FindAsync(id);
        return s == null ? NotFound() : View(s);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSubscription(Subscription m)
    {
        if (!CanManage) return Denied();
        if (!ModelState.IsValid) { await FillAsync(); ViewBag.Items = await Db.Items.Where(i => i.IsActive && i.Type == ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync(); return View("EditSubscription", m); }
        if (await Db.Subscriptions.AnyAsync(x => x.Code == m.Code && x.Id != m.Id)) throw new BusinessException($"Mã {m.Code} đã tồn tại.");
        if (m.EndDate != null && m.EndDate < m.StartDate) throw new BusinessException("Ngày kết thúc phải sau ngày bắt đầu.");
        var s = m.Id == 0 ? new Subscription() : await Db.Subscriptions.FirstAsync(x => x.Id == m.Id);
        if (m.Id != 0 && await Db.SubscriptionBills.AnyAsync(b => b.SubscriptionId == s.Id) && (s.StartDate != m.StartDate || s.PeriodMonths != m.PeriodMonths))
            throw new BusinessException("Hợp đồng đã lập hóa đơn: không đổi ngày bắt đầu / chu kỳ. Hãy kết thúc hợp đồng này và lập hợp đồng mới.");
        s.Code = m.Code; s.Name = m.Name; s.CustomerId = m.CustomerId; s.ItemId = m.ItemId; s.Amount = m.Amount; s.VatRate = m.VatRate; s.PeriodMonths = m.PeriodMonths;
        s.StartDate = m.StartDate; s.EndDate = m.EndDate; s.IsActive = m.IsActive; s.Note = m.Note;
        if (m.Id == 0) Db.Subscriptions.Add(s);
        await Db.SaveChangesAsync();
        Success($"Đã lưu hợp đồng thuê bao {s.Code}.");
        return RedirectToAction(nameof(Subscriptions));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RunSubscriptions()
    {
        if (!CanManage) return Denied();
        var n = await _svc.RunSubscriptionsAsync(DateTime.Today);
        Success(n == 0 ? "Không có kỳ thuê bao nào đến hạn chưa lập hóa đơn." : $"Đã lập {n} hóa đơn nháp cho các kỳ thuê bao đến hạn.");
        return RedirectToAction(nameof(Subscriptions));
    }

    // ------------------------------------------------------------------ Báo cáo
    public async Task<IActionResult> Reports(DateTime? from, DateTime? to)
    {
        var f = (from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date; var t = (to ?? f.AddMonths(1).AddDays(-1)).Date;
        ViewBag.From = f; ViewBag.To = t;
        ViewBag.Profit = await _svc.ProfitAsync();
        ViewBag.Util = await _svc.UtilizationAsync(f, t);
        return View();
    }
}
