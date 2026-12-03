using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class StockCenterTests
{
    private readonly ErpFixture _f;
    public StockCenterTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Menu_HasWarehouseManagementEntries()
    {
        var keys = Menu.Groups.First(g => g.Key == "stock").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "wh-req-in", "wh-req-out", "wh-req-transfer", "wh-req-count", "wh-putaway", "wh-pick", "wh-issue-tx", "stock-lots", "stock-levels", "wh-binhistory", "wh-serials", "rpt-monthly", "rpt-history", "rpt-area", "rpt-value", "rpt-slow", "stock-alerts",
            "rpt-receipts", "rpt-issues", "rpt-total", "rpt-matrix", "rpt-card", "rpt-handover", "wh-settings", "wh-avgjob" }) Assert.Contains(k, keys);
    }

    [Fact]
    public async Task AllWarehousePages_Render_Export_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var pages = new[] { "/WarehouseRequests?type=Receipt", "/WarehouseRequests?type=Issue", "/WarehouseRequests?type=Transfer", "/WarehouseRequests?type=Stocktake", "/WarehouseRequests/Create?type=Receipt", "/WarehouseRequests/Create?type=Stocktake", "/WarehouseTasks/Putaway", "/WarehouseTasks/Pick",
            "/StockCenter/Monthly", "/StockCenter/History", "/StockCenter/Area", "/StockCenter/Value", "/StockCenter/Slow?days=30", "/StockCenter/Receipts", "/StockCenter/Issues", "/StockCenter/Total", "/StockCenter/Matrix", "/StockCenter/MultiCard", "/StockCenter/BinHistory", "/StockCenter/Serials",
            "/StockCenter/Handovers", "/StockCenter/AvgCostJob", "/StockCenter/Settings", "/Inventory/Docs?type=Issue" };
        foreach (var p in pages) { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        foreach (var p in new[] { "Monthly", "History", "Area", "Value", "Slow", "Receipts", "Issues", "Total", "Matrix", "MultiCard", "BinHistory", "Serials" })
        { var r = await admin.GetAsync($"/StockCenter/{p}?export=true"); Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType); }
        Assert.Contains("BÁO CÁO TỔNG HỢP TỒN KHO THEO THÁNG", WebUtility.HtmlDecode(await admin.GetStringAsync("/StockCenter/Monthly")));
        var qc = await _f.LoginAsync("qc");
        foreach (var p in new[] { "/StockCenter/Monthly", "/WarehouseRequests?type=Receipt", "/WarehouseTasks/Putaway" }) Assert.NotEqual(HttpStatusCode.OK, (await qc.GetAsync(p)).StatusCode);
    }

    [Fact]
    public async Task Request_Approval_Fulfill_CreatesDraftDoc_AndPutawayPickFlow_UpdatesBinsAndHistory()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        int itemId = 0, whId = 0, binA = 0, binB = 0, counter = 0; var docIds = new List<int>();
        try
        {
            (itemId, whId, binA, binB, counter) = await _f.WithDbAsync(async db =>
            {
                var wh = await db.Warehouses.OrderBy(w => w.Id).FirstAsync();
                var item = new Item { Code = "KS" + tag, Name = "Hang kho " + tag, Unit = "Cai", Type = ItemType.Merchandise }; db.Items.Add(item);
                var a = new BinLocation { WarehouseId = wh.Id, Code = "ZA" + tag, Name = "Ke A", IsActive = true }; var b = new BinLocation { WarehouseId = wh.Id, Code = "ZB" + tag, Name = "Ke B", IsActive = true }; db.BinLocations.AddRange(a, b);
                await db.SaveChangesAsync();
                var acc = await db.Accounts.Where(x => x.IsPostable && x.IsActive && x.Code.StartsWith("711")).Select(x => x.Id).FirstAsync();
                return (item.Id, wh.Id, a.Id, b.Id, acc);
            });
            Task<HttpResponseMessage> Create(string type, decimal qty) => _f.PostAsync(admin, $"/WarehouseRequests/Create?type={type}", "/WarehouseRequests/Save", ("Type", type), ("Date", DateTime.Today.ToString("yyyy-MM-dd")), ("WarehouseId", whId.ToString()), ("Reason", "YC " + tag), ("itemId", itemId.ToString()), ("qty", qty.ToString()), ("lot", ""), ("note", ""));

            // yêu cầu nhập 10: chờ duyệt → duyệt → tạo phiếu nhập nháp
            Assert.Equal(HttpStatusCode.Redirect, (await Create("Receipt", 10)).StatusCode);
            var req = await _f.WithDbAsync(db => db.WarehouseRequests.Include(r => r.Lines).AsNoTracking().FirstAsync(r => r.Reason == "YC " + tag));
            Assert.Equal(WhRequestStatus.Pending, req.Status); Assert.StartsWith("YCN", req.Number); Assert.Equal(10m, Assert.Single(req.Lines).Quantity);
            await _f.PostAsync(admin, $"/WarehouseRequests/Details/{req.Id}", $"/WarehouseRequests/Fulfill/{req.Id}");   // chưa duyệt: không thực hiện được
            Assert.Null((await _f.WithDbAsync(db => db.WarehouseRequests.AsNoTracking().FirstAsync(r => r.Id == req.Id))).ResultDocId);
            await _f.PostAsync(admin, $"/WarehouseRequests/Details/{req.Id}", $"/WarehouseRequests/Decide/{req.Id}", ("approve", "true"), ("note", "ok"));
            await _f.PostAsync(admin, $"/WarehouseRequests/Details/{req.Id}", $"/WarehouseRequests/Fulfill/{req.Id}");
            req = await _f.WithDbAsync(db => db.WarehouseRequests.AsNoTracking().FirstAsync(r => r.Id == req.Id));
            Assert.Equal(WhRequestStatus.Fulfilled, req.Status); Assert.NotNull(req.ResultDocId); docIds.Add(req.ResultDocId!.Value);
            var doc = await _f.WithDbAsync(db => db.InventoryDocs.Include(d => d.Lines).AsNoTracking().FirstAsync(d => d.Id == req.ResultDocId));
            Assert.Equal(DocStatus.Draft, doc.Status); Assert.Equal(InvDocType.Receipt, doc.Type); Assert.Equal(req.Number, doc.OriginRef);
            // từ chối cần lý do
            await Create("Issue", 1);
            var rej = await _f.WithDbAsync(db => db.WarehouseRequests.AsNoTracking().OrderByDescending(r => r.Id).FirstAsync(r => r.Reason == "YC " + tag));
            await _f.PostAsync(admin, $"/WarehouseRequests/Details/{rej.Id}", $"/WarehouseRequests/Decide/{rej.Id}", ("approve", "false"), ("note", ""));
            Assert.Equal(WhRequestStatus.Pending, (await _f.WithDbAsync(db => db.WarehouseRequests.AsNoTracking().FirstAsync(r => r.Id == rej.Id))).Status);
            await _f.PostAsync(admin, $"/WarehouseRequests/Details/{rej.Id}", $"/WarehouseRequests/Decide/{rej.Id}", ("approve", "false"), ("note", "khong can"));
            Assert.Equal(WhRequestStatus.Rejected, (await _f.WithDbAsync(db => db.WarehouseRequests.AsNoTracking().FirstAsync(r => r.Id == rej.Id))).Status);

            // ghi sổ phiếu nhập 10 → tồn chưa có vị trí → công việc cất hàng
            await Scoped(async (sp, db) => { var d = await db.InventoryDocs.Include(x => x.Lines).FirstAsync(x => x.Id == doc.Id); d.CounterAccountId = counter; await sp.GetRequiredService<InventoryService>().PostAsync(d); return 0; });
            await _f.PostAsync(admin, "/WarehouseTasks/Putaway", "/WarehouseTasks/Generate", ("docId", doc.Id.ToString()), ("kind", "Putaway"));
            var put = await _f.WithDbAsync(db => db.WarehouseTasks.AsNoTracking().FirstAsync(t => t.InventoryDocId == doc.Id)); Assert.Equal(WhTaskKind.Putaway, put.Kind); Assert.Equal(10m, put.Quantity); Assert.StartsWith("CH", put.Number);
            await _f.PostAsync(admin, "/WarehouseTasks/Putaway", "/WarehouseTasks/Generate", ("docId", doc.Id.ToString()), ("kind", "Putaway"));   // tạo lại không nhân đôi
            Assert.Equal(1, await _f.WithDbAsync(db => db.WarehouseTasks.CountAsync(t => t.InventoryDocId == doc.Id)));
            await _f.PostAsync(admin, "/WarehouseTasks/Putaway", $"/WarehouseTasks/Confirm/{put.Id}", ("binId", binA.ToString()), ("note", ""));
            Assert.Equal(10m, (await _f.WithDbAsync(db => db.StockBins.AsNoTracking().FirstAsync(s => s.ItemId == itemId && s.BinId == binA))).Quantity);
            Assert.Equal(WhTaskStatus.Done, (await _f.WithDbAsync(db => db.WarehouseTasks.AsNoTracking().FirstAsync(t => t.Id == put.Id))).Status);

            // phiếu xuất nháp 4 → công việc lấy hàng gợi ý vị trí A → xác nhận ghi vị trí vào dòng phiếu → ghi sổ trừ đúng vị trí
            var issueId = await _f.WithDbAsync(async db =>
            {
                var d = new InventoryDoc { Type = InvDocType.Issue, Number = "PX-" + tag, Date = DateTime.Today, WarehouseId = whId, CounterAccountId = counter, Reason = "xuat " + tag, Status = DocStatus.Draft };
                d.Lines.Add(new InventoryDocLine { ItemId = itemId, Quantity = 4 }); db.InventoryDocs.Add(d); await db.SaveChangesAsync(); return d.Id;
            });
            docIds.Add(issueId);
            await _f.PostAsync(admin, "/WarehouseTasks/Pick", "/WarehouseTasks/Generate", ("docId", issueId.ToString()), ("kind", "Pick"));
            var pick = await _f.WithDbAsync(db => db.WarehouseTasks.AsNoTracking().FirstAsync(t => t.InventoryDocId == issueId)); Assert.Equal(WhTaskKind.Pick, pick.Kind); Assert.Equal(binA, pick.FromBinId); Assert.StartsWith("LH", pick.Number);
            await _f.PostAsync(admin, "/WarehouseTasks/Pick", $"/WarehouseTasks/Confirm/{pick.Id}", ("binId", binA.ToString()), ("note", ""));
            Assert.Equal(binA, (await _f.WithDbAsync(db => db.InventoryDocLines.AsNoTracking().FirstAsync(l => l.InventoryDocId == issueId))).BinId);
            await Scoped(async (sp, db) => { var d = await db.InventoryDocs.Include(x => x.Lines).FirstAsync(x => x.Id == issueId); await sp.GetRequiredService<InventoryService>().PostAsync(d); return 0; });
            Assert.Equal(6m, (await _f.WithDbAsync(db => db.StockBins.AsNoTracking().FirstAsync(s => s.ItemId == itemId && s.BinId == binA))).Quantity);

            // lịch sử vị trí: cất hàng + xuất ra khỏi vị trí
            var hist = WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/BinHistory?item=KS{tag}&from={DateTime.Today:yyyy-MM-dd}&to={DateTime.Today:yyyy-MM-dd}"));
            Assert.Contains("KS" + tag, hist); Assert.Contains("ZA" + tag, hist); Assert.Contains(put.Number, hist);

            // các báo cáo nhập xuất tồn phản ánh phát sinh
            var q = $"item=KS{tag}&from={DateTime.Today:yyyy-MM-dd}&to={DateTime.Today:yyyy-MM-dd}";
            var monthly = WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/Monthly?year={DateTime.Today.Year}&month={DateTime.Today.Month}&item=KS{tag}"));
            Assert.Contains("KS" + tag, monthly);
            Assert.Contains("KS" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/History?{q}")));
            Assert.Contains("KS" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/Receipts?{q}")));
            Assert.Contains("KS" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/Issues?{q}")));
            Assert.Contains("KS" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/Matrix?{q}")));
            var card = WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/MultiCard?{q}"));
            Assert.Contains("Tồn đầu kỳ", card); Assert.Contains("PX-" + tag, card);
            Assert.Contains("KS" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/Value?item=KS{tag}")));
            var area = WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/Area?from={DateTime.Today:yyyy-MM-dd}&to={DateTime.Today:yyyy-MM-dd}"));
            Assert.Contains("ZA" + tag, area);

            // bàn giao ca: ghi tồn tại thời điểm giao, người nhận kiểm đếm lệch
            await _f.PostAsync(admin, "/StockCenter/Handovers", "/StockCenter/HandoverCreate", ("warehouseId", whId.ToString()), ("shift", "Ca sáng"), ("toUser", "Nguoi nhan " + tag), ("note", "BG " + tag), ("includeStock", "true"));
            var ho = await _f.WithDbAsync(db => db.ShiftHandovers.Include(h => h.Lines).AsNoTracking().FirstAsync(h => h.ToUser == "Nguoi nhan " + tag));
            Assert.StartsWith("BG", ho.Number); Assert.True(ho.DocsPosted >= 2); Assert.Equal(6m, ho.Lines.First(l => l.ItemId == itemId).Quantity);
            var line = ho.Lines.First(l => l.ItemId == itemId);
            await _f.PostAsync(admin, $"/StockCenter/HandoverDetails/{ho.Id}", $"/StockCenter/HandoverReceive/{ho.Id}", ($"counted[{line.Id}]", "5"), ("note", "thieu 1"));
            var done = await _f.WithDbAsync(db => db.ShiftHandovers.Include(h => h.Lines).AsNoTracking().FirstAsync(h => h.Id == ho.Id));
            Assert.Equal(HandoverStatus.Received, done.Status); Assert.Equal(5m, done.Lines.First(l => l.ItemId == itemId).ReceivedQty);
            Assert.Contains(ho.Number, WebUtility.HtmlDecode(await admin.GetStringAsync("/StockCenter/Handovers")));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                var hos = await db.ShiftHandovers.Where(h => h.ToUser == "Nguoi nhan " + tag).Select(h => h.Id).ToListAsync();
                await db.ShiftHandoverLines.Where(l => hos.Contains(l.ShiftHandoverId)).ExecuteDeleteAsync(); await db.ShiftHandovers.Where(h => hos.Contains(h.Id)).ExecuteDeleteAsync();
                await db.WarehouseTasks.Where(t => t.ItemId == itemId).ExecuteDeleteAsync(); await db.BinMoveLogs.Where(l => l.ItemId == itemId).ExecuteDeleteAsync();
                var reqs = await db.WarehouseRequests.Where(r => r.Reason == "YC " + tag).Select(r => r.Id).ToListAsync();
                await db.WarehouseRequestLines.Where(l => reqs.Contains(l.WarehouseRequestId)).ExecuteDeleteAsync(); await db.WarehouseRequests.Where(r => reqs.Contains(r.Id)).ExecuteDeleteAsync();
                var nums = await db.InventoryDocs.Where(d => docIds.Contains(d.Id)).Select(d => d.Number).ToListAsync();
                var jes = await db.JournalEntries.Where(j => j.SourceRef != null && nums.Contains(j.SourceRef)).Select(j => j.Id).ToListAsync();
                await db.JournalLineCounters.Where(c => jes.Contains(c.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalLines.Where(l => jes.Contains(l.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalEntries.Where(j => jes.Contains(j.Id)).ExecuteDeleteAsync();
                await db.StockLotMoves.Where(m => m.ItemId == itemId).ExecuteDeleteAsync(); await db.StockLots.Where(l => l.ItemId == itemId).ExecuteDeleteAsync(); await db.StockMoves.Where(m => m.ItemId == itemId).ExecuteDeleteAsync();
                await db.StockBins.Where(s => s.ItemId == itemId).ExecuteDeleteAsync(); await db.StockLevels.Where(s => s.ItemId == itemId).ExecuteDeleteAsync();
                await db.InventoryDocLines.Where(l => docIds.Contains(l.InventoryDocId)).ExecuteDeleteAsync(); await db.InventoryDocs.Where(d => docIds.Contains(d.Id)).ExecuteDeleteAsync();
                await db.BinLocations.Where(b => b.Id == binA || b.Id == binB).ExecuteDeleteAsync(); await db.Items.Where(i => i.Id == itemId).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task AvgCostJob_ComparesBookedIssueToMonthlyAverage_AndSettingsAreSaved()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper(); var date = new DateTime(DateTime.Today.Year - 3, 2, 10);
        int itemId = 0; var docIds = new List<int>();
        try
        {
            itemId = await _f.WithDbAsync(async db =>
            {
                var wh = await db.Warehouses.OrderBy(w => w.Id).FirstAsync(); var item = new Item { Code = "AV" + tag, Name = "Hang gia " + tag, Unit = "Cai", Type = ItemType.Merchandise }; db.Items.Add(item); await db.SaveChangesAsync();
                var r = new InventoryDoc { Type = InvDocType.Receipt, Number = "PN-" + tag, Date = date, WarehouseId = wh.Id, Status = DocStatus.Posted }; var x = new InventoryDoc { Type = InvDocType.Issue, Number = "PX-" + tag, Date = date.AddDays(5), WarehouseId = wh.Id, Status = DocStatus.Posted };
                db.InventoryDocs.AddRange(r, x); await db.SaveChangesAsync(); docIds.AddRange(new[] { r.Id, x.Id });
                db.StockMoves.Add(new StockMove { Date = r.Date, ItemId = item.Id, WarehouseId = wh.Id, Quantity = 10, UnitCost = 1000, Amount = 10_000, InventoryDocId = r.Id, DocNumber = r.Number });
                db.StockMoves.Add(new StockMove { Date = x.Date, ItemId = item.Id, WarehouseId = wh.Id, Quantity = -4, UnitCost = 1250, Amount = -5_000, InventoryDocId = x.Id, DocNumber = x.Number });
                await db.SaveChangesAsync(); return item.Id;
            });
            // không chạy cho tháng chưa kết thúc
            await Assert.ThrowsAsync<BusinessException>(() => Scoped(async (sp, db) => await sp.GetRequiredService<StockCenterService>().RunAvgCostJobAsync(DateTime.Today.Year, DateTime.Today.Month)));
            var run = await Scoped(async (sp, db) => await sp.GetRequiredService<StockCenterService>().RunAvgCostJobAsync(date.Year, date.Month));
            var line = await _f.WithDbAsync(db => db.AvgCostLines.AsNoTracking().FirstAsync(l => l.AvgCostRunId == run.Id && l.ItemId == itemId));
            Assert.Equal(1000m, line.AvgCost); Assert.Equal(5_000m, line.IssueBooked); Assert.Equal(4_000m, line.IssueAtAvg); Assert.Equal(1_000m, line.Variance);
            var pr = await admin.GetAsync($"/StockCenter/AvgCostJob?runId={run.Id}"); Assert.True(pr.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await pr.Content.ReadAsStringAsync()));
            var page = WebUtility.HtmlDecode(await pr.Content.ReadAsStringAsync());
            Assert.Contains("AV" + tag, page); Assert.Contains("BẢNG GIÁ TRUNG BÌNH THÁNG", page);
            Assert.Contains($"{date.Month:00}/{date.Year}", WebUtility.HtmlDecode(await admin.GetStringAsync("/StockCenter/AvgCostJob")));
            // chạy lại cùng tháng ghi đè, không nhân đôi
            var again = await Scoped(async (sp, db) => await sp.GetRequiredService<StockCenterService>().RunAvgCostJobAsync(date.Year, date.Month));
            Assert.Equal(1, await _f.WithDbAsync(db => db.AvgCostRuns.CountAsync(r => r.Year == date.Year && r.Month == date.Month)));
            Assert.Equal(1, await _f.WithDbAsync(db => db.AvgCostLines.CountAsync(l => l.AvgCostRunId == again.Id && l.ItemId == itemId)));
            // báo cáo giá trị tồn tại ngày trong quá khứ
            Assert.Contains("AV" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/StockCenter/Value?item=AV{tag}&at={date.AddDays(6):yyyy-MM-dd}")));

            // tham số kho
            await _f.PostAsync(admin, "/StockCenter/Settings", "/StockCenter/SaveSettings", ("Inventory.PickStrategy", "fifo"), ("Inventory.SlowMovingDays", "45"));
            Assert.Equal("fifo", await Scoped(async (sp, db) => await sp.GetRequiredService<StockCenterService>().PickStrategyAsync()));
            Assert.Equal(45, await Scoped(async (sp, db) => await sp.GetRequiredService<StockCenterService>().SlowDaysAsync()));
            Assert.Contains("không xuất kho từ 45 ngày", WebUtility.HtmlDecode(await admin.GetStringAsync("/StockCenter/Slow")));
        }
        finally
        {
            await _f.PostAsync(admin, "/StockCenter/Settings", "/StockCenter/SaveSettings", ("Inventory.RequestApproval", "true"), ("Inventory.PickStrategy", "fefo"), ("Inventory.SlowMovingDays", "90"));
            await _f.WithDbAsync(async db =>
            {
                var runs = await db.AvgCostRuns.Where(r => r.Year == date.Year && r.Month == date.Month).Select(r => r.Id).ToListAsync();
                await db.AvgCostLines.Where(l => runs.Contains(l.AvgCostRunId)).ExecuteDeleteAsync(); await db.AvgCostRuns.Where(r => runs.Contains(r.Id)).ExecuteDeleteAsync();
                await db.StockMoves.Where(m => m.ItemId == itemId).ExecuteDeleteAsync(); await db.InventoryDocs.Where(d => docIds.Contains(d.Id)).ExecuteDeleteAsync(); await db.Items.Where(i => i.Id == itemId).ExecuteDeleteAsync(); return 0;
            });
        }
    }
}
