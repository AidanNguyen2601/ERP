using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class WordLibraryTests
{
    private readonly ErpFixture _f;
    public WordLibraryTests(ErpFixture f) => _f = f;

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static byte[] Docx(string paragraphsXml)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string n, string c) { using var w = new StreamWriter(zip.CreateEntry(n).Open(), new UTF8Encoding(false)); w.Write(c); }
            Add("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""");
            Add("_rels/.rels", """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>""");
            Add("word/document.xml", """<?xml version="1.0" encoding="UTF-8"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>""" + paragraphsXml + "</w:body></w:document>");
        }
        return ms.ToArray();
    }

    private static string Entry(byte[] docx, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        var e = zip.GetEntry(name); if (e == null) return "";
        using var r = new StreamReader(e.Open()); return r.ReadToEnd();
    }

    [Fact]
    public void ImageTools_ReadPngAndJpeg_AndRenderQr()
    {
        var qr = WordImageTools.QrPng("SO-2026-0001")!;
        Assert.Equal("png", qr.Extension); Assert.True(qr.WidthPx > 40); Assert.Equal(qr.WidthPx, qr.HeightPx);
        var read = WordImageTools.Read(qr.Bytes)!; Assert.Equal(qr.WidthPx, read.WidthPx);
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0, 0, 0xFF, 0xC0, 0x00, 0x0B, 8, 0x00, 0x30, 0x00, 0x40, 1, 1, 0x11, 0, 0xFF, 0xD9 };
        var j = WordImageTools.Read(jpeg)!; Assert.Equal("jpeg", j.Extension); Assert.Equal(64, j.WidthPx); Assert.Equal(48, j.HeightPx);
        Assert.Null(WordImageTools.Read(Encoding.ASCII.GetBytes("not an image at all, just text........")));
        Assert.Null(WordImageTools.QrPng(new string('x', 400)));
        var m = WordImageToken.Pattern.Match("a {{ Image : Logo | w = 80 }} b"); Assert.True(m.Success);
        var r = WordImageToken.FromMatch(m); Assert.Equal("Image", r.Kind); Assert.Equal("Logo", r.Name); Assert.Equal(80, r.Width);
    }

    [Fact]
    public void Merge_InsertsImages_AcrossSplitRuns_AndKeepsSurroundingText()
    {
        var qr = WordImageTools.QrPng("ABC-123")!;
        var docx = Docx("""<w:p><w:r><w:t xml:space="preserve">Mã: </w:t></w:r><w:r><w:t>{{QR:Num</w:t></w:r><w:r><w:t>ber}} xong</w:t></w:r></w:p><w:p><w:r><w:t>Ký: {{Image:Logo|w=60}} / {{Image:Missing}}</w:t></w:r></w:p>""");
        var logo = WordImageTools.QrPng("LOGO", 4)!;
        var images = new Dictionary<string, WordImage> { ["qr:number"] = qr, ["image:logo"] = logo };
        var svc = new WordMergeService();
        var res = svc.Merge(docx, new Dictionary<string, string> { ["Number"] = "ABC-123" }, new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>(), images);
        WordMergeService.Validate(res);
        var doc = Entry(res, "word/document.xml");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(doc, "<w:drawing>").Count);
        Assert.DoesNotContain("{{QR:", doc); Assert.DoesNotContain("{{Image:Logo", doc); Assert.Contains("{{Image:Missing}}", doc);   // ảnh không có giữ nguyên mã
        var text = string.Concat(XDocument.Parse(doc).Descendants(W + "t").Select(t => t.Value));
        Assert.Contains("Mã: ", text); Assert.Contains(" xong", text); Assert.Contains("Ký: ", text);
        Assert.Contains("media/erp1.png", Entry(res, "word/_rels/document.xml.rels")); Assert.Contains("Extension=\"png\"", Entry(res, "[Content_Types].xml"));
        using var zip = new ZipArchive(new MemoryStream(res), ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("word/media/erp1.png")); Assert.NotNull(zip.GetEntry("word/media/erp2.png"));
        Assert.Contains("cx=\"" + 60 * 9525 + "\"", doc);   // |w=60 → 60 px
        // không truyền ảnh: hành vi cũ không đổi
        var plain = svc.Merge(docx, new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>());
        Assert.Contains("{{QR:Num", Entry(plain, "word/document.xml").Replace("</w:t></w:r><w:r><w:t>", ""));
    }

    // ------------------------------------------------------------------ tích hợp
    private async Task<(int OrderId, int TemplateId, string Tag)> SetupAsync(HttpClient admin)
    {
        var tag = "WL" + Guid.NewGuid().ToString("N")[..6];
        var orderId = await _f.WithDbAsync(async db =>
        {
            var cust = new Partner { Code = "C" + tag, Name = "Khach " + tag, IsCustomer = true }; db.Partners.Add(cust); await db.SaveChangesAsync();
            var so = new SalesOrder { Number = "SO-" + tag, CustomerId = cust.Id, WarehouseId = (await db.Warehouses.FirstAsync()).Id, Total = 1000000 };
            db.SalesOrders.Add(so); await db.SaveChangesAsync(); return so.Id;
        });
        Assert.Equal(HttpStatusCode.Redirect, (await _f.PostAsync(admin, "/DocTemplates", "/DocTemplates/SaveStarter", ("sourceType", "SalesOrder"), ("name", "Mau " + tag))).StatusCode);
        var tid = await _f.WithDbAsync(db => db.WordDocumentTemplates.Where(x => x.Name == "Mau " + tag).Select(x => x.Id).FirstAsync());
        return (orderId, tid, tag);
    }

    private async Task CleanAsync(string tag) => await _f.WithDbAsync(async db =>
    {
        var ids = await db.WordDocumentTemplates.Where(x => x.Name == "Mau " + tag).Select(x => x.Id).ToListAsync();
        await db.WordTemplateVersions.Where(v => ids.Contains(v.TemplateId)).ExecuteDeleteAsync();
        await db.WordIssuedDocuments.Where(x => x.TemplateName == "Mau " + tag).ExecuteDeleteAsync();
        await db.WordDocumentTemplates.Where(x => x.Name == "Mau " + tag).ExecuteDeleteAsync();
        await db.WordAssets.Where(a => a.Name.EndsWith(tag)).ExecuteDeleteAsync();
        await db.SalesOrders.Where(s => s.Number == "SO-" + tag).ExecuteDeleteAsync();
        await db.Partners.Where(p => p.Code == "C" + tag).ExecuteDeleteAsync();
        return 0;
    });

    private static byte[] AppendParagraph(byte[] docx, string text)
    {
        using var src = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        using var ms = new MemoryStream();
        using (var dst = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var e in src.Entries)
            {
                using var rd = new StreamReader(e.Open()); var t = rd.ReadToEnd();
                if (e.FullName == "word/document.xml") t = t.Replace("<w:sectPr>", $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p><w:sectPr>");
                using var w = new StreamWriter(dst.CreateEntry(e.FullName).Open(), new UTF8Encoding(false)); w.Write(t);
            }
        return ms.ToArray();
    }

    [Fact]
    public async Task Images_Versions_Default_AndPrintButton_EndToEnd()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var (orderId, tid, tag) = await SetupAsync(admin);
        try
        {
            // thư viện ảnh
            var png = WordImageTools.QrPng("logo " + tag, 3)!.Bytes;
            var up = new MultipartFormDataContent { { new StringContent("Logo" + tag), "name" }, { new StringContent("Logo thử"), "description" }, { new ByteArrayContent(png), "file", "logo.png" } };
            up.Add(new StringContent(ErpFixture.Token(await admin.GetStringAsync("/DocTemplates/Images"))), "__RequestVerificationToken");
            Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync("/DocTemplates/UploadImage", up)).StatusCode);
            Assert.Contains("Logo" + tag, await admin.GetStringAsync("/DocTemplates/Images"));
            var badUp = new MultipartFormDataContent { { new StringContent("Bad" + tag), "name" }, { new ByteArrayContent(Encoding.ASCII.GetBytes("khong phai anh, chi la van ban dai du dai")), "file", "x.png" } };
            badUp.Add(new StringContent(ErpFixture.Token(await admin.GetStringAsync("/DocTemplates/Images"))), "__RequestVerificationToken");
            await admin.PostAsync("/DocTemplates/UploadImage", badUp);
            Assert.Equal(0, await _f.WithDbAsync(db => db.WordAssets.CountAsync(a => a.Name == "Bad" + tag)));

            // sửa mẫu: thêm ảnh + QR rồi tải lên lại → phiên bản 2, bản gốc vào lịch sử
            var original = await _f.WithDbAsync(db => db.WordDocumentTemplates.Where(x => x.Id == tid).Select(x => x.Content).FirstAsync());
            var edited = AppendParagraph(AppendParagraph(original, "QR {{QR:Number}} Ky {{Image:Logo" + tag + "|w=70}} Khac {{Image:KhongCo" + tag + "}}"), "Het");
            var mp = new MultipartFormDataContent { { new ByteArrayContent(edited), "file", "sua.docx" } };
            mp.Add(new StringContent(ErpFixture.Token(await admin.GetStringAsync($"/DocTemplates/Edit/{tid}"))), "__RequestVerificationToken");
            Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync($"/DocTemplates/Replace/{tid}", mp)).StatusCode);
            var editHtml = WebUtility.HtmlDecode(await admin.GetStringAsync($"/DocTemplates/Edit/{tid}"));
            Assert.Contains("Lịch sử phiên bản", editHtml); Assert.Contains("Image:Logo" + tag, editHtml); Assert.Contains("Chưa có ảnh này trong Thư viện ảnh", editHtml);
            var v = await _f.WithDbAsync(db => db.WordTemplateVersions.Where(x => x.TemplateId == tid).ToListAsync());
            Assert.Single(v); Assert.Equal(1, v[0].Version); Assert.Equal(original, v[0].Content);

            // tạo tài liệu: có 2 ảnh (QR + logo), mã ảnh không có giữ nguyên
            var gen = await _f.PostAsync(admin, $"/DocTemplates/Generate?templateId={tid}", "/DocTemplates/CreateDocument", ("templateId", tid.ToString()), ("recordId", orderId.ToString()), ("format", "docx"));
            Assert.Equal(HttpStatusCode.OK, gen.StatusCode);
            var output = await gen.Content.ReadAsByteArrayAsync();
            var xml = Entry(output, "word/document.xml");
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(xml, "<w:drawing>").Count); Assert.Contains("{{Image:KhongCo" + tag + "}}", xml);
            XDocument.Parse(xml);   // vẫn là XML hợp lệ

            // khôi phục phiên bản 1 → nội dung trở lại bản gốc, tạo phiên bản 3 và lưu bản 2 vào lịch sử
            var restore = await _f.PostAsync(admin, $"/DocTemplates/Edit/{tid}", $"/DocTemplates/Restore/{tid}?versionId={v[0].Id}");
            Assert.Equal(HttpStatusCode.Redirect, restore.StatusCode);
            var t = await _f.WithDbAsync(db => db.WordDocumentTemplates.FirstAsync(x => x.Id == tid));
            Assert.Equal(3, t.Version); Assert.Equal(original, t.Content);
            Assert.Equal(2, await _f.WithDbAsync(db => db.WordTemplateVersions.CountAsync(x => x.TemplateId == tid)));
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/DocTemplates/DownloadVersion/{tid}?versionId={v[0].Id}")).StatusCode);

            // mẫu mặc định + nút In / Xuất Word trên trang chi tiết đơn bán
            Assert.Equal(HttpStatusCode.Redirect, (await _f.PostAsync(admin, "/DocTemplates", $"/DocTemplates/SetDefault/{tid}")).StatusCode);
            Assert.True(await _f.WithDbAsync(db => db.WordDocumentTemplates.Where(x => x.Id == tid).Select(x => x.IsDefault).FirstAsync()));
            var page = WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesOrders/Details/{orderId}"));
            Assert.Contains("In / Xuất Word", page); Assert.Contains("Mau " + tag, page); Assert.Contains("Mặc định", page);
            var kd = WebUtility.HtmlDecode(await (await _f.LoginAsync("kinhdoanh")).GetStringAsync($"/SalesOrders/Details/{orderId}"));
            Assert.Contains("Mau " + tag, kd);   // người bán hàng dùng được mẫu của đơn bán
            Assert.Equal(HttpStatusCode.Found, (await (await _f.LoginAsync("kinhdoanh")).GetAsync("/DocTemplates/Images")).StatusCode);   // nhưng không quản lý thư viện ảnh
        }
        finally { await CleanAsync(tag); }
    }
}
