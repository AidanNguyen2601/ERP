using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Tính các trường merge do người dùng cấu hình (văn bản ghép, công thức, tổng / đếm dòng chi tiết) trên dữ liệu chứng từ đã nạp.</summary>
public static class MergeFieldEngine
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly Regex Token = new(@"\{\{\s*([A-Za-z0-9_.]+)\s*(?:\|\s*([a-z0-9]+)\s*)?\}\}", RegexOptions.Compiled);
    public static readonly Regex NameRule = new(@"^[A-Za-z_][A-Za-z0-9_.]{0,59}$", RegexOptions.Compiled);
    public static readonly string[] Formats = { "none", "number0", "number2", "money", "date", "upper", "lower", "words" };

    public static string FormatLabel(string f) => f switch
    {
        "number0" => "Số nguyên (1.234)", "number2" => "Số 2 số lẻ (1.234,50)", "money" => "Tiền (1.234 đ)", "date" => "Ngày dd/MM/yyyy",
        "upper" => "CHỮ HOA", "lower" => "chữ thường", "words" => "Bằng chữ (tiếng Việt)", _ => "Giữ nguyên"
    };

    /// <summary>Kiểm tra cấu hình trước khi lưu; trả về thông báo lỗi hoặc null.</summary>
    public static string? Validate(WordMergeField f)
    {
        if (!NameRule.IsMatch(f.Name ?? "")) return "Tên trường chỉ gồm chữ không dấu, số, dấu gạch dưới hoặc dấu chấm, bắt đầu bằng chữ cái (tối đa 60 ký tự).";
        if (string.IsNullOrWhiteSpace(f.Label)) return "Nhập tên hiển thị của trường.";
        if (string.IsNullOrWhiteSpace(f.Expression)) return "Nhập biểu thức / nội dung của trường.";
        if (!Formats.Contains(f.Format ?? "none")) return "Định dạng không hợp lệ.";
        if (f.Collection is { Length: > 0 } c && !NameRule.IsMatch(c)) return "Tên bảng chi tiết không hợp lệ.";
        switch (f.Kind)
        {
            case MergeFieldKind.Sum when !Regex.IsMatch(f.Expression.Trim(), @"^[A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_.]*$"): return "Tổng cột nhập dạng Bảng.Cột, ví dụ Lines.LineAmount.";
            case MergeFieldKind.Count when !Regex.IsMatch(f.Expression.Trim(), @"^[A-Za-z_][A-Za-z0-9_]*$"): return "Đếm dòng nhập tên bảng chi tiết, ví dụ Lines.";
            case MergeFieldKind.Formula:
                var probe = Token.Replace(f.Expression, "1");
                if (!TryEvaluate(probe, out _, out var err) && err != "div0") return "Công thức không hợp lệ: " + err;
                break;
        }
        return null;
    }

    /// <summary>Thêm các trường tùy chỉnh vào dữ liệu chứng từ: trường theo dòng trước, trường chứng từ sau. Trả về bảng dòng mới (đã thêm cột).</summary>
    public static Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> Apply(IEnumerable<WordMergeField> fields, Dictionary<string, string> values,
        IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> collections)
    {
        var list = fields.Where(f => f.IsActive).OrderBy(f => f.SortOrder).ThenBy(f => f.Id).ToList();
        var rowsByName = collections.ToDictionary(p => p.Key, p => p.Value.Select(r => new Dictionary<string, string>(r.ToDictionary(x => x.Key, x => x.Value), StringComparer.OrdinalIgnoreCase)).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var f in list.Where(f => f.Collection.Length > 0 && f.Kind is MergeFieldKind.Text or MergeFieldKind.Formula))
            if (rowsByName.TryGetValue(f.Collection, out var rows))
                foreach (var row in rows) row[f.Name] = Compute(f, name => row.TryGetValue(name, out var v) ? v : values.GetValueOrDefault(name), rowsByName);
        foreach (var f in list.Where(f => f.Collection.Length == 0 || f.Kind is MergeFieldKind.Sum or MergeFieldKind.Count))
            values[f.Name] = Compute(f, name => values.GetValueOrDefault(name), rowsByName);
        return rowsByName.ToDictionary(p => p.Key, p => (IReadOnlyList<IReadOnlyDictionary<string, string>>)p.Value.Cast<IReadOnlyDictionary<string, string>>().ToList(), StringComparer.OrdinalIgnoreCase);
    }

    public static string Compute(WordMergeField f, Func<string, string?> lookup, IReadOnlyDictionary<string, List<Dictionary<string, string>>> rowsByName)
    {
        try
        {
            switch (f.Kind)
            {
                case MergeFieldKind.Count:
                    return Finish(f, rowsByName.TryGetValue(f.Expression.Trim(), out var cr) ? cr.Count : 0m);
                case MergeFieldKind.Sum:
                    {
                        var parts = f.Expression.Trim().Split('.', 2);
                        if (!rowsByName.TryGetValue(parts[0], out var rows)) return Default(f);
                        return Finish(f, rows.Sum(r => r.TryGetValue(parts[1], out var v) && TryNumber(v, out var n) ? n : 0m));
                    }
                case MergeFieldKind.Formula:
                    {
                        var expr = Token.Replace(f.Expression, m => (TryNumber(lookup(m.Groups[1].Value), out var n) ? n : 0m).ToString(CultureInfo.InvariantCulture));
                        return TryEvaluate(expr, out var result, out _) ? Finish(f, result) : Default(f);
                    }
                default:
                    {
                        var text = Token.Replace(f.Expression, m => ApplyFormat(lookup(m.Groups[1].Value) ?? "", m.Groups[2].Success ? m.Groups[2].Value : "none"));
                        return string.IsNullOrWhiteSpace(text) ? Default(f) : ApplyFormat(text, f.Format);
                    }
            }
        }
        catch { return Default(f); }
    }

    private static string Default(WordMergeField f) => f.DefaultValue ?? "";

    private static string Finish(WordMergeField f, decimal value) => f.Format switch
    {
        "none" => value == decimal.Truncate(value) ? value.ToString("N0", Vi) : value.ToString("N2", Vi),
        _ => ApplyFormat(value.ToString(CultureInfo.InvariantCulture), f.Format)
    };

    /// <summary>Định dạng một giá trị đã ở dạng chuỗi (số có thể là vi-VN "1.234,50" hoặc invariant "1234.5").</summary>
    public static string ApplyFormat(string text, string format)
    {
        switch (format)
        {
            case "upper": return text.ToUpper(Vi);
            case "lower": return text.ToLower(Vi);
            case "number0": return TryNumber(text, out var a) ? Math.Round(a, MidpointRounding.AwayFromZero).ToString("N0", Vi) : text;
            case "number2": return TryNumber(text, out var b) ? b.ToString("N2", Vi) : text;
            case "money": return TryNumber(text, out var c) ? Math.Round(c, MidpointRounding.AwayFromZero).ToString("N0", Vi) + " đ" : text;
            case "words": return TryNumber(text, out var d) ? VietnameseNumber.ToWords(d) : text;
            case "date": return DateTime.TryParse(text, Vi, DateTimeStyles.None, out var dt) ? dt.ToString("dd/MM/yyyy", Vi) : text;
            default: return text;
        }
    }

    /// <summary>Đọc số: chấp nhận "1.234,50" (vi-VN) hoặc "1234.5" (invariant).</summary>
    public static bool TryNumber(string? s, out decimal n)
    {
        n = 0; if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim().Replace(" đ", "").Replace("%", "");
        if (s.Contains(',')) return decimal.TryParse(s, NumberStyles.Number, Vi, out n);
        if (Regex.IsMatch(s, @"^-?\d{1,3}(\.\d{3})+$")) return decimal.TryParse(s, NumberStyles.Number, Vi, out n);
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out n);
    }

    // ---- bộ tính biểu thức số học: + - * / ( ) và số thập phân (chấm)
    public static bool TryEvaluate(string expr, out decimal result, out string error)
    {
        result = 0; error = "";
        var p = new Parser(expr);
        try { result = p.Parse(); return true; }
        catch (DivideByZeroException) { error = "div0"; return false; }
        catch (FormatException ex) { error = ex.Message; return false; }
        catch (OverflowException) { error = "số quá lớn"; return false; }
    }

    private sealed class Parser
    {
        private readonly string _s; private int _i;
        public Parser(string s) { _s = s; }
        public decimal Parse() { var v = Expr(); Skip(); if (_i < _s.Length) throw new FormatException($"ký tự không hợp lệ '{_s[_i]}'"); return v; }
        private void Skip() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        private decimal Expr()
        {
            var v = Term();
            for (; ; ) { Skip(); if (_i < _s.Length && _s[_i] == '+') { _i++; v += Term(); } else if (_i < _s.Length && _s[_i] == '-') { _i++; v -= Term(); } else return v; }
        }
        private decimal Term()
        {
            var v = Factor();
            for (; ; )
            {
                Skip();
                if (_i < _s.Length && _s[_i] == '*') { _i++; v *= Factor(); }
                else if (_i < _s.Length && _s[_i] == '/') { _i++; var d = Factor(); if (d == 0) throw new DivideByZeroException(); v /= d; }
                else return v;
            }
        }
        private decimal Factor()
        {
            Skip();
            if (_i >= _s.Length) throw new FormatException("thiếu toán hạng");
            if (_s[_i] == '-') { _i++; return -Factor(); }
            if (_s[_i] == '+') { _i++; return Factor(); }
            if (_s[_i] == '(') { _i++; var v = Expr(); Skip(); if (_i >= _s.Length || _s[_i] != ')') throw new FormatException("thiếu dấu )"); _i++; return v; }
            var start = _i;
            while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
            if (start == _i) throw new FormatException($"ký tự không hợp lệ '{_s[_i]}'");
            return decimal.Parse(_s[start.._i], NumberStyles.Number, CultureInfo.InvariantCulture);
        }
    }
}
