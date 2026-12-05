using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class ScenarioCoverageTests
{
    private readonly ErpFixture _f;
    public ScenarioCoverageTests(ErpFixture f) => _f = f;

    private static readonly string[] Steps =
    {
        "Đề xuất đặt hàng", "Đánh giá nhà cung cấp", "Chuyến giao hàng", "Hàng ký gửi", "Thu nợ & hẹn thanh toán", "Chiết khấu doanh số cuối kỳ", "Đối chiếu công nợ khách hàng",
        "Mẫu và chạy thử", "Giá thành thực tế so với báo giá", "Phân tích ABC/XYZ tồn kho", "Lịch nhận / giao hàng tại cửa kho", "Chi phí & hoàn ứng nhân viên", "An toàn lao động & PCCC", "Hồ sơ pháp lý & giấy phép", "Việc cần làm hôm nay"
    };

    [Fact]
    public async Task Scenarios_ContainNewSteps_AndEveryShortcutOpens()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/Scenarios"));
        foreach (var s in Steps) Assert.Contains(s, html);
        var links = Regex.Matches(html, "href=\"(/(?:Expenses|Rebates|DebtConfirm|AbcXyz|Safety|Licenses|Dock|Replenish|Suppliers|Trips|Consignment|Collections|PackSamples|MfgWorkflow/QuoteActual[A-Za-z]*)[^\"]*)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();
        Assert.True(links.Count >= 25, "Số lối tắt tìm thấy: " + links.Count);
        foreach (var l in links) { var r = await admin.GetAsync(l); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{l} → {(int)r.StatusCode}"); }
    }

    [Fact]
    public async Task Handbook_DescribesNewFeatures()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/Help"));
        foreach (var k in new[] { "Việc cần làm hôm nay", "Chấm điểm tự động", "Chiết khấu doanh số cuối kỳ", "Đối chiếu công nợ khách hàng", "ABC/XYZ", "Hàng ký gửi", "Chuyến giao hàng", "hoàn ứng", "An toàn lao động", "giấy phép", "Giá thành thực tế so với báo giá" })
            Assert.Contains(k, html, StringComparison.OrdinalIgnoreCase);
    }
}
