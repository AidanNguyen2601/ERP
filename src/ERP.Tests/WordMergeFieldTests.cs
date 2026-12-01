using System.IO.Compression;
using System.Net;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class WordMergeFieldTests
{
    private readonly ErpFixture _f;
    public WordMergeFieldTests(ErpFixture f) => _f = f;

    private static WordMergeField F(MergeFieldKind kind, string expr, string format = "none", string collection = "", string name = "X") =>
        new() { Name = name, Label = "L", Kind = kind, Expression = expr, Format = format, Collection = collection, IsActive = true };

    private static Dictionary<string, List<Dictionary<string, string>>> Rows(params (string, string)[][] rows) =>
        new() { ["Lines"] = rows.Select(r => r.ToDictionary(x => x.Item1, x => x.Item2, StringComparer.OrdinalIgnoreCase)).ToList() };

    [Fact]
    public void Formula_UsesViNumbers_AndPrecedence()
    {
        var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Qty"] = "2,00", ["Price"] = "1.250.000,50", ["Pct"] = "10" };
        string Run(string e, string fmt = "none") => MergeFieldEngine.Compute(F(MergeFieldKind.Formula, e, fmt), n => v.GetValueOrDefault(n), new Dictionary<string, List<Dictionary<string, string>>>());
        Assert.Equal("2.500.001", Run("{{Qty}} * {{Price}}", "number0"));
        Assert.Equal("2.250.000,90", Run("{{Qty}} * {{Price}} * (1 - {{Pct}} / 100)", "number2"));
        Assert.Equal("7", Run("1 + 2 * 3"));
        Assert.Equal("0", Run("{{Missing}} * 5"));
        Assert.Equal("-5", Run("-(2+3)"));
        Assert.Equal("", MergeFieldEngine.Compute(F(MergeFieldKind.Formula, "1/0"), _ => null, new Dictionary<string, List<Dictionary<string, string>>>()));
    }

    [Fact]
    public void Text_Sum_Count_AndFormats()
    {
        var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Name"] = "Công ty An", ["Total"] = "1.500.000,00", ["Date"] = "05/03/2026" };
        var rows = Rows(new[] { ("Amount", "100.000,00") }, new[] { ("Amount", "250.500,50") });
        string Run(WordMergeField f) => MergeFieldEngine.Compute(f, n => v.GetValueOrDefault(n), rows);
        Assert.Equal("CÔNG TY AN – 1.500.000 đ", Run(F(MergeFieldKind.Text, "{{Name|upper}} – {{Total|money}}")));
        Assert.Contains("triệu", MergeFieldEngine.ApplyFormat("1.500.000,00", "words"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("350.500,50", Run(F(MergeFieldKind.Sum, "Lines.Amount", "number2")));
        Assert.Equal("2", Run(F(MergeFieldKind.Count, "Lines")));
        Assert.Equal("n/a", Run(new WordMergeField { Name = "Y", Kind = MergeFieldKind.Text, Expression = "{{Nope}}", Format = "none", DefaultValue = "n/a" }));
    }

    [Fact]
    public void Apply_RowLevelThenDocumentLevel_AndValidation()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cols = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Lines"] = new List<IReadOnlyDictionary<string, string>>
            {
                new Dictionary<string, string> { ["Quantity"] = "2,00", ["UnitPrice"] = "100.000,00" },
                new Dictionary<string, string> { ["Quantity"] = "3,00", ["UnitPrice"] = "50.000,00" }
            }
        };
        var fields = new[]
        {
            F(MergeFieldKind.Formula, "{{Quantity}} * {{UnitPrice}}", "number0", "Lines", "Thanh"),
            F(MergeFieldKind.Sum, "Lines.Thanh", "number0", "", "Tong"),
            F(MergeFieldKind.Text, "Tổng {{Tong}}", "none", "", "Ghep")
        };
        fields[1].SortOrder = 1; fields[2].SortOrder = 2;
        var res = MergeFieldEngine.Apply(fields, values, cols);
        Assert.Equal("200.000", res["Lines"][0]["Thanh"]); Assert.Equal("150.000", res["Lines"][1]["Thanh"]);
        Assert.Equal("350.000", values["Tong"]); Assert.Equal("Tổng 350.000", values["Ghep"]);

        Assert.NotNull(MergeFieldEngine.Validate(F(MergeFieldKind.Text, "x", name: "1bad")));
        Assert.NotNull(MergeFieldEngine.Validate(F(MergeFieldKind.Formula, "1 +* 2")));
        Assert.NotNull(MergeFieldEngine.Validate(F(MergeFieldKind.Sum, "Lines")));
        Assert.NotNull(MergeFieldEngine.Validate(F(MergeFieldKind.Text, "x", "zzz")));
        Assert.Null(MergeFieldEngine.Validate(F(MergeFieldKind.Formula, "{{A}} / {{B}}")));
    }

    private static string DocXml(byte[] docx)
    {
        using var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        using var r = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        return r.ReadToEnd();
    }

    [Fact]
    public async Task EndToEnd_CustomFields_Starter_Upload_Generate()
    {
        if (!_f.Enabled) return;
        var tag = "WM" + Guid.NewGuid().ToString("N")[..6];
        int orderId = 0;
        await _f.WithDbAsync(async db =>
        {
            var cust = new Partner { Code = "C" + tag, Name = "Khach " + tag, IsCustomer = true }; db.Partners.Add(cust);
            var item = new Item { Code = "I" + tag, Name = "Hang " + tag, Type = ItemType.FinishedGood, Unit = "Cái" }; db.Items.Add(item);
            await db.SaveChangesAsync();
            var wh = await db.Warehouses.FirstAsync();
            var so = new SalesOrder { Number = "SO-" + tag, CustomerId = cust.Id, WarehouseId = wh.Id, Status = SoStatus.Draft, Total = 1500000 };
            so.Lines.Add(new SalesOrderLine { ItemId = item.Id, Quantity = 2, UnitPrice = 100000, DiscountPct = 10, VatRate = 10 });
            so.Lines.Add(new SalesOrderLine { ItemId = item.Id, Quantity = 3, UnitPrice = 50000, DiscountPct = 0, VatRate = 10 });
            db.SalesOrders.Add(so); await db.SaveChangesAsync(); orderId = so.Id; return 0;
        });
        var admin = await _f.LoginAsync("admin");
        string fn = "ThanhTien" + tag, tn = "TongTien" + tag, gn = "GhepTen" + tag;
        try
        {
            async Task Save(string name, int kind, string expr, string fmt, string coll, int order) =>
                Assert.Equal(HttpStatusCode.Redirect, (await _f.PostAsync(admin, "/DocTemplates/Fields", "/DocTemplates/SaveField", ("Id", "0"), ("SourceType", "SalesOrder"), ("Name", name), ("Label", "Trường " + name), ("Kind", kind.ToString()),
                    ("Expression", expr), ("Format", fmt), ("Collection", coll), ("DefaultValue", ""), ("SortOrder", order.ToString()), ("IsActive", "true"))).StatusCode);
            await Save(fn, 1, "{{Quantity}} * {{UnitPrice}} * (1 - {{DiscountPct}} / 100)", "number0", "Lines", 1);
            await Save(tn, 2, "Lines." + fn, "number0", "", 2);
            await Save(gn, 0, "{{Customer.Name}} / {{Number}}", "upper", "", 3);

            // trùng tên hoặc biểu thức sai bị từ chối
            var dup = await _f.PostAsync(admin, "/DocTemplates/Fields", "/DocTemplates/SaveField", ("Id", "0"), ("SourceType", "SalesOrder"), ("Name", fn), ("Label", "x"), ("Kind", "1"), ("Expression", "1+1"), ("Format", "none"));
            Assert.Contains("/DocTemplates/Fields", dup.Headers.Location!.ToString());
            Assert.Equal(1, await _f.WithDbAsync(db => db.WordMergeFields.CountAsync(x => x.Name == fn)));

            // trang xem trước liệt kê trường tùy chỉnh kèm giá trị
            var preview = WebUtility.HtmlDecode(await admin.GetStringAsync($"/DocTemplates?sourceType=SalesOrder&recordId={orderId}"));
            Assert.Contains("{{" + tn + "}}", preview); var at = preview.IndexOf("{{" + tn + "}}"); Assert.True(preview.Substring(at, 400).Contains("330.000"), preview.Substring(at, 400)); Assert.Contains("KHACH " + tag.ToUpper() + " / SO-" + tag.ToUpper(), preview.ToUpper());

            // thử trường (chưa lưu)
            var tok = ErpFixture.Token(await admin.GetStringAsync("/DocTemplates/Fields?sourceType=SalesOrder"));
            var t = await admin.PostAsync("/DocTemplates/TestField", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = tok, ["sourceType"] = "SalesOrder", ["recordId"] = orderId.ToString(), ["Kind"] = "1", ["Expression"] = "{{Total}} / 1000", ["Format"] = "number0", ["Name"] = "T" }));
            Assert.Equal(HttpStatusCode.OK, t.StatusCode); Assert.Contains("1.500", await t.Content.ReadAsStringAsync());
            var bad = await admin.PostAsync("/DocTemplates/TestField", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = tok, ["sourceType"] = "SalesOrder", ["recordId"] = orderId.ToString(), ["Kind"] = "1", ["Expression"] = "1 +* 2", ["Name"] = "T" }));
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

            // tệp Word khởi tạo: tải về và lưu thành mẫu
            var starter = await admin.GetByteArrayAsync("/DocTemplates/Starter?sourceType=SalesOrder");
            WordMergeService.Validate(starter);
            var tokens = WordMergeService.ExtractTokens(starter);
            Assert.Contains("Number", tokens); Assert.Contains(tn, tokens); Assert.Contains(fn, tokens);
            var save = await _f.PostAsync(admin, "/DocTemplates", "/DocTemplates/SaveStarter", ("sourceType", "SalesOrder"), ("name", "Mau " + tag));
            Assert.Equal(HttpStatusCode.Redirect, save.StatusCode);
            var tid = await _f.WithDbAsync(db => db.WordDocumentTemplates.Where(x => x.Name == "Mau " + tag).Select(x => x.Id).FirstAsync());

            // tải về → sửa (thêm field khác) → tải lên lại: dùng chính tệp khởi tạo cộng thêm một mã tùy ý
            var edited = ReplaceInDocx(starter, "Ghi chú:", "Ghi chú {{Ngu" + tag + "}}:");
            var mp = new MultipartFormDataContent { { new ByteArrayContent(edited), "file", "mau-sua.docx" } };
            var editPage = await admin.GetStringAsync($"/DocTemplates/Edit/{tid}");
            mp.Add(new StringContent(ErpFixture.Token(editPage)), "__RequestVerificationToken");
            var rep = await admin.PostAsync($"/DocTemplates/Replace/{tid}", mp);
            Assert.Equal(HttpStatusCode.Redirect, rep.StatusCode);
            Assert.Equal(2, await _f.WithDbAsync(db => db.WordDocumentTemplates.Where(x => x.Id == tid).Select(x => x.Version).FirstAsync()));
            var after = WebUtility.HtmlDecode(await admin.GetStringAsync($"/DocTemplates/Edit/{tid}"));
            Assert.Contains("{{Ngu" + tag + "}}", after); Assert.Contains("Phiên bản 2", after);

            // tạo tài liệu: mọi mã có sẵn và tùy chỉnh được điền, mã lạ giữ nguyên
            var gen = await _f.PostAsync(admin, $"/DocTemplates/Generate?templateId={tid}", "/DocTemplates/CreateDocument", ("templateId", tid.ToString()), ("recordId", orderId.ToString()));
            Assert.Equal(HttpStatusCode.OK, gen.StatusCode);
            var xml = WebUtility.HtmlDecode(DocXml(await gen.Content.ReadAsByteArrayAsync()));
            Assert.Contains("SO-" + tag, xml); Assert.Contains("330.000", xml); Assert.Contains("180.000", xml); Assert.Contains("150.000", xml);
            Assert.DoesNotContain("{{Number}}", xml); Assert.DoesNotContain("{{" + tn + "}}", xml); Assert.Contains("{{Ngu" + tag + "}}", xml);
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.WordMergeFields.Where(x => x.Name.EndsWith(tag)).ExecuteDeleteAsync();
                await db.WordDocumentTemplates.Where(x => x.Name == "Mau " + tag).ExecuteDeleteAsync();
                await db.SalesOrderLines.Where(l => l.SalesOrder!.Number == "SO-" + tag).ExecuteDeleteAsync();
                await db.SalesOrders.Where(s => s.Number == "SO-" + tag).ExecuteDeleteAsync();
                await db.Items.Where(i => i.Code == "I" + tag).ExecuteDeleteAsync();
                await db.Partners.Where(p => p.Code == "C" + tag).ExecuteDeleteAsync();
                return 0;
            });
        }
    }

    private static byte[] ReplaceInDocx(byte[] docx, string find, string replace)
    {
        using var src = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        using var ms = new MemoryStream();
        using (var dst = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var e in src.Entries)
            {
                using var rd = new StreamReader(e.Open()); var text = rd.ReadToEnd();
                if (e.FullName == "word/document.xml") text = text.Replace(find, replace);
                var ne = dst.CreateEntry(e.FullName); using var w = new StreamWriter(ne.Open(), new System.Text.UTF8Encoding(false)); w.Write(text);
            }
        return ms.ToArray();
    }

    [Fact]
    public async Task FieldsPage_RendersInEnglish()
    {
        if (!_f.Enabled) return;
        var c = await _f.LoginAsync("admin");
        try
        {
            await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
            var html = WebUtility.HtmlDecode(await c.GetStringAsync("/DocTemplates/Fields"));
            Assert.Contains("Custom merge fields", html); Assert.Contains("Result format", html);
            Assert.Contains("Start from a starter template", WebUtility.HtmlDecode(await c.GetStringAsync("/DocTemplates")));
        }
        finally { await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/")); }
    }

    [Fact]
    public async Task Fields_AreForManagersOnly()
    {
        if (!_f.Enabled) return;
        var sx = await _f.LoginAsync("sanxuat");
        Assert.Equal(HttpStatusCode.Found, (await sx.GetAsync("/DocTemplates/Fields")).StatusCode);
        var sales = await _f.LoginAsync("kinhdoanh");
        Assert.Equal(HttpStatusCode.Found, (await sales.GetAsync("/DocTemplates/Starter?sourceType=ProductionOrder")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/DocTemplates/Starter?sourceType=SalesOrder")).StatusCode);
    }
}
