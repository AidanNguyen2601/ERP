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
public class ComplaintTests
{
    private readonly ErpFixture _f;
    public ComplaintTests(ErpFixture f) => _f = f;

    private async Task Run(Func<IServiceProvider, ErpDbContext, Task> body)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try { await body(scope.ServiceProvider, db); } finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Resolve_RequiresCauseAction_AndCreditNoteOfSameCustomer()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<ComplaintService>(); var tag = Guid.NewGuid().ToString("N")[..6];
            var c1 = new Partner { Code = "KC" + tag, Name = "Khách A", IsCustomer = true }; var c2 = new Partner { Code = "KD" + tag, Name = "Khách B", IsCustomer = true };
            db.AddRange(c1, c2); await db.SaveChangesAsync();
            var c = new QualityComplaint { Number = await svc.NextNumberAsync(DateTime.Today), CustomerId = c1.Id, Description = "Thùng sai kích thước", DeliveredQty = 1000, DefectQty = 50, DefectType = DefectType.Dimension };
            db.QualityComplaints.Add(c); await db.SaveChangesAsync();
            Assert.Equal(5m, c.DefectRatePct);
            await Assert.ThrowsAsync<BusinessException>(() => svc.ValidateResolvedAsync(c));            // chưa có nguyên nhân
            c.Cause = ComplaintCause.Machine; c.RootCause = "Lệch dao bế";
            await Assert.ThrowsAsync<BusinessException>(() => svc.ValidateResolvedAsync(c));            // chưa có khắc phục
            c.CorrectiveAction = "Chỉnh lại dao, kiểm tra mẫu đầu"; 
            await Assert.ThrowsAsync<BusinessException>(() => svc.ValidateResolvedAsync(c));            // chưa chọn cách xử lý
            c.Resolution = ComplaintResolution.Replace; await svc.ValidateResolvedAsync(c);             // giao bù: không cần chứng từ
            c.Resolution = ComplaintResolution.Credit;
            await Assert.ThrowsAsync<BusinessException>(() => svc.ValidateResolvedAsync(c));            // thiếu chứng từ
            var inv = new Invoice { Number = "HD" + tag, Series = "T", PartnerId = c2.Id, Direction = InvoiceDirection.Sales, Status = InvoiceStatus.Issued, Date = DateTime.Today };
            db.Invoices.Add(inv); await db.SaveChangesAsync();
            var note = new SalesCreditNote { Number = "DC" + tag, CustomerId = c2.Id, InvoiceId = inv.Id, Reason = "x", Status = DocStatus.Posted };
            db.SalesCreditNotes.Add(note); await db.SaveChangesAsync();
            c.CreditNoteId = note.Id;
            await Assert.ThrowsAsync<BusinessException>(() => svc.ValidateResolvedAsync(c));            // chứng từ của khách khác
            note.CustomerId = c1.Id; await db.SaveChangesAsync(); await svc.ValidateResolvedAsync(c);
        });
    }

    [Fact]
    public async Task Trace_LinksProductionOrder_AndMaterialLots_AndLotHitsGroupRepeats()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        await Run(async (sp, db) =>
        {
            var svc = sp.GetRequiredService<ComplaintService>(); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
            var cust = new Partner { Code = "KT" + tag, Name = "Khách truy vết", IsCustomer = true };
            var fg = new Item { Code = "TF" + tag, Name = "Thùng truy vết", Type = ItemType.FinishedGood }; var rm = new Item { Code = "TR" + tag, Name = "Giấy truy vết", Type = ItemType.Material };
            db.AddRange(cust, fg, rm); await db.SaveChangesAsync();
            var bom = new Bom { Code = "B" + tag, FinishedItemId = fg.Id, OutputQuantity = 1 }; db.Boms.Add(bom); await db.SaveChangesAsync();
            var wh = await db.Warehouses.FirstAsync();
            var po = new ProductionOrder { Number = "LSX-T" + tag, ItemId = fg.Id, BomId = bom.Id, MaterialWarehouseId = wh.Id, FinishedWarehouseId = wh.Id, Quantity = 100, Status = ProductionStatus.Completed };
            db.ProductionOrders.Add(po); await db.SaveChangesAsync();
            var lot = "LOT" + tag;
            db.LotLinks.Add(new LotLink { ProductionOrderId = po.Id, FgLotNo = lot, FgItemId = fg.Id, ItemId = rm.Id, RmLotNo = "RM" + tag, Qty = 50, Source = "Test" });
            db.StockLotMoves.Add(new StockLotMove { Date = DateTime.Today, ItemId = fg.Id, WarehouseId = (await db.Warehouses.FirstAsync()).Id, LotNo = lot, Quantity = 100, OriginRef = po.Number, DocNumber = "PN" + tag, DocType = "Receipt" });
            await db.SaveChangesAsync();

            var a = new QualityComplaint { Number = "KN-A" + tag, CustomerId = cust.Id, ItemId = fg.Id, LotNo = lot, Description = "Lỗi", DefectQty = 10, DeliveredQty = 100, LossAmount = 100_000 };
            var b = new QualityComplaint { Number = "KN-B" + tag, CustomerId = cust.Id, ItemId = fg.Id, LotNo = lot, Description = "Lỗi", DefectQty = 5, DeliveredQty = 100, LossAmount = 50_000 };
            db.QualityComplaints.AddRange(a, b); await db.SaveChangesAsync();
            Assert.True(await svc.TraceAsync(a)); Assert.True(await svc.TraceAsync(b)); await db.SaveChangesAsync();
            Assert.Equal(po.Id, a.ProductionOrderId);
            Assert.Equal("RM" + tag, (await db.QualityComplaintLots.SingleAsync(l => l.ComplaintId == a.Id)).LotNo);
            var hit = (await svc.LotHitsAsync(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1), 2)).Single(h => h.LotNo == "RM" + tag);
            Assert.Equal(2, hit.Complaints); Assert.Equal(15m, hit.DefectQty); Assert.Equal(150_000m, hit.LossAmount);

            var none = new QualityComplaint { Number = "KN-C" + tag, CustomerId = cust.Id, LotNo = "KHONGCO" + tag, Description = "x" };
            db.QualityComplaints.Add(none); await db.SaveChangesAsync();
            Assert.False(await svc.TraceAsync(none));
        });
    }

    [Fact]
    public async Task Pages_Render_SaveTraces_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var u in new[] { "/Complaints", "/Complaints/Edit", "/MfgWorkflow/Complaints", "/MfgWorkflow/ComplaintLots", "/MfgWorkflow/Complaints?export=true" })
        { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
        var cust = await _f.WithDbAsync(db => db.Partners.FirstAsync(p => p.IsCustomer));
        var desc = "Khiếu nại thử " + Guid.NewGuid().ToString("N")[..5];
        var save = await _f.PostAsync(admin, "/Complaints/Edit", "/Complaints/Save", ("Id", "0"), ("Date", DateTime.Today.ToString("yyyy-MM-dd")), ("CustomerId", cust.Id.ToString()), ("LotNo", "KHONGCO-LOT"), ("DeliveredQty", "100"), ("DefectQty", "3"), ("DefectType", "2"), ("Description", desc));
        Assert.True(save.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK, ErpFixture.ErrorText(await save.Content.ReadAsStringAsync()));
        var c = await _f.WithDbAsync(db => db.QualityComplaints.FirstOrDefaultAsync(x => x.Description == desc));
        Assert.NotNull(c); Assert.StartsWith("KN", c!.Number);
        var d = await admin.GetAsync("/Complaints/Details/" + c.Id); Assert.True(d.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await d.Content.ReadAsStringAsync()));
        Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync("thukho")).GetAsync("/Complaints")).StatusCode);
        await _f.WithDbAsync(async db => { db.QualityComplaints.Remove((await db.QualityComplaints.FindAsync(c.Id))!); await db.SaveChangesAsync(); return 0; });
    }
}
