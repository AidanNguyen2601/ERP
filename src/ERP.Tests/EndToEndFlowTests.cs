using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.ViewModels;
using Xunit;

namespace ERP.Tests;

/// <summary>
/// Kiểm thử luồng nghiệp vụ đi suốt qua nhiều phân hệ (mua → nhận → hóa đơn → trả tiền; bán → giao → hóa đơn → thu tiền;
/// sản xuất → xuất NVL → nhập thành phẩm) và các bất biến kế toán: sổ cái cân, thẻ kho khớp tồn, giá trị kho khớp tài khoản kho.
/// Mỗi luồng chạy trong giao dịch rồi hoàn tác nên không làm bẩn dữ liệu của các bài kiểm thử khác.
/// </summary>
[Collection("erp")]
public class EndToEndFlowTests
{
    private readonly ErpFixture _f;
    public EndToEndFlowTests(ErpFixture f) => _f = f;

    private async Task Run(Func<IServiceProvider, ErpDbContext, Task> body)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try { await body(scope.ServiceProvider, db); }
        finally { await tx.RollbackAsync(); }
    }

    private static async Task<decimal> Bal(ErpDbContext db, string codePrefix, int? partnerId = null) =>
        await db.JournalLines.Where(l => l.JournalEntry!.Status == DocStatus.Posted && l.Account!.Code.StartsWith(codePrefix) && (partnerId == null || l.PartnerId == partnerId))
            .SumAsync(l => (decimal?)(l.Debit - l.Credit)) ?? 0;

    private static async Task AssertBooksConsistent(ErpDbContext db, string where)
    {
        var d = await db.JournalLines.Where(l => l.JournalEntry!.Status == DocStatus.Posted).SumAsync(l => (decimal?)l.Debit) ?? 0;
        var c = await db.JournalLines.Where(l => l.JournalEntry!.Status == DocStatus.Posted).SumAsync(l => (decimal?)l.Credit) ?? 0;
        Assert.True(d == c, $"{where}: sổ cái không cân, Nợ {d:N0} ≠ Có {c:N0}");
        // thẻ kho khớp tồn từng mặt hàng × kho
        var moves = await db.StockMoves.GroupBy(m => new { m.ItemId, m.WarehouseId }).Select(g => new { g.Key.ItemId, g.Key.WarehouseId, Q = g.Sum(x => x.Quantity) }).ToListAsync();
        var levels = (await db.StockLevels.ToListAsync()).GroupBy(s => (s.ItemId, s.WarehouseId)).ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity));
        var bad = moves.Where(m => levels.GetValueOrDefault((m.ItemId, m.WarehouseId)) != m.Q).Take(3).Select(m => $"hàng {m.ItemId} kho {m.WarehouseId}: thẻ kho {m.Q} ≠ tồn {levels.GetValueOrDefault((m.ItemId, m.WarehouseId))}").ToList();
        Assert.True(!bad.Any(), $"{where}: thẻ kho lệch tồn – {string.Join("; ", bad)}");
    }

    [Fact]
    public async Task SeededBooks_AreConsistent()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) => await AssertBooksConsistent(db, "dữ liệu mẫu"));
    }

    [Fact]
    public async Task PurchaseToPay_Flow_PostsStockPayableAndSettles()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) =>
        {
            var purchase = sp.GetRequiredService<PurchaseService>(); var invoices = sp.GetRequiredService<InvoiceService>(); var cash = sp.GetRequiredService<CashService>();
            var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
            var wh = new Warehouse { Code = "KM" + tag, Name = "Kho thử mua" }; var it = new Item { Code = "VM" + tag, Name = "Vật tư thử mua", Type = ItemType.Material, VatRate = 10 };
            var v = new Partner { Code = "NC" + tag, Name = "NCC thử", IsVendor = true };
            db.AddRange(wh, it, v); await db.SaveChangesAsync();
            var ca = await db.CashAccounts.FirstAsync();
            var stock0 = await Bal(db, "152"); var ap0 = await Bal(db, "331", v.Id);

            var po = new PurchaseOrder { Date = DateTime.Today, VendorId = v.Id, WarehouseId = wh.Id, ExpectedDate = DateTime.Today.AddDays(3), Number = "TEST" + tag };
            po.Lines.Add(new PurchaseOrderLine { ItemId = it.Id, Quantity = 100, UnitPrice = 10_000, VatRate = 10 });
            PurchaseService.Recalc(po); db.PurchaseOrders.Add(po); await db.SaveChangesAsync();
            await purchase.SubmitAsync(po);
            if (po.Status != PoStatus.Approved) await purchase.ApproveAsync(po, true);
            Assert.Equal(PoStatus.Approved, po.Status);

            await purchase.ReceiveAsync(po, DateTime.Today, po.Lines.ToDictionary(l => l.Id, l => l.Quantity));
            Assert.Equal(100m, await db.StockLevels.Where(s => s.ItemId == it.Id && s.WarehouseId == wh.Id).SumAsync(s => s.Quantity));
            Assert.Equal(1_000_000m, await Bal(db, "152") - stock0);
            Assert.Equal(PoStatus.Received, po.Status);

            var inv = await purchase.CreateInvoiceAsync(po, DateTime.Today, "1C26TTT", "T" + tag); await invoices.IssueAsync(inv);
            Assert.Equal(1_100_000m, inv.Total);
            Assert.Equal(-1_100_000m, await Bal(db, "331", v.Id) - ap0);
            Assert.Equal(1_000_000m, await Bal(db, "152") - stock0);   // hóa đơn không ghi kho lần hai (GoodsPosted)

            await cash.CreateAsync(new CashVoucherForm { Type = CashVoucherType.Payment, Purpose = CashPurpose.VendorPayment, Date = DateTime.Today, CashAccountId = ca.Id, Amount = inv.Total, Description = "TT thử", PartnerId = v.Id, InvoiceId = inv.Id });
            Assert.Equal(0m, await Bal(db, "331", v.Id) - ap0);
            await db.Entry(inv).ReloadAsync();
            Assert.Equal(inv.Total, inv.PaidAmount);
            await AssertBooksConsistent(db, "mua → trả tiền");
        });
    }

    [Fact]
    public async Task SalesToCash_Flow_PostsCostRevenueReceivableAndSettles()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) =>
        {
            var sales = sp.GetRequiredService<SalesService>(); var invoices = sp.GetRequiredService<InvoiceService>(); var cash = sp.GetRequiredService<CashService>(); var inv = sp.GetRequiredService<InventoryService>();
            var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
            var wh = new Warehouse { Code = "KB" + tag, Name = "Kho thử bán" }; var it = new Item { Code = "HB" + tag, Name = "Hàng thử bán", Type = ItemType.Merchandise, VatRate = 10, SalePrice = 30_000 };
            var c = new Partner { Code = "KH" + tag, Name = "KH thử", IsCustomer = true, CreditLimit = 1_000_000_000 };
            db.AddRange(wh, it, c); await db.SaveChangesAsync();
            var ca = await db.CashAccounts.FirstAsync();
            var acct = await db.Accounts.FirstAsync(a => a.Code == "4111");
            var d = new InventoryDoc { Type = InvDocType.Receipt, Date = DateTime.Today, WarehouseId = wh.Id, CounterAccountId = acct.Id, Reason = "Tồn thử", Number = await inv.NextNumberAsync(InvDocType.Receipt, DateTime.Today) };
            d.Lines.Add(new InventoryDocLine { ItemId = it.Id, Quantity = 50, UnitCost = 20_000 }); await inv.PostAsync(d);
            var stock0 = await Bal(db, "156"); var ar0 = await Bal(db, "131", c.Id); var cogs0 = await Bal(db, "632");

            var so = new SalesOrder { Date = DateTime.Today, CustomerId = c.Id, WarehouseId = wh.Id, DeliveryDate = DateTime.Today.AddDays(2), Number = "TESTB" + tag };
            so.Lines.Add(new SalesOrderLine { ItemId = it.Id, Quantity = 10, UnitPrice = 30_000, VatRate = 10 });
            SalesService.Recalc(so); db.SalesOrders.Add(so); await db.SaveChangesAsync();
            await sales.ConfirmAsync(so, false);
            await sales.DeliverAsync(so, DateTime.Today, so.Lines.ToDictionary(l => l.Id, l => l.Quantity));
            Assert.Equal(40m, await db.StockLevels.Where(s => s.ItemId == it.Id && s.WarehouseId == wh.Id).SumAsync(s => s.Quantity));
            Assert.Equal(-200_000m, await Bal(db, "156") - stock0);   // xuất 10 × giá vốn 20.000
            Assert.Equal(200_000m, await Bal(db, "632") - cogs0);

            var bill = await sales.CreateInvoiceAsync(so, DateTime.Today); await invoices.IssueAsync(bill);
            Assert.Equal(330_000m, bill.Total);
            Assert.Equal(330_000m, await Bal(db, "131", c.Id) - ar0);
            Assert.Equal(200_000m, await Bal(db, "632") - cogs0);   // không ghi giá vốn lần hai khi lập hóa đơn

            await cash.CreateAsync(new CashVoucherForm { Type = CashVoucherType.Receipt, Purpose = CashPurpose.CustomerReceipt, Date = DateTime.Today, CashAccountId = ca.Id, Amount = bill.Total, Description = "Thu thử", PartnerId = c.Id, InvoiceId = bill.Id });
            Assert.Equal(0m, await Bal(db, "131", c.Id) - ar0);
            await AssertBooksConsistent(db, "bán → thu tiền");
        });
    }

    [Fact]
    public async Task Production_Flow_MovesMaterialToFinishedAndLeavesNoWip()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) =>
        {
            var prod = sp.GetRequiredService<ProductionService>(); var inv = sp.GetRequiredService<InventoryService>();
            var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
            var wm = new Warehouse { Code = "KN" + tag, Name = "Kho NVL thử" }; var wf = new Warehouse { Code = "KT" + tag, Name = "Kho TP thử" };
            var mat = new Item { Code = "NV" + tag, Name = "NVL thử", Type = ItemType.Material }; var fg = new Item { Code = "TP" + tag, Name = "Thành phẩm thử", Type = ItemType.FinishedGood, SalePrice = 100_000 };
            db.AddRange(wm, wf, mat, fg); await db.SaveChangesAsync();
            var acct = await db.Accounts.FirstAsync(a => a.Code == "4111");
            var d = new InventoryDoc { Type = InvDocType.Receipt, Date = DateTime.Today, WarehouseId = wm.Id, CounterAccountId = acct.Id, Reason = "NVL thử", Number = await inv.NextNumberAsync(InvDocType.Receipt, DateTime.Today) };
            d.Lines.Add(new InventoryDocLine { ItemId = mat.Id, Quantity = 100, UnitCost = 5_000 }); await inv.PostAsync(d);
            var bom = new Bom { Code = "B" + tag, FinishedItemId = fg.Id, OutputQuantity = 1 }; bom.Lines.Add(new BomLine { ItemId = mat.Id, Quantity = 2 });
            db.Boms.Add(bom); await db.SaveChangesAsync();
            var raw0 = await Bal(db, "152"); var fin0 = await Bal(db, "155"); var wip0 = await Bal(db, "154");

            var po = await prod.CreateAsync(new ProductionOrder { BomId = bom.Id, Quantity = 10, MaterialWarehouseId = wm.Id, FinishedWarehouseId = wf.Id, StartDate = DateTime.Today, DueDate = DateTime.Today.AddDays(3) });
            await prod.ReleaseAsync(po);
            await prod.IssueMaterialsAsync(po, DateTime.Today);
            Assert.Equal(80m, await db.StockLevels.Where(s => s.ItemId == mat.Id && s.WarehouseId == wm.Id).SumAsync(s => s.Quantity));   // 10 × 2 = 20 NVL
            await prod.CompleteAsync(po, DateTime.Today, 10, 100_000, 50_000);
            Assert.Equal(10m, await db.StockLevels.Where(s => s.ItemId == fg.Id && s.WarehouseId == wf.Id).SumAsync(s => s.Quantity));
            Assert.Equal(-100_000m, await Bal(db, "152") - raw0);       // 20 × 5.000
            Assert.Equal(0m, await Bal(db, "154") - wip0);               // không còn dở dang
            Assert.Equal(250_000m, await Bal(db, "155") - fin0);         // NVL 100.000 + nhân công 100.000 + SXC 50.000
            await AssertBooksConsistent(db, "sản xuất");
        });
    }
}
