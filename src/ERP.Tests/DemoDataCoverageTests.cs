using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ERP.Tests;

/// <summary>
/// Dữ liệu mẫu phủ mọi nghiệp vụ: các bảng dưới đây phải có dữ liệu sau khi khởi động với dữ liệu mẫu.
/// Seeder lỗi chỉ ghi log và hoàn tác nên không làm hỏng khởi động – test này phát hiện trường hợp đó.
/// </summary>
[Collection("erp")]
public class DemoDataCoverageTests
{
    private readonly ErpFixture _f;
    public DemoDataCoverageTests(ErpFixture f) => _f = f;

    public static readonly string[] RequiredTables =
    {
        // Bán hàng & mua hàng
        "SalesOrgs", "SalesGroups", "SalesGroupMembers", "PricePolicies", "PriceChangeLogs", "PurchasePriceLists", "PurchasePriceLines",
        "Campaigns", "ServiceTickets", "CreditContracts",
        // Nhân sự
        "JobOpenings", "Candidates", "TrainingCourses", "TrainingAttendees", "AppraisalCycles", "AppraisalCriteria", "Appraisals", "AppraisalScores",
        "SalaryAdvances", "EmployeeAssetIssues", "WorkCrews", "WorkCrewMembers",
        // Sản xuất
        "WorkCenterTypes", "OperationMasters", "MfgOrderTypes", "RoutingTemplates", "RoutingTemplateLines", "PlanningParams", "PlannedOrders",
        "ProductSpecs", "ProductSpecLines", "ProductionRequests", "MaterialRequests", "MaterialRequestLines", "AndonCalls", "ShiftHandovers", "ShiftHandoverLines",
        // Kho, chất lượng, tài sản, bao bì, logistics
        "WarehouseRequests", "WarehouseRequestLines", "QualityComplaints", "QualityComplaintLots", "AssetCounts", "AssetCountLines",
        "PackQuotes", "PackSamples", "PackTools", "PackToolUses", "PackPaperPrices", "StorageBills", "CarrierBills",
        // Tài chính, công nợ, báo cáo & quản trị
        "BankMatchRules", "CashForecastItems", "DebtFollowUps", "ReceivableAdjustments", "RetentionReleases", "ContractLines", "ContractPriceChanges",
        "SavedReports", "ReportSchedules", "ApprovalDelegations",
    };

    [Fact]
    public async Task BusinessTables_HaveDemoData()
    {
        if (!_f.Enabled) return;
        var empty = await _f.WithDbAsync(async db =>
        {
            var conn = db.Database.GetDbConnection(); if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
            var res = new List<string>();
            foreach (var t in RequiredTables)
            {
                using var cmd = conn.CreateCommand(); cmd.CommandText = "SELECT COUNT(*) FROM [" + t.Replace("]", "]]") + "]";
                if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 0) res.Add(t);
            }
            return res;
        });
        Assert.True(empty.Count == 0, "Bảng chưa có dữ liệu mẫu: " + string.Join(", ", empty));
    }
}
