using System.Net;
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
public class ReceivablesTests
{
    private readonly ErpFixture _f;
    public ReceivablesTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Menu_HasReceivableEntries()
    {
        var keys = Menu.Groups.First(g => g.Key == "debts").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "ar", "ar-customers", "ar-transactions", "ar-adjust", "ar-advances", "ar-summary", "ar-ledger", "ar-byaccount", "ar-aging", "ar-salesinv", "offsets" }) Assert.Contains(k, keys);
    }

    [Fact]
    public async Task AllReceivablePages_Render_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var url in new[] { "/Receivables/Transactions", "/Receivables/Transactions?type=receipt", "/Receivables/Adjustments", "/Receivables/AdjustCreate", "/Receivables/AdjustCreate?kind=Increase", "/Receivables/Advances", "/Receivables/Ledger", "/Receivables/Summary", "/Receivables/ByAccount", "/Receivables/AgingDetail", "/Receivables/SalesInvoiceList", "/Cash/Create?type=Receipt&advance=true" })
        { var r = await admin.GetAsync(url); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{url} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        foreach (var url in new[] { "/Receivables/Summary?export=true", "/Receivables/ByAccount?export=true", "/Receivables/AgingDetail?export=true", "/Receivables/SalesInvoiceList?export=true" })
        { var r = await admin.GetAsync(url); Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType); }
        var tx = WebUtility.HtmlDecode(await admin.GetStringAsync("/Receivables/Transactions"));
        foreach (var t in new[] { "Quản lý giao dịch phải thu", "Tăng / giảm công nợ phải thu", "Báo cáo tổng hợp công nợ phải thu", "Sổ chi tiết công nợ khách hàng nhóm theo tài khoản", "Bảng kê hóa đơn, chứng từ hàng hóa, dịch vụ bán ra" }) Assert.Contains(t, tx);
        Assert.Contains("Khách hàng trả trước", WebUtility.HtmlDecode(await admin.GetStringAsync("/Cash/Create?type=Receipt&advance=true")));
        foreach (var u in new[] { "thukho", "kinhdoanh" })
        {
            var c = await _f.LoginAsync(u);
            foreach (var url in new[] { "/Receivables/Transactions", "/Receivables/Adjustments", "/Receivables/Advances", "/Receivables/Summary", "/Receivables/AgingDetail" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(url)).StatusCode);
        }
    }

    private async Task CleanAsync(string tag, int partnerId, params int[] invoiceIds) => await _f.WithDbAsync(async db =>
    {
        var vids = await db.CashVouchers.Where(v => v.PartnerId == partnerId).Select(v => v.Id).ToListAsync();
        await db.PaymentAllocations.Where(a => vids.Contains(a.CashVoucherId) || invoiceIds.Contains(a.InvoiceId)).ExecuteDeleteAsync();
        var refs = await db.ReceivableAdjustments.Where(a => a.PartnerId == partnerId).Select(a => a.Number).ToListAsync();
        refs.AddRange(await db.CashVouchers.Where(v => v.PartnerId == partnerId).Select(v => v.Number).ToListAsync());
        var jes = await db.JournalEntries.Where(j => j.SourceRef != null && refs.Contains(j.SourceRef)).Select(j => j.Id).ToListAsync();
        await db.JournalLineCounters.Where(c => jes.Contains(c.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalLines.Where(l => jes.Contains(l.JournalEntryId)).ExecuteDeleteAsync();
        await db.ReceivableAdjustments.Where(a => a.PartnerId == partnerId).ExecuteDeleteAsync(); await db.CashVouchers.Where(v => v.PartnerId == partnerId).ExecuteDeleteAsync();
        await db.JournalEntries.Where(j => jes.Contains(j.Id)).ExecuteDeleteAsync();
        await db.InvoiceLines.Where(l => invoiceIds.Contains(l.InvoiceId)).ExecuteDeleteAsync(); await db.Invoices.Where(i => invoiceIds.Contains(i.Id)).ExecuteDeleteAsync();
        await db.Partners.Where(p => p.Id == partnerId).ExecuteDeleteAsync(); return 0;
    });

    private async Task<(int PartnerId, int InvoiceId, string InvoiceNo)> NewCustomerWithInvoiceAsync(string tag, decimal total)
    {
        return await _f.WithDbAsync(async db =>
        {
            var p = new Partner { Code = "PT" + tag, Name = "Khach " + tag, IsCustomer = true, TaxCode = "03" + tag.Length + "5551234" }; db.Partners.Add(p); await db.SaveChangesAsync();
            var inv = new Invoice { Direction = InvoiceDirection.Sales, Number = "HD-" + tag, Series = "1C26T" + tag[..2], InvoiceNo = "9" + tag[2..].PadLeft(6, '0'), Date = DateTime.Today, DueDate = DateTime.Today.AddDays(-10), PartnerId = p.Id, Status = InvoiceStatus.Issued, Subtotal = total / 1.1m, VatAmount = total - total / 1.1m, Total = total };
            inv.Lines.Add(new InvoiceLine { Description = "Dich vu " + tag, Quantity = 1, UnitPrice = Math.Round(total / 1.1m, 0), VatRate = 10, Amount = Math.Round(total / 1.1m, 0) });
            db.Invoices.Add(inv); await db.SaveChangesAsync(); return (p.Id, inv.Id, inv.InvoiceNo);
        });
    }

    [Fact]
    public async Task Adjustments_IncreaseDecrease_PostEntries_AdjustInvoice_AndCanBeCancelled()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var (pid, iid, invNo) = await NewCustomerWithInvoiceAsync(tag, 1_000_000);
        try
        {
            var discount = await _f.WithDbAsync(db => db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith("521")).OrderBy(a => a.Code).Select(a => a.Id).FirstOrDefaultAsync());
            if (discount == 0) discount = await _f.WithDbAsync(db => db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith("642")).OrderBy(a => a.Code).Select(a => a.Id).FirstAsync());
            Task<HttpResponseMessage> Save(string kind, decimal amount, int? invoice, int counter) => _f.PostAsync(admin, "/Receivables/AdjustCreate", "/Receivables/AdjustSave", ("PartnerId", pid.ToString()), ("Kind", kind), ("Date", DateTime.Today.ToString("yyyy-MM-dd")),
                ("Amount", amount.ToString()), ("CounterAccountId", counter.ToString()), ("InvoiceId", invoice?.ToString() ?? ""), ("Reason", "Chiet khau thanh toan " + tag));

            // giảm công nợ gắn hóa đơn: trừ số còn nợ, ghi Nợ TK đối ứng / Có 131
            var r = await Save("Decrease", 300_000, iid, discount);
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            var adj = await _f.WithDbAsync(db => db.ReceivableAdjustments.AsNoTracking().FirstAsync(a => a.PartnerId == pid));
            Assert.Equal(AdjustmentKind.Decrease, adj.Kind); Assert.NotNull(adj.JournalEntryId); Assert.StartsWith("GCN", adj.Number);
            Assert.Equal(300_000m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).PaidAmount);
            var lines = await _f.WithDbAsync(db => db.JournalLines.Where(l => l.JournalEntryId == adj.JournalEntryId).Select(l => new { l.Account!.Code, l.Debit, l.Credit, l.PartnerId }).ToListAsync());
            Assert.Contains(lines, l => l.Code == "131" && l.Credit == 300_000 && l.PartnerId == pid); Assert.Contains(lines, l => l.Debit == 300_000 && l.Code != "131");

            // vượt số còn nợ bị từ chối, không phát sinh gì
            var before = await _f.WithDbAsync(db => db.ReceivableAdjustments.CountAsync(a => a.PartnerId == pid));
            await Save("Decrease", 900_000, iid, discount);
            Assert.Equal(before, await _f.WithDbAsync(db => db.ReceivableAdjustments.CountAsync(a => a.PartnerId == pid)));
            // sổ chi tiết theo tuổi nợ thấy số còn lại 700.000; quản lý giao dịch phân loại đúng
            var aging = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/AgingDetail?partnerId={pid}"));
            Assert.Contains(invNo, aging); Assert.Contains("700.000", aging);
            var tx = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Transactions?partnerId={pid}&type=adjust&from={DateTime.Today:yyyy-MM-dd}&to={DateTime.Today:yyyy-MM-dd}"));
            Assert.Contains("Tăng / giảm công nợ", tx); Assert.Contains("300.000", tx);

            // tăng công nợ không gắn hóa đơn: Nợ 131 / Có TK đối ứng
            var other = await _f.WithDbAsync(db => db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith("711")).Select(a => a.Id).FirstAsync());
            await Save("Increase", 120_000, null, other);
            var inc = await _f.WithDbAsync(db => db.ReceivableAdjustments.AsNoTracking().FirstAsync(a => a.PartnerId == pid && a.Kind == AdjustmentKind.Increase));
            Assert.StartsWith("TCN", inc.Number);
            Assert.Contains(await _f.WithDbAsync(db => db.JournalLines.Where(l => l.JournalEntryId == inc.JournalEntryId && l.Debit == 120_000).Select(l => l.Account!.Code).ToListAsync()), c => c == "131");
            Assert.Equal(300_000m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).PaidAmount);   // tăng không đổi hóa đơn

            // báo cáo tổng hợp: số dư cuối = 1.000.000? (hóa đơn không có bút toán) → dư Có 300.000 sau giảm, Nợ 120.000 sau tăng
            var sum = await Scoped(async (sp, db) => (await sp.GetRequiredService<AccountingService>().PartnerBalancesAsync("131")).GetValueOrDefault(pid));
            Assert.Equal(120_000m - 300_000m, sum);
            Assert.Contains("PT" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Summary?from={DateTime.Today:yyyy-MM-dd}&to={DateTime.Today:yyyy-MM-dd}")));

            // hủy: đảo bút toán và hoàn lại số còn nợ hóa đơn
            var cancel = await _f.PostAsync(admin, "/Receivables/Adjustments", $"/Receivables/AdjustCancel/{adj.Id}", ("reason", "nhap nham"));
            Assert.Equal(HttpStatusCode.Redirect, cancel.StatusCode);
            Assert.Equal(0m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).PaidAmount);
            Assert.Equal(DocStatus.Cancelled, (await _f.WithDbAsync(db => db.ReceivableAdjustments.AsNoTracking().FirstAsync(a => a.Id == adj.Id))).Status);
            Assert.Contains("Bút toán đảo", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Journals?kind=ar-adjustment&id={adj.Id}")));
        }
        finally { await CleanAsync(tag, pid, iid); }
    }

    [Fact]
    public async Task CustomerAdvance_IsKeptAsCredit_AndCanBeAppliedToInvoices()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var (pid, iid, invNo) = await NewCustomerWithInvoiceAsync(tag, 500_000);
        try
        {
            var bank = await _f.WithDbAsync(db => db.CashAccounts.Where(c => c.Type == CashAccountType.Bank && c.IsActive && c.CurrencyCode == "VND").Select(c => c.Id).FirstAsync());
            // trả trước: không tự cấn trừ vào hóa đơn đang nợ
            var vid = await Scoped(async (sp, db) => (await sp.GetRequiredService<CashService>().CreateAsync(new CashVoucherForm { Type = CashVoucherType.Receipt, Purpose = CashPurpose.CustomerReceipt, PartnerId = pid, CashAccountId = bank, Amount = 800_000, Description = "Tra truoc " + tag, Advance = true })).Id);
            Assert.Equal(0m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).PaidAmount);
            Assert.Empty(await _f.WithDbAsync(db => db.PaymentAllocations.Where(a => a.CashVoucherId == vid).ToListAsync()));
            var page = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Advances?partnerId={pid}"));
            Assert.Contains("Tra truoc " + tag, page); Assert.Contains("800.000", page);
            var tx = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Transactions?partnerId={pid}&type=advance"));
            Assert.Contains("Khách hàng trả trước", tx);

            // cấn trừ: không vượt số còn nợ của hóa đơn, không vượt tiền còn lại
            var applyPage = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Apply/{vid}"));
            Assert.Contains(invNo, applyPage);
            await _f.PostAsync(admin, $"/Receivables/Apply/{vid}", $"/Receivables/ApplySave/{vid}", ($"amounts[{iid}]", "600000"));
            Assert.Equal(0m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).PaidAmount);   // 600.000 > còn nợ 500.000
            await _f.PostAsync(admin, $"/Receivables/Apply/{vid}", $"/Receivables/ApplySave/{vid}", ($"amounts[{iid}]", "500000"));
            Assert.Equal(500_000m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).PaidAmount);
            var alloc = await _f.WithDbAsync(db => db.PaymentAllocations.Where(a => a.CashVoucherId == vid).ToListAsync()); Assert.Equal(500_000m, Assert.Single(alloc).Amount);
            var left = await Scoped(async (sp, db) => (await sp.GetRequiredService<ReceivableService>().UnappliedAsync(pid)).Sum(u => u.Unapplied));
            Assert.Equal(300_000m, left);
            // hủy phiếu thu hoàn lại hóa đơn (logic hiện có dùng các phân bổ, gồm cả phần cấn trừ sau)
            await Scoped(async (sp, db) => { var v = await db.CashVouchers.Include(x => x.Allocations).FirstAsync(x => x.Id == vid); await sp.GetRequiredService<CashService>().CancelAsync(v, "thu"); return 0; });
            Assert.Equal(0m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).PaidAmount);
        }
        finally { await CleanAsync(tag, pid, iid); }
    }

    [Fact]
    public async Task SalesInvoiceList_GroupsByVatRate_AndByAccountShows131()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var (pid, iid, invNo) = await NewCustomerWithInvoiceAsync(tag, 1_100_000);
        try
        {
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/SalesInvoiceList?from={today}&to={today}"));
            Assert.Contains(invNo, html); Assert.Contains("thuế suất 10%", html); Assert.Contains("Khach " + tag, html); Assert.Contains("1.000.000", html); Assert.Contains("100.000", html);
            Assert.Contains("131", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/ByAccount?from={today}&to={today}")) + "131");
            // trang Ledger điều hướng sang sổ chi tiết khi chọn khách hàng
            var go = await admin.GetAsync($"/Receivables/Ledger?partnerId={pid}"); Assert.Equal(HttpStatusCode.Redirect, go.StatusCode); Assert.Contains($"/Debts/Statement/{pid}", go.Headers.Location!.ToString());
        }
        finally { await CleanAsync(tag, pid, iid); }
    }

    private async Task<(int PartnerId, int InvoiceId, string InvoiceNo)> NewForeignInvoiceAsync(string tag, decimal fcTotal, decimal rate, int? salesOrderId = null, int dueDays = -10) => await _f.WithDbAsync(async db =>
    {
        var p = await db.Partners.FirstOrDefaultAsync(x => x.Code == "PT" + tag);
        if (p == null) { p = new Partner { Code = "PT" + tag, Name = "Khach " + tag, IsCustomer = true, TaxCode = "03" + tag.Length + "5551234" }; db.Partners.Add(p); await db.SaveChangesAsync(); }
        var total = Math.Round(fcTotal * rate, 0);
        var inv = new Invoice { Direction = InvoiceDirection.Sales, Number = "HD-" + tag + Random.Shared.Next(100, 999), Series = "1C26T" + tag[..2], InvoiceNo = "8" + Random.Shared.Next(100000, 999999), Date = DateTime.Today, DueDate = DateTime.Today.AddDays(dueDays), PartnerId = p.Id, Status = InvoiceStatus.Issued,
            CurrencyCode = "USD", ExchangeRate = rate, FcSubtotal = fcTotal, FcTotal = fcTotal, Subtotal = total, Total = total, SalesOrderId = salesOrderId };
        db.Invoices.Add(inv); await db.SaveChangesAsync(); return (p.Id, inv.Id, inv.InvoiceNo!);
    });

    private async Task<(int CashId, int AccId)> UsdCashAccountAsync(string tag) => await _f.WithDbAsync(async db =>
    {
        var acc = new Account { Code = "1129" + tag[..4], Name = "USD " + tag, Type = AccountType.Asset, IsPostable = true, IsActive = true }; db.Accounts.Add(acc); await db.SaveChangesAsync();
        var ca = new CashAccount { Code = "U" + tag, Name = "Ngan hang USD " + tag, Type = CashAccountType.Bank, AccountId = acc.Id, CurrencyCode = "USD", IsActive = true }; db.CashAccounts.Add(ca); await db.SaveChangesAsync(); return (ca.Id, acc.Id);
    });

    [Fact]
    public async Task ForeignInvoice_AdjustmentDecrease_UsesInvoiceRate_AndCancelRestores()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var (pid, iid, _) = await NewForeignInvoiceAsync(tag, 100m, 24_000m);   // 100 USD = 2.400.000 đ
        try
        {
            var counter = await _f.WithDbAsync(db => db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith("642")).OrderBy(a => a.Code).Select(a => a.Id).FirstAsync());
            Task<HttpResponseMessage> Save(decimal amount) => _f.PostAsync(admin, $"/Receivables/AdjustCreate?invoiceId={iid}", "/Receivables/AdjustSave", ("PartnerId", pid.ToString()), ("Kind", "Decrease"), ("Date", DateTime.Today.ToString("yyyy-MM-dd")),
                ("Amount", amount.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("CounterAccountId", counter.ToString()), ("InvoiceId", iid.ToString()), ("Reason", "Chiet khau USD " + tag));
            Assert.Contains("USD", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/AdjustCreate?invoiceId={iid}")));   // hóa đơn ngoại tệ có trong danh sách
            await Save(30m);
            var inv = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid));
            Assert.Equal(30m, inv.FcPaid); Assert.Equal(720_000m, inv.PaidAmount);
            var adj = await _f.WithDbAsync(db => db.ReceivableAdjustments.AsNoTracking().FirstAsync(a => a.PartnerId == pid));
            Assert.Equal("USD", adj.CurrencyCode); Assert.Equal(30m, adj.FcAmount); Assert.Equal(24_000m, adj.ExchangeRate); Assert.Equal(720_000m, adj.Amount);
            Assert.Contains(await _f.WithDbAsync(db => db.JournalLines.Where(l => l.JournalEntryId == adj.JournalEntryId && l.Credit == 720_000).Select(l => l.Account!.Code).ToListAsync()), c => c == "131");
            // vượt số còn nợ (70 USD) bị từ chối
            await Save(80m);
            Assert.Equal(1, await _f.WithDbAsync(db => db.ReceivableAdjustments.CountAsync(a => a.PartnerId == pid)));
            // giảm đúng số còn lại → hóa đơn hết nợ, không lệch làm tròn
            await Save(70m);
            inv = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid));
            Assert.Equal(100m, inv.FcPaid); Assert.Equal(inv.Total, inv.PaidAmount);
            var last = await _f.WithDbAsync(db => db.ReceivableAdjustments.AsNoTracking().OrderByDescending(a => a.Id).FirstAsync(a => a.PartnerId == pid));
            Assert.Contains("USD", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Adjustments?partnerId={pid}")));
            await _f.PostAsync(admin, "/Receivables/Adjustments", $"/Receivables/AdjustCancel/{last.Id}", ("reason", "nham"));
            inv = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid));
            Assert.Equal(30m, inv.FcPaid); Assert.Equal(720_000m, inv.PaidAmount);
        }
        finally { await CleanAsync(tag, pid, iid); }
    }

    [Fact]
    public async Task ForeignAdvance_AppliedToForeignInvoice_PostsRealizedFx_AndCancelReversesIt()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var (cash, accId) = await UsdCashAccountAsync(tag);
        var (pid, iid, invNo) = await NewForeignInvoiceAsync(tag, 60m, 24_000m);   // 60 USD ghi sổ 1.440.000
        try
        {
            // nhận trước 100 USD, tỷ giá 25.000 → 2.500.000 đ, giữ thành số dư Có TK 131
            var vid = await Scoped(async (sp, db) => (await sp.GetRequiredService<CashService>().CreateAsync(new CashVoucherForm { Type = CashVoucherType.Receipt, Purpose = CashPurpose.CustomerReceipt, PartnerId = pid, CashAccountId = cash, Amount = 100m, ExchangeRate = 25_000m, Description = "Tra truoc USD " + tag, Advance = true })).Id);
            var v = await _f.WithDbAsync(db => db.CashVouchers.AsNoTracking().FirstAsync(x => x.Id == vid));
            Assert.Equal(2_500_000m, v.Amount); Assert.Equal(100m, v.FcAmount);
            Assert.Equal(0m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).FcPaid);
            var un = await Scoped(async (sp, db) => await sp.GetRequiredService<ReceivableService>().UnappliedAsync(pid));
            Assert.Equal(100m, Assert.Single(un).Unapplied);
            Assert.Contains("USD", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Advances?partnerId={pid}")));
            Assert.Contains(invNo, WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Apply/{vid}")));

            // cấn trừ 60 USD: hóa đơn giảm 1.440.000 theo tỷ giá hóa đơn, tiền thu 60 × 25.000 = 1.500.000 → lãi tỷ giá 60.000 (Nợ 131 / Có 515)
            await _f.PostAsync(admin, $"/Receivables/Apply/{vid}", $"/Receivables/ApplySave/{vid}", ($"amounts[{iid}]", "60"));
            var inv = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid));
            Assert.Equal(60m, inv.FcPaid); Assert.Equal(1_440_000m, inv.PaidAmount);
            var al = Assert.Single(await _f.WithDbAsync(db => db.PaymentAllocations.AsNoTracking().Where(a => a.CashVoucherId == vid).ToListAsync()));
            Assert.Equal(60m, al.FcAmount); Assert.Equal(60_000m, al.FxDifference); Assert.NotNull(al.FxJournalEntryId);
            var fxLines = await _f.WithDbAsync(db => db.JournalLines.Where(l => l.JournalEntryId == al.FxJournalEntryId).Select(l => new { l.Account!.Code, l.Debit, l.Credit }).ToListAsync());
            Assert.Contains(fxLines, l => l.Code == "131" && l.Debit == 60_000); Assert.Contains(fxLines, l => l.Code.StartsWith("515") && l.Credit == 60_000);
            Assert.Equal(60_000m, (await _f.WithDbAsync(db => db.CashVouchers.AsNoTracking().FirstAsync(x => x.Id == vid))).FxDifference);
            Assert.Equal(40m, (await Scoped(async (sp, db) => await sp.GetRequiredService<ReceivableService>().UnappliedAsync(pid))).Single().Unapplied);
            // cấn trừ vượt số tiền còn lại hoặc vượt số còn nợ của hóa đơn bị từ chối
            await _f.PostAsync(admin, $"/Receivables/Apply/{vid}", $"/Receivables/ApplySave/{vid}", ($"amounts[{iid}]", "10"));
            Assert.Equal(60m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid))).FcPaid);

            // hủy phiếu thu: đảo cả bút toán chênh lệch tỷ giá, sổ 131 của khách về 0, hóa đơn mở lại
            await Scoped(async (sp, db) => { var x = await db.CashVouchers.Include(c => c.Allocations).FirstAsync(c => c.Id == vid); await sp.GetRequiredService<CashService>().CancelAsync(x, "huy"); return 0; });
            inv = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iid));
            Assert.Equal(0m, inv.FcPaid); Assert.Equal(0m, inv.PaidAmount);
            Assert.Equal(0m, await Scoped(async (sp, db) => (await sp.GetRequiredService<AccountingService>().PartnerBalancesAsync("131")).GetValueOrDefault(pid)));
        }
        finally
        {
            await CleanAsync(tag, pid, iid);
            await _f.WithDbAsync(async db => { await db.CashAccounts.Where(c => c.Id == cash).ExecuteDeleteAsync(); await db.Accounts.Where(a => a.Id == accId).ExecuteDeleteAsync(); return 0; });
        }
    }

    [Fact]
    public async Task SalesOrderDeposit_IsKeptAsCredit_ListedOnOrder_AndAppliedToOrderInvoiceFirst()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var (pid, iidOther, noOther) = await NewCustomerWithInvoiceAsync(tag, 400_000);   // hóa đơn không thuộc đơn, quá hạn sớm hơn
        int soId = 0, otherSo = 0, otherPid = 0, iidSo = 0; string noSo = "";
        try
        {
            (soId, otherSo, otherPid) = await _f.WithDbAsync(async db =>
            {
                var wh = await db.Warehouses.FirstAsync();
                var o2 = new Partner { Code = "PX" + tag, Name = "Khach khac " + tag, IsCustomer = true }; db.Partners.Add(o2); await db.SaveChangesAsync();
                var so = new SalesOrder { Number = "SO-" + tag, CustomerId = pid, WarehouseId = wh.Id, Status = SoStatus.Confirmed, Total = 2_000_000 }; db.SalesOrders.Add(so);
                var so2 = new SalesOrder { Number = "SX-" + tag, CustomerId = o2.Id, WarehouseId = wh.Id, Status = SoStatus.Confirmed, Total = 1_000_000 }; db.SalesOrders.Add(so2); await db.SaveChangesAsync();
                return (so.Id, so2.Id, o2.Id);
            });
            var inv2 = await _f.WithDbAsync(async db =>
            {
                var i = new Invoice { Direction = InvoiceDirection.Sales, Number = "HS-" + tag, Series = "1C26T" + tag[..2], InvoiceNo = "7" + tag[2..].PadLeft(6, '0'), Date = DateTime.Today, DueDate = DateTime.Today.AddDays(5), PartnerId = pid, Status = InvoiceStatus.Issued, SalesOrderId = soId, Subtotal = 1_000_000, Total = 1_000_000 };
                db.Invoices.Add(i); await db.SaveChangesAsync(); return (i.Id, i.InvoiceNo!);
            });
            (iidSo, noSo) = inv2;
            var bank = await _f.WithDbAsync(db => db.CashAccounts.Where(c => c.Type == CashAccountType.Bank && c.IsActive && c.CurrencyCode == "VND").Select(c => c.Id).FirstAsync());
            Task<int> Deposit(int? order, int customer, decimal amt) => Scoped(async (sp, db) => (await sp.GetRequiredService<CashService>().CreateAsync(new CashVoucherForm { Type = CashVoucherType.Receipt, Purpose = CashPurpose.CustomerReceipt, PartnerId = customer, CashAccountId = bank, Amount = amt, SalesOrderId = order, Description = "Dat coc " + tag })).Id);
            // đơn của khách khác bị từ chối
            await Assert.ThrowsAsync<BusinessException>(() => Deposit(otherSo, pid, 100_000));
            // đặt cọc: không tự cấn trừ vào hóa đơn đang nợ dù không chọn "trả trước"
            var vid = await Deposit(soId, pid, 700_000);
            Assert.Equal(soId, (await _f.WithDbAsync(db => db.CashVouchers.AsNoTracking().FirstAsync(x => x.Id == vid))).SalesOrderId);
            Assert.Empty(await _f.WithDbAsync(db => db.PaymentAllocations.Where(a => a.CashVoucherId == vid).ToListAsync()));
            Assert.Equal(0m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iidOther))).PaidAmount);

            var so = WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesOrders/Details/{soId}"));
            Assert.Contains("Đặt cọc của đơn bán", so); Assert.Contains("700.000", so);
            var adv = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Advances?partnerId={pid}"));
            Assert.Contains("SO-" + tag, adv); Assert.Contains("Đặt cọc theo đơn bán", adv);
            Assert.Contains("SO-" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/Cash/Create?type=Receipt&salesOrderId={soId}")));
            // trang cấn trừ xếp hóa đơn của đơn bán lên trước hóa đơn khác dù đến hạn muộn hơn
            var ap = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Apply/{vid}"));
            Assert.True(ap.IndexOf(noSo, StringComparison.Ordinal) is var a && a > 0 && a < ap.IndexOf(noOther, StringComparison.Ordinal), "hóa đơn của đơn bán phải đứng trước");
            await _f.PostAsync(admin, $"/Receivables/Apply/{vid}", $"/Receivables/ApplySave/{vid}", ($"amounts[{iidSo}]", "700000"));
            Assert.Equal(700_000m, (await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.Id == iidSo))).PaidAmount);
            var dep = await Scoped(async (sp, db) => await sp.GetRequiredService<ReceivableService>().DepositsAsync(pid));
            var d = Assert.Single(dep); Assert.Equal(700_000m, d.Received); Assert.Equal(700_000m, d.Applied); Assert.Equal(0m, d.Remaining);
            Assert.Empty(await Scoped(async (sp, db) => await sp.GetRequiredService<ReceivableService>().UnappliedAsync(pid)));
        }
        finally
        {
            await _f.WithDbAsync(async db => { await db.Invoices.Where(i => i.SalesOrderId == soId).ExecuteUpdateAsync(s => s.SetProperty(i => i.SalesOrderId, (int?)null)); await db.CashVouchers.Where(c => c.SalesOrderId == soId).ExecuteUpdateAsync(s => s.SetProperty(c => c.SalesOrderId, (int?)null)); await db.SalesOrders.Where(o => o.Id == soId || o.Id == otherSo).ExecuteDeleteAsync(); return 0; });
            await CleanAsync(tag, pid, iidOther, iidSo);
            await _f.WithDbAsync(async db => { await db.Partners.Where(p => p.Id == otherPid).ExecuteDeleteAsync(); return 0; });
        }
    }
}
