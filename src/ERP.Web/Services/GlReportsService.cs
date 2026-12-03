using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public class IndirectLine
{
    public string Section { get; init; } = "";
    public string Label { get; init; } = "";
    public decimal Amount { get; set; }
    public bool IsTotal { get; init; }
    public string? Note { get; init; }
}

public class IndirectCashFlow
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public decimal Opening { get; set; }
    public decimal GlClosing { get; set; }
    public List<IndirectLine> Lines { get; set; } = new();
    public decimal Section(string s) => Lines.Where(l => l.Section == s && !l.IsTotal).Sum(l => l.Amount);
    public decimal Net => Section("I") + Section("II") + Section("III");
    public decimal Closing => Opening + Net;
}

public class DeferralRow
{
    public string Code { get; init; } = ""; public string Name { get; init; } = "";
    public decimal Opening { get; set; } public decimal Added { get; set; } public decimal Allocated { get; set; }
    public decimal Closing => Opening + Added - Allocated;
}

public class DeferralPlan
{
    public string Name { get; init; } = ""; public string Source { get; init; } = ""; public string Kind { get; init; } = "";
    public decimal Total { get; init; } public decimal Allocated { get; init; } public DateTime? Next { get; init; } public string Targets { get; init; } = "";
    public decimal Remaining => Total - Allocated;
}

public class DepositRow
{
    public CashAccount Account { get; init; } = null!; public decimal Opening { get; set; } public decimal In { get; set; } public decimal Out { get; set; }
    public decimal Closing => Opening + In - Out;
}

/// <summary>Báo cáo kế toán tổng hợp bổ sung: lưu chuyển tiền tệ gián tiếp, phân bổ chi phí trả trước / doanh thu chưa thực hiện, số dư tài khoản, sổ tiền gửi</summary>
public class GlReportsService
{
    private readonly ErpDbContext _db; private readonly StandardReportService _std;
    public GlReportsService(ErpDbContext db, StandardReportService std) { _db = db; _std = std; }

    /// <summary>
    /// Báo cáo lưu chuyển tiền tệ theo phương pháp gián tiếp. Tiền thuần từ hoạt động kinh doanh bằng tiền thuần của phương pháp trực tiếp (nên luôn khớp số dư tiền),
    /// được diễn giải từ lợi nhuận trước thuế, các khoản điều chỉnh và biến động vốn lưu động; phần chưa phân loại được ghi ở dòng “điều chỉnh khác”.
    /// </summary>
    public async Task<IndirectCashFlow> IndirectAsync(DateTime from, DateTime to)
    {
        var f = from.Date; var t = to.Date;
        var direct = await _std.CashFlowAsync(f, t);
        var rep = new IndirectCashFlow { From = f, To = t, Opening = direct.Opening + direct.OpeningInPeriod, GlClosing = direct.GlClosing };

        var posted = _db.JournalLines.AsNoTracking().Where(l => l.JournalEntry!.Status == DocStatus.Posted);
        var period = await posted.Where(l => l.JournalEntry!.Date >= f && l.JournalEntry.Date <= t && l.JournalEntry.Source != JournalSource.Closing && l.JournalEntry.Source != JournalSource.Opening)
            .Select(l => new { Code = l.Account!.Code, l.JournalEntry!.Source, l.Debit, l.Credit }).ToListAsync();
        decimal Net(Func<string, bool> pred, Func<JournalSource, bool>? src = null) => period.Where(x => pred(x.Code) && (src == null || src(x.Source))).Sum(x => x.Debit - x.Credit);

        // Lợi nhuận trước thuế = doanh thu + thu nhập − chi phí (đầu 5–8, không kể 821)
        var profit = -Net(c => (c[0] is '5' or '6' or '7' or '8') && !c.StartsWith("821"));
        var depreciation = -Net(c => c.StartsWith("214"), s => s == JournalSource.Depreciation);
        var fxUnrealized = Net(c => c.StartsWith("515") || c.StartsWith("635"), s => s == JournalSource.Fx);
        var investGainLoss = Net(c => c.StartsWith("711") || c.StartsWith("811"), s => s == JournalSource.FixedAsset);
        var interest = Net(c => c.StartsWith("635"), s => s != JournalSource.Fx);

        // Biến động số dư các khoản vốn lưu động (cuối kỳ − đầu kỳ)
        var bal = await posted.Where(l => l.JournalEntry!.Date <= t).GroupBy(l => l.Account!.Code).Select(g => new { Code = g.Key, Open = g.Where(x => x.JournalEntry!.Date < f).Sum(x => x.Debit - x.Credit), Close = g.Sum(x => x.Debit - x.Credit) }).ToListAsync();
        decimal Delta(Func<string, bool> pred) => bal.Where(b => pred(b.Code)).Sum(b => b.Close - b.Open);
        var dReceivable = Delta(c => c.StartsWith("131") || c.StartsWith("138") || c.StartsWith("141") || c.StartsWith("133"));
        var dInventory = Delta(c => c.StartsWith("15"));
        var dPayable = -Delta(c => c.StartsWith("331") || c.StartsWith("333") && !c.StartsWith("3334") || c.StartsWith("334") || c.StartsWith("335") || c.StartsWith("336") || c.StartsWith("338") || c.StartsWith("337"));
        var dPrepaid = Delta(c => c.StartsWith("242") || c.StartsWith("244"));

        var opDirect = direct.Section("I");
        var interestPaid = direct.Lines.FirstOrDefault(l => l.Key == "op_interest")?.Amount ?? 0;
        void Add(string s, string label, decimal amount, bool total = false, string? note = null) => rep.Lines.Add(new IndirectLine { Section = s, Label = label, Amount = amount, IsTotal = total, Note = note });

        Add("I", "1. Lợi nhuận trước thuế", profit);
        Add("I", "2. Điều chỉnh cho các khoản:", 0, true);
        Add("I", "   - Khấu hao tài sản cố định và bất động sản đầu tư", depreciation);
        Add("I", "   - Các khoản dự phòng và lãi / lỗ chênh lệch tỷ giá hối đoái do đánh giá lại", fxUnrealized);
        Add("I", "   - Lãi, lỗ từ hoạt động đầu tư (thanh lý, nhượng bán tài sản)", investGainLoss);
        Add("I", "   - Chi phí lãi vay", interest);
        Add("I", "3. Lợi nhuận từ hoạt động kinh doanh trước thay đổi vốn lưu động", profit + depreciation + fxUnrealized + investGainLoss + interest, true);
        Add("I", "   - Tăng, giảm các khoản phải thu", -dReceivable, note: "TK 131, 133, 138, 141");
        Add("I", "   - Tăng, giảm hàng tồn kho", -dInventory, note: "TK 15x");
        Add("I", "   - Tăng, giảm các khoản phải trả (không kể lãi vay, thuế TNDN phải nộp)", dPayable, note: "TK 331, 333, 334, 335, 336, 337, 338");
        Add("I", "   - Tăng, giảm chi phí trả trước", -dPrepaid, note: "TK 242, 244");
        Add("I", "   - Tiền lãi vay đã trả", interestPaid);
        var explained = rep.Lines.Where(l => l.Section == "I" && !l.IsTotal).Sum(l => l.Amount);
        Add("I", "   - Thuế thu nhập doanh nghiệp đã nộp và các điều chỉnh, thu chi khác từ hoạt động kinh doanh", opDirect - explained, note: "Chênh lệch giữa diễn giải gián tiếp và tiền thuần phương pháp trực tiếp");
        Add("I", "Lưu chuyển tiền thuần từ hoạt động kinh doanh", opDirect, true);
        foreach (var l in direct.Lines.Where(l => l.Section == "II")) Add("II", "   " + l.Label, l.Amount);
        Add("II", "Lưu chuyển tiền thuần từ hoạt động đầu tư", direct.Section("II"), true);
        foreach (var l in direct.Lines.Where(l => l.Section == "III")) Add("III", "   " + l.Label, l.Amount);
        Add("III", "Lưu chuyển tiền thuần từ hoạt động tài chính", direct.Section("III"), true);
        return rep;
    }

    /// <summary>Chi phí trả trước (242) và doanh thu chưa thực hiện (3387): số đầu kỳ, phát sinh tăng, đã phân bổ, còn lại; kèm các kế hoạch phân bổ đang chạy</summary>
    public async Task<(List<DeferralRow> Rows, List<DeferralPlan> Plans)> DeferralsAsync(DateTime from, DateTime to)
    {
        var f = from.Date; var t = to.Date;
        var lines = await _db.JournalLines.AsNoTracking().Where(l => l.JournalEntry!.Status == DocStatus.Posted && l.JournalEntry.Date <= t && l.JournalEntry.Source != JournalSource.Closing && (l.Account!.Code.StartsWith("242") || l.Account.Code.StartsWith("3387")))
            .Select(l => new { l.Account!.Code, Name = l.Account.Name, l.JournalEntry!.Date, l.Debit, l.Credit }).ToListAsync();
        var rows = new List<DeferralRow>();
        foreach (var g in lines.GroupBy(x => x.Code).OrderBy(g => g.Key))
        {
            var prepaid = g.Key.StartsWith("242");   // chi phí trả trước: Nợ tăng, Có phân bổ; doanh thu chưa thực hiện: Có tăng, Nợ phân bổ
            var r = new DeferralRow { Code = g.Key, Name = g.First().Name };
            foreach (var x in g)
            {
                var inc = prepaid ? x.Debit : x.Credit; var dec = prepaid ? x.Credit : x.Debit;
                if (x.Date < f) r.Opening += inc - dec; else { r.Added += inc; r.Allocated += dec; }
            }
            if (r.Opening != 0 || r.Added != 0 || r.Allocated != 0) rows.Add(r);
        }
        var plans = new List<DeferralPlan>();
        foreach (var t0 in await _db.ToolItems.AsNoTracking().Where(x => x.Status == ToolStatus.InUse).OrderBy(x => x.Code).ToListAsync())
            plans.Add(new DeferralPlan { Name = $"{t0.Code} – {t0.Name}", Source = "242 (công cụ dụng cụ)", Kind = "Chi phí trả trước", Total = t0.Cost, Allocated = t0.Allocated, Next = t0.Remaining > 0 ? new DateTime(t.Year, t.Month, 1).AddMonths(1).AddDays(-1) : null, Targets = (t0.Department ?? "") + (t0.ExpenseAccount != null ? " · TK " + t0.ExpenseAccount.Code : "") });
        foreach (var r in await _db.RecurringJournals.AsNoTracking().Include(x => x.SourceAccount).Include(x => x.Lines).ThenInclude(l => l.Account).Where(x => x.IsActive && x.IsAllocation && x.SourceAccountId != null).OrderBy(x => x.Name).ToListAsync())
        {
            var done = await _db.JournalEntries.AsNoTracking().Where(j => j.Source == JournalSource.Allocation && j.SourceRef == "DK" + r.Id && j.Status == DocStatus.Posted && j.ReversalOfId == null).SelectMany(j => j.Lines).Where(l => l.AccountId == r.SourceAccountId).SumAsync(l => (decimal?)l.Credit) ?? 0;
            var code = r.SourceAccount?.Code ?? "";
            var bal = await _db.JournalLines.AsNoTracking().Where(l => l.AccountId == r.SourceAccountId && l.JournalEntry!.Status == DocStatus.Posted && l.JournalEntry.Date <= t).SumAsync(l => (decimal?)(l.Debit - l.Credit)) ?? 0;
            plans.Add(new DeferralPlan { Name = r.Name, Source = $"{code} – {r.SourceAccount?.Name}", Kind = code.StartsWith("3387") ? "Doanh thu chưa thực hiện" : "Chi phí trả trước / phân bổ khác", Total = done + Math.Abs(bal), Allocated = done, Next = r.NextDate,
                Targets = string.Join(", ", r.Lines.Where(l => l.Percent > 0).Select(l => $"{l.Account?.Code} {l.Percent:0.##}%")) });
        }
        return (rows, plans);
    }

    /// <summary>Sổ tiền gửi ngân hàng không kỳ hạn (TK 112): số dư đầu kỳ, thu, chi, số dư cuối kỳ của từng tài khoản ngân hàng</summary>
    public async Task<List<DepositRow>> DepositsAsync(DateTime from, DateTime to)
    {
        var f = from.Date; var t = to.Date;
        var accounts = await _db.CashAccounts.AsNoTracking().Include(c => c.Account).Where(c => c.Type == CashAccountType.Bank && c.IsActive).OrderBy(c => c.Code).ToListAsync();
        var ids = accounts.Select(a => a.AccountId).Distinct().ToList();
        var rows = await _db.JournalLines.AsNoTracking().Where(l => ids.Contains(l.AccountId) && l.JournalEntry!.Status == DocStatus.Posted && l.JournalEntry.Date <= t)
            .GroupBy(l => l.AccountId).Select(g => new { Id = g.Key, Open = g.Where(x => x.JournalEntry!.Date < f).Sum(x => x.Debit - x.Credit), In = g.Where(x => x.JournalEntry!.Date >= f).Sum(x => x.Debit), Out = g.Where(x => x.JournalEntry!.Date >= f).Sum(x => x.Credit) }).ToDictionaryAsync(x => x.Id);
        return accounts.Select(a => { var x = rows.GetValueOrDefault(a.AccountId); return new DepositRow { Account = a, Opening = x?.Open ?? 0, In = x?.In ?? 0, Out = x?.Out ?? 0 }; }).ToList();
    }
}
