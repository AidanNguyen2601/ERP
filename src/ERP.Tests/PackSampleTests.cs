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
public class PackSampleTests
{
    private readonly ErpFixture _f;
    public PackSampleTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Flow_RejectRemake_ThenApprove_StatsAndGate_AndPagesRender()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<PackSampleService>(); var pack = sp.GetRequiredService<PackagingService>(); var set = sp.GetRequiredService<SettingsService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "MA" + tag, Name = "Khách mẫu", IsCustomer = true }; var other = new Partner { Code = "MB" + tag, Name = "Khách khác", IsCustomer = true };
            var flute = new PackFlute { Code = "M" + tag, Name = "Sóng", MediumLayers = 1, TakeUp = 1.3m };
            var liner = new PackPaper { Code = "ML" + tag, Name = "Mặt", Role = PaperRole.Liner, Gsm = 150, PricePerKg = 10000 }; var medium = new PackPaper { Code = "MM" + tag, Name = "Sóng", Role = PaperRole.Medium, Gsm = 100, PricePerKg = 9000 };
            db.AddRange(cust, other, flute, liner, medium); await db.SaveChangesAsync();
            var quote = new PackQuote { Number = "BGB-M" + tag, CustomerId = cust.Id, ProductName = "Thùng mẫu", FluteId = flute.Id, LinerPaperId = liner.Id, MediumPaperId = medium.Id, Quantity = 1000 };
            db.PackQuotes.Add(quote); await db.SaveChangesAsync();

            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateAsync(new PackSample { CustomerId = other.Id, QuoteId = quote.Id, ProductName = "x" }));   // báo giá của khách khác
            var s1 = await svc.CreateAsync(new PackSample { CustomerId = cust.Id, QuoteId = quote.Id, ProductName = "", Date = DateTime.Today.AddDays(-10), DueDate = DateTime.Today.AddDays(-5) });
            Assert.StartsWith("MAU", s1.Number); Assert.Equal("Thùng mẫu", s1.ProductName); Assert.True(s1.Late);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SendAsync(s1.Id, DateTime.Today));            // chưa làm xong
            await svc.MadeAsync(s1.Id, DateTime.Today.AddDays(-8), 200_000); await svc.SendAsync(s1.Id, DateTime.Today.AddDays(-7));
            await Assert.ThrowsAsync<BusinessException>(() => svc.RejectAsync(s1.Id, DateTime.Today.AddDays(-6), " ", true));   // thiếu lý do
            await Assert.ThrowsAsync<BusinessException>(() => svc.ApproveAsync(s1.Id, DateTime.Today, "A", null));             // thiếu thông số chuẩn
            var s2 = await svc.RejectAsync(s1.Id, DateTime.Today.AddDays(-6), "Màu in nhạt", true);
            Assert.NotNull(s2); Assert.Equal(2, s2!.Revision); Assert.Equal(s1.Id, s2.ParentId); Assert.Equal(SampleStatus.Requested, s2.Status); Assert.Contains("Màu in nhạt", s2.Note);
            Assert.False(await svc.HasApprovedAsync(quote.Id));

            // chặn chuyển đơn khi bật yêu cầu mẫu được duyệt
            await set.SetAsync("Pack.RequireApprovedSample", "true");
            var ex = await Assert.ThrowsAsync<BusinessException>(() => pack.ConvertAsync(quote)); Assert.Contains("mẫu được khách duyệt", ex.Message);

            await svc.MadeAsync(s2.Id, DateTime.Today.AddDays(-4), 150_000); await svc.SendAsync(s2.Id, DateTime.Today.AddDays(-3));
            await svc.ApproveAsync(s2.Id, DateTime.Today.AddDays(-1), "Anh Bình", "Mặt in 4 màu, sóng B, 400×300×250");
            Assert.True(await svc.HasApprovedAsync(quote.Id));
            var ex2 = await Record.ExceptionAsync(() => pack.ConvertAsync(quote)); Assert.False(ex2 is BusinessException b && b.Message.Contains("mẫu được khách duyệt"));   // qua cổng mẫu
            await Assert.ThrowsAsync<BusinessException>(() => svc.CancelAsync(s2.Id));   // đã duyệt thì không hủy

            var st = await svc.StatsAsync(DateTime.Today.AddDays(-30), DateTime.Today);
            Assert.Equal(2, st.Total); Assert.Equal(1, st.Approved); Assert.Equal(1, st.Rejected); Assert.Equal(0m, st.FirstTimeApprovalPct); Assert.Equal(5m, st.AvgLeadDays); Assert.Equal(350_000m, st.Cost);
        }
        finally { await tx.RollbackAsync(); }
        var anyId = await db.PackSamples.Select(x => (int?)x.Id).FirstOrDefaultAsync();
        foreach (var u in new[] { "/PackSamples", "/PackSamples/Edit" }.Concat(anyId == null ? Array.Empty<string>() : new[] { "/PackSamples/Details/" + anyId }))
        { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
    }
}
