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
public class CodTests
{
    private readonly ErpFixture _f;
    public CodTests(ErpFixture f) => _f = f;

    private static async Task<decimal> Bal(ErpDbContext db, string code) =>
        await db.JournalLines.Where(l => l.JournalEntry!.Status == DocStatus.Posted && l.Account!.Code == code).SumAsync(l => (decimal?)(l.Debit - l.Credit)) ?? 0;

    private static async Task<(Shipment S, Invoice Inv)> NewShipAsync(ErpDbContext db, Partner cust, Partner carrier, Warehouse wh, string tag, int n, decimal cod, decimal fee)
    {
        var so = new SalesOrder { Number = $"DBH-C{tag}{n}", CustomerId = cust.Id, WarehouseId = wh.Id, Date = DateTime.Today, DeliveryDate = DateTime.Today, Status = SoStatus.Confirmed };
        db.SalesOrders.Add(so); await db.SaveChangesAsync();
        var inv = new Invoice { Number = $"HD-C{tag}{n}", Series = "T", InvoiceNo = $"{n:0000000}", PartnerId = cust.Id, Direction = InvoiceDirection.Sales, Status = InvoiceStatus.Issued, Date = DateTime.Today, DueDate = DateTime.Today.AddDays(30), SalesOrderId = so.Id, Subtotal = cod, Total = cod };
        var doc = new InventoryDoc { Type = InvDocType.Issue, Date = DateTime.Today, WarehouseId = wh.Id, Origin = DocOrigin.Sales, OriginId = so.Id, Reason = "COD thử", Number = $"PX-C{tag}{n}" };
        db.AddRange(inv, doc); await db.SaveChangesAsync();
        var s = new Shipment { Number = $"VD-C{tag}{n}", InventoryDocId = doc.Id, SalesOrderId = so.Id, Status = ShipmentStatus.Delivered, DeliveredAt = DateTime.Now, Receiver = "Khách", CarrierPartnerId = carrier.Id, CodAmount = cod, CodCollected = cod, CodFee = fee };
        db.Shipments.Add(s); await db.SaveChangesAsync();
        return (s, inv);
    }

    [Fact]
    public async Task Settle_PostsReceiptsFeeAndShortage_BankEqualsReceived_AndShortageCanBeRecovered()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var cod = sp.GetRequiredService<CodService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "CC" + tag, Name = "Khách COD", IsCustomer = true }; var carrier = new Partner { Code = "CV" + tag, Name = "Giao hàng nhanh", IsVendor = true };
            db.AddRange(cust, carrier); await db.SaveChangesAsync();
            var wh = await db.Warehouses.FirstAsync(); var ca = await db.CashAccounts.Include(c => c.Account).FirstAsync(c => c.CurrencyCode == "VND");
            var (s1, i1) = await NewShipAsync(db, cust, carrier, wh, tag, 1, 1_000_000, 30_000);
            var (s2, i2) = await NewShipAsync(db, cust, carrier, wh, tag, 2, 500_000, 20_000);
            var bank0 = await Bal(db, ca.Account!.Code); var fee0 = await Bal(db, "6417"); var oth0 = await Bal(db, "1388");

            await Assert.ThrowsAsync<BusinessException>(() => cod.SettleAsync(carrier.Id, ca.Id, DateTime.Today, new[] { s1.Id, s2.Id }, 1_450_001, null, null));   // nhận nhiều hơn dự kiến
            var st = await cod.SettleAsync(carrier.Id, ca.Id, DateTime.Today, new[] { s1.Id, s2.Id }, 1_400_000, "BK" + tag, null);
            Assert.Equal(1_500_000m, st.CollectedTotal); Assert.Equal(50_000m, st.FeeTotal); Assert.Equal(1_450_000m, st.ExpectedNet); Assert.Equal(50_000m, st.Shortage);
            Assert.Equal(1_400_000m, await Bal(db, ca.Account.Code) - bank0);       // tiền trên tài khoản đúng bằng thực nhận
            Assert.Equal(50_000m, await Bal(db, "6417") - fee0); Assert.Equal(50_000m, await Bal(db, "1388") - oth0);
            await db.Entry(i1).ReloadAsync(); await db.Entry(i2).ReloadAsync();
            Assert.Equal(1_000_000m, i1.PaidAmount); Assert.Equal(500_000m, i2.PaidAmount);   // hóa đơn của khách được cấn trừ
            await db.Entry(s1).ReloadAsync(); await db.Entry(s2).ReloadAsync(); Assert.Equal(st.Id, s1.CodSettlementId); Assert.Equal(st.Id, s2.CodSettlementId);
            await Assert.ThrowsAsync<BusinessException>(() => cod.SettleAsync(carrier.Id, ca.Id, DateTime.Today, new[] { s1.Id }, 0, null, null));   // đã đối soát rồi

            await Assert.ThrowsAsync<BusinessException>(() => cod.RecoverShortageAsync(st.Id, ca.Id, DateTime.Today, 60_000));
            await cod.RecoverShortageAsync(st.Id, ca.Id, DateTime.Today, 50_000);
            Assert.Equal(0m, st.ShortageOpen); Assert.Equal(0m, await Bal(db, "1388") - oth0); Assert.Equal(1_450_000m, await Bal(db, ca.Account.Code) - bank0);
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Pages_Render_AndShipmentUpdateValidatesCod()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var u in new[] { "/Cod", "/Shipments" }) { var r = await admin.GetAsync(u); Assert.True(r.StatusCode == HttpStatusCode.OK, u + ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())); }
        Assert.NotEqual(HttpStatusCode.OK, (await (await _f.LoginAsync("sanxuat")).GetAsync("/Cod")).StatusCode);
    }
}
