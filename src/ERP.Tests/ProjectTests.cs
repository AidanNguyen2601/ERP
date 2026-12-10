using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class ProjectTests
{
    private readonly ErpFixture _f;
    public ProjectTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Project_TimeApprovalMilestoneInvoice_AndProfit()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<ProjectService>(); var inv = sp.GetRequiredService<InvoiceService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "KH" + tag, Name = "Khách dịch vụ " + tag, IsCustomer = true };
            var e1 = new Employee { Code = "A" + tag, FullName = "Tư vấn A", BaseSalary = 17_600_000 };
            var e2 = new Employee { Code = "B" + tag, FullName = "Tư vấn B", BaseSalary = 8_800_000 };
            db.AddRange(cust, e1, e2); await db.SaveChangesAsync();
            var p = new ServiceProject { Code = "DA" + tag, Name = "Triển khai", CustomerId = cust.Id, DefaultRate = 500_000, VatRate = 10 };
            p.Members.Add(new ProjectMember { EmployeeId = e1.Id, BillRate = 600_000 });   // giá vốn = 17.6tr / 176 = 100.000
            p.Members.Add(new ProjectMember { EmployeeId = e2.Id });                        // giá mặc định 500.000, vốn 50.000
            p.Milestones.Add(new ProjectMilestone { Name = "Nghiệm thu giai đoạn 1", Amount = 10_000_000 });
            db.ServiceProjects.Add(p); await db.SaveChangesAsync();
            var outsider = new Employee { Code = "C" + tag, FullName = "Người ngoài dự án" }; db.Employees.Add(outsider); await db.SaveChangesAsync();

            var day = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            await Assert.ThrowsAsync<BusinessException>(() => svc.LogTimeAsync(new ProjectTime { ProjectId = p.Id, EmployeeId = outsider.Id, Date = day, Hours = 1, Description = "x" }));
            await Assert.ThrowsAsync<BusinessException>(() => svc.LogTimeAsync(new ProjectTime { ProjectId = p.Id, EmployeeId = e1.Id, Date = day, Hours = 25, Description = "x" }));
            var t1 = await svc.LogTimeAsync(new ProjectTime { ProjectId = p.Id, EmployeeId = e1.Id, Date = day, Hours = 8, Description = "Khảo sát" });
            var t2 = await svc.LogTimeAsync(new ProjectTime { ProjectId = p.Id, EmployeeId = e2.Id, Date = day, Hours = 4, Description = "Cài đặt" });
            var t3 = await svc.LogTimeAsync(new ProjectTime { ProjectId = p.Id, EmployeeId = e2.Id, Date = day, Hours = 2, Description = "Họp nội bộ", Billable = false });
            await Assert.ThrowsAsync<BusinessException>(() => svc.LogTimeAsync(new ProjectTime { ProjectId = p.Id, EmployeeId = e1.Id, Date = day, Hours = 17, Description = "quá 24h" }));
            Assert.Equal(600_000m, t1.BillRate); Assert.Equal(100_000m, t1.CostRate); Assert.Equal(500_000m, t2.BillRate); Assert.Equal(50_000m, t2.CostRate);

            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateInvoiceAsync(p.Id, DateTime.Today));   // chưa duyệt giờ nào
            await svc.ApproveTimesAsync(new[] { t1.Id, t2.Id, t3.Id }, true);
            await Assert.ThrowsAsync<BusinessException>(() => svc.DeleteTimeAsync(t1.Id));                      // đã duyệt không xóa
            var ms = p.Milestones.First();
            await svc.AcceptMilestoneAsync(ms.Id);
            await Assert.ThrowsAsync<BusinessException>(() => svc.AcceptMilestoneAsync(ms.Id));

            var before = (await svc.ProfitAsync(p.Id)).Single();
            Assert.Equal(0m, before.Billed);
            Assert.Equal(8 * 600_000m + 4 * 500_000m + 10_000_000m, before.Unbilled);
            Assert.Equal(8 * 100_000m + 4 * 50_000m + 2 * 50_000m, before.Cost);

            var invoice = await svc.CreateInvoiceAsync(p.Id, DateTime.Today);
            Assert.Equal(InvoiceStatus.Draft, invoice.Status);
            Assert.Equal(3, invoice.Lines.Count);   // 2 nhân viên có giờ tính tiền + 1 mốc (giờ không tính tiền bị loại)
            Assert.Equal(16_800_000m, invoice.Subtotal); Assert.Equal(1_680_000m, invoice.VatAmount);
            var after = (await svc.ProfitAsync(p.Id)).Single();
            Assert.Equal(16_800_000m, after.Billed); Assert.Equal(0m, after.Unbilled);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateInvoiceAsync(p.Id, DateTime.Today));   // không lập trùng

            // Xóa hóa đơn nháp: giờ công và mốc quay lại để lập lại
            var full = await db.Invoices.Include(i => i.Lines).FirstAsync(i => i.Id == invoice.Id);
            await inv.DeleteDraftAsync(full);
            Assert.Equal(16_800_000m, (await svc.ProfitAsync(p.Id)).Single().Unbilled);
            var again = await svc.CreateInvoiceAsync(p.Id, DateTime.Today);
            Assert.Equal(16_800_000m, again.Subtotal);

            var util = (await svc.UtilizationAsync(day, day)).ToDictionary(r => r.Employee.Id);
            Assert.Equal(8m, util[e1.Id].BillableHours); Assert.Equal(4m, util[e2.Id].BillableHours); Assert.Equal(6m, util[e2.Id].Hours);
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Subscription_RunCreatesDraftInvoicePerPeriod_Once()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<ProjectService>(); var inv = sp.GetRequiredService<InvoiceService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "TB" + tag, Name = "Khách thuê bao " + tag, IsCustomer = true };
            db.Partners.Add(cust); await db.SaveChangesAsync();
            var today = DateTime.Today;
            var s = new Subscription { Code = "TB" + tag, Name = "Hosting", CustomerId = cust.Id, Amount = 2_000_000, VatRate = 10, PeriodMonths = 1, StartDate = today.AddMonths(-2), EndDate = null };
            db.Subscriptions.Add(s); await db.SaveChangesAsync();

            var made = await svc.RunSubscriptionsAsync(today);
            Assert.True(made >= 3);   // các kỳ -2, -1 tháng và kỳ hiện tại
            var mine = await db.SubscriptionBills.Where(b => b.SubscriptionId == s.Id).ToListAsync();
            Assert.Equal(3, mine.Count);
            await svc.RunSubscriptionsAsync(today); Assert.Equal(3, await db.SubscriptionBills.CountAsync(b => b.SubscriptionId == s.Id));   // chạy lại không trùng
            var bill = mine.OrderBy(b => b.PeriodIndex).First();
            var invoice = await db.Invoices.Include(i => i.Lines).FirstAsync(i => i.Id == bill.InvoiceId);
            Assert.Equal(InvoiceStatus.Draft, invoice.Status); Assert.Equal(2_000_000m, invoice.Subtotal); Assert.Equal(2_200_000m, invoice.Total);

            // Hóa đơn nháp bị xóa → kỳ đó được lập lại
            await inv.DeleteDraftAsync(invoice);
            await svc.RunSubscriptionsAsync(today); Assert.Equal(3, await db.SubscriptionBills.CountAsync(b => b.SubscriptionId == s.Id));

            // Hết hiệu lực thì không lập tiếp
            s.EndDate = today.AddMonths(-1); await db.SaveChangesAsync();
            s.IsActive = false; await db.SaveChangesAsync();
            await svc.RunSubscriptionsAsync(today.AddMonths(3)); Assert.Equal(3, await db.SubscriptionBills.CountAsync(b => b.SubscriptionId == s.Id));
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task ProjectPages_Open_AndMenuGuarded()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var url in new[] { "/Projects", "/Projects/Edit", "/Projects/Timesheets", "/Projects/Subscriptions", "/Projects/EditSubscription", "/Projects/Reports" })
        {
            var r = await admin.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        var wh = await _f.LoginAsync("thukho");
        var denied = await wh.GetAsync("/Projects");
        Assert.False(denied.IsSuccessStatusCode && denied.RequestMessage?.RequestUri?.AbsolutePath == "/Projects");
    }

    [Fact]
    public async Task DemoData_HasProjectsTimesAndSubscriptions()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>(); var svc = scope.ServiceProvider.GetRequiredService<ProjectService>();
        var p = (await svc.ProfitAsync()).Where(x => x.Project.Code.StartsWith("DA-DEMO")).ToList();
        Assert.Equal(2, p.Count);
        Assert.All(p, x => Assert.True(x.Revenue > 0));
        Assert.True(await db.ProjectTimes.AnyAsync(t => t.Status == TimeStatus.Draft));
        Assert.True(await db.SubscriptionBills.AnyAsync());
    }
}
