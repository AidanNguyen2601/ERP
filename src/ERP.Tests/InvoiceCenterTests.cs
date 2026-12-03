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
public class InvoiceCenterTests
{
    private readonly ErpFixture _f;
    public InvoiceCenterTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Menu_HasInvoiceManagementEntries()
    {
        var keys = Menu.Groups.First(g => g.Key == "invoices").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "inv-cfg-out", "inv-cfg-in", "inv-series", "inv-purchase", "inv-sales", "inv-import", "inv-export", "inv-history" }) Assert.Contains(k, keys);
    }

    [Fact]
    public async Task AllInvoiceManagementPages_Render_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var p in new[] { "/InvoiceCenter/Providers?direction=out", "/InvoiceCenter/Providers?direction=in", "/InvoiceCenter/Series", "/InvoiceCenter/Imports", "/Invoices?direction=Purchase&trade=Domestic", "/Invoices?direction=Sales&trade=Domestic", "/Invoices?direction=Purchase&trade=Import", "/Invoices?direction=Sales&trade=Export",
            "/Invoices/Create?direction=Purchase&trade=Import", "/Invoices/Create?direction=Sales&trade=Export" })
        { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        Assert.Contains("Hóa đơn nhập khẩu", WebUtility.HtmlDecode(await admin.GetStringAsync("/Invoices?direction=Purchase&trade=Import")));
        Assert.Contains("Số tờ khai hải quan", WebUtility.HtmlDecode(await admin.GetStringAsync("/Invoices/Create?direction=Sales&trade=Export")));
        foreach (var u in new[] { "thukho", "kinhdoanh" })
        {
            var c = await _f.LoginAsync(u);
            foreach (var p in new[] { "/InvoiceCenter/Series", "/InvoiceCenter/Imports", "/InvoiceCenter/Providers?direction=in" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        }
    }

    [Fact]
    public async Task ImportAndExportInvoices_RequireCustoms_AndAreFilteredByTrade()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var (vendor, customer) = await _f.WithDbAsync(async db =>
        {
            var v = new Partner { Code = "VN" + tag, Name = "NCC nhap khau " + tag, IsVendor = true }; var c = new Partner { Code = "KX" + tag, Name = "KH xuat khau " + tag, IsCustomer = true }; db.Partners.AddRange(v, c); await db.SaveChangesAsync(); return (v.Id, c.Id);
        });
        try
        {
            Task<HttpResponseMessage> Save(string direction, string trade, int partner, string customs) => _f.PostAsync(admin, $"/Invoices/Create?direction={direction}&trade={trade}", "/Invoices/Save", ("Direction", direction), ("TradeType", trade), ("PartnerId", partner.ToString()),
                ("Date", DateTime.Today.ToString("yyyy-MM-dd")), ("DueDate", DateTime.Today.AddDays(30).ToString("yyyy-MM-dd")), ("CurrencyCode", "VND"), ("ExchangeRate", "1"), ("CustomsDeclarationNo", customs), ("TradeCountry", "Nhat Ban"), ("Incoterms", "CIF"), ("Series", "NK" + tag[..3]), ("InvoiceNo", "N" + tag),
                ("Lines[0].Description", "Hang nhap " + tag), ("Lines[0].Quantity", "2"), ("Lines[0].UnitPrice", "500000"), ("Lines[0].VatRate", "8"));
            // thiếu số tờ khai: không lưu
            var bad = await Save("Purchase", "Import", vendor, "");
            Assert.Equal(HttpStatusCode.OK, bad.StatusCode);
            Assert.False(await _f.WithDbAsync(db => db.Invoices.AnyAsync(i => i.PartnerId == vendor)));
            var ok = await Save("Purchase", "Import", vendor, "TK-" + tag); Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
            var inv = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.PartnerId == vendor));
            Assert.Equal(InvoiceTrade.Import, inv.TradeType); Assert.Equal("TK-" + tag, inv.CustomsDeclarationNo); Assert.Equal("CIF", inv.Incoterms); Assert.Equal(1_000_000m, inv.Subtotal);
            Assert.Contains("TK-" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/Invoices/Details/{inv.Id}")));
            Assert.Contains("NCC nhap khau " + tag, WebUtility.HtmlDecode(await admin.GetStringAsync("/Invoices?direction=Purchase&trade=Import&unpaid=false")));
            Assert.DoesNotContain("NCC nhap khau " + tag, WebUtility.HtmlDecode(await admin.GetStringAsync("/Invoices?direction=Purchase&trade=Domestic")));
            // xuất khẩu
            var ex = await Save("Sales", "Export", customer, "XK-" + tag); Assert.Equal(HttpStatusCode.Redirect, ex.StatusCode);
            Assert.Equal(InvoiceTrade.Export, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.PartnerId == customer))).TradeType);
            Assert.Contains("KH xuat khau " + tag, WebUtility.HtmlDecode(await admin.GetStringAsync("/Invoices?direction=Sales&trade=Export")));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                var ids = await db.Invoices.Where(i => i.PartnerId == vendor || i.PartnerId == customer).Select(i => i.Id).ToListAsync();
                await db.InvoiceLines.Where(l => ids.Contains(l.InvoiceId)).ExecuteDeleteAsync(); await db.Invoices.Where(i => ids.Contains(i.Id)).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == vendor || p.Id == customer).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task SeriesDeclaration_AssignsNumbersInRange_AndBlocksWhenExhausted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..4].ToUpper(); var series = "9T" + tag;
        int partnerId = 0; var invIds = new List<int>();
        try
        {
            partnerId = await _f.WithDbAsync(async db => { var p = new Partner { Code = "KS" + tag, Name = "KH ky hieu " + tag, IsCustomer = true }; db.Partners.Add(p); await db.SaveChangesAsync(); return p.Id; });
            Task<HttpResponseMessage> Save(int from, int to, bool def = true) => _f.PostAsync(admin, "/InvoiceCenter/Series", "/InvoiceCenter/SeriesSave", ("Series", series), ("TemplateCode", "1"), ("Name", "HD GTGT"), ("FromNo", from.ToString()), ("ToNo", to.ToString()), ("ValidFrom", DateTime.Today.ToString("yyyy-MM-dd")), ("Status", "Active"), ("IsDefault", def ? "true" : "false"));
            Assert.Equal(HttpStatusCode.Redirect, (await Save(700, 701)).StatusCode);
            Assert.Contains(series.ToLowerInvariant(), WebUtility.HtmlDecode(await admin.GetStringAsync("/InvoiceCenter/Series")).ToLowerInvariant());
            // dải số trùng với khai báo đang dùng bị từ chối
            await Save(701, 710, false);
            Assert.Equal(1, await _f.WithDbAsync(db => db.InvoiceSeriesDecls.CountAsync(s => s.Series == series)));
            Assert.Equal(series, await Scoped(async (sp, db) => (await sp.GetRequiredService<InvoiceCenterService>().DefaultSeriesAsync())!.Series));

            async Task<Invoice> Issue()
            {
                var id = await _f.WithDbAsync(async db =>
                {
                    var inv = new Invoice { Direction = InvoiceDirection.Sales, Number = "HDK-" + Guid.NewGuid().ToString("N")[..8], Date = DateTime.Today, DueDate = DateTime.Today.AddDays(30), PartnerId = partnerId };
                    inv.Lines.Add(new InvoiceLine { Description = "Dich vu " + tag, Quantity = 1, UnitPrice = 100_000, VatRate = 10 }); InvoiceService.Recalc(inv); db.Invoices.Add(inv); await db.SaveChangesAsync(); return inv.Id;
                });
                invIds.Add(id);
                return await Scoped(async (sp, db) => { var inv = await db.Invoices.Include(i => i.Lines).FirstAsync(i => i.Id == id); await sp.GetRequiredService<InvoiceService>().IssueAsync(inv); return inv; });
            }
            var a = await Issue(); Assert.Equal(series, a.Series); Assert.Equal("0000700", a.InvoiceNo);
            var b = await Issue(); Assert.Equal("0000701", b.InvoiceNo);
            // hết dải số: chặn phát hành
            var ex = await Assert.ThrowsAsync<BusinessException>(Issue); Assert.Contains("dùng hết dải số", ex.Message);
            Assert.Contains("0000701", WebUtility.HtmlDecode(await admin.GetStringAsync("/InvoiceCenter/Series")));
            // đã phát hành hóa đơn: không xóa được khai báo
            var decl = await _f.WithDbAsync(db => db.InvoiceSeriesDecls.AsNoTracking().FirstAsync(s => s.Series == series));
            await _f.PostAsync(admin, "/InvoiceCenter/Series", $"/InvoiceCenter/SeriesDelete/{decl.Id}");
            Assert.True(await _f.WithDbAsync(db => db.InvoiceSeriesDecls.AnyAsync(s => s.Id == decl.Id)));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.InvoiceSeriesDecls.Where(s => s.Series == series).ExecuteDeleteAsync();
                var invs = await db.Invoices.Where(i => i.PartnerId == partnerId).Select(i => new { i.Id, i.Number, i.JournalEntryId }).ToListAsync();
                var jes = invs.Where(i => i.JournalEntryId != null).Select(i => i.JournalEntryId!.Value).ToList();
                await db.JournalLineCounters.Where(c => jes.Contains(c.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalLines.Where(l => jes.Contains(l.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalEntries.Where(j => jes.Contains(j.Id)).ExecuteDeleteAsync();
                var ids = invs.Select(i => i.Id).ToList();
                await db.InvoiceLines.Where(l => ids.Contains(l.InvoiceId)).ExecuteDeleteAsync(); await db.Invoices.Where(i => ids.Contains(i.Id)).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == partnerId).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task ImportHistory_ListsBatches_CreatesDrafts_AndParsesJson()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper(); var tax = "0" + Random.Shared.Next(100000000, 999999999);
        int vendor = 0, batchId = 0;
        try
        {
            vendor = await _f.WithDbAsync(async db => { var p = new Partner { Code = "VI" + tag, Name = "NCC nhap " + tag, IsVendor = true, TaxCode = tax }; db.Partners.Add(p); await db.SaveChangesAsync(); return p.Id; });
            var rows = new List<InvoiceCenterService.ImportRow>
            {
                new("H" + tag + "1", DateTime.Today.AddDays(-3), "1C26TAB", tax, "NCC nhap " + tag, 1_000_000, 100_000),
                new("H" + tag + "2", DateTime.Today.AddDays(-2), "1C26TAB", "9999999999", "NCC la " + tag, 500_000, 50_000)
            };
            var batch = await Scoped(async (sp, db) => await sp.GetRequiredService<InvoiceCenterService>().ImportAsync(InvoiceDirection.Purchase, rows, 1, "file", "bang_ke_" + tag + ".xlsx"));
            batchId = batch.Id; Assert.Equal(2, batch.NewRows); Assert.Equal(3, batch.TotalRows); Assert.Equal(1, batch.SkippedRows);
            // nhập lại cùng dữ liệu: cập nhật, không nhân đôi
            var again = await Scoped(async (sp, db) => await sp.GetRequiredService<InvoiceCenterService>().ImportAsync(InvoiceDirection.Purchase, rows, 0, "file", "bang_ke_lai.xlsx"));
            Assert.Equal(0, again.NewRows); Assert.Equal(2, again.UpdatedRows);
            var hist = WebUtility.HtmlDecode(await admin.GetStringAsync("/InvoiceCenter/Imports"));
            Assert.Contains("bang_ke_" + tag + ".xlsx", hist);
            var detail = WebUtility.HtmlDecode(await admin.GetStringAsync($"/InvoiceCenter/ImportDetails/{again.Id}"));   // các dòng thuộc lần nhập gần nhất
            Assert.Contains("H" + tag + "1", detail); Assert.Contains("Chưa có", detail);

            // tạo hóa đơn mua nháp: chỉ dòng khớp nhà cung cấp theo mã số thuế
            var res = await Scoped(async (sp, db) => await sp.GetRequiredService<InvoiceCenterService>().CreateDraftsAsync(again.Id));
            Assert.Equal(1, res.Created); Assert.Equal(1, res.NoVendor);
            var draft = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.PartnerId == vendor));
            Assert.Equal(InvoiceStatus.Draft, draft.Status); Assert.Equal(1_100_000m, draft.Total); Assert.Equal("H" + tag + "1", draft.InvoiceNo);
            Assert.Equal(0, (await Scoped(async (sp, db) => await sp.GetRequiredService<InvoiceCenterService>().CreateDraftsAsync(again.Id))).Created);   // không tạo trùng
            // xóa lần nhập: giữ dòng đã tạo hóa đơn
            await _f.PostAsync(admin, "/InvoiceCenter/Imports", $"/InvoiceCenter/DeleteBatch/{again.Id}");
            Assert.True((await _f.WithDbAsync(db => db.InvoiceImportBatches.AsNoTracking().FirstAsync(b => b.Id == again.Id))).IsDeleted);
            Assert.Equal(1, await _f.WithDbAsync(db => db.TaxPortalInvoices.CountAsync(p => p.BatchId == again.Id)));

            // đọc JSON từ cổng tích hợp
            var (jrows, skipped) = InvoiceCenterService.ParseJson("{\"data\":[{\"series\":\"1C26TAA\",\"invoiceNo\":\"55\",\"date\":\"2026-03-05\",\"taxCode\":\"0101\",\"name\":\"ABC\",\"subtotal\":1000,\"vat\":80},{\"invoiceNo\":\"\"}]}");
            Assert.Single(jrows); Assert.Equal(1, skipped); Assert.Equal(80m, jrows[0].Vat); Assert.Equal(new DateTime(2026, 3, 5), jrows[0].Date);
            Assert.Throws<BusinessException>(() => InvoiceCenterService.ParseJson("{\"a\":1}"));
            // cổng tích hợp chưa bật: báo lỗi rõ ràng
            await Assert.ThrowsAsync<BusinessException>(() => Scoped(async (sp, db) => await sp.GetRequiredService<InvoiceCenterService>().FetchInboundAsync(DateTime.Today.AddDays(-5), DateTime.Today)));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                var ids = await db.Invoices.Where(i => i.PartnerId == vendor).Select(i => i.Id).ToListAsync();
                await db.InvoiceLines.Where(l => ids.Contains(l.InvoiceId)).ExecuteDeleteAsync(); await db.Invoices.Where(i => ids.Contains(i.Id)).ExecuteDeleteAsync();
                await db.TaxPortalInvoices.Where(p => p.InvoiceNo.StartsWith("H" + tag)).ExecuteDeleteAsync(); await db.InvoiceImportBatches.Where(b => b.FileName != null && b.FileName.Contains(tag) || b.FileName == "bang_ke_lai.xlsx" && b.CreatedAt > DateTime.Today.AddDays(-1) && b.NewRows == 0 && b.UpdatedRows == 2).ExecuteDeleteAsync();
                await db.Partners.Where(p => p.Id == vendor).ExecuteDeleteAsync(); return 0;
            });
        }
    }
}
