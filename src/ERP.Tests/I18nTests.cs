using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ERP.Tests;

/// <summary>
/// Giao diện tiếng Anh: duyệt mọi mục menu với ngôn ngữ "en" và tìm chữ tiếng Việt còn sót ở phần khung giao diện
/// (tiêu đề, tiêu đề cột, nhãn, nút, placeholder, tooltip). Dữ liệu người dùng nhập (tên khách hàng, hàng hóa...) không xét.
/// </summary>
[Collection("erp")]
public class I18nTests
{
    private readonly ErpFixture _f;
    public I18nTests(ErpFixture f) => _f = f;

    private static readonly Regex Vn = new("[àáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđ]", RegexOptions.IgnoreCase);
    private static readonly Regex Chrome = new(@"<(h[1-6]|th|label|button|legend)\b[^>]*>(.*?)</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex Attr = new(@"\b(placeholder|title)=""([^""]+)""", RegexOptions.IgnoreCase);
    private static readonly Regex Tag = new("<[^>]+>");
    private static readonly Regex DocCode = new(@"^[A-Z]{2,}[0-9]*-[0-9]+\b");

    /// <summary>Nhãn khung giao diện của một trang theo thứ tự xuất hiện</summary>
    private static List<string> Labels(string html)
    {
        html = Regex.Replace(html, "<(script|style)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return Chrome.Matches(html).Select(m => Tag.Replace(m.Groups[2].Value, " "))
            .Concat(Attr.Matches(html).Select(m => m.Groups[2].Value))
            .Select(t => Regex.Replace(WebUtility.HtmlDecode(t), @"\s+", " ").Trim()).ToList();
    }

    [Fact]
    public async Task EnglishUi_HasNoVietnameseLabels()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var home = await admin.GetStringAsync("/");
        var urls = Regex.Matches(home, "<a class=\"nav-item[^\"]*\" href=\"([^\"]+)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();
        // Lấy nhãn tiếng Việt của từng trang trước (để báo kèm câu gốc cần thêm vào từ điển)
        var vi = new Dictionary<string, List<string>>();
        foreach (var url in urls)
        {
            var res = await admin.GetAsync(url);
            if (res.StatusCode == HttpStatusCode.OK) vi[url] = Labels(await res.Content.ReadAsStringAsync());
        }
        await _f.PostAsync(admin, "/", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
        var found = new Dictionary<string, (int Count, string Url, string Original)>();
        try
        {
            foreach (var url in urls)
            {
                var res = await admin.GetAsync(url);
                if (res.StatusCode != HttpStatusCode.OK) continue;
                var en = Labels(await res.Content.ReadAsStringAsync());
                var orig = vi.GetValueOrDefault(url);
                for (var i = 0; i < en.Count; i++)
                {
                    var t = en[i];
                    if (t.Length <= 1 || !Vn.IsMatch(t) || DocCode.IsMatch(t)) continue;   // dòng bắt đầu bằng mã chứng từ là dữ liệu, không phải nhãn
                    var o = orig != null && orig.Count == en.Count ? orig[i] : t;
                    found[t] = found.TryGetValue(t, out var v) ? (v.Count + 1, v.Url, v.Original) : (1, url, o);
                }
            }
        }
        finally
        {
            await _f.WithDbAsync(async db => { await db.Users.Where(u => u.Username == "admin").ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "vi")); return 0; });
        }
        var report = found.OrderByDescending(x => x.Value.Count).Select(x => $"{x.Value.Count}\t{x.Key}\t{x.Value.Original}\t{x.Value.Url}").ToList();
        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "erp-i18n-missing.tsv"), report);
        Assert.True(report.Count == 0, $"{report.Count} nhãn giao diện còn tiếng Việt khi chọn tiếng Anh (danh sách: %TEMP%\\erp-i18n-missing.tsv):\n" + string.Join("\n", report.Take(40)));
    }
}
