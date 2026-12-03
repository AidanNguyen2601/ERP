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
public class TreasuryTests
{
    private readonly ErpFixture _f;
    public TreasuryTests(ErpFixture f) => _f = f;

    [Fact]
    public void Menu_HasCashManagementEntries()
    {
        var keys = Menu.Groups.First(g => g.Key == "money").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "cash-receipt", "cash-payment", "bank-debit", "bank-credit", "bank-recon", "credit-contracts", "fin-files", "fin-tx", "fin-pay", "forecast-items", "forecast", "cash-book", "deposits", "fin-summary", "fin-txreport", "fin-paydetail", "cash-control" }) Assert.Contains(k, keys);
    }

    [Fact]
    public async Task AllCashManagementPages_Render_Export_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var pages = new[] { "/Treasury/Contracts", "/Treasury/Files", "/Treasury/FileCreate?kind=Loan", "/Treasury/FileCreate?kind=Deposit", "/Treasury/Transactions", "/Treasury/Payments", "/Treasury/ForecastItems", "/Treasury/Forecast", "/Treasury/Forecast?view=week&periods=8",
            "/Treasury/FileSummary", "/Treasury/TxReport", "/Treasury/PaymentDetail", "/Treasury/Control", "/Cash/CashBook", "/Cash/Deposits", "/Cash/Index?type=Payment&accountType=Bank", "/Cash/Index?type=Receipt&accountType=Cash", "/Cash/Create?type=Payment&accountType=Bank" };
        foreach (var p in pages) { var r = await admin.GetAsync(p); Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Redirect, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        foreach (var p in new[] { "Forecast", "FileSummary", "TxReport", "PaymentDetail", "Control" })
        { var r = await admin.GetAsync($"/Treasury/{p}?export=true"); Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType); }
        Assert.Contains("Giấy báo nợ", WebUtility.HtmlDecode(await admin.GetStringAsync("/Cash/Index?type=Payment&accountType=Bank")));
        Assert.Contains("BÁO CÁO DỰ BÁO DÒNG TIỀN", WebUtility.HtmlDecode(await admin.GetStringAsync("/Treasury/Forecast")));
        foreach (var u in new[] { "thukho", "kinhdoanh" })
        {
            var c = await _f.LoginAsync(u);
            foreach (var p in new[] { "/Treasury/Files", "/Treasury/Forecast", "/Treasury/Control", "/Treasury/Contracts" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        }
    }

    [Fact]
    public async Task Loan_WithCreditLimit_Deposit_Forecast_AndCancel()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper(); var today = DateTime.Today.ToString("yyyy-MM-dd");
        var contractId = 0; var fileIds = new List<int>();
        try
        {
            var bank = await _f.WithDbAsync(db => db.CashAccounts.Where(c => c.Type == CashAccountType.Bank && c.IsActive && c.CurrencyCode == "VND").Select(c => c.Id).FirstAsync());
            // hợp đồng tín dụng hạn mức 100 triệu
            await _f.PostAsync(admin, "/Treasury/Contracts", "/Treasury/ContractSave", ("Number", "HDTD-" + tag), ("BankName", "NH " + tag), ("SignDate", today), ("ExpiryDate", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd")), ("LimitAmount", "100000000"), ("InterestRate", "9"), ("Status", "Active"));
            contractId = await _f.WithDbAsync(db => db.CreditContracts.Where(c => c.Number == "HDTD-" + tag).Select(c => c.Id).FirstAsync());
            Task<HttpResponseMessage> NewFile(string kind, decimal amount, int? contract) => _f.PostAsync(admin, $"/Treasury/FileCreate?kind={kind}", "/Treasury/FileSave", ("Kind", kind), ("CreditContractId", contract?.ToString() ?? ""), ("BankName", "NH " + tag), ("Reference", "KU-" + tag),
                ("StartDate", today), ("MaturityDate", DateTime.Today.AddDays(45).ToString("yyyy-MM-dd")), ("Principal", amount.ToString()), ("InterestRate", "9"), ("CashAccountId", bank.ToString()));
            var r = await NewFile("Loan", 80_000_000, contractId); Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            var loan = await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().OrderByDescending(f => f.Id).FirstAsync(f => f.Reference == "KU-" + tag)); fileIds.Add(loan.Id);
            Assert.StartsWith("HSV", loan.Number); Assert.Equal(FinanceStatus.Draft, loan.Status);

            // giải ngân: Nợ TK tiền / Có 3411
            await _f.PostAsync(admin, $"/Treasury/FileDetails/{loan.Id}", $"/Treasury/Disburse/{loan.Id}", ("date", today), ("cashAccountId", bank.ToString()), ("amount", "80000000"));
            loan = await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().FirstAsync(f => f.Id == loan.Id));
            Assert.Equal(80_000_000m, loan.Disbursed); Assert.Equal(FinanceStatus.Active, loan.Status);
            var dis = await _f.WithDbAsync(db => db.FinanceTransactions.AsNoTracking().FirstAsync(t => t.FinanceFileId == loan.Id));
            Assert.Contains(await _f.WithDbAsync(db => db.JournalLines.Where(l => l.JournalEntryId == dis.JournalEntryId && l.Credit == 80_000_000).Select(l => l.Account!.Code).ToListAsync()), c => c == "3411");

            // khoản vay thứ hai cùng hợp đồng: vượt hạn mức bị từ chối
            await NewFile("Loan", 50_000_000, contractId);
            var loan2 = await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().OrderByDescending(f => f.Id).FirstAsync(f => f.Reference == "KU-" + tag)); fileIds.Add(loan2.Id);
            await _f.PostAsync(admin, $"/Treasury/FileDetails/{loan2.Id}", $"/Treasury/Disburse/{loan2.Id}", ("date", today), ("cashAccountId", bank.ToString()), ("amount", "30000000"));
            Assert.Equal(0m, (await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().FirstAsync(f => f.Id == loan2.Id))).Disbursed);
            Assert.Contains("20.000.000", WebUtility.HtmlDecode(await admin.GetStringAsync("/Treasury/Contracts")));   // còn được vay

            // dự báo: trả gốc vay đến hạn trong 45 ngày tới, hồ sơ chưa giải ngân là dòng tiền vào
            var fc = WebUtility.HtmlDecode(await admin.GetStringAsync("/Treasury/Forecast?view=month&periods=3"));
            Assert.Contains("Trả gốc vay đến hạn", fc); Assert.Contains("Giải ngân khoản vay", fc);

            // trả gốc 30 triệu + lãi 1 triệu: Nợ 3411, Nợ 635 / Có TK tiền
            await _f.PostAsync(admin, "/Treasury/Payments", $"/Treasury/Pay/{loan.Id}", ("date", today), ("cashAccountId", bank.ToString()), ("principal", "30000000"), ("interest", "1000000"), ("returnUrl", "/Treasury/Payments"));
            loan = await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().FirstAsync(f => f.Id == loan.Id));
            Assert.Equal(30_000_000m, loan.Repaid); Assert.Equal(1_000_000m, loan.InterestPaid); Assert.Equal(50_000_000m, loan.Outstanding);
            var pay = await _f.WithDbAsync(db => db.FinanceTransactions.AsNoTracking().FirstAsync(t => t.FinanceFileId == loan.Id && t.Type == FinanceTxType.Payment));
            var pl = await _f.WithDbAsync(db => db.JournalLines.Where(l => l.JournalEntryId == pay.JournalEntryId).Select(l => new { l.Account!.Code, l.Debit, l.Credit }).ToListAsync());
            Assert.Contains(pl, l => l.Code == "3411" && l.Debit == 30_000_000); Assert.Contains(pl, l => l.Code.StartsWith("635") && l.Debit == 1_000_000); Assert.Contains(pl, l => l.Credit == 31_000_000);
            // trả gốc vượt dư nợ bị từ chối
            await _f.PostAsync(admin, "/Treasury/Payments", $"/Treasury/Pay/{loan.Id}", ("date", today), ("cashAccountId", bank.ToString()), ("principal", "60000000"), ("interest", "0"));
            Assert.Equal(30_000_000m, (await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().FirstAsync(f => f.Id == loan.Id))).Repaid);

            var sum = WebUtility.HtmlDecode(await admin.GetStringAsync("/Treasury/FileSummary?kind=Loan"));
            Assert.Contains(loan.Number, sum); Assert.Contains("50.000.000", sum);
            var pd = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Treasury/PaymentDetail?from={today}&to={today}"));
            Assert.Contains(pay.Number, pd); Assert.Contains("31.000.000", pd);
            Assert.Contains(dis.Number, WebUtility.HtmlDecode(await admin.GetStringAsync($"/Treasury/TxReport?from={today}&to={today}")));

            // hủy thanh toán: đảo bút toán, trả lại dư nợ
            await _f.PostAsync(admin, $"/Treasury/FileDetails/{loan.Id}", "/Treasury/CancelTx", ("txId", pay.Id.ToString()), ("reason", "nhap sai"));
            loan = await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().FirstAsync(f => f.Id == loan.Id));
            Assert.Equal(0m, loan.Repaid); Assert.Equal(80_000_000m, loan.Outstanding);

            // tiền gửi có kỳ hạn: gửi 20 triệu (Nợ 1281), tất toán nhận lãi 500.000 (Có 515)
            await NewFile("Deposit", 20_000_000, null);
            var dep = await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().OrderByDescending(f => f.Id).FirstAsync(f => f.Reference == "KU-" + tag)); fileIds.Add(dep.Id);
            Assert.StartsWith("HSG", dep.Number);
            await _f.PostAsync(admin, "/Treasury/Transactions", $"/Treasury/Disburse/{dep.Id}", ("date", today), ("cashAccountId", bank.ToString()), ("amount", "20000000"), ("returnUrl", "/Treasury/Transactions"));
            var dtx = await _f.WithDbAsync(db => db.FinanceTransactions.AsNoTracking().FirstAsync(t => t.FinanceFileId == dep.Id));
            Assert.Contains(await _f.WithDbAsync(db => db.JournalLines.Where(l => l.JournalEntryId == dtx.JournalEntryId && l.Debit == 20_000_000).Select(l => l.Account!.Code).ToListAsync()), c => c == "1281");
            await _f.PostAsync(admin, $"/Treasury/FileDetails/{dep.Id}", $"/Treasury/Pay/{dep.Id}", ("date", today), ("cashAccountId", bank.ToString()), ("principal", "20000000"), ("interest", "500000"));
            dep = await _f.WithDbAsync(db => db.FinanceFiles.AsNoTracking().FirstAsync(f => f.Id == dep.Id));
            Assert.Equal(FinanceStatus.Settled, dep.Status); Assert.Equal(500_000m, dep.InterestPaid);
            var wtx = await _f.WithDbAsync(db => db.FinanceTransactions.AsNoTracking().FirstAsync(t => t.FinanceFileId == dep.Id && t.Type == FinanceTxType.Payment));
            Assert.Contains(await _f.WithDbAsync(db => db.JournalLines.Where(l => l.JournalEntryId == wtx.JournalEntryId && l.Credit == 500_000).Select(l => l.Account!.Code).ToListAsync()), c => c.StartsWith("515"));

            // khai báo dự báo: khoản chi lặp hàng tháng hiện trong báo cáo dự báo và kế hoạch của kiểm soát dòng tiền
            await _f.PostAsync(admin, "/Treasury/ForecastItems", "/Treasury/ForecastItemSave", ("Direction", "Out"), ("Category", "Thue VP " + tag), ("Description", "Thue van phong"), ("Date", DateTime.Today.AddDays(3).ToString("yyyy-MM-dd")), ("Amount", "12345000"), ("RepeatMonths", "2"), ("IsActive", "true"));
            fc = WebUtility.HtmlDecode(await admin.GetStringAsync("/Treasury/Forecast?view=month&periods=6"));
            Assert.Contains("Thue VP " + tag, fc); Assert.Contains("12.345.000", fc);
            var ctl = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Treasury/Control?from={DateTime.Today:yyyy-MM-01}&to={DateTime.Today.AddMonths(2):yyyy-MM-dd}"));
            Assert.Contains("BÁO CÁO KIỂM SOÁT DÒNG TIỀN", ctl); Assert.Contains("Kế hoạch chi", ctl);
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                var nums = await db.FinanceTransactions.Where(t => fileIds.Contains(t.FinanceFileId)).Select(t => t.Number).ToListAsync();
                var jes = await db.JournalEntries.Where(j => j.SourceRef != null && nums.Contains(j.SourceRef)).Select(j => j.Id).ToListAsync();
                await db.JournalLineCounters.Where(c => jes.Contains(c.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalLines.Where(l => jes.Contains(l.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalEntries.Where(j => jes.Contains(j.Id)).ExecuteDeleteAsync();
                await db.FinanceTransactions.Where(t => fileIds.Contains(t.FinanceFileId)).ExecuteDeleteAsync(); await db.FinanceFiles.Where(f => fileIds.Contains(f.Id)).ExecuteDeleteAsync();
                await db.CreditContracts.Where(c => c.Id == contractId).ExecuteDeleteAsync(); await db.CashForecastItems.Where(x => x.Category == "Thue VP " + tag).ExecuteDeleteAsync(); return 0;
            });
        }
    }
}
