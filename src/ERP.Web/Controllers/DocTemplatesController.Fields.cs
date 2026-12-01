using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Trường merge cấu hình động, mẫu Word khởi tạo và phân tích mẫu đã tải lên.</summary>
public sealed partial class DocTemplatesController
{
    /// <summary>Trường tùy chỉnh áp dụng cho một loại chứng từ (gồm cả trường dùng cho mọi loại).</summary>
    private async Task<List<WordMergeField>> CustomFieldsAsync(string sourceType) =>
        await Db.WordMergeFields.AsNoTracking().Where(f => f.IsActive && (f.SourceType == "" || f.SourceType == sourceType)).OrderBy(f => f.SortOrder).ThenBy(f => f.Id).ToListAsync();

    public sealed record TokenStatus(string Token, string State, string Label);

    /// <summary>Đối chiếu từng mã trong tệp Word với danh mục trường: có sẵn / tùy chỉnh / chưa nhận diện.</summary>
    private async Task<List<TokenStatus>> AnalyzeAsync(string sourceType, byte[] content)
    {
        var custom = await CustomFieldsAsync(sourceType);
        var catalog = FieldCatalog(sourceType, custom).ToDictionary(c => c.Token.Trim('{', '}'), c => c.Description, StringComparer.OrdinalIgnoreCase);
        var customNames = custom.ToDictionary(c => c.Name, c => c.Label, StringComparer.OrdinalIgnoreCase);
        var list = WordMergeService.ExtractTokens(content).Select(t =>
            customNames.TryGetValue(t, out var cl) ? new TokenStatus(t, "custom", cl)
            : catalog.TryGetValue(t, out var d) ? new TokenStatus(t, "ok", d)
            : new TokenStatus(t, "unknown", "")).ToList();
        var assetNames = (await Db.WordAssets.AsNoTracking().Select(a => a.Name).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in WordMergeService.ExtractImageTokens(content))
            list.Add(r.Kind == "QR" ? new TokenStatus("QR:" + r.Name, "ok", "Mã QR") : assetNames.Contains(r.Name) ? new TokenStatus("Image:" + r.Name, "ok", "Ảnh trong thư viện") : new TokenStatus("Image:" + r.Name, "unknown", "Chưa có ảnh này trong Thư viện ảnh"));
        return list;
    }

    private async Task<string> UnknownNoteAsync(string sourceType, byte[] content)
    {
        try
        {
            var unknown = (await AnalyzeAsync(sourceType, content)).Where(t => t.State == "unknown").Select(t => "{{" + t.Token + "}}").ToList();
            return unknown.Count == 0 ? "" : $" Lưu ý: {unknown.Count} mã chưa nhận diện cho loại này (sẽ giữ nguyên khi tạo tài liệu): {string.Join(", ", unknown.Take(8))}{(unknown.Count > 8 ? "…" : "")}. Có thể tạo trường tùy chỉnh trùng tên ở mục Trường tùy chỉnh.";
        }
        catch { return ""; }
    }

    // ---------------------------------------------------------------- mẫu Word khởi tạo
    private async Task<byte[]> BuildStarterAsync(string sourceType, bool appendix)
    {
        var source = Sources.First(s => s.Key == sourceType);
        var catalog = FieldCatalog(sourceType, await CustomFieldsAsync(sourceType));
        bool IsMarker(string t) => t.StartsWith("{{#", StringComparison.Ordinal) || t.StartsWith("{{/", StringComparison.Ordinal);
        bool IsLine(string d) => d.StartsWith("Dòng ·", StringComparison.Ordinal);
        var header = catalog.Where(c => !IsMarker(c.Token) && !c.Token.StartsWith("{{QR:") && !c.Token.StartsWith("{{Image:") && !c.Token.Contains('.') && !IsLine(c.Description) && !c.Description.Contains("từng dòng")
            && c.Token is not ("{{ItemCode}}" or "{{ItemName}}" or "{{Unit}}" or "{{Quantity}}" or "{{UnitPrice}}" or "{{LineAmount}}")).Select(c => (c.Token, c.Description)).Take(40).ToList();
        var lineFields = catalog.Where(c => !IsMarker(c.Token) && !c.Token.StartsWith("{{QR:") && !c.Token.StartsWith("{{Image:") && (IsLine(c.Description) || c.Token is "{{ItemCode}}" or "{{ItemName}}" or "{{Unit}}" or "{{Quantity}}" or "{{UnitPrice}}" or "{{LineAmount}}"
            || c.Description.Contains("từng dòng"))).ToList();
        var preferred = new[] { "{{ItemCode}}", "{{ItemName}}", "{{Unit}}", "{{Quantity}}", "{{UnitPrice}}", "{{LineAmount}}" };
        var blocks = new List<WordStarter.Block>();
        foreach (var marker in catalog.Where(c => c.Token.StartsWith("{{#", StringComparison.Ordinal)))
        {
            var name = marker.Token.Trim('{', '}', '#');
            var cols = preferred.Where(p => lineFields.Any(l => l.Token == p)).Select(p => lineFields.First(l => l.Token == p)).ToList();
            if (cols.Count == 0) cols = lineFields.Take(5).ToList();
            foreach (var extra in lineFields.Where(l => l.Description.Contains("từng dòng " + name) && cols.All(c => c.Token != l.Token))) cols.Add(extra);
            blocks.Add(new WordStarter.Block(name, cols.Select(c => new WordStarter.Column(c.Token, c.Description.Replace("Dòng · ", "").Replace("Tùy chỉnh · ", ""))).ToList()));
        }
        var reference = appendix ? catalog.Where(c => !IsMarker(c.Token) && !c.Token.StartsWith("{{QR:") && !c.Token.StartsWith("{{Image:")).Select(c => (c.Token, c.Description)).ToList() : new List<(string, string)>();
        return WordStarter.Build(source.Label, $"Mẫu khởi tạo từ ERP · tạo ngày {DateTime.Today:dd/MM/yyyy}", header, blocks, reference);
    }

    public async Task<IActionResult> Starter(string sourceType, bool appendix = true)
    {
        if (Sources.All(s => s.Key != sourceType)) return NotFound();
        if (!CanAccessSource(sourceType)) return Forbid();
        var label = Sources.First(s => s.Key == sourceType).Label;
        return File(await BuildStarterAsync(sourceType, appendix), "application/vnd.openxmlformats-officedocument.wordprocessingml.document", SafeName("MauKhoiTao_" + sourceType) + ".docx");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveStarter(string sourceType, string? name)
    {
        if (!CanManage) return Forbid();
        if (Sources.All(s => s.Key != sourceType) || !CanAccessSource(sourceType)) { TempData["Error"] = "Loại hồ sơ không hợp lệ hoặc bạn không có quyền dùng."; return RedirectToAction(nameof(Index)); }
        var label = Sources.First(s => s.Key == sourceType).Label;
        var content = await BuildStarterAsync(sourceType, appendix: true);
        WordMergeService.Validate(content);
        var template = new WordDocumentTemplate { Name = string.IsNullOrWhiteSpace(name) ? "Mẫu khởi tạo – " + label : name.Trim()[..Math.Min(name.Trim().Length, 160)], SourceType = sourceType, OriginalFileName = SafeName("MauKhoiTao_" + sourceType) + ".docx", Content = content, CreatedById = Me };
        Db.WordDocumentTemplates.Add(template); await Db.SaveChangesAsync();
        await Db.LogAsync("Tạo mẫu Word khởi tạo", nameof(WordDocumentTemplate), template.Name, template.Id, sourceType);
        TempData["Success"] = "Đã tạo mẫu Word khởi tạo với đầy đủ merge field. Bấm “Tải mẫu về sửa”, chỉnh bố cục trong Word rồi “Thay mẫu đã sửa” để tải lên lại.";
        return RedirectToAction(nameof(Index));
    }

    // ---------------------------------------------------------------- trường tùy chỉnh
    public async Task<IActionResult> Fields(string? sourceType, int? editId, int? recordId)
    {
        if (!CanManage) return Forbid();
        var sources = Sources.Where(s => CanAccessSource(s.Key)).ToList();
        ViewBag.Sources = sources.Select(s => new SelectListItem(s.Label, s.Key, s.Key == sourceType)).ToList();
        ViewBag.SourceType = sourceType ?? "";
        var all = await Db.WordMergeFields.AsNoTracking().OrderBy(f => f.SourceType).ThenBy(f => f.SortOrder).ThenBy(f => f.Id).ToListAsync();
        ViewBag.All = all;
        ViewBag.Edit = editId == null ? null : all.FirstOrDefault(f => f.Id == editId);
        ViewBag.SourceLabels = Sources.ToDictionary(s => s.Key, s => s.Label);
        var sample = ((WordMergeField?)ViewBag.Edit)?.SourceType is { Length: > 0 } es ? es : sourceType;
        ViewBag.Records = string.IsNullOrEmpty(sample) || Sources.All(s => s.Key != sample) || !CanAccessSource(sample) ? new List<SelectListItem>() : await RecordsAsync(sample);
        ViewBag.Catalog = string.IsNullOrEmpty(sample) || Sources.All(s => s.Key != sample) ? new List<(string, string)>() : FieldCatalog(sample, await CustomFieldsAsync(sample)).Where(c => !c.Token.StartsWith("{{#") && !c.Token.StartsWith("{{/") && !c.Token.StartsWith("{{QR:") && !c.Token.StartsWith("{{Image:")).ToList();
        ViewBag.SampleSource = sample ?? "";
        ViewBag.Formats = MergeFieldEngine.Formats.Select(f => new SelectListItem(MergeFieldEngine.FormatLabel(f), f)).ToList();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveField(WordMergeField model)
    {
        if (!CanManage) return Forbid();
        model.SourceType = (model.SourceType ?? "").Trim(); model.Name = (model.Name ?? "").Trim(); model.Label = (model.Label ?? "").Trim();
        model.Expression = (model.Expression ?? "").Trim(); model.Format ??= "none"; model.Collection = (model.Collection ?? "").Trim(); model.DefaultValue ??= "";
        if (model.SourceType.Length > 0 && (Sources.All(s => s.Key != model.SourceType) || !CanAccessSource(model.SourceType))) { TempData["Error"] = "Loại chứng từ không hợp lệ."; return RedirectToAction(nameof(Fields)); }
        var error = MergeFieldEngine.Validate(model);
        if (error == null && await Db.WordMergeFields.AnyAsync(f => f.Id != model.Id && f.SourceType == model.SourceType && f.Name == model.Name)) error = "Đã có trường cùng tên cho loại chứng từ này.";
        if (error != null) { TempData["Error"] = error; return RedirectToAction(nameof(Fields), new { sourceType = model.SourceType, editId = model.Id == 0 ? (int?)null : model.Id }); }
        WordMergeField entity;
        if (model.Id == 0) { entity = new WordMergeField(); Db.WordMergeFields.Add(entity); }
        else entity = await Db.WordMergeFields.FindAsync(model.Id) ?? throw new BusinessException("Không tìm thấy trường.");
        entity.SourceType = model.SourceType; entity.Name = model.Name; entity.Label = model.Label; entity.Kind = model.Kind; entity.Expression = model.Expression;
        entity.Format = model.Format; entity.Collection = model.Collection; entity.DefaultValue = model.DefaultValue; entity.SortOrder = model.SortOrder; entity.IsActive = model.IsActive;
        await Db.SaveChangesAsync();
        await Db.LogAsync("Lưu trường merge tùy chỉnh", nameof(WordMergeField), entity.Name, entity.Id, entity.Expression);
        TempData["Success"] = $"Đã lưu trường {{{{{entity.Name}}}}}. Chèn mã này vào mẫu Word để dùng ngay.";
        return RedirectToAction(nameof(Fields), new { sourceType = entity.SourceType });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteField(int id)
    {
        if (!CanManage) return Forbid();
        var f = await Db.WordMergeFields.FindAsync(id);
        if (f != null) { Db.WordMergeFields.Remove(f); await Db.SaveChangesAsync(); await Db.LogAsync("Xóa trường merge tùy chỉnh", nameof(WordMergeField), f.Name, id, ""); TempData["Success"] = "Đã xóa trường."; }
        return RedirectToAction(nameof(Fields), new { sourceType = f?.SourceType });
    }

    /// <summary>Thử một trường (chưa lưu) trên bản ghi mẫu để xem giá trị sẽ ra gì.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> TestField(WordMergeField model, string sourceType, int recordId)
    {
        if (!CanManage) return Forbid();
        if (Sources.All(s => s.Key != sourceType) || !CanAccessSource(sourceType)) return BadRequest(new { error = "Chọn loại chứng từ để thử." });
        model.Name = string.IsNullOrWhiteSpace(model.Name) ? "Thu" : model.Name.Trim(); model.Label = string.IsNullOrWhiteSpace(model.Label) ? "Thử" : model.Label; model.Format ??= "none"; model.Collection = (model.Collection ?? "").Trim(); model.DefaultValue ??= ""; model.Expression = (model.Expression ?? "").Trim();
        var error = MergeFieldEngine.Validate(model);
        if (error != null) return BadRequest(new { error });
        var data = await DocumentDataAsync(sourceType, recordId);
        if (data == null) return BadRequest(new { error = "Không tìm thấy bản ghi mẫu." });
        var rowsByName = data.Value.Collections.ToDictionary(p => p.Key, p => p.Value.Select(r => r.ToDictionary(x => x.Key, x => x.Value)).ToList(), StringComparer.OrdinalIgnoreCase);
        if (model.Collection.Length > 0 && model.Kind is MergeFieldKind.Text or MergeFieldKind.Formula)
        {
            if (!rowsByName.TryGetValue(model.Collection, out var rows)) return BadRequest(new { error = "Bản ghi này không có bảng chi tiết " + model.Collection + "." });
            return Json(new { rows = rows.Take(5).Select(r => MergeFieldEngine.Compute(model, n => r.TryGetValue(n, out var v) ? v : data.Value.Values.GetValueOrDefault(n), rowsByName)).ToList(), total = rows.Count });
        }
        return Json(new { value = MergeFieldEngine.Compute(model, n => data.Value.Values.GetValueOrDefault(n), rowsByName) });
    }
}
