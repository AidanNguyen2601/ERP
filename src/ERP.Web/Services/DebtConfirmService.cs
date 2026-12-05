using System.Net;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record ConfirmSummary(int Total, int Sent, int Confirmed, int Disputed, int Waiting, decimal DisputedAmount);

/// <summary>Đối chiếu công nợ cuối kỳ: lập biên bản cho từng khách còn số dư, gửi email kèm liên kết xác nhận, ghi nhận phản hồi và theo dõi chênh lệch</summary>
public class DebtConfirmService
{
    private readonly ErpDbContext _db; private readonly AccountingService _acc; private readonly MailService _mail; private readonly SettingsService _set; private readonly CurrentUser _user;
    public DebtConfirmService(ErpDbContext db, AccountingService acc, MailService mail, SettingsService set, CurrentUser user, Microsoft.Extensions.Options.IOptions<ErpSettings> cfg) { _db = db; _acc = acc; _mail = mail; _set = set; _user = user; _cfg = cfg.Value; }
    private readonly ErpSettings _cfg;

    /// <summary>Lập biên bản cho mọi khách hàng còn số dư phải thu (khác 0) tại ngày chốt; khách đã có biên bản còn hiệu lực cùng ngày thì bỏ qua</summary>
    public async Task<List<DebtConfirmation>> CreateBatchAsync(DateTime asOf, int? onlyPartnerId = null)
    {
        var day = asOf.Date; if (day > DateTime.Today) throw new BusinessException("Ngày chốt không được ở tương lai.");
        var balances = await _acc.PartnerBalancesAsync("131", day);
        var existing = (await _db.DebtConfirmations.Where(c => c.AsOfDate == day && c.Status != ConfirmStatus.Cancelled).Select(c => c.PartnerId).ToListAsync()).ToHashSet();
        var made = new List<DebtConfirmation>();
        foreach (var (pid, bal) in balances.Where(b => b.Value != 0 && (onlyPartnerId == null || b.Key == onlyPartnerId)).OrderBy(b => b.Key))
        {
            if (existing.Contains(pid)) continue;
            var c = new DebtConfirmation { PartnerId = pid, AsOfDate = day, OurBalance = bal, CreatedById = _user.Id, Number = await DocNumbers.NextAsync(_db.DebtConfirmations.Select(x => x.Number), "DC", day) };
            _db.DebtConfirmations.Add(c); await _db.SaveChangesAsync(); made.Add(c);
        }
        return made;
    }

    public static string BodyHtml(string customer, DateTime asOf, decimal balance, IEnumerable<Invoice> open, string company, string? link)
    {
        var rows = string.Concat(open.OrderBy(i => i.Date).Select(i => $"<tr><td>{WebUtility.HtmlEncode(i.InvoiceNo ?? i.Number)}</td><td>{i.Date:dd/MM/yyyy}</td><td style=\"text-align:right\">{(i.Total - i.PaidAmount).ToMoney()}</td></tr>"));
        var act = link != null ? $"<p>Vui lòng bấm vào liên kết sau để xác nhận số dư hoặc báo chênh lệch: <a href=\"{WebUtility.HtmlEncode(link)}\">{WebUtility.HtmlEncode(link)}</a></p>" : "<p>Vui lòng phản hồi thư này để xác nhận số dư hoặc báo chênh lệch.</p>";
        return $"<p>Kính gửi {WebUtility.HtmlEncode(customer)},</p><p>{WebUtility.HtmlEncode(company)} xin đối chiếu công nợ đến hết ngày {asOf:dd/MM/yyyy}. Theo sổ sách của chúng tôi, số dư Quý khách còn phải thanh toán là <b>{balance.ToMoney()} đ</b>.</p>"
            + (rows.Length > 0 ? $"<table border=\"1\" cellpadding=\"4\" cellspacing=\"0\"><tr><th>Hóa đơn</th><th>Ngày</th><th>Còn nợ</th></tr>{rows}</table>" : "") + act + "<p>Trân trọng.</p>";
    }

    public async Task<DebtConfirmation> SendAsync(int id)
    {
        var c = await _db.DebtConfirmations.Include(x => x.Partner).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy biên bản.");
        if (c.Status is not (ConfirmStatus.Draft or ConfirmStatus.Sent)) throw new BusinessException("Biên bản đã có phản hồi hoặc đã hủy.");
        if (string.IsNullOrWhiteSpace(c.Partner!.Email)) throw new BusinessException($"Khách hàng {c.Partner.Name} chưa có email. Bổ sung email ở danh mục khách hàng hoặc in biên bản gửi trực tiếp.");
        var open = await _db.Invoices.Where(i => i.PartnerId == c.PartnerId && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.Date <= c.AsOfDate).ToListAsync();
        var baseUrl = (await _set.GetAsync("Confirm.PublicBaseUrl")).Trim().TrimEnd('/');
        var link = string.IsNullOrEmpty(baseUrl) ? null : $"{baseUrl}/DebtConfirmPublic/Respond/{c.Token}";
        await _mail.QueueAsync(c.Partner.Email!, $"Đối chiếu công nợ đến {c.AsOfDate:dd/MM/yyyy}", BodyHtml(c.Partner.Name, c.AsOfDate, c.OurBalance, open, _cfg.CompanyName, link), source: "Đối chiếu công nợ");
        c.Status = ConfirmStatus.Sent; c.SentAt = DateTime.Now; c.SentTo = c.Partner.Email; await _db.SaveChangesAsync(); return c;
    }

    /// <summary>Ghi nhận phản hồi của khách: đồng ý với số dư, hoặc báo số dư khác kèm giải thích</summary>
    public async Task<DebtConfirmation> RespondAsync(int id, bool agree, decimal? customerBalance, string? note, string? by, string channel)
    {
        var c = await _db.DebtConfirmations.FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy biên bản.");
        return await ApplyAsync(c, agree, customerBalance, note, by, channel);
    }

    public async Task<DebtConfirmation?> ByTokenAsync(string token) => string.IsNullOrWhiteSpace(token) ? null : await _db.DebtConfirmations.Include(x => x.Partner).FirstOrDefaultAsync(x => x.Token == token);

    public async Task<DebtConfirmation> RespondByTokenAsync(string token, bool agree, decimal? customerBalance, string? note, string? by)
    {
        var c = await ByTokenAsync(token) ?? throw new BusinessException("Liên kết không hợp lệ.");
        return await ApplyAsync(c, agree, customerBalance, note, by, "Khách phản hồi qua liên kết email");
    }

    private async Task<DebtConfirmation> ApplyAsync(DebtConfirmation c, bool agree, decimal? customerBalance, string? note, string? by, string channel)
    {
        if (c.Status is not (ConfirmStatus.Draft or ConfirmStatus.Sent)) throw new BusinessException("Biên bản đã có phản hồi hoặc đã hủy.");
        if (agree) { c.Status = ConfirmStatus.Confirmed; c.CustomerBalance = c.OurBalance; c.Difference = 0; }
        else
        {
            if (customerBalance == null) throw new BusinessException("Nhập số dư theo sổ sách của khách hàng.");
            if (customerBalance == c.OurBalance) throw new BusinessException("Số dư khách nhập bằng số dư của chúng tôi: hãy chọn \"Xác nhận đúng\".");
            if (string.IsNullOrWhiteSpace(note)) throw new BusinessException("Ghi lý do chênh lệch để kế toán đối chiếu.");
            c.Status = ConfirmStatus.Disputed; c.CustomerBalance = customerBalance; c.Difference = c.OurBalance - customerBalance.Value;
        }
        c.ResponseNote = string.IsNullOrWhiteSpace(note) ? null : (note.Trim().Length > 500 ? note.Trim()[..500] : note.Trim());
        c.RespondedBy = string.IsNullOrWhiteSpace(by) ? null : (by.Trim().Length > 120 ? by.Trim()[..120] : by.Trim());
        c.ResponseChannel = channel; c.RespondedAt = DateTime.Now; await _db.SaveChangesAsync(); return c;
    }

    public async Task ResolveAsync(int id, string? note)
    {
        var c = await _db.DebtConfirmations.FindAsync(id) ?? throw new BusinessException("Không tìm thấy biên bản.");
        if (c.Status != ConfirmStatus.Disputed) throw new BusinessException("Chỉ xử lý biên bản khách báo chênh lệch.");
        if (string.IsNullOrWhiteSpace(note)) throw new BusinessException("Ghi cách xử lý chênh lệch.");
        c.Resolved = true; c.ResolveNote = note.Trim(); await _db.SaveChangesAsync();
    }

    public async Task CancelAsync(int id)
    {
        var c = await _db.DebtConfirmations.FindAsync(id) ?? throw new BusinessException("Không tìm thấy biên bản.");
        if (c.Status is ConfirmStatus.Confirmed or ConfirmStatus.Disputed) throw new BusinessException("Biên bản đã có phản hồi, không hủy được.");
        c.Status = ConfirmStatus.Cancelled; await _db.SaveChangesAsync();
    }

    public async Task<ConfirmSummary> SummaryAsync(DateTime asOf)
    {
        var l = await _db.DebtConfirmations.AsNoTracking().Where(c => c.AsOfDate == asOf.Date && c.Status != ConfirmStatus.Cancelled).ToListAsync();
        return new ConfirmSummary(l.Count, l.Count(c => c.SentAt != null), l.Count(c => c.Status == ConfirmStatus.Confirmed), l.Count(c => c.Status == ConfirmStatus.Disputed),
            l.Count(c => c.Status is ConfirmStatus.Draft or ConfirmStatus.Sent), l.Where(c => c.Status == ConfirmStatus.Disputed && !c.Resolved).Sum(c => Math.Abs(c.Difference)));
    }
}
