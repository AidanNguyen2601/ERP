using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

/// <summary>Một kỳ của báo cáo dự báo / kiểm soát dòng tiền</summary>
public class FlowPeriod
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public string Label { get; set; } = "";
    public decimal Opening { get; set; }
    public Dictionary<string, decimal> In { get; } = new();
    public Dictionary<string, decimal> Out { get; } = new();
    public decimal TotalIn => In.Values.Sum();
    public decimal TotalOut => Out.Values.Sum();
    public decimal Closing => Opening + TotalIn - TotalOut;
    public void AddIn(string k, decimal v) { if (v != 0) In[k] = In.GetValueOrDefault(k) + v; }
    public void AddOut(string k, decimal v) { if (v != 0) Out[k] = Out.GetValueOrDefault(k) + v; }
}

/// <summary>Quản lý vay / tiền gửi có kỳ hạn, hợp đồng tín dụng, dự báo và kiểm soát dòng tiền</summary>
public class TreasuryService
{
    private readonly ErpDbContext _db; private readonly AccountingService _acc; private readonly CashService _cash; private readonly CurrentUser _user;
    public TreasuryService(ErpDbContext db, AccountingService acc, CashService cash, CurrentUser user) { _db = db; _acc = acc; _cash = cash; _user = user; }

    public const string LoanAccount = "3411", DepositAccount = "1281";

    // ------------------------------------------------------------------ hồ sơ
    public async Task<FinanceFile> CreateFileAsync(FinanceFile f)
    {
        if (f.MaturityDate.Date <= f.StartDate.Date) throw new BusinessException("Ngày đáo hạn phải sau ngày bắt đầu.");
        if (f.Principal <= 0) throw new BusinessException("Nhập số tiền vay / gửi.");
        if (f.CreditContractId != null)
        {
            if (f.Kind != FinanceKind.Loan) throw new BusinessException("Chỉ khoản vay mới gắn hợp đồng tín dụng.");
            var c = await _db.CreditContracts.FindAsync(f.CreditContractId) ?? throw new BusinessException("Không tìm thấy hợp đồng tín dụng.");
            if (c.Status != CreditContractStatus.Active) throw new BusinessException($"Hợp đồng {c.Number} đã hết hiệu lực.");
            if (f.MaturityDate.Date > c.ExpiryDate.Date.AddYears(5)) throw new BusinessException("Ngày đáo hạn vượt quá thời hạn hợp đồng tín dụng.");
            if (string.IsNullOrWhiteSpace(f.BankName)) f.BankName = c.BankName;
        }
        f.Number = await DocNumbers.NextAsync(_db.FinanceFiles.Select(x => x.Number), f.Kind == FinanceKind.Loan ? "HSV" : "HSG", f.StartDate);
        f.Status = FinanceStatus.Draft; f.Disbursed = 0; f.Repaid = 0; f.InterestPaid = 0;
        _db.FinanceFiles.Add(f); await _db.SaveChangesAsync();
        return f;
    }

    /// <summary>Dư nợ đang dùng của một hợp đồng tín dụng (các khoản vay chưa tất toán)</summary>
    public async Task<decimal> ContractUsedAsync(int contractId, int? exceptFileId = null) =>
        await _db.FinanceFiles.Where(x => x.CreditContractId == contractId && x.Id != exceptFileId).SumAsync(x => (decimal?)(x.Disbursed - x.Repaid)) ?? 0;

    /// <summary>Lãi dự tính (đơn, 365 ngày) trên dư nợ / số dư hiện tại từ ngày đến ngày</summary>
    public static decimal EstimatedInterest(FinanceFile f, DateTime from, DateTime to, decimal? balance = null)
    {
        var days = (to.Date - from.Date).Days; if (days <= 0) return 0;
        return Math.Round((balance ?? f.Outstanding) * f.InterestRate / 100m * days / 365m, 0);
    }

    /// <summary>Ngày trả lãi gần nhất (hoặc ngày giải ngân đầu tiên) làm mốc tính lãi dự tính</summary>
    public async Task<DateTime> InterestFromAsync(FinanceFile f)
    {
        var last = await _db.FinanceTransactions.Where(t => t.FinanceFileId == f.Id && t.Status == DocStatus.Posted && (t.Type == FinanceTxType.Payment && t.Interest > 0 || t.Type == FinanceTxType.Disbursement))
            .OrderByDescending(t => t.Type == FinanceTxType.Payment).ThenByDescending(t => t.Date).Select(t => (DateTime?)t.Date).FirstOrDefaultAsync();
        return last ?? f.StartDate;
    }

    // ------------------------------------------------------------------ giao dịch
    public async Task<FinanceTransaction> DisburseAsync(int fileId, DateTime date, int cashAccountId, decimal amount, string? note)
    {
        var f = await _db.FinanceFiles.FirstOrDefaultAsync(x => x.Id == fileId) ?? throw new BusinessException("Không tìm thấy hồ sơ.");
        if (f.Status == FinanceStatus.Settled) throw new BusinessException("Hồ sơ đã tất toán.");
        amount = Math.Round(amount, 0); if (amount <= 0) throw new BusinessException("Số tiền phải lớn hơn 0.");
        if (f.Disbursed + amount > f.Principal) throw new BusinessException($"Vượt số tiền của hồ sơ: đã {(f.IsLoan ? "giải ngân" : "gửi")} {f.Disbursed.ToMoney()} / {f.Principal.ToMoney()}.");
        if (date.Date < f.StartDate.Date || date.Date > f.MaturityDate.Date) throw new BusinessException("Ngày giao dịch phải nằm trong thời hạn của hồ sơ.");
        var ca = await CashAccountAsync(cashAccountId);
        if (f.IsLoan && f.CreditContractId != null)
        {
            var c = await _db.CreditContracts.FindAsync(f.CreditContractId);
            var used = await ContractUsedAsync(c!.Id);
            if (used + amount > c.LimitAmount) throw new BusinessException($"Vượt hạn mức hợp đồng tín dụng {c.Number}: dư nợ {used.ToMoney()} + {amount.ToMoney()} > hạn mức {c.LimitAmount.ToMoney()}.");
        }
        if (!f.IsLoan) await EnsureBalanceAsync(ca, amount, date);
        await _acc.EnsurePeriodOpenAsync(date);
        var tx = new FinanceTransaction { FinanceFileId = f.Id, Type = FinanceTxType.Disbursement, Date = date.Date, CashAccountId = ca.Id, Principal = amount, Note = note, CreatedBy = _user.Name,
            Number = await DocNumbers.NextAsync(_db.FinanceTransactions.Select(x => x.Number), f.IsLoan ? "GNV" : "GTG", date) };
        _db.FinanceTransactions.Add(tx); await _db.SaveChangesAsync();
        var fin = await _acc.IdAsync(f.IsLoan ? LoanAccount : DepositAccount);
        var desc = f.IsLoan ? $"Giải ngân khoản vay {f.Number} – {f.BankName}" : $"Gửi tiền có kỳ hạn {f.Number} – {f.BankName}";
        var lines = f.IsLoan ? new[] { new JLine(ca.AccountId, amount, 0, null, desc), new JLine(fin, 0, amount, null, desc) } : new[] { new JLine(fin, amount, 0, null, desc), new JLine(ca.AccountId, 0, amount, null, desc) };
        tx.JournalEntryId = (await _acc.PostAsync(tx.Date, desc, JournalSource.Finance, tx.Number, tx.Id, lines)).Id;
        f.Disbursed += amount; f.Status = FinanceStatus.Active;
        await _db.SaveChangesAsync();
        return tx;
    }

    public async Task<FinanceTransaction> PayAsync(int fileId, DateTime date, int cashAccountId, decimal principal, decimal interest, string? note)
    {
        var f = await _db.FinanceFiles.FirstOrDefaultAsync(x => x.Id == fileId) ?? throw new BusinessException("Không tìm thấy hồ sơ.");
        if (f.Status != FinanceStatus.Active) throw new BusinessException(f.Status == FinanceStatus.Settled ? "Hồ sơ đã tất toán." : "Hồ sơ chưa giải ngân / chưa gửi tiền.");
        principal = Math.Round(principal, 0); interest = Math.Round(interest, 0);
        if (principal < 0 || interest < 0 || principal + interest <= 0) throw new BusinessException("Nhập số tiền gốc và / hoặc lãi.");
        if (principal > f.Outstanding) throw new BusinessException($"Số gốc ({principal.ToMoney()}) vượt {(f.IsLoan ? "dư nợ" : "số dư tiền gửi")} ({f.Outstanding.ToMoney()}).");
        var ca = await CashAccountAsync(cashAccountId);
        if (f.IsLoan) await EnsureBalanceAsync(ca, principal + interest, date);
        await _acc.EnsurePeriodOpenAsync(date);
        var tx = new FinanceTransaction { FinanceFileId = f.Id, Type = FinanceTxType.Payment, Date = date.Date, CashAccountId = ca.Id, Principal = principal, Interest = interest, Note = note, CreatedBy = _user.Name,
            Number = await DocNumbers.NextAsync(_db.FinanceTransactions.Select(x => x.Number), f.IsLoan ? "TTV" : "RTG", date) };
        _db.FinanceTransactions.Add(tx); await _db.SaveChangesAsync();
        var fin = await _acc.IdAsync(f.IsLoan ? LoanAccount : DepositAccount);
        var desc = f.IsLoan ? $"Trả nợ vay {f.Number} – {f.BankName}" : $"Rút tiền gửi / nhận lãi {f.Number} – {f.BankName}";
        var lines = new List<JLine>();
        if (f.IsLoan)
        {
            if (principal > 0) lines.Add(new JLine(fin, principal, 0, null, "Trả gốc vay " + f.Number));
            if (interest > 0) lines.Add(new JLine(await _acc.IdAsync("635"), interest, 0, null, "Lãi vay " + f.Number));
            lines.Add(new JLine(ca.AccountId, 0, principal + interest, null, desc));
        }
        else
        {
            lines.Add(new JLine(ca.AccountId, principal + interest, 0, null, desc));
            if (principal > 0) lines.Add(new JLine(fin, 0, principal, null, "Rút gốc tiền gửi " + f.Number));
            if (interest > 0) lines.Add(new JLine(await _acc.IdAsync("515"), 0, interest, null, "Lãi tiền gửi " + f.Number));
        }
        tx.JournalEntryId = (await _acc.PostAsync(tx.Date, desc, JournalSource.Finance, tx.Number, tx.Id, lines)).Id;
        f.Repaid += principal; f.InterestPaid += interest;
        if (f.Outstanding == 0 && f.Disbursed >= f.Principal) f.Status = FinanceStatus.Settled;
        await _db.SaveChangesAsync();
        return tx;
    }

    public async Task CancelAsync(int txId, string reason)
    {
        var tx = await _db.FinanceTransactions.Include(t => t.FinanceFile).FirstOrDefaultAsync(t => t.Id == txId) ?? throw new BusinessException("Không tìm thấy giao dịch.");
        if (tx.Status != DocStatus.Posted) throw new BusinessException("Giao dịch đã hủy.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do hủy.");
        var f = tx.FinanceFile!;
        if (tx.Type == FinanceTxType.Disbursement && f.Outstanding - tx.Principal < 0) throw new BusinessException("Đã trả / rút gốc vượt số còn lại nếu hủy giao dịch này – hủy các lần thanh toán trước.");
        await _acc.ReverseAsync(tx.JournalEntryId, DateTime.Today, $"Hủy {tx.Number}: {reason}");
        if (tx.Type == FinanceTxType.Disbursement) f.Disbursed -= tx.Principal; else { f.Repaid -= tx.Principal; f.InterestPaid -= tx.Interest; }
        f.Status = f.Disbursed == 0 ? FinanceStatus.Draft : f.Outstanding == 0 && f.Disbursed >= f.Principal ? FinanceStatus.Settled : FinanceStatus.Active;
        tx.Status = DocStatus.Cancelled; tx.Note = $"{tx.Note} [Hủy: {reason}]".Trim();
        await _db.SaveChangesAsync();
    }

    private async Task<CashAccount> CashAccountAsync(int id)
    {
        var ca = await _db.CashAccounts.Include(c => c.Account).FirstOrDefaultAsync(c => c.Id == id) ?? throw new BusinessException("Chọn quỹ / tài khoản tiền.");
        if (ca.CurrencyCode != "VND") throw new BusinessException("Hồ sơ vay / tiền gửi hiện chỉ hỗ trợ tài khoản VND.");
        return ca;
    }

    private async Task EnsureBalanceAsync(CashAccount ca, decimal amount, DateTime date)
    {
        var bal = await _cash.BalanceAsync(ca, date);
        if (bal < amount) throw new BusinessException($"Số dư {ca.Name} ({bal.ToMoney()}) không đủ để chi {amount.ToMoney()}.");
    }

    // ------------------------------------------------------------------ dự báo dòng tiền
    private static List<FlowPeriod> Periods(DateTime start, int count, bool weekly)
    {
        var list = new List<FlowPeriod>();
        for (var i = 0; i < count; i++)
        {
            DateTime s, e;
            if (weekly) { s = start.AddDays(7 * i); e = s.AddDays(6); }
            else { s = i == 0 ? start : new DateTime(start.Year, start.Month, 1).AddMonths(i); e = new DateTime(s.Year, s.Month, 1).AddMonths(1).AddDays(-1); }
            list.Add(new FlowPeriod { Start = s, End = e, Label = weekly ? $"{s:dd/MM}–{e:dd/MM}" : $"Tháng {s:MM/yyyy}" });
        }
        return list;
    }

    public async Task<decimal> CashOnHandAsync(DateTime? at = null)
    {
        decimal total = 0;
        foreach (var a in await _db.CashAccounts.Include(c => c.Account).Where(c => c.CurrencyCode == "VND").ToListAsync()) total += await _cash.BalanceAsync(a, at);
        return total;
    }

    /// <summary>
    /// Dự báo dòng tiền từ hôm nay: số dư tiền hiện có + thu công nợ phải thu đến hạn + đáo hạn tiền gửi + khoản thu khai báo
    /// − trả công nợ phải trả đến hạn − trả nợ vay (gốc + lãi dự tính) − khoản chi khai báo. Nợ quá hạn dồn vào kỳ đầu.
    /// </summary>
    public async Task<List<FlowPeriod>> ForecastAsync(int count, bool weekly)
    {
        var today = DateTime.Today; var periods = Periods(today, count, weekly); var last = periods[^1].End;
        FlowPeriod? At(DateTime d) => d.Date <= today ? periods[0] : periods.FirstOrDefault(p => d.Date >= p.Start && d.Date <= p.End);
        periods[0].Opening = await CashOnHandAsync();

        var invs = await _db.Invoices.Where(i => i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && (i.PlannedPayDate ?? i.DueDate) <= last).Select(i => new { i.Direction, Due = i.PlannedPayDate ?? i.DueDate, Open = i.Total - i.PaidAmount }).ToListAsync();
        foreach (var i in invs) { var p = At(i.Due); if (p == null) continue; if (i.Direction == InvoiceDirection.Sales) p.AddIn("Thu tiền khách hàng", i.Open); else p.AddOut("Trả nhà cung cấp", i.Open); }

        foreach (var f in await _db.FinanceFiles.Where(x => x.Status == FinanceStatus.Active).ToListAsync())
        {
            var p = At(f.MaturityDate); if (p == null) continue;
            var interest = EstimatedInterest(f, await InterestFromAsync(f), f.MaturityDate);
            if (f.IsLoan) { p.AddOut("Trả gốc vay đến hạn", f.Outstanding); p.AddOut("Trả lãi vay (dự tính)", interest); }
            else { p.AddIn("Tiền gửi đáo hạn", f.Outstanding); p.AddIn("Lãi tiền gửi (dự tính)", interest); }
        }
        foreach (var f in await _db.FinanceFiles.Where(x => x.Status == FinanceStatus.Draft).ToListAsync())
        {   // hồ sơ chưa giải ngân / chưa gửi: dòng tiền dự kiến tại ngày bắt đầu
            var p = At(f.StartDate); if (p == null) continue;
            if (f.IsLoan) p.AddIn("Giải ngân khoản vay", f.Principal); else p.AddOut("Gửi tiền có kỳ hạn", f.Principal);
        }
        foreach (var it in await _db.CashForecastItems.Where(x => x.IsActive).ToListAsync())
            foreach (var d in it.Occurrences().Where(d => d.Date >= today && d.Date <= last))
            { var p = At(d); if (p == null) continue; if (it.Direction == ForecastDirection.In) p.AddIn(it.Category, it.Amount); else p.AddOut(it.Category, it.Amount); }

        for (var i = 1; i < periods.Count; i++) periods[i].Opening = periods[i - 1].Closing;
        return periods;
    }

    /// <summary>Kiểm soát dòng tiền theo tháng: kế hoạch (khai báo + công nợ đến hạn trong tháng + vay/gửi đáo hạn) so với thực tế (sổ tiền 111, 112)</summary>
    public record ControlRow(DateTime Month, decimal PlanIn, decimal ActualIn, decimal PlanOut, decimal ActualOut)
    {
        public decimal DiffIn => ActualIn - PlanIn;
        public decimal DiffOut => ActualOut - PlanOut;
        public decimal PlanNet => PlanIn - PlanOut;
        public decimal ActualNet => ActualIn - ActualOut;
    }

    public async Task<List<ControlRow>> ControlAsync(DateTime from, DateTime to)
    {
        var m0 = new DateTime(from.Year, from.Month, 1); var mEnd = new DateTime(to.Year, to.Month, 1).AddMonths(1).AddDays(-1);
        var months = new List<DateTime>(); for (var m = m0; m <= mEnd; m = m.AddMonths(1)) months.Add(m);
        // thực tế: phát sinh Nợ / Có các TK tiền, trừ chuyển tiền nội bộ giữa các TK tiền trong cùng bút toán
        var cashIds = await _db.CashAccounts.Select(c => c.AccountId).Distinct().ToListAsync();
        var lines = await _acc.PostedLines().Where(l => cashIds.Contains(l.AccountId) && l.JournalEntry!.Date >= m0 && l.JournalEntry.Date <= mEnd)
            .Select(l => new { l.JournalEntryId, l.JournalEntry!.Date, l.Debit, l.Credit }).ToListAsync();
        var actual = lines.GroupBy(l => l.JournalEntryId).Select(g => new { g.First().Date, Net = g.Sum(x => x.Debit - x.Credit) }).ToList();

        var invs = await _db.Invoices.Where(i => i.Status == InvoiceStatus.Issued && (i.PlannedPayDate ?? i.DueDate) >= m0 && (i.PlannedPayDate ?? i.DueDate) <= mEnd).Select(i => new { i.Direction, Due = i.PlannedPayDate ?? i.DueDate, i.Total }).ToListAsync();
        var items = await _db.CashForecastItems.Where(x => x.IsActive).ToListAsync();
        var files = await _db.FinanceFiles.Where(x => x.Status != FinanceStatus.Draft || x.StartDate >= m0).ToListAsync();
        return months.Select(m =>
        {
            var e = m.AddMonths(1).AddDays(-1); bool In(DateTime d) => d.Date >= m && d.Date <= e;
            var planIn = invs.Where(i => i.Direction == InvoiceDirection.Sales && In(i.Due)).Sum(i => i.Total) + items.Where(i => i.Direction == ForecastDirection.In).Sum(i => i.Occurrences().Count(In) * i.Amount)
                + files.Where(f => !f.IsLoan && In(f.MaturityDate)).Sum(f => f.Principal) + files.Where(f => f.IsLoan && In(f.StartDate)).Sum(f => f.Principal);
            var planOut = invs.Where(i => i.Direction == InvoiceDirection.Purchase && In(i.Due)).Sum(i => i.Total) + items.Where(i => i.Direction == ForecastDirection.Out).Sum(i => i.Occurrences().Count(In) * i.Amount)
                + files.Where(f => f.IsLoan && In(f.MaturityDate)).Sum(f => f.Principal) + files.Where(f => !f.IsLoan && In(f.StartDate)).Sum(f => f.Principal);
            var act = actual.Where(a => In(a.Date)).ToList();
            return new ControlRow(m, planIn, act.Where(a => a.Net > 0).Sum(a => a.Net), planOut, act.Where(a => a.Net < 0).Sum(a => -a.Net));
        }).ToList();
    }
}
