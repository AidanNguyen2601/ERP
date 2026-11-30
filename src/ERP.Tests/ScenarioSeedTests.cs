using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class ScenarioSeedTests
{
    private readonly ErpFixture _f;
    public ScenarioSeedTests(ErpFixture f) => _f = f;

    private sealed class ListLogger : ILogger
    {
        public List<string> Warnings = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { if (logLevel >= LogLevel.Warning) Warnings.Add(formatter(state, exception) + " " + exception?.Message); }
    }

    [Fact]
    public async Task MesScenario_SeedsEveryFeatureWithoutErrors_AndIsIdempotent()
    {
        if (!_f.Enabled) return;
        var log = new ListLogger();
        async Task Run() { using var scope = _f.Factory!.Services.CreateScope(); await MesScenarioSeeder.SeedAsync(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>(), log, force: true); }
        await Run();
        Assert.True(log.Warnings.Count == 0, "Bước nạp lỗi: " + string.Join(" | ", log.Warnings));
        var c = await _f.WithDbAsync(async db => new
        {
            Orders = await db.ProductionOrders.CountAsync(p => p.Note != null && p.Note.StartsWith("[MES]")), Jobs = await db.WorkJobs.CountAsync(), Done = await db.WorkJobs.CountAsync(j => j.Status == WorkJobStatus.Done), Running = await db.WorkJobs.CountAsync(j => j.Status == WorkJobStatus.InProgress),
            Readings = await db.ProcessReadings.CountAsync(), Oos = await db.ProcessReadings.CountAsync(r => r.OutOfSpec), Ccp = await db.CcpDeviations.CountAsync(d => d.Open), Holds = await db.LotHolds.CountAsync(h => h.Active),
            Links = await db.LotLinks.CountAsync(), Req = await db.MaterialRequests.CountAsync(), Andon = await db.AndonCalls.CountAsync(a => a.ResolvedAt == null), Time = await db.WorkTimeEntries.CountAsync(), Docs = await db.ControlledDocs.CountAsync(),
            Roster = await db.ShiftAssignments.CountAsync(), Ebr = await db.EbrApprovals.CountAsync(), Repair = await db.MaintenanceOrders.CountAsync(o => o.ResourceStatusLogId != null), HourPlans = await db.MaintenancePlans.CountAsync(p => p.IntervalHours > 0),
            Piece = await db.PieceRateEntries.CountAsync(p => p.WorkTimeEntryId != null), Down = await db.ResourceStatusLogs.CountAsync(), Insp = await db.QcInspections.CountAsync(i => i.QcPlanId != null && i.Origin == DocOrigin.Production), Online = await db.MesDevices.CountAsync(d => d.LastSeenAt != null),
            FgLots = await db.StockLots.CountAsync(l => l.Item!.Code == "TP-BLV120"), Completed = await db.ProductionOrders.CountAsync(p => p.Note != null && p.Note.StartsWith("[MES] Lệnh A") && p.Status == ProductionStatus.Completed)
        });
        var dump = System.Text.Json.JsonSerializer.Serialize(c);
        Assert.True(c.Orders >= 2 && c.Completed >= 1, dump); Assert.True(c.Jobs >= 16, dump); Assert.True(c.Done >= 8, dump); Assert.True(c.Running >= 2, dump);
        Assert.True(c.Readings >= 10 && c.Oos >= 2, dump); Assert.True(c.Ccp >= 1, dump); Assert.True(c.Holds >= 2, dump); Assert.True(c.Links >= 1, dump); Assert.True(c.Req >= 3, dump); Assert.True(c.Andon >= 2, dump);
        Assert.True(c.Time >= 8 && c.Docs >= 1 && c.Roster >= 1 && c.Ebr >= 1 && c.Repair >= 1 && c.HourPlans >= 2 && c.Piece >= 1 && c.Down >= 10 && c.Insp >= 3 && c.Online >= 3, dump);
        // chạy lại không nạp trùng
        await Run();
        Assert.Empty(log.Warnings);
        Assert.Equal(c.Orders, await _f.WithDbAsync(db => db.ProductionOrders.CountAsync(p => p.Note != null && p.Note.StartsWith("[MES]"))));
        Assert.Equal(c.Docs, await _f.WithDbAsync(db => db.ControlledDocs.CountAsync()));
    }
}
