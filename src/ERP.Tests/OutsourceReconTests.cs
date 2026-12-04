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
public class OutsourceReconTests
{
    private readonly ErpFixture _f;
    public OutsourceReconTests(ErpFixture f) => _f = f;

    private async Task Run(Func<IServiceProvider, ErpDbContext, Task> body)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try { await body(scope.ServiceProvider, db); } finally { await tx.RollbackAsync(); }
    }

    private static async Task<decimal> Bal(ErpDbContext db, string prefix) =>
        await db.JournalLines.Where(l => l.JournalEntry!.Status == DocStatus.Posted && l.Account!.Code.StartsWith(prefix)).SumAsync(l => (decimal?)(l.Debit - l.Credit)) ?? 0;

    /// <summary>Dựng phiếu gia công: 1 thành phẩm cần 2 NVL (hao hụt định mức 10%), tồn NVL 1.000 giá 5.000</summary>
    private static async Task<(OutsourceOrder O, Item Mat, Warehouse Wm, Warehouse Wf)> BuildAsync(IServiceProvider sp, ErpDbContext db, decimal qty = 100)
    {
        var inv = sp.GetRequiredService<InventoryService>(); var os = sp.GetRequiredService<OutsourceService>();
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var wm = new Warehouse { Code = "GN" + tag, Name = "Kho NVL gia công" }; var wf = new Warehouse { Code = "GT" + tag, Name = "Kho nhận gia công" };
        var mat = new Item { Code = "GM" + tag, Name = "Giấy tấm", Type = ItemType.Material }; var fg = new Item { Code = "GF" + tag, Name = "Tấm đã in", Type = ItemType.SemiFinished };
        var vendor = new Partner { Code = "GV" + tag, Name = "Xưởng in thử", IsVendor = true };
        db.AddRange(wm, wf, mat, fg, vendor); await db.SaveChangesAsync();
        var acct = await db.Accounts.FirstAsync(a => a.Code == "4111");
        var d = new InventoryDoc { Type = InvDocType.Receipt, Date = DateTime.Today, WarehouseId = wm.Id, CounterAccountId = acct.Id, Reason = "NVL thử", Number = await inv.NextNumberAsync(InvDocType.Receipt, DateTime.Today) };
        d.Lines.Add(new InventoryDocLine { ItemId = mat.Id, Quantity = 1000, UnitCost = 5000 }); await inv.PostAsync(d);
        var bom = new Bom { Code = "B" + tag, FinishedItemId = fg.Id, OutputQuantity = 1 }; bom.Lines.Add(new BomLine { ItemId = mat.Id, Quantity = 2, ScrapPct = 10 });
        db.Boms.Add(bom); await db.SaveChangesAsync();
        var o = await os.CreateAsync(new OutsourceOrder { VendorId = vendor.Id, BomId = bom.Id, Quantity = qty, FeePerUnit = 0, MaterialWarehouseId = wm.Id, ReceiveWarehouseId = wf.Id, Stage = OutsourceStage.Print, AllowedWastePct = 3 });
        o = await db.OutsourceOrders.Include(x => x.Bom).ThenInclude(b => b!.Lines).Include(x => x.Materials).Include(x => x.Receipts).Include(x => x.Item).FirstAsync(x => x.Id == o.Id);
        return (o, mat, wm, wf);
    }

    [Fact]
    public async Task Reconcile_FlagsLossAboveAllowance_AndValuesTheExcess()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) =>
        {
            var os = sp.GetRequiredService<OutsourceService>();
            var (o, mat, wm, wf) = await BuildAsync(sp, db);
            Assert.Equal(220m, o.Materials.Single().Quantity);   // 2 × 100 × 1,10
            var wip0 = await Bal(db, "154");
            await os.SendAsync(o, DateTime.Today);
            await os.ReceiveAsync(o, DateTime.Today, 100, null, null);
            Assert.Equal(OutsourceStatus.Received, o.Status);
            Assert.Equal(0m, await Bal(db, "154") - wip0);   // chi phí dở dang về 0 sau khi nhận đủ

            var r = OutsourceService.Reconcile(o).Single();
            Assert.Equal(200m, r.NetRequirement);            // 2 × 100 chưa tính hao hụt
            Assert.Equal(20m, r.Loss); Assert.Equal(10m, r.LossPct);
            Assert.Equal(6m, r.AllowedQty);                  // 3% × 200
            Assert.Equal(14m, r.ExcessQty); Assert.Equal(14 * 5000m, r.ExcessValue);
        });
    }

    [Fact]
    public async Task ReturnMaterial_OnlyExcessOverRemainingNeed_AndAdjustsCostAndLoss()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) =>
        {
            var os = sp.GetRequiredService<OutsourceService>();
            var (o, mat, wm, wf) = await BuildAsync(sp, db);
            var wip0 = await Bal(db, "154");
            await os.SendAsync(o, DateTime.Today);
            Assert.Equal(1_100_000m, o.MaterialCost);
            // chưa nhận hàng: toàn bộ NVL còn cần → không trả được
            await Assert.ThrowsAsync<BusinessException>(() => os.ReturnMaterialAsync(o, DateTime.Today, mat.Id, 1));
            await os.ReceiveAsync(o, DateTime.Today, 50, null, null);   // còn phải nhận 50 → cần 110
            await Assert.ThrowsAsync<BusinessException>(() => os.ReturnMaterialAsync(o, DateTime.Today, mat.Id, 111));
            var stock0 = await db.StockLevels.Where(s => s.ItemId == mat.Id && s.WarehouseId == wm.Id).SumAsync(s => s.Quantity);
            await os.ReturnMaterialAsync(o, DateTime.Today, mat.Id, 20);
            Assert.Equal(stock0 + 20, await db.StockLevels.Where(s => s.ItemId == mat.Id && s.WarehouseId == wm.Id).SumAsync(s => s.Quantity));
            Assert.Equal(1_000_000m, o.MaterialCost);   // 1.100.000 − 20 × 5.000

            await os.ReceiveAsync(o, DateTime.Today, 50, null, null);
            Assert.Equal(OutsourceStatus.Received, o.Status);
            Assert.Equal(1_000_000m, o.Receipts.Sum(x => x.MaterialAmount));   // toàn bộ NVL còn lại vào giá thành hàng nhận về
            var r = OutsourceService.Reconcile(o).Single();
            Assert.Equal(0m, r.Loss); Assert.Equal(0m, r.ExcessQty);   // trả lại phần dư → không còn hao vượt mức
            Assert.Equal(0m, await Bal(db, "154") - wip0);   // 154 về 0 cả khi có trả lại NVL dư
        });
    }

    [Fact]
    public async Task ReconPage_RendersAndExports_AndIsRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var r = await admin.GetAsync("/MfgWorkflow/OutsourceRecon"); Assert.True(r.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await r.Content.ReadAsStringAsync()));
        var x = await admin.GetAsync("/MfgWorkflow/OutsourceRecon?export=true"); Assert.Equal(HttpStatusCode.OK, x.StatusCode); Assert.Contains("spreadsheetml", x.Content.Headers.ContentType!.MediaType);
        var ids = await _f.WithDbAsync(db => db.OutsourceOrders.Select(o => o.Id).ToListAsync());
        foreach (var id in ids.Take(10)) { var d = await admin.GetAsync($"/Outsource/Details/{id}"); Assert.True(d.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await d.Content.ReadAsStringAsync())); }
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Outsource/Create")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync("muahang")).GetAsync("/MfgWorkflow/OutsourceRecon")).StatusCode);
    }
}
