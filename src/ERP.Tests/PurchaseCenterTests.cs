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
public class PurchaseCenterTests
{
    private readonly ErpFixture _f;
    public PurchaseCenterTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Menu_HasPurchaseEntries()
    {
        var keys = Menu.Groups.First(g => g.Key == "purchase").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "pur-pricehist", "pur-pricelist", "pr", "po", "pur-receipts", "pur-invoices", "pur-cfg-process", "pur-cfg-gr", "pur-cfg-variance", "pur-rpt-pr", "pur-rpt-journal", "pur-rpt-receipts", "pur-rpt-exec", "pur-rpt-payable", "pur-rpt-ledger", "pur-rpt-byitem", "pur-rpt-stats", "pur-rpt-variance" }) Assert.Contains(k, keys);
    }

    [Fact]
    public async Task AllPurchasePages_Render_Export_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var pages = new[] { "/PurchasePricing", "/PurchasePricing/Edit", "/PurchaseCenter/GoodsReceipts", "/PurchaseCenter/Process", "/PurchaseCenter/AutoReceive", "/PurchaseCenter/PriceVariance", "/PurchaseCenter/PriceHistory", "/PurchaseCenter/Requisitions", "/PurchaseCenter/Journal", "/PurchaseCenter/ReceiptReport",
            "/PurchaseCenter/Execution", "/PurchaseCenter/PayableDetail", "/PurchaseCenter/Ledger", "/PurchaseCenter/ByItemVendor", "/PurchaseCenter/Statistics", "/PurchaseCenter/Variance" };
        foreach (var p in pages) { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        foreach (var p in new[] { "Requisitions", "Journal", "ReceiptReport", "Execution", "PayableDetail", "Ledger", "ByItemVendor", "Statistics", "PriceHistory", "Variance" })
        { var r = await admin.GetAsync($"/PurchaseCenter/{p}?export=true"); Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType); }
        Assert.Contains("NHẬT KÝ MUA HÀNG", WebUtility.HtmlDecode(await admin.GetStringAsync("/PurchaseCenter/Journal")));
        foreach (var u in new[] { "kinhdoanh", "qc" })
        {
            var c = await _f.LoginAsync(u);
            foreach (var p in new[] { "/PurchaseCenter/Journal", "/PurchaseCenter/Process", "/PurchasePricing" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        }
    }

    [Fact]
    public async Task PriceList_FillsPoPrice_AndRequireRequisition_BlocksManualPo()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        int itemId = 0, vendorId = 0, whId = 0;
        try
        {
            (itemId, vendorId, whId) = await _f.WithDbAsync(async db =>
            {
                var it = new Item { Code = "MG" + tag, Name = "Hang mua " + tag, Unit = "Cai", Type = ItemType.Merchandise, VatRate = 10 }; var v = new Partner { Code = "NC" + tag, Name = "NCC " + tag, IsVendor = true }; db.Items.Add(it); db.Partners.Add(v); await db.SaveChangesAsync();
                return (it.Id, v.Id, (await db.Warehouses.OrderBy(w => w.Id).FirstAsync()).Id);
            });
            // lập bảng giá mua: 100 cái trở lên giá thấp hơn
            var save = await _f.PostAsync(admin, "/PurchasePricing/Edit", "/PurchasePricing/Save", ("Id", "0"), ("Code", "BG" + tag), ("Name", "Bang gia " + tag), ("VendorId", vendorId.ToString()), ("ValidFrom", DateTime.Today.AddDays(-5).ToString("yyyy-MM-dd")), ("IsActive", "true"),
                ("itemId", itemId.ToString()), ("minQty", "0"), ("price", "1000"), ("note", ""));
            await _f.WithDbAsync(async db => { var lid = await db.PurchasePriceLists.Where(l => l.Code == "BG" + tag).Select(l => l.Id).FirstAsync(); db.PurchasePriceLines.Add(new PurchasePriceLine { PurchasePriceListId = lid, ItemId = itemId, MinQty = 100, Price = 900 }); await db.SaveChangesAsync(); return 0; });
            Assert.Equal(HttpStatusCode.Redirect, save.StatusCode);
            Assert.Contains("BG" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync("/PurchasePricing")));
            Assert.Equal(1000m, await Scoped(async (sp, db) => await PurchasePricing.BestAsync(db, vendorId, itemId, 10, DateTime.Today)));
            Assert.Equal(900m, await Scoped(async (sp, db) => await PurchasePricing.BestAsync(db, vendorId, itemId, 150, DateTime.Today)));
            Assert.Null(await Scoped(async (sp, db) => await PurchasePricing.BestAsync(db, vendorId, itemId, 10, DateTime.Today.AddDays(-30))));   // trước ngày hiệu lực
            Assert.Null(await Scoped(async (sp, db) => await PurchasePricing.BestAsync(db, vendorId + 99999, itemId, 10, DateTime.Today)));        // bảng giá của nhà cung cấp khác

            // đơn mua để trống đơn giá → lấy theo bảng giá
            Task<HttpResponseMessage> NewPo(string qty) => _f.PostAsync(admin, "/PurchaseOrders/Create", "/PurchaseOrders/Save", ("PartnerId", vendorId.ToString()), ("WarehouseId", whId.ToString()), ("Date", DateTime.Today.ToString("yyyy-MM-dd")), ("DeliveryDate", DateTime.Today.AddDays(7).ToString("yyyy-MM-dd")), ("Note", "PO " + tag),
                ("Lines[0].ItemId", itemId.ToString()), ("Lines[0].Quantity", qty), ("Lines[0].UnitPrice", "0"), ("Lines[0].VatRate", "10"));
            var r = await NewPo("120"); Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            var po = await _f.WithDbAsync(db => db.PurchaseOrders.Include(p => p.Lines).AsNoTracking().FirstAsync(p => p.VendorId == vendorId));
            Assert.Equal(900m, Assert.Single(po.Lines).UnitPrice); Assert.Equal(108_000m, po.Subtotal);
            var hist = WebUtility.HtmlDecode(await admin.GetStringAsync($"/PurchaseCenter/PriceHistory?item=MG{tag}"));
            Assert.Contains(po.Number, hist); Assert.Contains("BG" + tag, hist);

            // bắt buộc lập đơn từ đề nghị mua: không cho lập đơn thủ công
            await _f.PostAsync(admin, "/PurchaseCenter/Process", "/PurchaseCenter/SaveConfig", ("page", "Process"), ("Purchase.RequireRequisition", "true"));
            var before = await _f.WithDbAsync(db => db.PurchaseOrders.CountAsync(p => p.VendorId == vendorId));
            await NewPo("5");
            Assert.Equal(before, await _f.WithDbAsync(db => db.PurchaseOrders.CountAsync(p => p.VendorId == vendorId)));
        }
        finally
        {
            await _f.PostAsync(admin, "/PurchaseCenter/Process", "/PurchaseCenter/SaveConfig", ("page", "Process"));
            await _f.WithDbAsync(async db =>
            {
                var pos = await db.PurchaseOrders.Where(p => p.VendorId == vendorId).Select(p => p.Id).ToListAsync();
                await db.PurchaseOrderLines.Where(l => pos.Contains(l.PurchaseOrderId)).ExecuteDeleteAsync(); await db.PurchaseOrders.Where(p => pos.Contains(p.Id)).ExecuteDeleteAsync();
                var lists = await db.PurchasePriceLists.Where(l => l.Code == "BG" + tag).Select(l => l.Id).ToListAsync();
                await db.PurchasePriceLines.Where(l => lists.Contains(l.PurchasePriceListId)).ExecuteDeleteAsync(); await db.PurchasePriceLists.Where(l => lists.Contains(l.Id)).ExecuteDeleteAsync();
                await db.Items.Where(i => i.Id == itemId).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == vendorId).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task PriceVariance_BlocksOrForcesApproval_AndAutoReceiveCreatesReceiptAndDraftInvoice()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        int itemId = 0, vendorId = 0, whId = 0; var poIds = new List<int>();
        async Task SetCfg(string page, params (string, string)[] kv) => await _f.PostAsync(admin, $"/PurchaseCenter/{page}", "/PurchaseCenter/SaveConfig", new[] { ("page", page) }.Concat(kv).ToArray());
        async Task<int> NewDraftPo(decimal est, decimal price)
        {
            var id = await _f.WithDbAsync(async db =>
            {
                var po = new PurchaseOrder { Number = "DMH-" + tag + Random.Shared.Next(100, 999), VendorId = vendorId, WarehouseId = whId, Date = DateTime.Today, ExpectedDate = DateTime.Today.AddDays(3), Status = PoStatus.Draft };
                po.Lines.Add(new PurchaseOrderLine { ItemId = itemId, Quantity = 10, UnitPrice = price, VatRate = 10, EstimatedPrice = est }); PurchaseService.Recalc(po); db.PurchaseOrders.Add(po); await db.SaveChangesAsync(); return po.Id;
            });
            poIds.Add(id); return id;
        }
        Task<string> Submit(int id) => Scoped(async (sp, db) => await sp.GetRequiredService<PurchaseService>().SubmitAsync(await db.PurchaseOrders.Include(p => p.Lines).ThenInclude(l => l.Item).FirstAsync(p => p.Id == id)));
        try
        {
            (itemId, vendorId, whId) = await _f.WithDbAsync(async db =>
            {
                var it = new Item { Code = "VR" + tag, Name = "Hang chenh gia " + tag, Unit = "Cai", Type = ItemType.Merchandise, VatRate = 10 }; var v = new Partner { Code = "NV" + tag, Name = "NCC chenh " + tag, IsVendor = true }; db.Items.Add(it); db.Partners.Add(v); await db.SaveChangesAsync();
                return (it.Id, v.Id, (await db.Warehouses.OrderBy(w => w.Id).FirstAsync()).Id);
            });
            // chặn: đơn giá 1.500 vượt giá dự kiến 1.000 quá 10% → không gửi duyệt được
            await SetCfg("PriceVariance", ("Purchase.PriceVarianceAction", "block"), ("Purchase.PriceVarianceTolerancePct", "10"), ("Purchase.PriceListAction", "off"), ("Purchase.PriceListTolerancePct", "5"));
            var p1 = await NewDraftPo(1000, 1500);
            var ex = await Assert.ThrowsAsync<BusinessException>(() => Submit(p1)); Assert.Contains("vượt giá dự kiến", ex.Message);
            Assert.Equal(PoStatus.Draft, (await _f.WithDbAsync(db => db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == p1))).Status);
            // trong dung sai (1.080 ≤ 1.100) → qua
            var p2 = await NewDraftPo(1000, 1080); await Submit(p2); Assert.NotEqual(PoStatus.Draft, (await _f.WithDbAsync(db => db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == p2))).Status);
            // phải duyệt: vượt dung sai → chờ duyệt dù đơn nhỏ
            await SetCfg("PriceVariance", ("Purchase.PriceVarianceAction", "approve"), ("Purchase.PriceVarianceTolerancePct", "10"), ("Purchase.PriceListAction", "off"), ("Purchase.PriceListTolerancePct", "5"));
            var p3 = await NewDraftPo(1000, 1500); var msg = await Submit(p3);
            Assert.Equal(PoStatus.PendingApproval, (await _f.WithDbAsync(db => db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == p3))).Status); Assert.Contains("duyệt", msg);
            var rep = WebUtility.HtmlDecode(await admin.GetStringAsync($"/PurchaseCenter/Variance?item=VR{tag}"));
            Assert.Contains("VR" + tag, rep); Assert.Contains("Vượt", rep);
            await SetCfg("PriceVariance", ("Purchase.PriceVarianceAction", "off"), ("Purchase.PriceVarianceTolerancePct", "10"), ("Purchase.PriceListAction", "off"), ("Purchase.PriceListTolerancePct", "5"));

            // luồng nhập kho tự động: duyệt xong tự nhập kho và lập hóa đơn mua nháp
            await SetCfg("AutoReceive", ("Purchase.AutoReceiveOnApprove", "true"), ("Purchase.AutoInvoiceDraft", "true"));
            var p4 = await NewDraftPo(0, 2000); var m4 = await Submit(p4);
            if ((await _f.WithDbAsync(db => db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == p4))).Status == PoStatus.PendingApproval)
                m4 = await Scoped(async (sp, db) => await sp.GetRequiredService<PurchaseService>().ApproveAsync(await db.PurchaseOrders.Include(p => p.Lines).ThenInclude(l => l.Item).FirstAsync(p => p.Id == p4), true));
            Assert.Contains("tự động nhập kho", m4);
            var line = await _f.WithDbAsync(db => db.PurchaseOrderLines.AsNoTracking().FirstAsync(l => l.PurchaseOrderId == p4)); Assert.Equal(10m, line.ReceivedQty); Assert.Equal(10m, line.InvoicedQty);
            var doc = await _f.WithDbAsync(db => db.InventoryDocs.Include(d => d.Lines).AsNoTracking().FirstAsync(d => d.OriginId == p4 && d.Origin == DocOrigin.Purchase));
            Assert.Equal(DocStatus.Posted, doc.Status); Assert.Equal(20_000m, doc.Lines.Sum(l => l.Amount));
            var inv = await _f.WithDbAsync(db => db.Invoices.AsNoTracking().FirstAsync(i => i.PurchaseOrderId == p4)); Assert.Equal(InvoiceStatus.Draft, inv.Status);
            var po4 = await _f.WithDbAsync(db => db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == p4));
            // các báo cáo / danh sách phản ánh đơn đã nhập
            Assert.Contains(doc.Number, WebUtility.HtmlDecode(await admin.GetStringAsync("/PurchaseCenter/GoodsReceipts")));
            Assert.Contains(doc.Number, WebUtility.HtmlDecode(await admin.GetStringAsync($"/PurchaseCenter/ReceiptReport?item=VR{tag}")));
            Assert.Contains(po4.Number, WebUtility.HtmlDecode(await admin.GetStringAsync("/PurchaseCenter/Execution")));
            Assert.Contains("Tháng", WebUtility.HtmlDecode(await admin.GetStringAsync($"/PurchaseCenter/Statistics?year={DateTime.Today.Year}")));
        }
        finally
        {
            await SetCfg("AutoReceive", ("Purchase.AutoReceiveOnApprove", "false"), ("Purchase.AutoInvoiceDraft", "false"));
            await SetCfg("PriceVariance", ("Purchase.PriceVarianceAction", "off"), ("Purchase.PriceVarianceTolerancePct", "10"), ("Purchase.PriceListAction", "off"), ("Purchase.PriceListTolerancePct", "5"));
            await _f.WithDbAsync(async db =>
            {
                var nums = await db.InventoryDocs.Where(d => d.Origin == DocOrigin.Purchase && d.OriginId != null && poIds.Contains(d.OriginId.Value)).Select(d => new { d.Id, d.Number }).ToListAsync(); var docIds = nums.Select(n => n.Id).ToList(); var docNums = nums.Select(n => n.Number).ToList();
                var jes = await db.JournalEntries.Where(j => j.SourceRef != null && docNums.Contains(j.SourceRef)).Select(j => j.Id).ToListAsync();
                await db.JournalLineCounters.Where(c => jes.Contains(c.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalLines.Where(l => jes.Contains(l.JournalEntryId)).ExecuteDeleteAsync(); await db.JournalEntries.Where(j => jes.Contains(j.Id)).ExecuteDeleteAsync();
                var invs = await db.Invoices.Where(i => i.PurchaseOrderId != null && poIds.Contains(i.PurchaseOrderId.Value)).Select(i => i.Id).ToListAsync();
                await db.InvoiceLines.Where(l => invs.Contains(l.InvoiceId)).ExecuteDeleteAsync(); await db.Invoices.Where(i => invs.Contains(i.Id)).ExecuteDeleteAsync();
                await db.StockLotMoves.Where(m => m.ItemId == itemId).ExecuteDeleteAsync(); await db.StockLots.Where(l => l.ItemId == itemId).ExecuteDeleteAsync(); await db.StockMoves.Where(m => m.ItemId == itemId).ExecuteDeleteAsync(); await db.StockBins.Where(s => s.ItemId == itemId).ExecuteDeleteAsync(); await db.StockLevels.Where(s => s.ItemId == itemId).ExecuteDeleteAsync();
                await db.InventoryDocLines.Where(l => docIds.Contains(l.InventoryDocId)).ExecuteDeleteAsync(); await db.InventoryDocs.Where(d => docIds.Contains(d.Id)).ExecuteDeleteAsync();
                var reqs = await db.ApprovalRequests.Where(r => r.DocType == ApprovalDocType.PurchaseOrder && poIds.Contains(r.DocId)).Select(r => r.Id).ToListAsync();
                await db.ApprovalSteps.Where(s => reqs.Contains(s.ApprovalRequestId)).ExecuteDeleteAsync(); await db.ApprovalRequests.Where(r => reqs.Contains(r.Id)).ExecuteDeleteAsync();
                await db.PurchaseOrderLines.Where(l => poIds.Contains(l.PurchaseOrderId)).ExecuteDeleteAsync(); await db.PurchaseOrders.Where(p => poIds.Contains(p.Id)).ExecuteDeleteAsync();
                await db.Items.Where(i => i.Id == itemId).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == vendorId).ExecuteDeleteAsync(); return 0;
            });
        }
    }
}
