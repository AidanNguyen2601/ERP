using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class NewFeaturesSeedTests
{
    private readonly ErpFixture _f;
    public NewFeaturesSeedTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task DemoData_IsLoaded_ForEveryNewFeature()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await _f.WithDbAsync(async db =>
        {
            Assert.True(await db.ExpenseAdvances.AnyAsync(), "Tạm ứng");
            Assert.True(await db.ExpenseClaims.AnyAsync(c => c.Status == ClaimStatus.Paid), "Bản kê đã chi");
            Assert.True(await db.ExpenseClaims.AnyAsync(c => c.Status == ClaimStatus.Approved), "Bản kê chờ chi");
            Assert.True(await db.ExpenseClaims.AnyAsync(c => c.Status == ClaimStatus.Submitted), "Bản kê chờ duyệt");
            Assert.True(await db.RebatePrograms.Include(p => p.Tiers).AnyAsync(p => p.Tiers.Count >= 2), "Chương trình rebate");
            Assert.True(await db.SafetyIncidents.AnyAsync(i => i.Status == IncidentStatus.Open), "Sự cố đang mở");
            Assert.True(await db.FireEquipments.CountAsync() >= 5, "Thiết bị PCCC");
            Assert.True(await db.PpeIssues.AnyAsync() && await db.SafetyTrainings.AnyAsync(), "Bảo hộ / huấn luyện");
            Assert.True(await db.CompanyLicenses.CountAsync() >= 4, "Giấy phép");
            Assert.True(await db.DockDoors.CountAsync() >= 3, "Cửa kho");
            Assert.True(await db.DockAppointments.AnyAsync(a => a.Status == DockStatus.Completed), "Lịch sử giao nhận");
            Assert.True(await db.DockAppointments.AnyAsync(a => a.Status == DockStatus.Booked && a.Start > DateTime.Now), "Lịch sắp tới");
            return 0;
        });
    }
}
