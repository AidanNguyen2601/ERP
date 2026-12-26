using System.Net;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Services.Reporting;
using Xunit;

namespace ERP.Tests;

/// <summary>Báo cáo chuẩn (mẫu dựng sẵn) và báo cáo động phủ mọi khối nghiệp vụ</summary>
public class ReportTemplateTests
{
    [Fact]
    public void EveryTemplate_UsesExistingDatasetAndFields()
    {
        var bad = new List<string>();
        foreach (var t in ReportTemplates.All)
        {
            var ds = DatasetRegistry.Find(t.Def.Dataset);
            if (ds == null) { bad.Add($"{t.Slug}: không có nguồn {t.Def.Dataset}"); continue; }
            var fields = t.Def.Rows.Concat(t.Def.Columns).Concat(t.Def.Measures.SelectMany(m => new[] { m.Field, m.Field2 })).Concat(t.Def.Filters.Select(f => f.Field))
                .Append(t.Def.PivotColumn).Where(f => !string.IsNullOrEmpty(f));
            bad.AddRange(fields.Where(f => ds.Find(f!) == null).Select(f => $"{t.Slug}: nguồn {ds.Key} không có trường {f}"));
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
        Assert.Equal(ReportTemplates.All.Count, ReportTemplates.All.Select(t => t.Slug).Distinct().Count());
    }

    /// <summary>Mỗi khối nghiệp vụ có ít nhất một nguồn dữ liệu báo cáo động và một báo cáo chuẩn</summary>
    [Theory]
    [InlineData("Logistics & vận tải"), InlineData("Bán lẻ"), InlineData("Xây dựng"), InlineData("Phân phối"), InlineData("Thực phẩm & đồ uống")]
    [InlineData("Bảo trì thiết bị"), InlineData("Bao bì & carton"), InlineData("Dịch vụ & dự án"), InlineData("Bán hàng"), InlineData("Mua hàng")]
    [InlineData("Kho"), InlineData("Sản xuất"), InlineData("Chất lượng"), InlineData("Tài sản"), InlineData("Kế toán"), InlineData("Nhân sự")]
    public void EveryDomain_HasDatasetAndStandardReport(string group)
    {
        Assert.Contains(DatasetRegistry.All, d => d.Group == group);
        Assert.Contains(ReportTemplates.All, t => t.Group == group);
    }
}

[Collection("erp")]
public class ReportCoverageTests
{
    private readonly ErpFixture _f;
    public ReportCoverageTests(ErpFixture f) => _f = f;

    public static readonly string[] IndustryDatasets = { "transport", "pos", "site-acceptance", "visits", "maintenance", "mes-jobs", "pack-quotes", "tickets", "project-time" };

    [Fact]
    public async Task IndustryDatasets_HaveDemoRows()
    {
        if (!_f.Enabled) return;
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        var empty = new List<string>();
        foreach (var key in IndustryDatasets)
            if ((await DatasetRegistry.Find(key)!.LoadAsync(db, null, null)).Count == 0) empty.Add(key);
        Assert.True(empty.Count == 0, "Nguồn dữ liệu chưa có số liệu mẫu: " + string.Join(", ", empty));
        // Nguồn CCP chỉ có số liệu khi bật kịch bản MES mẫu (tắt trong kiểm thử): chỉ cần chạy được
        await DatasetRegistry.Find("ccp")!.LoadAsync(db, null, null);
    }

    [Fact]
    public async Task EveryTemplate_RunsAndOpensInDesigner()
    {
        if (!_f.Enabled) return;
        using (var scope = _f.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
            foreach (var t in ReportTemplates.All)
            {
                var r = await ReportEngine.RunAsync(DatasetRegistry.Find(t.Def.Dataset)!, t.Def, db);
                Assert.True(r.Columns.Count > 0, $"{t.Slug}: không có cột kết quả");
            }
        }
        var admin = await _f.LoginAsync("admin");
        foreach (var t in ReportTemplates.All)
        {
            var res = await admin.GetAsync("/DynamicReports/Designer?slug=" + Uri.EscapeDataString(t.Slug));
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{t.Slug}: {(int)res.StatusCode}");
        }
    }
}
