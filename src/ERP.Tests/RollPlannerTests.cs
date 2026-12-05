using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

public class RollPlannerTests
{
    private static readonly decimal[] Rolls = { 1000, 1100, 1200, 1300, 1400, 1500, 1600, 1700, 1800, 1900, 2000 };

    [Fact]
    public void TwoOrdersOfSameBoard_AreCombinedInOneRun_WithLessTrimThanSeparately()
    {
        var a = new RollDemand(1, "B", "A", 700, 1000, 1000, null); var b = new RollDemand(2, "B", "B", 400, 1000, 1000, null);
        var plan = RollPlanner.Plan(new[] { a, b }, Rolls, 20, 6, 10);
        Assert.All(plan.Runs, r => Assert.True(r.UsedMm <= r.RollMm - 20));
        Assert.Contains(plan.Runs, r => r.Lines.Count == 2);   // có lượt ghép hai đơn cạnh nhau
        foreach (var x in new[] { a, b }) Assert.True(plan.Runs.SelectMany(r => r.Lines).Where(l => l.Demand.Id == x.Id).Sum(l => l.Sheets) >= x.Sheets);
        Assert.True(plan.TrimM2 <= 100m);                      // không kém phương án một lượt khổ 1200 (xén 100 mm × 1.000 m)
        Assert.True(plan.TrimM2 < plan.BaselineTrimM2);
    }

    [Fact]
    public void DifferentBoards_AreNeverMixed_AndEveryDemandIsFullyCovered()
    {
        var d = new[]
        {
            new RollDemand(1, "B1", "A", 520, 1435, 3000, DateTime.Today.AddDays(5)), new RollDemand(2, "B1", "B", 480, 1000, 1200, DateTime.Today.AddDays(3)),
            new RollDemand(3, "B1", "C", 300, 1200, 600, null), new RollDemand(4, "B2", "D", 650, 900, 2000, null), new RollDemand(5, "B2", "E", 350, 900, 1000, null)
        };
        var plan = RollPlanner.Plan(d, Rolls, 20, 6, 10);
        Assert.Empty(plan.Unfit);
        Assert.All(plan.Runs, r => { Assert.Single(r.Lines.Select(l => l.Demand.Board).Distinct()); Assert.True(r.UsedMm <= r.RollMm - 20); Assert.True(r.TotalUps <= 6); });
        foreach (var x in d) Assert.True(plan.Runs.SelectMany(r => r.Lines).Where(l => l.Demand.Id == x.Id).Sum(l => l.Sheets) >= x.Sheets, $"đơn {x.Label} chưa đủ số tấm");
        Assert.True(plan.TrimM2 <= plan.BaselineTrimM2);
    }

    [Fact]
    public void FillerOverrunIsLimitedByTolerance_AndTooWideSheetIsReportedUnfit()
    {
        var main = new RollDemand(1, "B", "Chính", 500, 1000, 10000, null); var small = new RollDemand(2, "B", "Nhỏ", 300, 1000, 50, null);
        var plan = RollPlanner.Plan(new[] { main, small }, Rolls, 20, 6, 10);
        foreach (var l in plan.Runs.SelectMany(r => r.Lines).Where(l => l.Demand.Id == 2)) Assert.True(l.Sheets <= 55, "đơn nhỏ bị chạy dư quá dung sai");
        var wide = RollPlanner.Plan(new[] { new RollDemand(9, "B", "Quá khổ", 2500, 1000, 100, null) }, Rolls, 20, 6, 10);
        Assert.Single(wide.Unfit); Assert.Empty(wide.Runs);
    }

    [Fact]
    public void EarliestDueOrderIsPlannedFirst()
    {
        var late = new RollDemand(1, "B", "Muộn", 600, 1000, 5000, DateTime.Today.AddDays(30)); var soon = new RollDemand(2, "B", "Gấp", 600, 1000, 100, DateTime.Today.AddDays(2));
        var plan = RollPlanner.Plan(new[] { late, soon }, Rolls, 20, 1, 0);   // mỗi lượt chỉ một tấm song song → không ghép được
        Assert.Equal("Gấp", plan.Runs[0].Lines[0].Demand.Label);
    }
}

[Collection("erp")]
public class RollPlanPageTests
{
    private readonly ErpFixture _f;
    public RollPlanPageTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Page_RendersAndExports_AndIsRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var r = await admin.GetAsync("/MfgWorkflow/RollPlan"); Assert.True(r.StatusCode == System.Net.HttpStatusCode.OK, ErpFixture.ErrorText(await r.Content.ReadAsStringAsync()));
        var x = await admin.GetAsync("/MfgWorkflow/RollPlan?export=true"); Assert.Equal(System.Net.HttpStatusCode.OK, x.StatusCode);
        Assert.NotEqual(System.Net.HttpStatusCode.OK, (await (await _f.LoginAsync("muahang")).GetAsync("/MfgWorkflow/RollPlan")).StatusCode);
    }
}
