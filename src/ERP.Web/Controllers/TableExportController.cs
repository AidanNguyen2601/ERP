using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using ERP.Web.Data;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>
/// Xuất Excel cho mọi bảng danh sách: trình duyệt gửi lên đúng các cột / dòng đang hiển thị (đã lọc, ẩn cột, đổi thứ tự),
/// máy chủ nhận dạng cột số / ngày rồi dựng file .xlsx. Không truy vấn dữ liệu nào ngoài những gì người dùng đã thấy trên màn hình.
/// </summary>
public class TableExportController : ErpControllerBase
{
    private const int MaxRows = 50_000, MaxCols = 60;
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    public TableExportController(ErpDbContext db) : base(db) { }

    public record TablePayload(string? Title, List<string>? Cols, List<List<string?>>? Rows);

    [HttpPost, ValidateAntiForgeryToken, RequestFormLimits(ValueLengthLimit = 40_000_000, MultipartBodyLengthLimit = 40_000_000)]
    public IActionResult Xlsx(string payload)
    {
        TablePayload? p;
        try { p = JsonSerializer.Deserialize<TablePayload>(payload ?? "", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch (JsonException) { return BadRequest("Dữ liệu xuất không hợp lệ."); }
        if (p?.Cols == null || p.Cols.Count == 0 || p.Cols.Count > MaxCols) return BadRequest("Bảng không có cột để xuất.");
        var rows = (p.Rows ?? new()).Take(MaxRows).Select(r => (r ?? new()).Take(p.Cols.Count).ToList()).ToList();
        var bytes = Build(p.Title, p.Cols, rows);
        var name = new string((p.Title ?? "DanhSach").Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
        if (name.Length == 0) name = "DanhSach"; if (name.Length > 40) name = name[..40];
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{name}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");
    }

    /// <summary>Dựng file từ bảng chữ: cột toàn số → số (giữ phần thập phân), cột toàn ngày dd/MM/yyyy → ngày, còn lại là chữ</summary>
    public static byte[] Build(string? title, IList<string> headers, List<List<string?>> rows)
    {
        var kinds = new FieldKind[headers.Count]; var number = new bool[headers.Count]; var date = new bool[headers.Count]; var frac = new bool[headers.Count];
        for (var i = 0; i < headers.Count; i++)
        {
            var vals = rows.Select(r => i < r.Count ? (r[i] ?? "").Trim() : "").Where(v => v.Length > 0).ToList();
            number[i] = vals.Count > 0 && vals.All(v => TryNumber(v, out _));
            date[i] = !number[i] && vals.Count > 0 && vals.All(v => TryDate(v, out _));
            frac[i] = number[i] && vals.Any(v => TryNumber(v, out var d) && d != Math.Truncate(d));
            kinds[i] = number[i] ? (frac[i] ? FieldKind.Qty : FieldKind.Money) : date[i] ? FieldKind.Date : FieldKind.Text;
        }
        var cols = headers.Select((h, i) => new ReportExport.Col(string.IsNullOrWhiteSpace(h) ? $"Cột {i + 1}" : h.Trim(), kinds[i])).ToList();
        var data = rows.Select(r => Enumerable.Range(0, headers.Count).Select(i =>
        {
            var v = i < r.Count ? (r[i] ?? "").Trim() : "";
            if (v.Length == 0) return null;
            if (number[i] && TryNumber(v, out var d)) return (object?)d;
            if (date[i] && TryDate(v, out var dt)) return dt;
            return v;
        }).ToArray()).ToList();
        var t = string.IsNullOrWhiteSpace(title) ? "Danh sách" : title.Trim();
        return ReportExport.Xlsx(t, t.ToUpper(), new[] { $"Xuất ngày {DateTime.Now:dd/MM/yyyy HH:mm}", $"{data.Count} dòng" }, cols, data, null);
    }

    private static bool TryNumber(string s, out decimal d)
    {
        d = 0; s = s.Replace(" ", "").Replace(" ", "");
        if (s.Length == 0 || s.Length > 24) return false;
        // Chỉ nhận định dạng số kiểu Việt Nam: 1.234.567 hoặc 1.234,56 hoặc -12,5 (mã chứng từ, số điện thoại… giữ nguyên là chữ)
        if (!System.Text.RegularExpressions.Regex.IsMatch(s, @"^-?(\d{1,3}(\.\d{3})+|\d+)(,\d+)?$")) return false;
        if (s.TrimStart('-').Length > 1 && s.TrimStart('-')[0] == '0' && !s.TrimStart('-').StartsWith("0,")) return false;   // 0123… là mã, không phải số
        return decimal.TryParse(s, NumberStyles.Number | NumberStyles.AllowLeadingSign, Vi, out d);
    }

    private static bool TryDate(string s, out DateTime d) => DateTime.TryParseExact(s, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
}
