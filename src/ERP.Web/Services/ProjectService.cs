using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record ProjectProfit(ServiceProject Project, decimal Billed, decimal Unbilled, decimal Cost, decimal Hours, decimal BillableHours)
{
    public decimal Revenue => Billed + Unbilled;
    public decimal Margin => Revenue - Cost;
    public decimal MarginPct => Revenue == 0 ? 0 : Math.Round(Margin * 100 / Revenue, 1);
}

public record UtilizationRow(Employee Employee, decimal Hours, decimal BillableHours, decimal Available)
{
    public decimal Pct => Available == 0 ? 0 : Math.Round(BillableHours * 100 / Available, 1);
}

/// <summary>Dịch vụ & dự án: chấm giờ, duyệt giờ, thu tiền theo giờ công / mốc nghiệm thu, hợp đồng thuê bao tự lập hóa đơn, lãi lỗ dự án</summary>
public class ProjectService
{
    public const decimal HoursPerMonth = 176m;
    private readonly ErpDbContext _db;
    private readonly InvoiceService _invoices;
    private readonly ErpSettings _cfg;
    private readonly CurrentUser _user;
    public ProjectService(ErpDbContext db, InvoiceService invoices, IOptions<ErpSettings> cfg, CurrentUser user) { _db = db; _invoices = invoices; _cfg = cfg.Value; _user = user; }

    // ------------------------------------------------------------------ Chấm giờ
    public async Task<ProjectTime> LogTimeAsync(ProjectTime t)
    {
        var p = await _db.ServiceProjects.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == t.ProjectId) ?? throw new BusinessException("Không tìm thấy dự án.");
        if (p.Status != ProjectStatus.Active) throw new BusinessException("Dự án không còn ở trạng thái đang thực hiện, không ghi thêm giờ.");
        if (t.Hours < 0.25m || t.Hours > 24) throw new BusinessException("Số giờ phải từ 0,25 đến 24.");
        if (string.IsNullOrWhiteSpace(t.Description)) throw new BusinessException("Nhập nội dung công việc.");
        var m = p.Members.FirstOrDefault(x => x.EmployeeId == t.EmployeeId) ?? throw new BusinessException("Nhân viên chưa được phân công vào dự án này.");
        var emp = await _db.Employees.FindAsync(t.EmployeeId) ?? throw new BusinessException("Không tìm thấy nhân viên.");
        var day = t.Date.Date;
        var logged = await _db.ProjectTimes.Where(x => x.EmployeeId == t.EmployeeId && x.Date == day && x.Status != TimeStatus.Rejected && x.Id != t.Id).SumAsync(x => (decimal?)x.Hours) ?? 0;
        if (logged + t.Hours > 24) throw new BusinessException($"Nhân viên đã chấm {logged:0.##} giờ trong ngày {day:dd/MM/yyyy}; tổng không quá 24 giờ.");
        t.Date = day;
        t.BillRate = m.BillRate > 0 ? m.BillRate : p.DefaultRate;
        t.CostRate = m.CostRate > 0 ? m.CostRate : Math.Round(emp.BaseSalary / HoursPerMonth, 0);
        t.Status = TimeStatus.Draft; t.InvoiceId = null;
        _db.ProjectTimes.Add(t);
        await _db.SaveChangesAsync();
        return t;
    }

    public async Task DeleteTimeAsync(int id)
    {
        var t = await _db.ProjectTimes.FindAsync(id) ?? throw new BusinessException("Không tìm thấy dòng chấm giờ.");
        if (t.Status is TimeStatus.Approved or TimeStatus.Invoiced) throw new BusinessException("Giờ đã duyệt / đã lập hóa đơn không xóa được.");
        _db.ProjectTimes.Remove(t);
        await _db.SaveChangesAsync();
    }

    public async Task<int> ApproveTimesAsync(IEnumerable<int> ids, bool approve)
    {
        var list = ids.ToList();
        var rows = await _db.ProjectTimes.Where(x => list.Contains(x.Id) && x.Status == TimeStatus.Draft).ToListAsync();
        foreach (var r in rows) r.Status = approve ? TimeStatus.Approved : TimeStatus.Rejected;
        await _db.SaveChangesAsync();
        return rows.Count;
    }

    // ------------------------------------------------------------------ Mốc nghiệm thu
    public async Task AcceptMilestoneAsync(int id)
    {
        var m = await _db.ProjectMilestones.FindAsync(id) ?? throw new BusinessException("Không tìm thấy mốc.");
        if (m.Status != MilestoneStatus.Planned) throw new BusinessException("Mốc này đã nghiệm thu.");
        m.Status = MilestoneStatus.Accepted; m.AcceptedOn = DateTime.Today;
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Hóa đơn
    private async Task<string> SeriesAsync() =>
        (await _db.InvoiceSeriesDecls.Where(s => s.Status == SeriesStatus.Active && s.ValidFrom <= DateTime.Today).OrderByDescending(s => s.IsDefault).ThenByDescending(s => s.ValidFrom).Select(s => s.Series).FirstOrDefaultAsync()) ?? _cfg.InvoiceSeries;

    /// <summary>Lập hóa đơn nháp từ giờ công đã duyệt (tính tiền) và các mốc đã nghiệm thu chưa lập hóa đơn</summary>
    public async Task<Invoice> CreateInvoiceAsync(int projectId, DateTime date)
    {
        var p = await _db.ServiceProjects.Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == projectId) ?? throw new BusinessException("Không tìm thấy dự án.");
        var times = await _db.ProjectTimes.Include(x => x.Employee).Where(x => x.ProjectId == projectId && x.Status == TimeStatus.Approved && x.Billable && x.InvoiceId == null).ToListAsync();
        var miles = await _db.ProjectMilestones.Where(x => x.ProjectId == projectId && x.Status == MilestoneStatus.Accepted && x.InvoiceId == null).ToListAsync();
        if (times.Count == 0 && miles.Count == 0) throw new BusinessException("Chưa có giờ công đã duyệt hoặc mốc đã nghiệm thu để lập hóa đơn.");
        if (times.Any(t => t.BillRate <= 0)) throw new BusinessException("Có giờ công chưa có đơn giá: khai báo đơn giá giờ cho dự án hoặc nhân viên rồi chấm lại.");

        var inv = new Invoice
        {
            Direction = InvoiceDirection.Sales, Number = await _invoices.NextNumberAsync(InvoiceDirection.Sales, date), Date = date,
            DueDate = date.AddDays(p.Customer?.PaymentTermDays ?? 30), PartnerId = p.CustomerId, BranchId = p.BranchId, Series = await SeriesAsync(),
            CreatedById = _user.Id, Note = $"Dự án {p.Code} – {p.Name}"
        };
        foreach (var g in times.GroupBy(t => new { t.EmployeeId, t.BillRate }).OrderBy(g => g.First().Employee!.Code))
        {
            var from = g.Min(t => t.Date); var to = g.Max(t => t.Date);
            inv.Lines.Add(new InvoiceLine
            {
                Description = $"Giờ công {g.First().Employee!.FullName} ({from:dd/MM}–{to:dd/MM/yyyy}) – {p.Name}", Unit = "giờ",
                Quantity = g.Sum(t => t.Hours), UnitPrice = g.Key.BillRate, VatRate = p.VatRate
            });
        }
        foreach (var m in miles)
            inv.Lines.Add(new InvoiceLine { Description = $"Nghiệm thu: {m.Name} – {p.Name}", Unit = "mốc", Quantity = 1, UnitPrice = m.Amount, VatRate = p.VatRate });
        InvoiceService.Recalc(inv);
        _db.Invoices.Add(inv);
        await _db.SaveChangesAsync();
        foreach (var t in times) { t.Status = TimeStatus.Invoiced; t.InvoiceId = inv.Id; }
        foreach (var m in miles) { m.Status = MilestoneStatus.Invoiced; m.InvoiceId = inv.Id; }
        await _db.SaveChangesAsync();
        return inv;
    }

    /// <summary>Hóa đơn bị xóa nháp / hủy: trả giờ công, mốc về trạng thái chờ lập hóa đơn lại; thuê bao được lập lại kỳ đó</summary>
    public static async Task ReleaseInvoiceAsync(ErpDbContext db, int invoiceId)
    {
        foreach (var t in await db.ProjectTimes.Where(x => x.InvoiceId == invoiceId).ToListAsync()) { t.Status = TimeStatus.Approved; t.InvoiceId = null; }
        foreach (var m in await db.ProjectMilestones.Where(x => x.InvoiceId == invoiceId).ToListAsync()) { m.Status = MilestoneStatus.Accepted; m.InvoiceId = null; }
        db.SubscriptionBills.RemoveRange(await db.SubscriptionBills.Where(x => x.InvoiceId == invoiceId).ToListAsync());
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Báo cáo
    public async Task<List<ProjectProfit>> ProfitAsync(int? projectId = null)
    {
        var projects = await _db.ServiceProjects.AsNoTracking().Include(p => p.Customer).Where(p => projectId == null || p.Id == projectId).OrderBy(p => p.Code).ToListAsync();
        var ids = projects.Select(p => p.Id).ToList();
        var times = await _db.ProjectTimes.AsNoTracking().Where(t => ids.Contains(t.ProjectId) && t.Status != TimeStatus.Rejected).ToListAsync();
        var miles = await _db.ProjectMilestones.AsNoTracking().Where(m => ids.Contains(m.ProjectId)).ToListAsync();
        // Hóa đơn đã hủy không còn được liên kết (ReleaseInvoiceAsync), nên "đã lập hóa đơn" luôn là doanh thu thật
        return projects.Select(p =>
        {
            var pt = times.Where(t => t.ProjectId == p.Id).ToList(); var pm = miles.Where(m => m.ProjectId == p.Id).ToList();
            var billed = pt.Where(t => t.Status == TimeStatus.Invoiced).Sum(t => t.BillAmount) + pm.Where(m => m.Status == MilestoneStatus.Invoiced).Sum(m => m.Amount);
            var unbilled = pt.Where(t => t.Status == TimeStatus.Approved).Sum(t => t.BillAmount) + pm.Where(m => m.Status == MilestoneStatus.Accepted).Sum(m => m.Amount);
            var approved = pt.Where(t => t.Status is TimeStatus.Approved or TimeStatus.Invoiced).ToList();
            return new ProjectProfit(p, billed, unbilled, approved.Sum(t => t.CostAmount), approved.Sum(t => t.Hours), approved.Where(t => t.Billable).Sum(t => t.Hours));
        }).ToList();
    }

    /// <summary>Tỷ lệ sử dụng nhân sự: giờ tính tiền / giờ chuẩn (8 giờ x ngày làm việc T2–T6 trong kỳ)</summary>
    public async Task<List<UtilizationRow>> UtilizationAsync(DateTime from, DateTime to)
    {
        from = from.Date; to = to.Date;
        var days = 0;
        for (var d = from; d <= to; d = d.AddDays(1)) if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) days++;
        var rows = await _db.ProjectTimes.AsNoTracking().Include(t => t.Employee)
            .Where(t => t.Date >= from && t.Date <= to && (t.Status == TimeStatus.Approved || t.Status == TimeStatus.Invoiced)).ToListAsync();
        return rows.GroupBy(t => t.EmployeeId).Select(g => new UtilizationRow(g.First().Employee!, g.Sum(t => t.Hours), g.Where(t => t.Billable).Sum(t => t.Hours), days * 8m))
            .OrderByDescending(r => r.Pct).ThenBy(r => r.Employee.Code).ToList();
    }

    // ------------------------------------------------------------------ Thuê bao
    public static DateTime PeriodStart(Subscription s, int index) => s.StartDate.Date.AddMonths(index * s.PeriodMonths);

    /// <summary>Lập hóa đơn nháp cho các kỳ thuê bao đã đến hạn mà chưa lập; chạy lại không bị trùng. Trả về số hóa đơn đã lập</summary>
    public async Task<int> RunSubscriptionsAsync(DateTime date)
    {
        date = date.Date;
        var subs = await _db.Subscriptions.Include(s => s.Customer).Include(s => s.Item).Where(s => s.IsActive && s.StartDate <= date).ToListAsync();
        var series = await SeriesAsync();
        var made = 0;
        foreach (var s in subs)
        {
            var billed = (await _db.SubscriptionBills.Where(b => b.SubscriptionId == s.Id).Select(b => b.PeriodIndex).ToListAsync()).ToHashSet();
            for (var k = 0; k < 120; k++)
            {
                var start = PeriodStart(s, k);
                if (start > date || (s.EndDate != null && start > s.EndDate.Value.Date)) break;
                if (billed.Contains(k)) continue;
                var inv = new Invoice
                {
                    Direction = InvoiceDirection.Sales, Number = await _invoices.NextNumberAsync(InvoiceDirection.Sales, date), Date = date,
                    DueDate = date.AddDays(s.Customer?.PaymentTermDays ?? 30), PartnerId = s.CustomerId, BranchId = s.BranchId, Series = series,
                    CreatedById = _user.Id, Note = $"Thuê bao {s.Code}, kỳ {start:dd/MM/yyyy}"
                };
                var end = PeriodStart(s, k + 1).AddDays(-1);
                inv.Lines.Add(new InvoiceLine
                {
                    ItemId = s.ItemId, Description = $"{s.Name} ({start:dd/MM/yyyy}–{end:dd/MM/yyyy})", Unit = s.Item?.Unit ?? "kỳ",
                    Quantity = 1, UnitPrice = s.Amount, VatRate = s.VatRate
                });
                InvoiceService.Recalc(inv);
                _db.Invoices.Add(inv);
                await _db.SaveChangesAsync();
                _db.SubscriptionBills.Add(new SubscriptionBill { SubscriptionId = s.Id, PeriodIndex = k, PeriodStart = start, InvoiceId = inv.Id });
                await _db.SaveChangesAsync();
                made++;
            }
        }
        return made;
    }
}
