using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class DebtConfirmTests
{
    private readonly ErpFixture _f;
    public DebtConfirmTests(ErpFixture f) => _f = f;

    [Fact]
    public void Body_ListsInvoices_EncodesNames_AndLinkIsOptional()
    {
        var html = DebtConfirmService.BodyHtml("A <b>&", new DateTime(2026, 9, 30), 1_500_000, new[] { new Invoice { Number = "HD1", Date = new DateTime(2026, 9, 1), Total = 1_500_000 } }, "Cty X", "https://erp.test/DebtConfirmPublic/Respond/abc");
        Assert.Contains("A &lt;b&gt;&amp;", html); Assert.Contains("HD1", html); Assert.Contains("https://erp.test/DebtConfirmPublic/Respond/abc", html);
        Assert.Contains("phản hồi thư này", DebtConfirmService.BodyHtml("B", DateTime.Today, 1, Array.Empty<Invoice>(), "Cty", null));
    }

    [Fact]
    public async Task Flow_CreateSendRespond_TracksConfirmedAndDisputed()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<DebtConfirmService>(); var acc = sp.GetRequiredService<AccountingService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var a = new Partner { Code = "DA" + tag, Name = "Khách A", IsCustomer = true, Email = "a@example.test" };
            var b = new Partner { Code = "DB" + tag, Name = "Khách B", IsCustomer = true };
            db.Partners.AddRange(a, b); await db.SaveChangesAsync();
            var ar = await acc.RuleAsync(PostingCatalog.SiReceivable); var rev = await acc.RuleAsync(PostingCatalog.CnPriceReduction);
            await acc.PostAsync(DateTime.Today, "Công nợ thử A", JournalSource.Manual, null, null, new[] { new JLine(ar, 2_000_000, 0, a.Id), new JLine(rev, 0, 2_000_000) });
            await acc.PostAsync(DateTime.Today, "Công nợ thử B", JournalSource.Manual, null, null, new[] { new JLine(ar, 700_000, 0, b.Id), new JLine(rev, 0, 700_000) });

            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateBatchAsync(DateTime.Today.AddDays(5)));
            var made = await svc.CreateBatchAsync(DateTime.Today);
            var ca = made.Single(x => x.PartnerId == a.Id); var cb = made.Single(x => x.PartnerId == b.Id);
            Assert.Equal(2_000_000m, ca.OurBalance); Assert.Equal(ConfirmStatus.Draft, ca.Status);
            Assert.DoesNotContain(await svc.CreateBatchAsync(DateTime.Today), x => x.PartnerId == a.Id || x.PartnerId == b.Id);   // không lập trùng

            await svc.SendAsync(ca.Id); Assert.Equal(ConfirmStatus.Sent, ca.Status); Assert.Equal("a@example.test", ca.SentTo);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SendAsync(cb.Id));    // khách B chưa có email
            Assert.Equal(1, await db.EmailOutbox.CountAsync(m => m.ToAddresses == "a@example.test" && m.Source == "Đối chiếu công nợ"));

            // khách xác nhận qua liên kết
            Assert.Null(await svc.ByTokenAsync("khong-co"));
            await svc.RespondByTokenAsync(ca.Token, true, null, null, "Kế toán A");
            Assert.Equal(ConfirmStatus.Confirmed, ca.Status); Assert.Equal(0m, ca.Difference);
            await Assert.ThrowsAsync<BusinessException>(() => svc.RespondByTokenAsync(ca.Token, true, null, null, null));    // đã phản hồi

            // khách B báo chênh lệch
            await Assert.ThrowsAsync<BusinessException>(() => svc.RespondAsync(cb.Id, false, null, "x", null, "Điện thoại"));            // thiếu số dư
            await Assert.ThrowsAsync<BusinessException>(() => svc.RespondAsync(cb.Id, false, 600_000, null, null, "Điện thoại"));        // thiếu lý do
            await svc.RespondAsync(cb.Id, false, 600_000, "Chưa nhận lô hàng ngày 3", "Chị Lan", "Điện thoại");
            Assert.Equal(ConfirmStatus.Disputed, cb.Status); Assert.Equal(100_000m, cb.Difference);
            var sum = await svc.SummaryAsync(DateTime.Today); Assert.True(sum.Disputed >= 1 && sum.Confirmed >= 1 && sum.DisputedAmount >= 100_000m);
            await Assert.ThrowsAsync<BusinessException>(() => svc.ResolveAsync(ca.Id, "x"));      // chỉ xử lý biên bản có chênh lệch
            await Assert.ThrowsAsync<BusinessException>(() => svc.ResolveAsync(cb.Id, " "));
            await svc.ResolveAsync(cb.Id, "Đã gửi lại biên bản giao hàng"); Assert.True(cb.Resolved);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CancelAsync(cb.Id));
        }
        finally { await tx.RollbackAsync(); }
    }
}
