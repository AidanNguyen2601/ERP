using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>
/// Báo trạng thái đơn vận chuyển cho khách qua email (SMTP của hệ thống) và Zalo (Zalo Official Account), theo cài đặt của từng khách.
/// Lỗi gửi không làm hỏng nghiệp vụ: chỉ ghi vào nhật ký gửi (EmailOutbox, nguồn "VD:{mã đơn}").
/// </summary>
public class TransportNoticeService
{
    private readonly ErpDbContext _db; private readonly MailService _mail; private readonly ChannelService _channel; private readonly SettingsService _set; private readonly ErpSettings _cfg;
    private readonly ILogger<TransportNoticeService> _log;
    public TransportNoticeService(ErpDbContext db, MailService mail, ChannelService channel, SettingsService set, IOptions<ErpSettings> cfg, ILogger<TransportNoticeService> log)
    { _db = db; _mail = mail; _channel = channel; _set = set; _cfg = cfg.Value; _log = log; }

    public static string SourceOf(int orderId) => "VD:" + orderId;

    private static bool Wants(TransportNoticeSetting s, TransportStatus st) => st switch
    {
        TransportStatus.PickedUp => s.OnPickedUp,
        TransportStatus.InTransit => s.OnInTransit,
        TransportStatus.Delivered => s.OnDelivered,
        TransportStatus.Failed => s.OnFailed,
        _ => false
    };

    public async Task NotifyAsync(TransportOrder o, TransportStatus status, string? location, string? note)
    {
        if (o.CustomerId == null) return;
        try
        {
            var s = await _db.TransportNoticeSettings.AsNoTracking().FirstOrDefaultAsync(x => x.CustomerId == o.CustomerId && x.IsActive);
            if (s == null || !Wants(s, status)) return;
            var baseUrl = (await _set.GetAsync("App.BaseUrl")).Trim().TrimEnd('/');
            var link = baseUrl.Length > 0 && o.TrackingCode != null ? $"{baseUrl}/Track?code={o.TrackingCode}" : null;
            var title = $"Đơn {o.Number}: {status.GetDisplayName()}";
            var lines = new List<string> { $"Tuyến: {o.Origin} → {o.Destination}" };
            if (!string.IsNullOrWhiteSpace(location)) lines.Add("Vị trí: " + location);
            if (status == TransportStatus.Delivered && o.ReceiverName != null) lines.Add($"Người nhận: {o.ReceiverName} lúc {o.PodAt:HH:mm dd/MM/yyyy}");
            if (status == TransportStatus.Failed && !string.IsNullOrWhiteSpace(note)) lines.Add("Lý do: " + note);
            if (o.CodAmount > 0 && status == TransportStatus.Delivered) lines.Add($"Tiền thu hộ đã thu: {o.CodCollected.ToMoney()} đ");
            if (!string.IsNullOrWhiteSpace(s.Email))
            {
                var html = $"<p>{WebUtility.HtmlEncode(_cfg.CompanyName)} xin thông báo:</p><p><b>{WebUtility.HtmlEncode(title)}</b></p><ul>"
                    + string.Concat(lines.Select(l => $"<li>{WebUtility.HtmlEncode(l)}</li>")) + "</ul>"
                    + (link == null ? "" : $"<p>Tra cứu hành trình: <a href=\"{link}\">{link}</a></p>");
                await _mail.QueueAsync(s.Email, $"[{_cfg.CompanyName}] {title}", html, source: SourceOf(o.Id));
            }
            if (!string.IsNullOrWhiteSpace(s.ZaloUserId))
                await _channel.LogAndSendAsync(new EmailOutbox { Channel = "zalo", ToAddresses = s.ZaloUserId.Trim(), Subject = title.Length > 300 ? title[..300] : title, Body = ChannelService.ZaloText(title, string.Join("\n", lines), link), Source = SourceOf(o.Id) });
        }
        catch (Exception ex) { _log.LogWarning(ex, "Không gửi được thông báo đơn {Order}", o.Number); }
    }

    public async Task<TransportNoticeSetting> SaveAsync(TransportNoticeSetting m)
    {
        if (!await _db.Partners.AnyAsync(p => p.Id == m.CustomerId && p.IsCustomer)) throw new BusinessException("Chọn khách hàng.");
        m.Email = string.IsNullOrWhiteSpace(m.Email) ? null : m.Email.Trim(); m.ZaloUserId = string.IsNullOrWhiteSpace(m.ZaloUserId) ? null : m.ZaloUserId.Trim();
        if (m.Email == null && m.ZaloUserId == null) throw new BusinessException("Nhập email hoặc Zalo user id để nhận thông báo.");
        foreach (var e in (m.Email ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(e)) throw new BusinessException($"Email {e} không hợp lệ.");
        var e2 = await _db.TransportNoticeSettings.FirstOrDefaultAsync(x => x.CustomerId == m.CustomerId);
        if (e2 == null) { m.Id = 0; _db.TransportNoticeSettings.Add(m); e2 = m; }
        else { e2.Email = m.Email; e2.ZaloUserId = m.ZaloUserId; e2.OnPickedUp = m.OnPickedUp; e2.OnInTransit = m.OnInTransit; e2.OnDelivered = m.OnDelivered; e2.OnFailed = m.OnFailed; e2.IsActive = m.IsActive; }
        await _db.SaveChangesAsync(); return e2;
    }
}
