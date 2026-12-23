using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class TodayVendorScoreTests
{
    private readonly ErpFixture _f;
    public TodayVendorScoreTests(ErpFixture f) => _f = f;
    private static ClaimsPrincipal As(string role) => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role), new Claim(ClaimTypes.NameIdentifier, "1") }, "test"));

    [Fact]
    public void Scores_AreBoundedAndMonotonic()
    {
        Assert.Equal(10m, SupplierService.PriceScore(0.9m)); Assert.Equal(10m, SupplierService.PriceScore(1m)); Assert.Equal(5m, SupplierService.PriceScore(1.1m)); Assert.Equal(0m, SupplierService.PriceScore(1.5m));
        Assert.Equal(9m, SupplierService.DeliveryScore(90, null)); Assert.Equal(8m, SupplierService.DeliveryScore(100, 60)); Assert.Equal(0m, SupplierService.DeliveryScore(null, null));
        Assert.Equal(9.5m, SupplierService.QualityScore(100, 1)); Assert.Equal(0m, SupplierService.QualityScore(50, 50));
    }

    [Fact]
    public async Task AutoEvaluate_ScoresVendorsAndUpdatesGrade_OncePerPeriod()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<SupplierService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cheap = new Partner { Code = "VC" + tag, Name = "NCC rẻ", IsVendor = true }; var dear = new Partner { Code = "VD" + tag, Name = "NCC đắt", IsVendor = true };
            var item = new Item { Code = "VI" + tag, Name = "Giấy thử", Type = ItemType.Material }; var wh = await db.Warehouses.FirstAsync();
            db.AddRange(cheap, dear, item); await db.SaveChangesAsync();
            PurchaseOrder Po(Partner v, decimal price) => new() { Number = "PO" + tag + v.Code, VendorId = v.Id, WarehouseId = wh.Id, Date = DateTime.Today.AddDays(-5), ExpectedDate = DateTime.Today.AddDays(-1), Status = PoStatus.Approved, Total = price * 100, Lines = { new PurchaseOrderLine { ItemId = item.Id, Quantity = 100, UnitPrice = price } } };
            db.PurchaseOrders.AddRange(Po(cheap, 900), Po(dear, 1100)); await db.SaveChangesAsync();

            var from = DateTime.Today.AddMonths(-1); var to = DateTime.Today;
            var sc = await svc.AutoScoreAsync(cheap.Id, from, to); var sd = await svc.AutoScoreAsync(dear.Id, from, to);
            Assert.Equal(0.9m, sc.PriceIndex); Assert.Equal(10m, sc.Price); Assert.Equal(1.1m, sd.PriceIndex); Assert.Equal(5m, sd.Price);
            Assert.Null(sc.Quality); Assert.Null(sc.Delivery);       // chưa có dữ liệu kiểm tra, nhận hàng, lịch cửa kho

            var made = await svc.AutoEvaluateAllAsync("TEST-" + tag, from, to, 7, "kiểm thử");
            var ec = made.Single(e => e.PartnerId == cheap.Id); var ed = made.Single(e => e.PartnerId == dear.Id);
            Assert.Equal(10m, ec.Price); Assert.Equal(7m, ec.Quality); Assert.Equal(7m, ec.Service); Assert.StartsWith("[Tự động]", ec.Note);
            Assert.True(ec.Total > ed.Total); Assert.Equal(SupplierService.GradeOf(ec.Total), (await db.Partners.FindAsync(cheap.Id))!.Grade);
            Assert.DoesNotContain(await svc.AutoEvaluateAllAsync("TEST-" + tag, from, to, 7, "kiểm thử"), e => e.PartnerId == cheap.Id || e.PartnerId == dear.Id);   // không chấm lại cùng kỳ
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Today_ShowsExpenseConfirmSafetyLicenseAndDockWork_ByRole()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<TodayService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper(); var today = DateTime.Today;
            var emp = new Employee { Code = "TD" + tag, FullName = "NV hôm nay" }; var cust = new Partner { Code = "TK" + tag, Name = "Khách đối chiếu", IsCustomer = true };
            var wh = new Warehouse { Code = "TW" + tag, Name = "Kho" }; db.AddRange(emp, cust, wh); await db.SaveChangesAsync();
            int Count(IEnumerable<TodayTask> l, string k) => l.Where(t => t.Key == k).Sum(t => t.Count);
            var b = await svc.BuildAsync(As(AppRoles.Admin)); var bAcc = await svc.BuildAsync(As(AppRoles.Accountant));

            db.ExpenseClaims.AddRange(new ExpenseClaim { Number = "C1" + tag, EmployeeId = emp.Id, Title = "a", Status = ClaimStatus.Submitted, Total = 1 }, new ExpenseClaim { Number = "C2" + tag, EmployeeId = emp.Id, Title = "b", Status = ClaimStatus.Approved, Total = 1 });
            db.DebtConfirmations.Add(new DebtConfirmation { Number = "D" + tag, PartnerId = cust.Id, AsOfDate = today.AddDays(-20), OurBalance = 1, Status = ConfirmStatus.Sent, SentAt = today.AddDays(-10) });
            db.CompanyLicenses.Add(new CompanyLicense { Name = "GP " + tag, ExpiryDate = today.AddDays(-3) });
            db.FireEquipments.Add(new FireEquipment { Code = "PC" + tag, Location = "x", InstalledDate = today.AddDays(-90), InspectEveryDays = 30 });
            var door = new DockDoor { WarehouseId = wh.Id, Code = "D1" }; db.DockDoors.Add(door); await db.SaveChangesAsync();
            var h = DateTime.Now.AddHours(-3); if (h.Date != today) h = today.AddHours(0.5);
            db.DockAppointments.Add(new DockAppointment { Number = "L" + tag, DoorId = door.Id, Start = h, End = h.AddHours(1), Status = DockStatus.Booked }); await db.SaveChangesAsync();

            var a = await svc.BuildAsync(As(AppRoles.Admin)); var acc = await svc.BuildAsync(As(AppRoles.Accountant));
            Assert.Equal(Count(b, "expense-approve") + 1, Count(a, "expense-approve")); Assert.Equal(Count(b, "expense-pay") + 1, Count(a, "expense-pay"));
            Assert.Equal(Count(b, "confirm") + 1, Count(a, "confirm")); Assert.True(Count(a, "licenses") >= 1 && Count(a, "safety") >= 1);
            if (h.Hour >= 1 && (DateTime.Now - h).TotalMinutes > 15) Assert.True(Count(a, "dock") >= 1);
            // kế toán thanh toán nhưng không duyệt; không thấy việc an toàn
            Assert.Equal(Count(bAcc, "expense-pay") + 1, Count(acc, "expense-pay")); Assert.Equal(0, Count(acc, "expense-approve")); Assert.Equal(0, Count(acc, "safety"));
        }
        finally { await tx.RollbackAsync(); }
    }
}
