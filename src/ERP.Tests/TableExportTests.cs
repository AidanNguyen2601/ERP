using System.IO.Compression;
using System.Text.Json;
using Xunit;
using ERP.Web.Controllers;

namespace ERP.Tests;

[Collection("erp")]
public class TableExportTests
{
    private readonly ErpFixture _f;
    public TableExportTests(ErpFixture f) => _f = f;

    private static string Sheet(byte[] xlsx)
    {
        using var zip = new ZipArchive(new MemoryStream(xlsx));
        using var r = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        return r.ReadToEnd();
    }

    [Fact]
    public void Build_DetectsNumbersAndDates_AndKeepsCodesAsText()
    {
        var rows = new List<List<string?>>
        {
            new() { "KH001", "Công ty A", "1.250.000", "12,5", "05/03/2026", "0903123456" },
            new() { "KH002", "Công ty <B> & C", "-300.000", "3", "", "0912000111" },
        };
        var xml = Sheet(TableExportController.Build("Khách hàng", new[] { "Mã", "Tên", "Số tiền", "Tỷ lệ", "Ngày", "Điện thoại" }, rows));
        Assert.Contains("<v>1250000</v>", xml); Assert.Contains("<v>-300000</v>", xml); Assert.Contains("<v>12.5</v>", xml);
        Assert.Contains("<v>46086</v>", xml);                       // 05/03/2026 là số ngày của Excel
        Assert.Contains("0903123456</t>", xml);                     // số điện thoại giữ nguyên chữ số 0 đầu
        Assert.Contains("Công ty &lt;B&gt; &amp; C", xml);          // ký tự đặc biệt được mã hóa
    }

    [Fact]
    public async Task Endpoint_ReturnsXlsx_ThroughHttp_AndRejectsBadInput()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var payload = JsonSerializer.Serialize(new { title = "Thử", cols = new[] { "Mã", "Tiền" }, rows = new[] { new[] { "A1", "1.000" }, new[] { "A2", "2.500" } } });
        var r = await _f.PostAsync(admin, "/Expenses/Edit", "/TableExport/Xlsx", ("payload", payload));
        Assert.True(r.IsSuccessStatusCode, "Xlsx → " + (int)r.StatusCode);
        Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType);
        Assert.Contains("<v>2500</v>", Sheet(await r.Content.ReadAsByteArrayAsync()));
        var bad = await _f.PostAsync(admin, "/Expenses/Edit", "/TableExport/Xlsx", ("payload", "không phải json"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task GridScript_ExposesExcelButton()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var js = await admin.GetStringAsync("/js/grid.js");
        Assert.Contains("data-act=\"xlsx\"", js); Assert.Contains("/TableExport/Xlsx", js);
    }
}
