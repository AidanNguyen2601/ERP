using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class WordIssueTests
{
    private readonly ErpFixture _f;
    public WordIssueTests(ErpFixture f) => _f = f;

    private async Task<(int OrderId, int TemplateId, string Tag)> SetupAsync(HttpClient admin)
    {
        var tag = "WI" + Guid.NewGuid().ToString("N")[..6];
        var orderId = await _f.WithDbAsync(async db =>
        {
            var cust = new Partner { Code = "C" + tag, Name = "Khach " + tag, IsCustomer = true, Email = tag.ToLower() + "@khach.vn" }; db.Partners.Add(cust);
            await db.SaveChangesAsync();
            var wh = await db.Warehouses.FirstAsync();
            var so = new SalesOrder { Number = "SO-" + tag, CustomerId = cust.Id, WarehouseId = wh.Id, Total = 1000000 };
            db.SalesOrders.Add(so); await db.SaveChangesAsync(); return so.Id;
        });
        Assert.Equal(HttpStatusCode.Redirect, (await _f.PostAsync(admin, "/DocTemplates", "/DocTemplates/SaveStarter", ("sourceType", "SalesOrder"), ("name", "Mau " + tag))).StatusCode);
        var tid = await _f.WithDbAsync(db => db.WordDocumentTemplates.Where(x => x.Name == "Mau " + tag).Select(x => x.Id).FirstAsync());
        return (orderId, tid, tag);
    }

    private async Task CleanAsync(string tag) => await _f.WithDbAsync(async db =>
    {
        await db.WordIssuedDocuments.Where(x => x.TemplateName == "Mau " + tag).ExecuteDeleteAsync();
        await db.EmailOutbox.Where(x => x.Subject.Contains(tag)).ExecuteDeleteAsync();
        await db.WordDocumentTemplates.Where(x => x.Name == "Mau " + tag).ExecuteDeleteAsync();
        await db.SalesOrders.Where(s => s.Number == "SO-" + tag).ExecuteDeleteAsync();
        await db.Partners.Where(p => p.Code == "C" + tag).ExecuteDeleteAsync();
        return 0;
    });

    [Fact]
    public async Task Pdf_IsIssued_Stored_AndDownloadable()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var (orderId, tid, tag) = await SetupAsync(admin);
        try
        {
            var page = await admin.GetStringAsync($"/DocTemplates/Generate?templateId={tid}");
            Assert.Contains("Tạo và tải PDF", System.Net.WebUtility.HtmlDecode(page)); Assert.DoesNotContain("Máy chủ chưa cài LibreOffice", System.Net.WebUtility.HtmlDecode(page));

            var pdf = await _f.PostAsync(admin, $"/DocTemplates/Generate?templateId={tid}", "/DocTemplates/CreateDocument", ("templateId", tid.ToString()), ("recordId", orderId.ToString()), ("format", "pdf"));
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode); Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
            Assert.StartsWith("%PDF", Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync()).Take(4).ToArray()));
            Assert.EndsWith(".pdf", pdf.Content.Headers.ContentDisposition!.FileNameStar ?? pdf.Content.Headers.ContentDisposition.FileName!.Trim('"'));

            var docx = await _f.PostAsync(admin, $"/DocTemplates/Generate?templateId={tid}", "/DocTemplates/CreateDocument", ("templateId", tid.ToString()), ("recordId", orderId.ToString()));
            Assert.Equal(HttpStatusCode.OK, docx.StatusCode); Assert.Contains("wordprocessingml", docx.Content.Headers.ContentType!.MediaType);

            var issued = await _f.WithDbAsync(db => db.WordIssuedDocuments.Where(x => x.TemplateId == tid).OrderBy(x => x.Id).Select(x => new { x.Id, x.Format, x.RecordNumber, x.RecordId }).ToListAsync());
            Assert.Equal(new[] { "pdf", "docx" }, issued.Select(x => x.Format).ToArray()); Assert.All(issued, x => Assert.Equal("SO-" + tag, x.RecordNumber));

            var list = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync($"/DocTemplates/Issued?templateId={tid}"));
            Assert.Contains("SO-" + tag, list); Assert.Contains("Mau " + tag, list);
            var dl = await admin.GetAsync($"/DocTemplates/DownloadIssued/{issued[0].Id}");
            Assert.Equal(HttpStatusCode.OK, dl.StatusCode); Assert.Equal("application/pdf", dl.Content.Headers.ContentType!.MediaType);
        }
        finally { await CleanAsync(tag); }
    }

    [Fact]
    public async Task Recipient_IsSuggested_AndEmailIsQueuedWithAttachment()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var (orderId, tid, tag) = await SetupAsync(admin);
        try
        {
            var rec = JsonDocument.Parse(await admin.GetStringAsync($"/DocTemplates/Recipient?templateId={tid}&recordId={orderId}")).RootElement.GetProperty("email").GetString();
            Assert.Equal(tag.ToLower() + "@khach.vn", rec);

            // địa chỉ sai bị từ chối, không tạo bản phát hành
            var bad = await _f.PostAsync(admin, $"/DocTemplates/Generate?templateId={tid}", "/DocTemplates/SendEmail", ("templateId", tid.ToString()), ("recordId", orderId.ToString()), ("to", "khong-hop-le"), ("attach", "pdf"));
            Assert.Equal(HttpStatusCode.Redirect, bad.StatusCode);
            Assert.Equal(0, await _f.WithDbAsync(db => db.WordIssuedDocuments.CountAsync(x => x.TemplateId == tid)));

            var ok = await _f.PostAsync(admin, $"/DocTemplates/Generate?templateId={tid}", "/DocTemplates/SendEmail", ("templateId", tid.ToString()), ("recordId", orderId.ToString()), ("to", rec + "; " + rec), ("subject", "Bao gia " + tag), ("body", "Xin chao <b>"), ("attach", "pdf"));
            Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
            var mail = await _f.WithDbAsync(db => db.EmailOutbox.Where(x => x.Subject == "Bao gia " + tag).FirstAsync());
            Assert.Equal(rec, mail.ToAddresses); Assert.EndsWith(".pdf", mail.AttachmentName); Assert.NotNull(mail.AttachmentData);
            Assert.Contains("&lt;b&gt;", mail.Body);   // nội dung do người dùng nhập được mã hóa HTML
            Assert.Equal(MailStatus.NotConfigured, mail.Status);   // môi trường test chưa cấu hình SMTP → giữ trong hộp thư đi
            var issued = await _f.WithDbAsync(db => db.WordIssuedDocuments.FirstAsync(x => x.TemplateId == tid));
            Assert.Equal(rec, issued.EmailedTo); Assert.Equal(mail.Id, issued.EmailId); Assert.NotNull(issued.EmailedAt);
        }
        finally { await CleanAsync(tag); }
    }

    [Fact]
    public async Task Issued_IsRestrictedBySourceAccess()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var (orderId, tid, tag) = await SetupAsync(admin);
        try
        {
            await _f.PostAsync(admin, $"/DocTemplates/Generate?templateId={tid}", "/DocTemplates/CreateDocument", ("templateId", tid.ToString()), ("recordId", orderId.ToString()), ("format", "pdf"));
            var id = await _f.WithDbAsync(db => db.WordIssuedDocuments.Where(x => x.TemplateId == tid).Select(x => x.Id).FirstAsync());
            var sx = await _f.LoginAsync("sanxuat");   // sản xuất không được dùng đơn bán hàng
            Assert.Equal(HttpStatusCode.Found, (await sx.GetAsync($"/DocTemplates/DownloadIssued/{id}")).StatusCode);
            Assert.DoesNotContain("SO-" + tag, System.Net.WebUtility.HtmlDecode(await sx.GetStringAsync("/DocTemplates/Issued")));
            Assert.Equal(HttpStatusCode.OK, (await (await _f.LoginAsync("kinhdoanh")).GetAsync($"/DocTemplates/DownloadIssued/{id}")).StatusCode);
        }
        finally { await CleanAsync(tag); }
    }
}
