using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Mẫu mặc định theo loại chứng từ, lịch sử phiên bản mẫu và thư viện ảnh (logo, chữ ký, con dấu, mã QR).</summary>
public sealed partial class DocTemplatesController
{
    // ---------------------------------------------------------------- mẫu mặc định
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetDefault(int id)
    {
        if (!CanManage) return Forbid();
        var t = await Db.WordDocumentTemplates.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (t == null) return NotFound();
        if (!CanAccessSource(t.SourceType)) return Forbid();
        var turnOn = !t.IsDefault;
        foreach (var other in await Db.WordDocumentTemplates.Where(x => x.SourceType == t.SourceType && x.IsDefault).ToListAsync()) other.IsDefault = false;
        t.IsDefault = turnOn;
        await Db.SaveChangesAsync();
        await Db.LogAsync(turnOn ? "Đặt mẫu Word mặc định" : "Bỏ mẫu Word mặc định", nameof(WordDocumentTemplate), t.Name, t.Id, t.SourceType);
        TempData["Success"] = turnOn ? $"Đã đặt “{t.Name}” làm mẫu mặc định. Nút In / Xuất Word trên trang chi tiết sẽ dùng mẫu này trước." : "Đã bỏ mẫu mặc định.";
        return RedirectToAction(nameof(Index));
    }

    // ---------------------------------------------------------------- lịch sử phiên bản
    public async Task<IActionResult> DownloadVersion(int id, int versionId)
    {
        var t = await Db.WordDocumentTemplates.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.SourceType }).FirstOrDefaultAsync();
        if (t == null) return NotFound();
        if (!CanManage || !CanAccessSource(t.SourceType)) return Forbid();
        var v = await Db.WordTemplateVersions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == versionId && x.TemplateId == id);
        return v == null ? NotFound() : File(v.Content, DocxType, SafeName(Path.GetFileNameWithoutExtension(v.FileName) + $"_v{v.Version}") + ".docx");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(int id, int versionId)
    {
        if (!CanManage) return Forbid();
        var t = await Db.WordDocumentTemplates.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (t == null) return NotFound();
        if (!CanAccessSource(t.SourceType)) return Forbid();
        var v = await Db.WordTemplateVersions.FirstOrDefaultAsync(x => x.Id == versionId && x.TemplateId == id);
        if (v == null) return NotFound();
        Db.WordTemplateVersions.Add(new WordTemplateVersion { TemplateId = t.Id, Version = Math.Max(1, t.Version), FileName = t.OriginalFileName, Content = t.Content, CreatedById = Me, Note = $"Trước khi khôi phục phiên bản {v.Version}" });
        t.Content = v.Content; t.OriginalFileName = v.FileName; t.Version = Math.Max(1, t.Version) + 1; t.UpdatedAt = DateTime.Now;
        await Db.SaveChangesAsync();
        await Db.LogAsync("Khôi phục phiên bản mẫu Word", nameof(WordDocumentTemplate), t.Name, t.Id, $"phiên bản {v.Version} → phiên bản {t.Version}");
        TempData["Success"] = $"Đã khôi phục nội dung phiên bản {v.Version}; mẫu hiện tại là phiên bản {t.Version} (bản trước đó vẫn được lưu trong lịch sử).";
        return RedirectToAction(nameof(Edit), new { id });
    }

    // ---------------------------------------------------------------- thư viện ảnh
    public async Task<IActionResult> Images()
    {
        if (!CanManage) return Forbid();
        ViewBag.Assets = await Db.WordAssets.AsNoTracking().OrderBy(a => a.Name).Select(a => new AssetRow(a.Id, a.Name, a.Description, a.ContentType, a.Content.Length, a.Width, a.Height)).ToListAsync();
        return View();
    }

    public sealed record VersionRow(int Id, int Version, string FileName, string? Note, DateTime CreatedAt, int Size);
    public sealed record AssetRow(int Id, string Name, string? Description, string ContentType, int Size, int Width, int Height);

    public async Task<IActionResult> ImageFile(int id)
    {
        if (!CanManage) return Forbid();
        var a = await Db.WordAssets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        return a == null ? NotFound() : File(a.Content, a.ContentType);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadImage(string name, string? description, IFormFile? file)
    {
        if (!CanManage) return Forbid();
        name = (name ?? "").Trim();
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9_]{1,60}$")) { TempData["Error"] = "Tên ảnh chỉ gồm chữ không dấu, số hoặc dấu gạch dưới (tối đa 60 ký tự), ví dụ Logo hoặc ChuKyGiamDoc."; return RedirectToAction(nameof(Images)); }
        if (file == null || file.Length == 0 || file.Length > WordImageTools.MaxImageBytes) { TempData["Error"] = "Chọn ảnh PNG hoặc JPEG, dung lượng tối đa 1 MB."; return RedirectToAction(nameof(Images)); }
        await using var ms = new MemoryStream(); await file.CopyToAsync(ms);
        var image = WordImageTools.Read(ms.ToArray());
        if (image == null) { TempData["Error"] = "Tệp không phải ảnh PNG hoặc JPEG hợp lệ."; return RedirectToAction(nameof(Images)); }
        var asset = await Db.WordAssets.FirstOrDefaultAsync(a => a.Name == name);
        var isNew = asset == null;
        if (asset == null) Db.WordAssets.Add(asset = new WordAsset { Name = name, CreatedById = Me });
        asset.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim()[..Math.Min(description.Trim().Length, 100)];
        asset.Content = image.Bytes; asset.ContentType = image.ContentType; asset.Width = image.WidthPx; asset.Height = image.HeightPx; asset.CreatedAt = DateTime.Now;
        await Db.SaveChangesAsync();
        await Db.LogAsync(isNew ? "Thêm ảnh mẫu Word" : "Cập nhật ảnh mẫu Word", nameof(WordAsset), name, asset.Id, $"{image.WidthPx}x{image.HeightPx}");
        TempData["Success"] = $"Đã lưu ảnh. Chèn vào Word bằng mã {{{{Image:{name}}}}} (thêm |w=120 để chỉnh chiều rộng).";
        return RedirectToAction(nameof(Images));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteImage(int id)
    {
        if (!CanManage) return Forbid();
        var a = await Db.WordAssets.FindAsync(id);
        if (a != null) { Db.WordAssets.Remove(a); await Db.SaveChangesAsync(); await Db.LogAsync("Xóa ảnh mẫu Word", nameof(WordAsset), a.Name, id, ""); TempData["Success"] = "Đã xóa ảnh. Mẫu Word còn dùng mã này sẽ giữ nguyên mã chưa thay."; }
        return RedirectToAction(nameof(Images));
    }

    /// <summary>Chuẩn bị ảnh cho từng mã {{Image:..}} / {{QR:..}} có trong mẫu: ảnh lấy từ thư viện, mã QR sinh từ giá trị trường (hoặc nội dung tự do).</summary>
    private async Task<Dictionary<string, WordImage>> ResolveImagesAsync(byte[] templateContent, IReadOnlyDictionary<string, string> values)
    {
        var result = new Dictionary<string, WordImage>(StringComparer.OrdinalIgnoreCase);
        var refs = WordMergeService.ExtractImageTokens(templateContent);
        if (refs.Count == 0) return result;
        var names = refs.Where(r => r.Kind == "Image").Select(r => r.Name.ToLower()).ToList();
        var assets = names.Count == 0 ? new List<WordAsset>() : await Db.WordAssets.AsNoTracking().Where(a => names.Contains(a.Name.ToLower())).ToListAsync();
        foreach (var r in refs)
        {
            if (r.Kind == "Image")
            {
                var asset = assets.FirstOrDefault(a => a.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase));
                var image = asset == null ? null : WordImageTools.Read(asset.Content);
                if (image != null) result[r.Key] = image;
            }
            else
            {
                var text = values.TryGetValue(r.Name, out var v) && !string.IsNullOrWhiteSpace(v) ? v : Regex.IsMatch(r.Name, @"^[A-Za-z_][A-Za-z0-9_.]*$") ? "" : r.Name;
                var qr = text.Length == 0 ? null : WordImageTools.QrPng(text);
                if (qr != null) result[r.Key] = qr;
            }
        }
        return result;
    }
}
