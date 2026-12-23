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
        "Mẫu và chạy thử", "Giá thành thực tế so với báo giá", "Phân tích ABC/XYZ tồn kho", "Lịch nhận / giao hàng tại cửa kho", "Chi phí & hoàn ứng nhân viên", "Lập dự án và phân công nhân sự", "Nhận đơn vận chuyển và xếp xe", "Giữ hàng cho khách (3PL)", "Soạn hàng theo đợt, cross-dock và đóng gói kiện", "Tính phí kho và lập hóa đơn", "Duyệt giờ công", "Thu phí thuê bao định kỳ", "Xem lãi lỗ dự án và công suất nhân sự", "An toàn lao động & PCCC", "Hồ sơ pháp lý & giấy phép", "Việc cần làm hôm nay",
        "Vị trí, pallet và serial", "Điểm đặt hàng và hàng chậm luân chuyển", "Đưa tài sản hiện có vào bằng Excel", "Kiểm kê, điều chuyển và báo cáo tài sản", "Kiểm tra sổ và tờ khai trước khi chốt", "Giao dịch phải thu, trả trước và cấn trừ", "Vay, tiền gửi và dự báo dòng tiền", "Nhập và xuất danh sách bằng Excel"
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

    /// <summary>Mọi lối tắt trong trang kịch bản (không chỉ tính năng mới) và mọi trang mà hướng dẫn trỏ tới phải mở được</summary>
    [Fact]
    public async Task EveryScenarioAndGuideLink_Opens()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var bad = new List<string>(); var seen = new HashSet<string>();
        foreach (var page in new[] { "/Scenarios", "/Help" })
        {
            var html = await admin.GetStringAsync(page);
            foreach (Match m in Regex.Matches(html, "<a [^>]*href=\"(/[A-Za-z][^\"#]*)\""))
            {
                var url = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (url.StartsWith("/lib") || url.StartsWith("/Account") || url.Contains(".") || !seen.Add(url)) continue;
                var r = await admin.GetAsync(url);
                if ((int)r.StatusCode >= 400) bad.Add($"{url} → {(int)r.StatusCode}");
            }
        }
        Assert.True(seen.Count > 200, "Số lối tắt: " + seen.Count);
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    [Fact]
    public async Task Handbook_DescribesNewFeatures()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/Help"));
        foreach (var k in new[] { "Việc cần làm hôm nay", "Chấm điểm tự động", "Chiết khấu doanh số cuối kỳ", "Đối chiếu công nợ khách hàng", "ABC/XYZ", "Hàng ký gửi", "Chuyến giao hàng", "hoàn ứng", "Hợp đồng thuê bao", "Lãi lỗ dự án", "Kho 3PL", "Lô hàng giao nhận", "Nhà xe thuê ngoài", "Container và hải quan", "Thu hộ COD", "Lệnh kho 3PL", "Cross-dock", "Nghiệm thu và thanh toán theo đợt", "Khuyến mại mua X tặng Y", "Thu hồi sản phẩm theo lô", "Ca thu ngân và kết ca", "An toàn lao động", "giấy phép", "Giá thành thực tế so với báo giá" })
            Assert.Contains(k, html, StringComparison.OrdinalIgnoreCase);
    }
}
