using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.ViewModels;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class ExpenseTests
{
    private readonly ErpFixture _f;
    public ExpenseTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Claim_ApproveThenPay_OffsetsAdvanceAndPostsByDepartment()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<ExpenseService>(); var cash = sp.GetRequiredService<CashService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var emp = new Employee { Code = "CP" + tag, FullName = "Nhân viên chi phí", Department = "Kinh doanh " + tag };
            db.Employees.Add(emp); await db.SaveChangesAsync();
            var ca = await db.CashAccounts.FirstAsync(c => c.CurrencyCode == "VND");
            var other = await db.Accounts.FirstAsync(a => a.Code == "3388");
            await cash.CreateAsync(new CashVoucherForm { Type = CashVoucherType.Receipt, Date = DateTime.Today, CashAccountId = ca.Id, Purpose = CashPurpose.Other, CounterAccountId = other.Id, Amount = 50_000_000, Description = "Nạp quỹ thử" });

            var adv = await svc.AdvanceAsync(emp.Id, DateTime.Today, 3_000_000, "Công tác", ca.Id);
            Assert.Equal(3_000_000m, await svc.OutstandingAsync(emp.Id));

            var claim = await svc.SaveDraftAsync(new ExpenseClaim { EmployeeId = emp.Id, Title = "Công tác Hà Nội", Date = DateTime.Today }, new[]
            {
                new ExpenseClaimLine { Description = "Vé máy bay", AccountCode = "6428", Amount = 2_500_000, ReceiptNo = "HD1" },
                new ExpenseClaimLine { Description = "Khách sạn", AccountCode = "6428", Amount = 1_500_000 },
            });
            Assert.Equal(4_000_000m, claim.Total); Assert.Equal(emp.Department, claim.Lines[0].Department);
            await Assert.ThrowsAsync<BusinessException>(() => svc.PayAsync(claim.Id, ca.Id, DateTime.Today));   // chưa duyệt
            await Assert.ThrowsAsync<BusinessException>(() => svc.ApproveAsync(claim.Id));                        // chưa gửi duyệt
            await svc.SubmitAsync(claim.Id);
            await Assert.ThrowsAsync<BusinessException>(() => svc.RejectAsync(claim.Id, " "));
            await svc.ApproveAsync(claim.Id);

            var before = await cash.BalanceAsync(ca);
            await svc.PayAsync(claim.Id, ca.Id, DateTime.Today);
            await db.Entry(claim).ReloadAsync();
            Assert.Equal(ClaimStatus.Paid, claim.Status); Assert.Equal(3_000_000m, claim.AdvanceOffset); Assert.Equal(1_000_000m, claim.NetPay);
            Assert.Equal(before - 1_000_000m, await cash.BalanceAsync(ca));
            Assert.Equal(0m, await svc.OutstandingAsync(emp.Id));
            var je = await db.JournalEntries.Include(j => j.Lines).FirstAsync(j => j.Id == claim.JournalEntryId);
            Assert.Equal(4_000_000m, je.Lines.Sum(l => l.Debit)); Assert.Equal(4_000_000m, je.Lines.Sum(l => l.Credit));
            Assert.All(je.Lines.Where(l => l.Debit > 0), l => Assert.Equal(emp.Department, l.Department));
            await Assert.ThrowsAsync<BusinessException>(() => svc.PayAsync(claim.Id, ca.Id, DateTime.Today));   // không thanh toán hai lần

            var rep = await svc.CostByDepartmentAsync(DateTime.Today, DateTime.Today);
            Assert.Equal(4_000_000m, rep.Where(r => r.Department == emp.Department).Sum(r => r.Amount));

            // chi phí chưa đến mức hết tạm ứng: tạm ứng còn dư vẫn mở
            var adv2 = await svc.AdvanceAsync(emp.Id, DateTime.Today, 5_000_000, null, ca.Id);
            var c2 = await svc.SaveDraftAsync(new ExpenseClaim { EmployeeId = emp.Id, Title = "Tiếp khách", Date = DateTime.Today }, new[] { new ExpenseClaimLine { Description = "Ăn uống", Amount = 800_000 } });
            await svc.SubmitAsync(c2.Id); await svc.ApproveAsync(c2.Id); await svc.PayAsync(c2.Id, ca.Id, DateTime.Today);
            await db.Entry(c2).ReloadAsync(); Assert.Equal(0m, c2.NetPay); Assert.Equal(4_200_000m, await svc.OutstandingAsync(emp.Id));

            // bị từ chối thì sửa và gửi lại được
            var c3 = await svc.SaveDraftAsync(new ExpenseClaim { EmployeeId = emp.Id, Title = "Mua văn phòng phẩm", Date = DateTime.Today }, new[] { new ExpenseClaimLine { Description = "Giấy in", Amount = 100_000 } });
            await svc.SubmitAsync(c3.Id); await svc.RejectAsync(c3.Id, "Thiếu hóa đơn");
            await svc.SaveDraftAsync(new ExpenseClaim { Id = c3.Id, EmployeeId = emp.Id, Title = "Mua văn phòng phẩm", Date = DateTime.Today }, new[] { new ExpenseClaimLine { Description = "Giấy in", Amount = 120_000, ReceiptNo = "HD9" } });
            await db.Entry(c3).ReloadAsync(); Assert.Equal(ClaimStatus.Draft, c3.Status); Assert.Equal(120_000m, c3.Total);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveDraftAsync(new ExpenseClaim { EmployeeId = emp.Id, Title = "x", Date = DateTime.Today }, new[] { new ExpenseClaimLine { Description = "TK sai", AccountCode = "99999", Amount = 1000 } }));
        }
        finally { await tx.RollbackAsync(); }
    }
}
