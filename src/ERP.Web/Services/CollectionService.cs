using Microsoft.EntityFrameworkCore;
using System.Net;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Một khách hàng có nợ quá hạn cần thu, kèm lần liên hệ gần nhất và hẹn thanh toán đang chờ</summary>
public record DebtWork(Partner Partner, decimal Overdue, decimal Outstanding, int OldestDays, int InvoiceCount, DebtFollowUp? Last, DebtFollowUp? OpenPromise, string State, string? Collector);

public record CollectorStat(string Name, int Contacts, int Promises, int Kept, int Broken, int Open, decimal Promised, decimal Collected)
{
    public decimal KeptRatePct => Kept + Broken == 0 ? 0 : Math.Round(Kept * 100m / (Kept + Broken), 1);
}

/// <summary>
/// Thu nợ: danh sách khách quá hạn theo thứ tự ưu tiên, nhật ký liên hệ, hẹn thanh toán (tự đánh giá đúng hẹn / lỡ hẹn theo phiếu thu thực tế), gửi email nhắc nợ và thống kê tỷ lệ giữ hẹn.
/// </summary>
public class CollectionService
{
    private readonly ErpDbContext _db; private readonly SettingsService _set; private readonly CurrentUser _user; private readonly MailService _mail;
    public CollectionService(ErpDbContext db, SettingsService set, CurrentUser user, MailService mail) { _db = db; _set = set; _user = user; _mail = mail; }

    public async Task<int> ContactEveryDaysAsync() => (int)await _set.DecAsync("Collect.ContactEveryDays", 7);
    public async Task<int> GraceDaysAsync() => (int)await _set.DecAsync("Collect.GraceDays", 0);

    /// <summary>Trạng thái công việc: lỡ hẹn → hẹn hôm nay → chưa từng liên hệ → lâu chưa liên hệ → đã hẹn → mới liên hệ</summary>
    public static string Classify(DebtFollowUp? last, DebtFollowUp? promise, DateTime today, int everyDays)
    {
        if (promise != null) { var d = promise.PromiseDate!.Value.Date; return d < today ? "broken" : d == today ? "today" : "promised"; }
        if (last == null) return "never";
        return (today - last.Date.Date).Days >= everyDays ? "stale" : "recent";
    }

    public static int Rank(string state) => state switch { "broken" => 0, "today" => 1, "never" => 2, "stale" => 3, "promised" => 4, _ => 5 };

    /// <summary>Đánh giá một hẹn thanh toán: đã trả đủ → đúng hẹn; quá hạn hẹn (cộng ngày châm chước) mà chưa đủ → lỡ hẹn</summary>
    public static PromiseStatus Judge(DebtFollowUp f, decimal paid, DateTime today, int graceDays)
    {
        if (f.PromiseStatus != PromiseStatus.Open || f.PromiseDate == null) return f.PromiseStatus;
        if (paid >= f.PromiseAmount) return PromiseStatus.Kept;
        return today > f.PromiseDate.Value.Date.AddDays(graceDays) ? PromiseStatus.Broken : PromiseStatus.Open;
    }

    /// <summary>Tiền khách trả (phiếu thu đã ghi sổ) từ ngày liên hệ đến hết hạn hẹn</summary>
    public async Task<decimal> PaidAsync(DebtFollowUp f, int graceDays)
    {
        var to = f.PromiseDate!.Value.Date.AddDays(graceDays + 1);
        return await _db.CashVouchers.Where(v => v.PartnerId == f.PartnerId && v.Type == CashVoucherType.Receipt && v.Purpose == CashPurpose.CustomerReceipt && v.Status == DocStatus.Posted && v.Date >= f.Date.Date && v.Date < to).SumAsync(v => (decimal?)v.Amount) ?? 0;
    }

    /// <summary>Chốt trạng thái các hẹn đang chờ (gọi khi mở màn hình thu nợ)</summary>
    public async Task<int> EvaluateAsync(DateTime? now = null)
    {
        var today = (now ?? DateTime.Today).Date; var grace = await GraceDaysAsync(); var n = 0;
        foreach (var f in await _db.DebtFollowUps.Where(x => x.PromiseStatus == PromiseStatus.Open).ToListAsync())
        {
            var paid = await PaidAsync(f, grace); var st = Judge(f, paid, today, grace);
            if (st == PromiseStatus.Open) continue;
            f.PromiseStatus = st; f.PaidAmount = paid; f.JudgedAt = DateTime.Now; n++;
        }
        if (n > 0) await _db.SaveChangesAsync();
        return n;
    }

    public async Task<List<DebtWork>> WorklistAsync(int? collectorId = null, DateTime? now = null)
    {
        var today = (now ?? DateTime.Today).Date; var every = await ContactEveryDaysAsync();
        var invs = await _db.Invoices.AsNoTracking().Include(i => i.Partner).Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total).ToListAsync();
        var follow = await _db.DebtFollowUps.AsNoTracking().OrderByDescending(f => f.Date).ThenByDescending(f => f.Id).ToListAsync();
        var users = await _db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName);
        var res = new List<DebtWork>();
        foreach (var g in invs.GroupBy(i => i.PartnerId))
        {
            var p = g.First().Partner!; if (collectorId != null && p.CollectorId != collectorId) continue;
            var late = g.Where(i => i.DueDate.Date < today).ToList(); if (late.Count == 0) continue;
            var mine = follow.Where(f => f.PartnerId == p.Id).ToList();
            var last = mine.FirstOrDefault(); var promise = mine.FirstOrDefault(f => f.PromiseStatus == PromiseStatus.Open);
            res.Add(new DebtWork(p, late.Sum(i => i.Total - i.PaidAmount), g.Sum(i => i.Total - i.PaidAmount), late.Max(i => (today - i.DueDate.Date).Days), late.Count, last, promise,
                Classify(last, promise, today, every), p.CollectorId != null && users.TryGetValue(p.CollectorId.Value, out var nm) ? nm : null));
        }
        return res.OrderBy(w => Rank(w.State)).ThenByDescending(w => w.Overdue).ToList();
    }

    public async Task<DebtFollowUp> AddAsync(int partnerId, FollowUpChannel channel, FollowUpResult result, string? note, DateTime? promiseDate, decimal promiseAmount, DateTime? date = null)
    {
        var p = await _db.Partners.FindAsync(partnerId) ?? throw new BusinessException("Không tìm thấy khách hàng.");
        if (!p.IsCustomer) throw new BusinessException("Chỉ ghi nhắc nợ cho khách hàng.");
        var day = (date ?? DateTime.Today).Date;
        var f = new DebtFollowUp { PartnerId = partnerId, Date = day, Channel = channel, Result = result, Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(), CreatedById = _user.Id, CreatedByName = _user.Name };
        if (result == FollowUpResult.Promised)
        {
            if (promiseDate == null || promiseDate.Value.Date < day) throw new BusinessException("Nhập ngày hẹn thanh toán (không trước ngày liên hệ).");
            if (promiseAmount <= 0) throw new BusinessException("Nhập số tiền khách hẹn thanh toán.");
            f.PromiseDate = promiseDate.Value.Date; f.PromiseAmount = Math.Round(promiseAmount, 0); f.PromiseStatus = PromiseStatus.Open;
            foreach (var old in await _db.DebtFollowUps.Where(x => x.PartnerId == partnerId && x.PromiseStatus == PromiseStatus.Open).ToListAsync()) old.PromiseStatus = PromiseStatus.Replaced;
        }
        else if (promiseDate != null || promiseAmount > 0) throw new BusinessException("Chỉ nhập ngày và số tiền hẹn khi kết quả là \"Hẹn thanh toán\".");
        _db.DebtFollowUps.Add(f); await _db.SaveChangesAsync();
        return f;
    }

    public async Task AssignCollectorAsync(int partnerId, int? userId)
    {
        var p = await _db.Partners.FindAsync(partnerId) ?? throw new BusinessException("Không tìm thấy khách hàng.");
        if (userId != null && !await _db.Users.AnyAsync(u => u.Id == userId && u.IsActive)) throw new BusinessException("Người phụ trách không hợp lệ.");
        p.CollectorId = userId; await _db.SaveChangesAsync();
    }

    public static string ReminderHtml(string customer, IEnumerable<Invoice> overdue, DateTime today)
    {
        var rows = string.Concat(overdue.OrderBy(i => i.DueDate).Select(i => $"<tr><td>{WebUtility.HtmlEncode(i.InvoiceNo ?? i.Number)}</td><td>{i.DueDate:dd/MM/yyyy}</td><td>{(today - i.DueDate.Date).Days}</td><td style=\"text-align:right\">{(i.Total - i.PaidAmount).ToMoney()}</td></tr>"));
        return $"<p>Kính gửi {WebUtility.HtmlEncode(customer)},</p><p>Theo sổ sách, các khoản sau đã quá hạn thanh toán. Kính mong Quý khách sắp xếp thanh toán; nếu đã thanh toán xin bỏ qua thư này.</p>"
            + $"<table border=\"1\" cellpadding=\"4\" cellspacing=\"0\"><tr><th>Hóa đơn</th><th>Hạn thanh toán</th><th>Quá hạn (ngày)</th><th>Còn nợ</th></tr>{rows}</table><p>Trân trọng.</p>";
    }

    /// <summary>Gửi email nhắc nợ cho khách có email và ghi một lần liên hệ</summary>
    public async Task<DebtFollowUp> SendReminderAsync(int partnerId)
    {
        var p = await _db.Partners.FindAsync(partnerId) ?? throw new BusinessException("Không tìm thấy khách hàng.");
        if (string.IsNullOrWhiteSpace(p.Email)) throw new BusinessException("Khách hàng chưa có email. Bổ sung email ở danh mục khách hàng.");
        var today = DateTime.Today;
        var late = await _db.Invoices.Where(i => i.PartnerId == partnerId && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.DueDate < today).ToListAsync();
        if (late.Count == 0) throw new BusinessException("Khách hàng không có hóa đơn quá hạn.");
        await _mail.QueueAsync(p.Email!, $"Nhắc thanh toán công nợ quá hạn ({late.Count} hóa đơn)", ReminderHtml(p.Name, late, today), source: "Nhắc nợ");
        return await AddAsync(partnerId, FollowUpChannel.Email, FollowUpResult.Contacted, $"Gửi email nhắc nợ {late.Count} hóa đơn, còn {late.Sum(i => i.Total - i.PaidAmount).ToMoney()} đ", null, 0);
    }

    public async Task<List<CollectorStat>> StatsAsync(DateTime from, DateTime to)
    {
        var rows = await _db.DebtFollowUps.AsNoTracking().Where(f => f.Date >= from.Date && f.Date <= to.Date).ToListAsync();
        return rows.GroupBy(f => f.CreatedByName ?? "(không rõ)").Select(g =>
        {
            var pr = g.Where(f => f.PromiseStatus is PromiseStatus.Open or PromiseStatus.Kept or PromiseStatus.Broken).ToList();
            return new CollectorStat(g.Key, g.Count(), pr.Count, pr.Count(f => f.PromiseStatus == PromiseStatus.Kept), pr.Count(f => f.PromiseStatus == PromiseStatus.Broken), pr.Count(f => f.PromiseStatus == PromiseStatus.Open),
                pr.Sum(f => f.PromiseAmount), pr.Where(f => f.PromiseStatus != PromiseStatus.Open).Sum(f => f.PaidAmount));
        }).OrderByDescending(s => s.Contacts).ToList();
    }
}
