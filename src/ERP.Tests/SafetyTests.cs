using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class SafetyTests
{
    private readonly ErpFixture _f;
    public SafetyTests(ErpFixture f) => _f = f;

    [Fact]
    public void LicenseState_FollowsExpiryAndAlertDays()
    {
        var t = new DateTime(2026, 6, 1);
        Assert.Equal("ok", LicenseService.StateOf(new CompanyLicense { ExpiryDate = null }, t));
        Assert.Equal("ok", LicenseService.StateOf(new CompanyLicense { ExpiryDate = t.AddDays(61), AlertDays = 60 }, t));
        Assert.Equal("soon", LicenseService.StateOf(new CompanyLicense { ExpiryDate = t.AddDays(60), AlertDays = 60 }, t));
        Assert.Equal("expired", LicenseService.StateOf(new CompanyLicense { ExpiryDate = t.AddDays(-1) }, t));
        Assert.Equal("ended", LicenseService.StateOf(new CompanyLicense { ExpiryDate = t.AddDays(-1), Status = LicenseStatus.Ended }, t));
    }

    [Fact]
    public async Task Flow_IncidentEquipmentPpeTraining_AndDueList()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<SafetyService>(); var lic = sp.GetRequiredService<LicenseService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper(); var today = DateTime.Today;
            var emp = new Employee { Code = "AT" + tag, FullName = "Nhân viên an toàn " + tag }; db.Employees.Add(emp); await db.SaveChangesAsync();

            await Assert.ThrowsAsync<BusinessException>(() => svc.ReportAsync(new SafetyIncident { Kind = IncidentKind.LostTime, Location = "Xưởng", Description = "Kẹt tay", LostDays = 0, Date = today }));
            await Assert.ThrowsAsync<BusinessException>(() => svc.ReportAsync(new SafetyIncident { Kind = IncidentKind.NearMiss, Location = "Xưởng", Description = "x", Date = today.AddDays(2) }));
            var inc = await svc.ReportAsync(new SafetyIncident { Kind = IncidentKind.LostTime, Severity = IncidentSeverity.Serious, Location = "Xưởng in", Description = "Kẹt tay vào máy cán", LostDays = 3, EmployeeId = emp.Id, Date = today.AddDays(-2) });
            Assert.StartsWith("SC", inc.Number);
            var stats = await svc.StatsAsync(today.Year); Assert.True(stats.LostTimeCases >= 1 && stats.LostDays >= 3 && stats.OpenIncidents >= 1); Assert.Equal(2, stats.DaysSinceLostTime);
            Assert.Contains(await svc.DueAsync(today), d => d.Group == "Sự cố" && d.Level == "danger" && d.Title.Contains(inc.Number));
            await Assert.ThrowsAsync<BusinessException>(() => svc.CloseIncidentAsync(inc.Id, "Thiếu che chắn", " "));
            await svc.CloseIncidentAsync(inc.Id, "Thiếu che chắn", "Lắp tấm chắn an toàn"); Assert.Equal(IncidentStatus.Closed, inc.Status);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CloseIncidentAsync(inc.Id, "a", "b"));
            Assert.DoesNotContain(await svc.DueAsync(today), d => d.Title.Contains(inc.Number));

            // thiết bị PCCC: chưa từng kiểm tra tính từ ngày lắp, quá chu kỳ thì báo quá hạn
            var eq = await svc.SaveEquipmentAsync(new FireEquipment { Code = "BC" + tag, Kind = FireEquipmentKind.Extinguisher, Location = "Cổng xưởng", InspectEveryDays = 30, InstalledDate = today.AddDays(-45), ExpiryDate = today.AddDays(10) });
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveEquipmentAsync(new FireEquipment { Code = "BC" + tag, Location = "Khác" }));      // trùng mã
            var due = await svc.DueAsync(today);
            Assert.Contains(due, d => d.Title.Contains("BC" + tag) && d.Title.Contains("quá hạn kiểm tra") && d.Level == "danger");
            Assert.Contains(due, d => d.Title.Contains("BC" + tag) && d.Title.Contains("sắp hết hạn nạp"));
            await Assert.ThrowsAsync<BusinessException>(() => svc.InspectAsync(eq.Id, today, false, null));            // không đạt phải ghi lỗi
            await svc.InspectAsync(eq.Id, today, true, "Áp suất đạt", today.AddYears(1));
            due = await svc.DueAsync(today, 7); Assert.DoesNotContain(due, d => d.Title.Contains("BC" + tag));    // kiểm tra kế tiếp sau 30 ngày, ngoài cửa sổ nhắc 7 ngày
            await svc.InspectAsync(eq.Id, today, false, "Vòi hỏng");
            Assert.Contains(await svc.DueAsync(today), d => d.Title.Contains("BC" + tag) && d.Title.Contains("không đạt"));

            // trang bị bảo hộ và huấn luyện
            await Assert.ThrowsAsync<BusinessException>(() => svc.IssuePpeAsync(new PpeIssue { EmployeeId = emp.Id, Item = "Mũ", IssuedDate = today, ExpiryDate = today.AddDays(-1) }));
            var ppe = await svc.IssuePpeAsync(new PpeIssue { EmployeeId = emp.Id, Item = "Giày bảo hộ", IssuedDate = today.AddDays(-300), ExpiryDate = today.AddDays(5) });
            Assert.Contains(await svc.DueAsync(today), d => d.Group == "Bảo hộ" && d.Title.Contains("Giày bảo hộ"));
            await svc.ReturnPpeAsync(ppe.Id, today); Assert.DoesNotContain(await svc.DueAsync(today), d => d.Group == "Bảo hộ" && d.Title.Contains(emp.FullName));
            await svc.AddTrainingAsync(new SafetyTraining { EmployeeId = emp.Id, Course = "PCCC cơ sở", TrainedDate = today.AddYears(-2), ExpiryDate = today.AddDays(-10) });
            Assert.Contains(await svc.DueAsync(today), d => d.Group == "Huấn luyện" && d.Title.Contains(emp.FullName) && d.Level == "danger");
            await svc.AddTrainingAsync(new SafetyTraining { EmployeeId = emp.Id, Course = "pccc cơ sở", TrainedDate = today, ExpiryDate = today.AddYears(2) });    // huấn luyện lại: lần mới nhất thay thế
            Assert.DoesNotContain(await svc.DueAsync(today), d => d.Group == "Huấn luyện" && d.Title.Contains(emp.FullName));

            // giấy phép
            await Assert.ThrowsAsync<BusinessException>(() => lic.SaveAsync(new CompanyLicense { Name = "GP", IssuedDate = today, ExpiryDate = today.AddDays(-1) }));
            var gp = await lic.SaveAsync(new CompanyLicense { Name = "Giấy phép PCCC " + tag, Kind = LicenseKind.Fire, Number = "PC-1", IssuedDate = today.AddYears(-2), ExpiryDate = today.AddDays(20), AlertDays = 60 });
            Assert.Contains(await lic.DueAsync(today), l => l.Id == gp.Id);
            await Assert.ThrowsAsync<BusinessException>(() => lic.RenewAsync(gp.Id, today, today.AddDays(10), null));       // hạn mới phải sau hạn cũ
            await lic.RenewAsync(gp.Id, today, today.AddYears(3), "PC-2");
            Assert.DoesNotContain(await lic.DueAsync(today), l => l.Id == gp.Id); Assert.Equal("PC-2", gp.Number); Assert.Contains("Gia hạn", gp.Note);
        }
        finally { await tx.RollbackAsync(); }
    }
}
