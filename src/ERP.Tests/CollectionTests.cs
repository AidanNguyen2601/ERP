using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class CollectionTests
{
    private readonly ErpFixture _f;
    public CollectionTests(ErpFixture f) => _f = f;

    private static readonly DateTime D = new(2026, 6, 10);

    [Fact]
    public void Classify_OrdersStates()
    {
        var old = new DebtFollowUp { Date = D.AddDays(-10) }; var recent = new DebtFollowUp { Date = D.AddDays(-2) };
        Assert.Equal("never", CollectionService.Classify(null, null, D, 7));
        Assert.Equal("stale", CollectionService.Classify(old, null, D, 7));
        Assert.Equal("recent", CollectionService.Classify(recent, null, D, 7));
        Assert.Equal("broken", CollectionService.Classify(recent, new DebtFollowUp { PromiseDate = D.AddDays(-1) }, D, 7));
        Assert.Equal("today", CollectionService.Classify(recent, new DebtFollowUp { PromiseDate = D }, D, 7));
        Assert.Equal("promised", CollectionService.Classify(recent, new DebtFollowUp { PromiseDate = D.AddDays(3) }, D, 7));
        Assert.True(CollectionService.Rank("broken") < CollectionService.Rank("today") && CollectionService.Rank("today") < CollectionService.Rank("never") && CollectionService.Rank("stale") < CollectionService.Rank("promised"));
    }

    [Fact]
    public void Judge_KeptWhenPaid_BrokenAfterGrace()
    {
        var f = new DebtFollowUp { PromiseStatus = PromiseStatus.Open, PromiseDate = D, PromiseAmount = 1000 };
        Assert.Equal(PromiseStatus.Kept, CollectionService.Judge(f, 1000, D.AddDays(-1), 0));
        Assert.Equal(PromiseStatus.Open, CollectionService.Judge(f, 400, D, 0));
        Assert.Equal(PromiseStatus.Broken, CollectionService.Judge(f, 400, D.AddDays(1), 0));
        Assert.Equal(PromiseStatus.Open, CollectionService.Judge(f, 400, D.AddDays(1), 2));
        Assert.Equal(PromiseStatus.Kept, CollectionService.Judge(f, 1000, D.AddDays(5), 0));
        Assert.Equal(PromiseStatus.Replaced, CollectionService.Judge(new DebtFollowUp { PromiseStatus = PromiseStatus.Replaced }, 0, D, 0));
    }

    [Fact]
    public void ReminderHtml_ListsInvoices_AndEncodesName()
    {
        var html = CollectionService.ReminderHtml("A <b>&", new[] { new Invoice { Number = "HD1", DueDate = D.AddDays(-5), Total = 1000, PaidAmount = 200 } }, D);
        Assert.Contains("HD1", html); Assert.Contains("A &lt;b&gt;&amp;", html); Assert.Contains("800", html);
    }

    [Fact]
    public async Task Flow_PromiseThenReceipt_IsKept_AndBrokenWhenNotPaid_AndPagesRender()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<CollectionService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "TN" + tag, Name = "Khách nợ " + tag, IsCustomer = true, Email = "k@example.com" };
            var cust2 = new Partner { Code = "TM" + tag, Name = "Khách nợ hai " + tag, IsCustomer = true };
            db.AddRange(cust, cust2); await db.SaveChangesAsync();
            db.Invoices.AddRange(
                new Invoice { Number = "HD-T" + tag, Series = "T", InvoiceNo = "1", PartnerId = cust.Id, Direction = InvoiceDirection.Sales, Status = InvoiceStatus.Issued, Date = DateTime.Today.AddDays(-40), DueDate = DateTime.Today.AddDays(-10), Subtotal = 1_000_000, Total = 1_000_000 },
                new Invoice { Number = "HD-U" + tag, Series = "T", InvoiceNo = "2", PartnerId = cust2.Id, Direction = InvoiceDirection.Sales, Status = InvoiceStatus.Issued, Date = DateTime.Today.AddDays(-40), DueDate = DateTime.Today.AddDays(-5), Subtotal = 500_000, Total = 500_000 });
            await db.SaveChangesAsync();

            var w = await svc.WorklistAsync();
            Assert.Equal("never", w.First(x => x.Partner.Id == cust.Id).State); Assert.Equal(1_000_000m, w.First(x => x.Partner.Id == cust.Id).Overdue); Assert.Equal(10, w.First(x => x.Partner.Id == cust.Id).OldestDays);

            await Assert.ThrowsAsync<BusinessException>(() => svc.AddAsync(cust.Id, FollowUpChannel.Phone, FollowUpResult.Promised, null, null, 0));       // thiếu ngày và tiền
            await Assert.ThrowsAsync<BusinessException>(() => svc.AddAsync(cust.Id, FollowUpChannel.Phone, FollowUpResult.Contacted, null, DateTime.Today.AddDays(2), 100));   // có hẹn nhưng kết quả khác
            var p1 = await svc.AddAsync(cust.Id, FollowUpChannel.Phone, FollowUpResult.Promised, "Hẹn trả", DateTime.Today.AddDays(3), 600_000);
            var p2 = await svc.AddAsync(cust.Id, FollowUpChannel.Visit, FollowUpResult.Promised, "Hẹn lại", DateTime.Today.AddDays(5), 1_000_000);
            await db.Entry(p1).ReloadAsync(); Assert.Equal(PromiseStatus.Replaced, p1.PromiseStatus); Assert.Equal(PromiseStatus.Open, p2.PromiseStatus);
            Assert.Equal("promised", (await svc.WorklistAsync()).First(x => x.Partner.Id == cust.Id).State);

            // khách 2 hẹn hôm qua nhưng không trả: lỡ hẹn
            var ca = await db.CashAccounts.FirstAsync(c => c.CurrencyCode == "VND");
            var broken = await svc.AddAsync(cust2.Id, FollowUpChannel.Phone, FollowUpResult.Promised, null, DateTime.Today.AddDays(-1), 500_000, DateTime.Today.AddDays(-3));
            Assert.Equal(1, await svc.EvaluateAsync()); await db.Entry(broken).ReloadAsync(); Assert.Equal(PromiseStatus.Broken, broken.PromiseStatus);

            // khách 1 trả đủ số tiền hẹn trước hạn: đúng hẹn
            db.CashVouchers.Add(new CashVoucher { Number = "PT-T" + tag, Type = CashVoucherType.Receipt, Purpose = CashPurpose.CustomerReceipt, Date = DateTime.Today, CashAccountId = ca.Id, PartnerId = cust.Id, Amount = 1_000_000, Description = "Thu nợ", Status = DocStatus.Posted });
            await db.SaveChangesAsync();
            Assert.Equal(1, await svc.EvaluateAsync()); await db.Entry(p2).ReloadAsync(); Assert.Equal(PromiseStatus.Kept, p2.PromiseStatus); Assert.Equal(1_000_000m, p2.PaidAmount);

            var st = (await svc.StatsAsync(DateTime.Today.AddDays(-7), DateTime.Today)).Sum(s => s.Kept);
            Assert.True(st >= 1);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SendReminderAsync(cust2.Id));   // chưa có email
            var rem = await svc.SendReminderAsync(cust.Id); Assert.Equal(FollowUpChannel.Email, rem.Channel);
            await svc.AssignCollectorAsync(cust.Id, (await db.Users.FirstAsync(u => u.Username == "admin")).Id);
            Assert.NotNull((await svc.WorklistAsync()).FirstOrDefault(x => x.Partner.Id == cust2.Id));
        }
        finally { await tx.RollbackAsync(); }
        var anyCust = await db.Partners.Where(p => p.IsCustomer).Select(p => p.Id).FirstAsync();
        foreach (var u in new[] { "/Collections", "/Collections?mine=true", "/Collections/Report", "/Collections/Customer/" + anyCust })
        { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
    }
}
