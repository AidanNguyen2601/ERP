using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record RebatePreviewRow(Partner Partner, decimal Sales, decimal RatePct, decimal Amount, bool Exists, decimal NextThreshold);

/// <summary>
/// Chiết khấu doanh số cuối kỳ: tính theo bậc trên doanh số thuần cả quý / năm, trích trước vào giảm trừ doanh thu (Nợ 521 / Có 3388)
/// và khi chi trả thì đảo khoản trích trước rồi lập hóa đơn điều chỉnh giảm (giảm giá hàng bán) cho khách hàng.
/// </summary>
public class RebateService
{
    public const string NotePrefix = "Chiết khấu doanh số";
    private readonly ErpDbContext _db; private readonly AccountingService _acc; private readonly SalesCreditService _credit; private readonly CurrentUser _user;
    public RebateService(ErpDbContext db, AccountingService acc, SalesCreditService credit, CurrentUser user) { _db = db; _acc = acc; _credit = credit; _user = user; }

    /// <summary>Tỷ lệ của bậc cao nhất mà doanh số đạt được; chưa đạt bậc nào thì 0</summary>
    public static decimal RateFor(IEnumerable<RebateTier> tiers, decimal sales) =>
        tiers.Where(t => sales >= t.FromAmount && t.RatePct > 0).OrderByDescending(t => t.FromAmount).Select(t => t.RatePct).FirstOrDefault();

    public static (DateTime From, DateTime To, string Label) PeriodOf(RebatePeriod p, DateTime day)
    {
        if (p == RebatePeriod.Year) return (new DateTime(day.Year, 1, 1), new DateTime(day.Year, 12, 31), day.Year.ToString());
        var q = (day.Month - 1) / 3; var from = new DateTime(day.Year, q * 3 + 1, 1);
        return (from, from.AddMonths(3).AddDays(-1), $"{day.Year}-Q{q + 1}");
    }

    /// <summary>Doanh số thuần chưa thuế của khách trong kỳ, không trừ các khoản giảm do chính chiết khấu doanh số</summary>
    public async Task<decimal> NetSalesAsync(int partnerId, DateTime from, DateTime to)
    {
        var sales = await _db.Invoices.Where(i => i.PartnerId == partnerId && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.Date >= from && i.Date <= to).SumAsync(i => (decimal?)i.Subtotal) ?? 0;
        var credits = await _db.SalesCreditNotes.Where(n => n.CustomerId == partnerId && n.Status == DocStatus.Posted && n.Date >= from && n.Date <= to && !n.Reason.StartsWith(NotePrefix)).SumAsync(n => (decimal?)n.Subtotal) ?? 0;
        return sales - credits;
    }

    public async Task<RebateProgram> SaveProgramAsync(RebateProgram p, IList<(decimal From, decimal Rate)> tiers)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) throw new BusinessException("Nhập tên chương trình.");
        tiers = tiers.Where(t => t.Rate > 0).ToList();
        if (tiers.Count == 0) throw new BusinessException("Khai báo ít nhất một bậc chiết khấu.");
        if (tiers.Any(t => t.Rate > 100 || t.From < 0)) throw new BusinessException("Tỷ lệ phải từ 0 đến 100% và doanh số không âm.");
        if (tiers.GroupBy(t => t.From).Any(g => g.Count() > 1)) throw new BusinessException("Hai bậc không được có cùng mức doanh số.");
        if (p.ValidTo != null && p.ValidTo < p.ValidFrom) throw new BusinessException("Ngày kết thúc phải sau ngày bắt đầu.");
        if (p.PartnerId != null && !await _db.Partners.AnyAsync(x => x.Id == p.PartnerId && x.IsCustomer)) throw new BusinessException("Khách hàng không hợp lệ.");
        RebateProgram target;
        if (p.Id > 0)
        {
            target = await _db.RebatePrograms.Include(x => x.Tiers).FirstOrDefaultAsync(x => x.Id == p.Id) ?? throw new BusinessException("Không tìm thấy chương trình.");
            _db.RebateTiers.RemoveRange(target.Tiers); target.Tiers = new();
        }
        else { target = new RebateProgram(); _db.RebatePrograms.Add(target); }
        target.Name = p.Name.Trim(); target.Period = p.Period; target.PartnerId = p.PartnerId; target.ValidFrom = p.ValidFrom.Date; target.ValidTo = p.ValidTo?.Date; target.IsActive = p.IsActive;
        foreach (var t in tiers.OrderBy(t => t.From)) target.Tiers.Add(new RebateTier { FromAmount = t.From, RatePct = t.Rate });
        await _db.SaveChangesAsync(); return target;
    }

    /// <summary>Tính chiết khấu của kỳ chứa ngày <paramref name="day"/> cho mọi khách hàng thuộc chương trình</summary>
    public async Task<(string Label, DateTime From, DateTime To, List<RebatePreviewRow> Rows)> PreviewAsync(int programId, DateTime day)
    {
        var p = await _db.RebatePrograms.Include(x => x.Tiers).FirstOrDefaultAsync(x => x.Id == programId) ?? throw new BusinessException("Không tìm thấy chương trình.");
        var (from, to, label) = PeriodOf(p.Period, day);
        if (to < p.ValidFrom || (p.ValidTo != null && from > p.ValidTo)) throw new BusinessException("Kỳ này nằm ngoài thời gian áp dụng của chương trình.");
        var q = _db.Partners.Where(x => x.IsCustomer);
        if (p.PartnerId != null) q = q.Where(x => x.Id == p.PartnerId);
        else
        {
            var ids = _db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.Date >= from && i.Date <= to && i.PartnerId != null).Select(i => i.PartnerId!.Value);
            q = q.Where(x => ids.Contains(x.Id));
        }
        var exists = (await _db.RebateAccruals.Where(a => a.ProgramId == programId && a.PeriodLabel == label && a.Status != RebateStatus.Cancelled).Select(a => a.PartnerId).ToListAsync()).ToHashSet();
        var rows = new List<RebatePreviewRow>();
        foreach (var c in await q.OrderBy(x => x.Name).ToListAsync())
        {
            var sales = await NetSalesAsync(c.Id, from, to);
            var rate = RateFor(p.Tiers, sales);
            var next = p.Tiers.Where(t => t.FromAmount > sales && t.RatePct > rate).OrderBy(t => t.FromAmount).Select(t => t.FromAmount).FirstOrDefault();
            rows.Add(new RebatePreviewRow(c, sales, rate, Math.Round(sales * rate / 100m, 0), exists.Contains(c.Id), next));
        }
        return (label, from, to, rows);
    }

    /// <summary>Trích trước chiết khấu của kỳ: ghi nhận vào giảm trừ doanh thu ngày cuối kỳ (hoặc hôm nay nếu kỳ chưa kết thúc)</summary>
    public async Task<List<RebateAccrual>> AccrueAsync(int programId, DateTime day)
    {
        var (label, from, to, rows) = await PreviewAsync(programId, day);
        var date = to > DateTime.Today ? DateTime.Today : to;
        await _acc.EnsurePeriodOpenAsync(date);
        var expense = await _acc.RuleAsync(PostingCatalog.CnPriceReduction);
        var liability = (await _db.Accounts.FirstOrDefaultAsync(a => a.Code == "3388") ?? throw new BusinessException("Chưa có tài khoản 3388.")).Id;
        var made = new List<RebateAccrual>();
        foreach (var r in rows.Where(r => !r.Exists && r.Amount > 0))
        {
            var a = new RebateAccrual
            {
                ProgramId = programId, PartnerId = r.Partner.Id, PeriodLabel = label, FromDate = from, ToDate = to, Sales = r.Sales, RatePct = r.RatePct, Amount = r.Amount,
                Number = await DocNumbers.NextAsync(_db.RebateAccruals.Select(x => x.Number), "CK", date)
            };
            _db.RebateAccruals.Add(a); await _db.SaveChangesAsync();
            var je = await _acc.PostAsync(date, $"Trích trước chiết khấu doanh số {a.Number} – {r.Partner.Name} ({label})", JournalSource.Rebate, a.Number, a.Id,
                new[] { new JLine(expense, a.Amount, 0, null, a.Number), new JLine(liability, 0, a.Amount, r.Partner.Id, $"Chiết khấu phải trả {label}") });
            a.AccrualJournalId = je.Id; made.Add(a);
        }
        await _db.SaveChangesAsync(); return made;
    }

    /// <summary>Chi trả: đảo khoản trích trước, lập hóa đơn điều chỉnh giảm (giảm giá hàng bán) trên các hóa đơn của kỳ, mới nhất trước</summary>
    public async Task<RebateAccrual> SettleAsync(int accrualId, DateTime date)
    {
        var a = await _db.RebateAccruals.Include(x => x.Partner).FirstOrDefaultAsync(x => x.Id == accrualId) ?? throw new BusinessException("Không tìm thấy khoản chiết khấu.");
        if (a.Status != RebateStatus.Accrued) throw new BusinessException("Khoản chiết khấu không ở trạng thái chờ chi trả.");
        await _acc.EnsurePeriodOpenAsync(date);
        var invoices = await _db.Invoices.Include(i => i.Lines).Where(i => i.PartnerId == a.PartnerId && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.Series != "DK" && i.Date >= a.FromDate && i.Date <= a.ToDate && i.Date <= date)
            .OrderByDescending(i => i.Date).ThenByDescending(i => i.Id).ToListAsync();
        var left = a.Amount; var forms = new List<CreditNoteForm>();
        foreach (var inv in invoices)
        {
            if (left <= 0) break;
            var credited = await _credit.CreditedAsync(inv.Id);
            var form = new CreditNoteForm { InvoiceId = inv.Id, Date = date, Kind = CreditNoteKind.PriceReduction, Reason = $"{NotePrefix} {a.PeriodLabel} ({a.Number})" };
            foreach (var l in inv.Lines.OrderByDescending(l => l.Amount))
            {
                if (left <= 0) break;
                var rem = l.Amount - (credited.TryGetValue(l.Id, out var c) ? c.Amount : 0);
                var take = Math.Min(rem, left);
                if (take > 0) { form.Lines.Add(new CreditLineInput { InvoiceLineId = l.Id, Amount = take }); left -= take; }
            }
            if (form.Lines.Count > 0) forms.Add(form);
        }
        if (left > 0) throw new BusinessException($"Các hóa đơn của kỳ không còn đủ giá trị để điều chỉnh giảm (thiếu {left.ToMoney()}).");
        var numbers = new List<string>();
        foreach (var f in forms) numbers.Add((await _credit.CreateAsync(f)).Number);
        var expense = await _acc.RuleAsync(PostingCatalog.CnPriceReduction);
        var liability = (await _db.Accounts.FirstAsync(x => x.Code == "3388")).Id;
        await _acc.PostAsync(date, $"Đảo trích trước chiết khấu {a.Number} khi chi trả", JournalSource.Rebate, a.Number, a.Id,
            new[] { new JLine(liability, a.Amount, 0, a.PartnerId, a.Number), new JLine(expense, 0, a.Amount, null, a.Number) });
        a.Status = RebateStatus.Settled; a.SettledDate = date.Date; a.CreditNotes = string.Join(", ", numbers);
        await _db.SaveChangesAsync(); return a;
    }

    /// <summary>Hủy khoản trích trước chưa chi trả: đảo bút toán</summary>
    public async Task CancelAsync(int accrualId)
    {
        var a = await _db.RebateAccruals.FindAsync(accrualId) ?? throw new BusinessException("Không tìm thấy khoản chiết khấu.");
        if (a.Status != RebateStatus.Accrued) throw new BusinessException("Chỉ hủy được khoản chưa chi trả.");
        await _acc.ReverseAsync(a.AccrualJournalId, DateTime.Today, $"Hủy trích trước chiết khấu {a.Number}");
        a.Status = RebateStatus.Cancelled; await _db.SaveChangesAsync();
    }
}
