using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class PostingTests
{
    private readonly ErpFixture _f;
    public PostingTests(ErpFixture f) => _f = f;

    [Fact]
    public void Catalog_CoversPayrollFxTax_WithUniqueKeys()
    {
        var keys = PostingCatalog.AllRules.Select(r => r.Key!).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        foreach (var k in new[] { PostingCatalog.PayPayable, PostingCatalog.PayBhxh, PostingCatalog.PayBhyt, PostingCatalog.PayBhtn, PostingCatalog.PayKpcd, PostingCatalog.PayPit, PostingCatalog.PayOther,
                                  PostingCatalog.FxGain, PostingCatalog.FxLoss, PostingCatalog.TaxCitExpense, PostingCatalog.TaxCitPayable })
            Assert.NotNull(PostingCatalog.Find(k));
        foreach (var t in new[] { "payroll", "depreciation", "fx", "vat-offset", "cit", "ar-ap-offset" }) Assert.Contains(PostingCatalog.Transactions, x => x.Code == t);
    }

    [Fact]
    public async Task EveryConfigurableLine_HasUsableDefaultAccount()
    {
        if (!_f.Enabled) return;
        var codes = await _f.WithDbAsync(db => db.Accounts.Where(a => a.IsPostable && a.IsActive).Select(a => a.Code).ToListAsync());
        foreach (var r in PostingCatalog.AllRules)
        {
            if (r.Key == PostingCatalog.TaxCitExpense) continue;   // có TK dự phòng 821
            Assert.True(codes.Contains(r.DefaultCode!), $"{r.Key}: TK mặc định {r.DefaultCode} chưa có / không hạch toán được trong hệ thống tài khoản");
        }
    }

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public async Task ConditionalRules_FollowPriority_PartnerWarehouseBranch_ThenGlobalThenDefault()
    {
        if (!_f.Enabled) return;
        var tag = Guid.NewGuid().ToString("N")[..4];
        var created = new List<string> { "1561" + tag[..2] + "1", "1561" + tag[..2] + "2", "1561" + tag[..2] + "3" };
        // ba tài khoản 156x tạm cho kiểm thử (số hiệu 3–8 chữ số)
        var codes = new[] { "156" + Random.Shared.Next(10000, 29999), "156" + Random.Shared.Next(30000, 59999), "156" + Random.Shared.Next(60000, 89999) };
        int whId = 0, brId = 0, ptId = 0; var accIds = new int[3];
        await _f.WithDbAsync(async db =>
        {
            for (var i = 0; i < 3; i++) { var a = new Account { Code = codes[i], Name = "Kho thử " + i, Type = AccountType.Asset, IsPostable = true, IsActive = true }; db.Accounts.Add(a); await db.SaveChangesAsync(); accIds[i] = a.Id; }
            var co = await db.Companies.FirstAsync();
            var br = new Branch { CompanyId = co.Id, Code = "BR" + tag, Name = "CN " + tag, IsActive = true }; db.Branches.Add(br);
            var wh = new Warehouse { Code = "WH" + tag, Name = "Kho " + tag }; db.Warehouses.Add(wh);
            var pt = new Partner { Code = "PT" + tag, Name = "Doi tuong " + tag, IsCustomer = true }; db.Partners.Add(pt);
            await db.SaveChangesAsync(); brId = br.Id; whId = wh.Id; ptId = pt.Id; return 0;
        });
        try
        {
            string Key = PostingCatalog.InvGoods;
            async Task<string> Resolve(int? branch, int? wh, int? partner) => await Scoped(async (sp, db) =>
            {
                var acc = sp.GetRequiredService<AccountingService>(); using var _ = acc.Context(branch, wh, partner);
                return (await acc.RuleAccountAsync(Key)).Code;
            });
            Assert.Equal("156", (await Resolve(null, null, null))[..3]);
            var baseline = await Resolve(null, null, null);
            await _f.WithDbAsync(async db =>
            {
                db.PostingRuleConditions.Add(new PostingRuleCondition { Key = Key, Scope = PostingScope.Branch, ScopeId = brId, AccountId = accIds[0] });
                db.PostingRuleConditions.Add(new PostingRuleCondition { Key = Key, Scope = PostingScope.Warehouse, ScopeId = whId, AccountId = accIds[1] });
                db.PostingRuleConditions.Add(new PostingRuleCondition { Key = Key, Scope = PostingScope.Partner, ScopeId = ptId, AccountId = accIds[2] });
                await db.SaveChangesAsync(); return 0;
            });
            Assert.Equal(codes[0], await Resolve(brId, null, null));
            Assert.Equal(codes[1], await Resolve(brId, whId, null));           // kho thắng chi nhánh
            Assert.Equal(codes[2], await Resolve(brId, whId, ptId));            // đối tượng thắng kho
            Assert.Equal(baseline, await Resolve(null, null, null));            // không điều kiện → cấu hình chung / mặc định
            // tài khoản không đúng đầu số bị bỏ qua: đổi điều kiện đối tượng sang một TK 111
            await _f.WithDbAsync(async db =>
            {
                var cash = await db.Accounts.FirstAsync(a => a.Code.StartsWith("111") && a.IsPostable);
                var c = await db.PostingRuleConditions.FirstAsync(x => x.Key == Key && x.Scope == PostingScope.Partner && x.ScopeId == ptId); c.AccountId = cash.Id; await db.SaveChangesAsync(); return 0;
            });
            Assert.Equal(codes[1], await Resolve(brId, whId, ptId));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.PostingRuleConditions.Where(c => accIds.Contains(c.AccountId) || c.ScopeId == ptId && c.Scope == PostingScope.Partner).ExecuteDeleteAsync();
                await db.PostingRuleConditions.Where(c => c.Key == PostingCatalog.InvGoods && (c.ScopeId == brId && c.Scope == PostingScope.Branch || c.ScopeId == whId && c.Scope == PostingScope.Warehouse)).ExecuteDeleteAsync();
                await db.Accounts.Where(a => accIds.Contains(a.Id)).ExecuteDeleteAsync();
                await db.Branches.Where(b => b.Id == brId).ExecuteDeleteAsync(); await db.Warehouses.Where(w => w.Id == whId).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == ptId).ExecuteDeleteAsync();
                return 0;
            });
        }
    }

    [Fact]
    public async Task ConfigurationScreens_ConditionsAndHistory_Work()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..4];
        var cashCode = "11" + Random.Shared.Next(1000000, 1999999);
        int ptId = 0, accId = 0, condId = 0;
        await _f.WithDbAsync(async db =>
        {
            var a = new Account { Code = "5111" + tag[..2].Select(c => (char)('1' + c % 8)).Aggregate("", (s, c) => s + c), Name = "DT thử " + tag, Type = AccountType.Revenue, IsPostable = true, IsActive = true };
            a.Code = "511" + Random.Shared.Next(10000, 99999); db.Accounts.Add(a);
            var p = new Partner { Code = "HP" + tag, Name = "Khach thu " + tag, IsCustomer = true }; db.Partners.Add(p); await db.SaveChangesAsync(); accId = a.Id; ptId = p.Id; return 0;
        });
        try
        {
            var page = WebUtility.HtmlDecode(await admin.GetStringAsync("/PostingRules"));
            Assert.Contains("Cấu hình theo điều kiện", page); Assert.Contains("Lịch sử thay đổi", page); Assert.Contains("Hạch toán tiền lương", page); Assert.Contains("Chênh lệch tỷ giá", page); Assert.Contains("Thuế thu nhập doanh nghiệp", page);
            var add = await _f.PostAsync(admin, "/PostingRules", "/PostingRules/AddCondition", ("tx", "sales-invoice"), ("key", PostingCatalog.SiRevenueGoods), ("scope", "Partner"), ("scopeId", ptId.ToString()), ("accountId", accId.ToString()));
            Assert.Equal(HttpStatusCode.Redirect, add.StatusCode);
            condId = await _f.WithDbAsync(db => db.PostingRuleConditions.Where(c => c.Key == PostingCatalog.SiRevenueGoods && c.ScopeId == ptId).Select(c => c.Id).FirstAsync());
            Assert.Contains("Khach thu " + tag, WebUtility.HtmlDecode(await admin.GetStringAsync("/PostingRules?module=H%C3%B3a%20%C4%91%C6%A1n")));
            // sai đầu số bị từ chối
            var bad = await _f.PostAsync(admin, "/PostingRules", "/PostingRules/AddCondition", ("tx", "sales-invoice"), ("key", PostingCatalog.SiRevenueGoods), ("scope", "Partner"), ("scopeId", ptId.ToString()), ("accountId", (await _f.WithDbAsync(db => db.Accounts.Where(a => a.Code == "131").Select(a => a.Id).FirstAsync())).ToString()));
            Assert.Equal(HttpStatusCode.Redirect, bad.StatusCode);
            Assert.Equal(1, await _f.WithDbAsync(db => db.PostingRuleConditions.CountAsync(c => c.Key == PostingCatalog.SiRevenueGoods && c.ScopeId == ptId)));
            // lịch sử ghi nhận
            var hist = WebUtility.HtmlDecode(await admin.GetStringAsync("/PostingRules/History?tx=sales-invoice"));
            Assert.Contains("Thêm điều kiện", hist); Assert.Contains("Khach thu " + tag, hist);
            // xóa điều kiện
            Assert.Equal(HttpStatusCode.Redirect, (await _f.PostAsync(admin, "/PostingRules", "/PostingRules/DeleteCondition", ("id", condId.ToString()))).StatusCode);
            Assert.Equal(0, await _f.WithDbAsync(db => db.PostingRuleConditions.CountAsync(c => c.Id == condId)));
            Assert.Contains("Xóa điều kiện", WebUtility.HtmlDecode(await admin.GetStringAsync("/PostingRules/History?tx=sales-invoice")));
            // lưu cấu hình chung ghi lịch sử (đổi sang TK vừa tạo rồi về mặc định)
            var def = await _f.WithDbAsync(db => db.Accounts.Where(a => a.Code == "5111").Select(a => a.Id).FirstAsync());
            await _f.PostAsync(admin, "/PostingRules", "/PostingRules/Save", ("tx", "sales-invoice"), ($"accounts[{PostingCatalog.SiRevenueGoods}]", accId.ToString()));
            await _f.PostAsync(admin, "/PostingRules", "/PostingRules/Save", ("tx", "sales-invoice"), ($"accounts[{PostingCatalog.SiRevenueGoods}]", def.ToString()));
            var h2 = WebUtility.HtmlDecode(await admin.GetStringAsync("/PostingRules/History?tx=sales-invoice"));
            Assert.Contains("Về mặc định", h2); Assert.Contains(">Đổi<", h2);
            // kế toán xem được nhưng không có quyền sửa: thủ kho không vào được
            Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync("thukho")).GetAsync("/PostingRules/History")).StatusCode);
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.PostingRuleConditions.Where(c => c.ScopeId == ptId && c.Scope == PostingScope.Partner).ExecuteDeleteAsync();
                await db.PostingRules.Where(r => r.AccountId == accId).ExecuteDeleteAsync();
                await db.Accounts.Where(a => a.Id == accId).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == ptId).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task Preview_ShowsEntries_WithoutSavingAnything_AndLookupShowsPosted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var tag = "PV" + Guid.NewGuid().ToString("N")[..5].ToUpper();
        int invId = 0, ptId = 0;
        await _f.WithDbAsync(async db =>
        {
            var p = new Partner { Code = "C" + tag, Name = "Khach " + tag, IsCustomer = true }; db.Partners.Add(p); await db.SaveChangesAsync(); ptId = p.Id;
            var inv = new Invoice { Direction = InvoiceDirection.Sales, Number = "HD-" + tag, Date = DateTime.Today, DueDate = DateTime.Today.AddDays(30), PartnerId = p.Id, Status = InvoiceStatus.Draft };
            inv.Lines.Add(new InvoiceLine { Description = "Dich vu " + tag, Quantity = 2, UnitPrice = 500_000, VatRate = 10, Amount = 1_000_000 });
            db.Invoices.Add(inv); await db.SaveChangesAsync(); invId = inv.Id; return 0;
        });
        try
        {
            var before = await _f.WithDbAsync(async db => (await db.JournalEntries.CountAsync(), await db.Notifications.CountAsync(), await db.EmailOutbox.CountAsync()));
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Preview?type=invoice&id={invId}"));
            Assert.Contains("Dự kiến", html); Assert.Contains("131", html); Assert.Contains("5113", html); Assert.Contains("33311", html);   // phải thu, doanh thu dịch vụ, thuế đầu ra
            Assert.Contains("1.100.000", html);
            var after = await _f.WithDbAsync(async db => (await db.JournalEntries.CountAsync(), await db.Notifications.CountAsync(), await db.EmailOutbox.CountAsync()));
            Assert.Equal(before, after);
            var inv = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == invId));
            Assert.Equal(InvoiceStatus.Draft, inv.Status); Assert.Null(inv.InvoiceNo); Assert.Null(inv.JournalEntryId);   // hoàn tác hoàn toàn: chưa cấp số, chưa ghi sổ
            // trang chi tiết có nút xem trước và khối bút toán (chưa có bút toán)
            var det = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Invoices/Details/{invId}"));
            Assert.Contains("data-posting-preview", det); Assert.Contains("Bút toán của giao dịch này", det);

            // phát hành thật: xem trước lúc này là bút toán thực tế; trang bút toán của giao dịch liệt kê đủ
            await _f.PostAsync(admin, $"/Invoices/Details/{invId}", $"/Invoices/Issue/{invId}");
            var posted = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == invId));
            Assert.Equal(InvoiceStatus.Issued, posted.Status); Assert.NotNull(posted.JournalEntryId);
            var real = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Preview?type=invoice&id={invId}"));
            Assert.Contains("Đã ghi sổ", real); Assert.Contains("131", real);
            var list = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Journals?kind=invoice&id={invId}"));
            Assert.Contains(posted.InvoiceNo!, list); Assert.Contains("1.100.000", list);

            // hủy hóa đơn → bút toán đảo xuất hiện trong danh sách
            await _f.PostAsync(admin, $"/Invoices/Details/{invId}", $"/Invoices/Cancel/{invId}", ("reason", "test"));
            Assert.Contains("Bút toán đảo", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Journals?kind=invoice&id={invId}")));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                var je = await db.JournalEntries.Where(j => j.SourceRef == "HD-" + tag).Select(j => j.Id).ToListAsync();
                await db.JournalLines.Where(l => je.Contains(l.JournalEntryId)).ExecuteDeleteAsync();
                await db.Invoices.Where(i => i.Id == invId).ExecuteUpdateAsync(s => s.SetProperty(i => i.JournalEntryId, (int?)null));
                await db.JournalEntries.Where(j => je.Contains(j.Id)).ExecuteDeleteAsync();
                await db.InvoiceLines.Where(l => l.InvoiceId == invId).ExecuteDeleteAsync(); await db.Invoices.Where(i => i.Id == invId).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == ptId).ExecuteDeleteAsync();
                return 0;
            });
        }
    }

    [Fact]
    public async Task Payroll_UsesConfiguredAccounts_InPreview()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var year = DateTime.Today.Year + 3; int runId = 0; var altCode = "3335" + Random.Shared.Next(1000, 9999); int altId = 0;
        await _f.WithDbAsync(async db => { var a = new Account { Code = altCode, Name = "Thue TNCN thu", Type = AccountType.Liability, IsPostable = true, IsActive = true }; db.Accounts.Add(a); await db.SaveChangesAsync(); altId = a.Id; db.PostingRules.Add(new PostingRule { Key = PostingCatalog.PayPit, AccountId = a.Id, UpdatedBy = "test" }); await db.SaveChangesAsync(); return 0; });
        try
        {
            var r = await _f.PostAsync(admin, "/Payroll", "/Payroll/Create", ("year", year.ToString()), ("month", "1"));
            runId = int.Parse(System.Text.RegularExpressions.Regex.Match(r.Headers.Location!.ToString(), @"/Payroll/Details/(\d+)").Groups[1].Value);
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Preview?type=payroll&id={runId}"));
            Assert.Contains("3341", html); Assert.Contains("3383", html);          // các TK lương, BHXH mặc định vẫn dùng
            Assert.Contains(altCode, html);                                         // TK thuế TNCN đã cấu hình lại
            Assert.DoesNotContain(">3335<", html.Replace("<b>3335</b>", ">3335<"));
            Assert.Equal(DocStatus.Draft, (await _f.WithDbAsync(db => db.PayrollRuns.AsNoTracking().FirstAsync(x => x.Id == runId))).Status);
        }
        finally
        {
            await _f.WithDbAsync(async db => { await db.PayrollLines.Where(l => l.PayrollRunId == runId).ExecuteDeleteAsync(); await db.PayrollRuns.Where(x => x.Id == runId).ExecuteDeleteAsync(); await db.PostingRules.Where(x => x.AccountId == altId).ExecuteDeleteAsync(); await db.Accounts.Where(a => a.Id == altId).ExecuteDeleteAsync(); return 0; });
        }
    }

    [Fact]
    public async Task Preview_Permissions_AndUnsupportedTypes()
    {
        if (!_f.Enabled) return;
        var wh = await _f.LoginAsync("thukho");
        Assert.NotEqual(HttpStatusCode.OK, (await wh.GetAsync("/Posting/Preview?type=invoice&id=1")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await wh.GetAsync("/Posting/Preview?type=payroll&id=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await wh.GetAsync("/Posting/Preview?type=inventory&id=999999")).StatusCode);   // quyền hợp lệ (không có chứng từ → thông báo)
        Assert.NotEqual(HttpStatusCode.OK, (await wh.GetAsync("/Posting/Journals?kind=invoice&id=1")).StatusCode);                 // sổ kế toán chỉ cho khối tài chính
        var admin = await _f.LoginAsync("admin");
        Assert.NotEqual(HttpStatusCode.OK, (await admin.GetAsync("/Posting/Preview?type=hack&id=1")).StatusCode);
        Assert.Contains("Không tìm thấy", WebUtility.HtmlDecode(await admin.GetStringAsync("/Posting/Preview?type=invoice&id=999999")));
    }
}
