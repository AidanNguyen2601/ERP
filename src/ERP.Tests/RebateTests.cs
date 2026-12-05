using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class RebateTests
{
    private readonly ErpFixture _f;
    public RebateTests(ErpFixture f) => _f = f;

    [Fact]
    public void Tiers_UseHighestReachedRate_AndPeriodsAreCalendarQuartersOrYears()
    {
        var tiers = new[] { new RebateTier { FromAmount = 100, RatePct = 1 }, new RebateTier { FromAmount = 300, RatePct = 2 }, new RebateTier { FromAmount = 0, RatePct = 0 } };
        Assert.Equal(0m, RebateService.RateFor(tiers, 50)); Assert.Equal(1m, RebateService.RateFor(tiers, 100)); Assert.Equal(1m, RebateService.RateFor(tiers, 299)); Assert.Equal(2m, RebateService.RateFor(tiers, 1000));
        var (f, t, l) = RebateService.PeriodOf(RebatePeriod.Quarter, new DateTime(2026, 11, 20)); Assert.Equal(new DateTime(2026, 10, 1), f); Assert.Equal(new DateTime(2026, 12, 31), t); Assert.Equal("2026-Q4", l);
        var (f2, t2, l2) = RebateService.PeriodOf(RebatePeriod.Year, new DateTime(2026, 3, 5)); Assert.Equal(new DateTime(2026, 1, 1), f2); Assert.Equal(new DateTime(2026, 12, 31), t2); Assert.Equal("2026", l2);
    }

    [Fact]
    public async Task Flow_AccrueThenSettle_PostsExpenseThenIssuesCreditNote()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<RebateService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "RB" + tag, Name = "Đại lý chiết khấu", IsCustomer = true };
            db.Partners.Add(cust); await db.SaveChangesAsync();
            Invoice Inv(string no, decimal sub) => new() { Number = "HD-R" + tag + no, Series = "R", InvoiceNo = no, PartnerId = cust.Id, Direction = InvoiceDirection.Sales, Status = InvoiceStatus.Issued, Date = DateTime.Today, DueDate = DateTime.Today.AddDays(30), Subtotal = sub, VatAmount = sub / 10, Total = sub * 1.1m,
                Lines = { new InvoiceLine { Description = "Bao bì", Quantity = 1, UnitPrice = sub, Amount = sub, VatRate = 10, VatAmount = sub / 10 } } };
            db.Invoices.AddRange(Inv("1", 150_000_000), Inv("2", 200_000_000)); await db.SaveChangesAsync();

            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveProgramAsync(new RebateProgram { Name = "Rỗng" }, new List<(decimal, decimal)>()));
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveProgramAsync(new RebateProgram { Name = "Trùng bậc" }, new List<(decimal, decimal)> { (100, 1), (100, 2) }));
            var prog = await svc.SaveProgramAsync(new RebateProgram { Name = "Quý " + tag, Period = RebatePeriod.Quarter, PartnerId = cust.Id, ValidFrom = DateTime.Today.AddYears(-1) }, new List<(decimal, decimal)> { (100_000_000, 1), (300_000_000, 2) });

            var (label, from, to, rows) = await svc.PreviewAsync(prog.Id, DateTime.Today);
            var row = Assert.Single(rows); Assert.Equal(350_000_000m, row.Sales); Assert.Equal(2m, row.RatePct); Assert.Equal(7_000_000m, row.Amount); Assert.False(row.Exists);

            var made = await svc.AccrueAsync(prog.Id, DateTime.Today);
            var a = Assert.Single(made); Assert.Equal(7_000_000m, a.Amount); Assert.Equal(RebateStatus.Accrued, a.Status);
            Assert.Empty(await svc.AccrueAsync(prog.Id, DateTime.Today));    // không trích trước hai lần
            var accrual = await db.JournalEntries.Include(j => j.Lines).FirstAsync(j => j.Id == a.AccrualJournalId);
            Assert.Equal(7_000_000m, accrual.Lines.Sum(l => l.Debit)); Assert.Equal(accrual.Lines.Sum(l => l.Debit), accrual.Lines.Sum(l => l.Credit));

            var settled = await svc.SettleAsync(a.Id, DateTime.Today);
            Assert.Equal(RebateStatus.Settled, settled.Status); Assert.False(string.IsNullOrEmpty(settled.CreditNotes));
            var notes = await db.SalesCreditNotes.Where(n => n.CustomerId == cust.Id).ToListAsync();
            Assert.Equal(7_000_000m, notes.Sum(n => n.Subtotal)); Assert.All(notes, n => { Assert.Equal(CreditNoteKind.PriceReduction, n.Kind); Assert.StartsWith(RebateService.NotePrefix, n.Reason); });
            Assert.Equal(350_000_000m, await svc.NetSalesAsync(cust.Id, from, to));    // chiết khấu đã chi không làm giảm doanh số tính chiết khấu
            await Assert.ThrowsAsync<BusinessException>(() => svc.SettleAsync(a.Id, DateTime.Today));
            await Assert.ThrowsAsync<BusinessException>(() => svc.CancelAsync(a.Id));
        }
        finally { await tx.RollbackAsync(); }
    }
}
