using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Phát hành tài liệu từ mẫu Word: tải Word / PDF, gửi email kèm tệp, lưu bản đã phát hành.</summary>
public sealed partial class DocTemplatesController
{
    private const string DocxType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private static readonly Regex EmailRx = new(@"^[^@\s,;]+@[^@\s,;]+\.[^@\s,;]+$", RegexOptions.Compiled);

    private static string ContentTypeOf(string format) => format == "pdf" ? "application/pdf" : DocxType;

    /// <summary>Ghép dữ liệu vào mẫu, chuyển PDF nếu cần và lưu bản đã phát hành.</summary>
    private async Task<WordIssuedDocument> IssueAsync(WordDocumentTemplate template, int recordId, string format)
    {
        format = format == "pdf" ? "pdf" : "docx";
        var data = await DocumentDataAsync(template.SourceType, recordId) ?? throw new BusinessException("Không tìm thấy hồ sơ / chứng từ đã chọn.");
        var docx = _merge.Merge(template.Content, data.Values, data.Collections, await ResolveImagesAsync(template.Content, data.Values));
        var content = format == "pdf" ? await _pdf.ConvertAsync(docx, HttpContext.RequestAborted) : docx;
        var issued = new WordIssuedDocument
        {
            TemplateId = template.Id, TemplateName = template.Name, SourceType = template.SourceType, RecordId = recordId,
            RecordNumber = data.Number.Length > 60 ? data.Number[..60] : data.Number, Format = format,
            FileName = SafeName($"{template.Name}_{data.Number}") + "." + format, Content = content, CreatedById = Me
        };
        Db.WordIssuedDocuments.Add(issued);
        await Db.SaveChangesAsync();
        await Db.LogAsync("Phát hành tài liệu từ mẫu Word", nameof(WordDocumentTemplate), template.Name, template.Id, $"{data.Number} · {format.ToUpperInvariant()}");
        return issued;
    }

    private async Task<WordDocumentTemplate?> ActiveTemplateAsync(int id) => await Db.WordDocumentTemplates.FirstOrDefaultAsync(t => t.Id == id && t.IsActive);

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateDocument(int templateId, int recordId, string format = "docx")
    {
        var template = await ActiveTemplateAsync(templateId);
        if (template == null) return NotFound();
        if (!CanAccessSource(template.SourceType)) return Forbid();
        try
        {
            var issued = await IssueAsync(template, recordId, format);
            return File(issued.Content, ContentTypeOf(issued.Format), issued.FileName);
        }
        catch (BusinessException ex) { TempData["Error"] = ex.Message; return RedirectToAction(nameof(Generate), new { templateId }); }
        catch (InvalidDataException ex) { TempData["Error"] = ex.Message; return RedirectToAction(nameof(Generate), new { templateId }); }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Không tạo được tài liệu từ mẫu Word {TemplateId} cho bản ghi {RecordId}", templateId, recordId);
            TempData["Error"] = "Không thể tạo tài liệu từ hồ sơ đã chọn. Hãy kiểm tra mẫu Word và dữ liệu của hồ sơ.";
            return RedirectToAction(nameof(Generate), new { templateId });
        }
    }

    /// <summary>Gợi ý địa chỉ email người nhận lấy từ chính hồ sơ (khách hàng, nhà cung cấp, nhân viên...).</summary>
    [HttpGet]
    public async Task<IActionResult> Recipient(int templateId, int recordId)
    {
        var template = await Db.WordDocumentTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId && t.IsActive);
        if (template == null || !CanAccessSource(template.SourceType)) return Json(new { email = "" });
        var data = await DocumentDataAsync(template.SourceType, recordId);
        if (data == null) return Json(new { email = "" });
        var order = new[] { "Customer.Email", "Vendor.Email", "Partner.Email", "Counterparty.Email", "Email" };
        var email = order.Select(k => data.Value.Values.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) && v.Contains('@'))
            ?? data.Value.Values.Where(p => p.Key.EndsWith("Email", StringComparison.OrdinalIgnoreCase) && p.Value.Contains('@')).Select(p => p.Value).FirstOrDefault() ?? "";
        return Json(new { email });
    }

    [HttpPost, ValidateAntiForgeryToken, NoTransaction]
    public async Task<IActionResult> SendEmail(int templateId, int recordId, string to, string? subject, string? body, string attach = "pdf")
    {
        var template = await ActiveTemplateAsync(templateId);
        if (template == null) return NotFound();
        if (!CanAccessSource(template.SourceType)) return Forbid();
        try
        {
            var addresses = (to ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (addresses.Count == 0) throw new BusinessException("Nhập ít nhất một địa chỉ email người nhận.");
            if (addresses.Count > 10) throw new BusinessException("Mỗi lần gửi tối đa 10 địa chỉ.");
            var bad = addresses.FirstOrDefault(a => !EmailRx.IsMatch(a));
            if (bad != null) throw new BusinessException($"Địa chỉ email không hợp lệ: {bad}");
            var issued = await IssueAsync(template, recordId, attach);
            var title = string.IsNullOrWhiteSpace(subject) ? $"{template.Name} {issued.RecordNumber}" : subject.Trim();
            var text = string.IsNullOrWhiteSpace(body) ? $"Kính gửi Quý đối tác,\n\nXin gửi kèm {template.Name} số {issued.RecordNumber}.\n\nTrân trọng." : body.Trim();
            var html = "<div style=\"font-family:Segoe UI,Arial;font-size:14px\">" + WebUtility.HtmlEncode(text).Replace("\r\n", "\n").Replace("\n", "<br>") + "</div>";
            var mail = await _mail.QueueAsync(string.Join(", ", addresses), title, html, issued.FileName, issued.Content, "Mẫu Word");
            issued.EmailedTo = mail.ToAddresses; issued.EmailedAt = DateTime.Now; issued.EmailId = mail.Id; issued.EmailStatus = mail.Status.ToString();
            await Db.SaveChangesAsync();
            await Db.LogAsync("Gửi email tài liệu Word", nameof(WordIssuedDocument), issued.FileName, issued.Id, $"{mail.ToAddresses} · {mail.Status}");
            TempData[mail.Status == MailStatus.Sent ? "Success" : "Error"] = mail.Status switch
            {
                MailStatus.Sent => $"Đã gửi {issued.FileName} tới {mail.ToAddresses}.",
                MailStatus.NotConfigured => "Chưa cấu hình máy chủ SMTP nên email đang nằm trong hộp thư đi (Cài đặt hệ thống → Smtp.Host). Tài liệu vẫn được lưu ở “Tài liệu đã phát hành”.",
                _ => "Gửi email thất bại: " + (mail.Error ?? "lỗi không xác định") + ". Email được giữ trong hộp thư đi để gửi lại."
            };
        }
        catch (BusinessException ex) { TempData["Error"] = ex.Message; }
        catch (InvalidDataException ex) { TempData["Error"] = ex.Message; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Không gửi được tài liệu mẫu Word {TemplateId} cho bản ghi {RecordId}", templateId, recordId);
            TempData["Error"] = "Không thể tạo hoặc gửi tài liệu từ hồ sơ đã chọn.";
        }
        return RedirectToAction(nameof(Generate), new { templateId });
    }

    // ---------------------------------------------------------------- tài liệu đã phát hành
    public async Task<IActionResult> Issued(int? templateId, string? sourceType, int? recordId)
    {
        var q = Db.WordIssuedDocuments.AsNoTracking().AsQueryable();
        if (templateId != null) q = q.Where(x => x.TemplateId == templateId);
        if (!string.IsNullOrEmpty(sourceType)) q = q.Where(x => x.SourceType == sourceType);
        if (recordId != null) q = q.Where(x => x.RecordId == recordId);
        var rows = await q.OrderByDescending(x => x.CreatedAt).Take(300)
            .Select(x => new IssuedRow(x.Id, x.TemplateName, x.SourceType, x.RecordNumber, x.Format, x.FileName, x.Content.Length, x.CreatedAt, x.CreatedBy != null ? x.CreatedBy.Username : "", x.EmailedTo, x.EmailedAt, x.EmailStatus)).ToListAsync();
        ViewBag.Rows = rows.Where(r => CanAccessSource(r.SourceType)).Take(100).ToList();
        ViewBag.TemplateId = templateId;
        return View();
    }

    public sealed record IssuedRow(int Id, string TemplateName, string SourceType, string RecordNumber, string Format, string FileName, int Size, DateTime CreatedAt, string By, string? EmailedTo, DateTime? EmailedAt, string? EmailStatus)
    { public string SourceLabel => Sources.FirstOrDefault(s => s.Key == SourceType)?.Label ?? SourceType; }

    public async Task<IActionResult> DownloadIssued(int id)
    {
        var x = await Db.WordIssuedDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id);
        if (x == null) return NotFound();
        if (!CanAccessSource(x.SourceType)) return Forbid();
        return File(x.Content, ContentTypeOf(x.Format), x.FileName);
    }
}
