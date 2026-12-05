using System.Net;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class TodayTests
{
    private readonly ErpFixture _f;
    public TodayTests(ErpFixture f) => _f = f;

    private static ClaimsPrincipal As(string role) => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role), new Claim(ClaimTypes.NameIdentifier, "1") }, "test"));

    [Fact]
    public void Visibility_FollowsRole()
    {
        Assert.True(TodayService.Sees(As(AppRoles.Warehouse), "low-stock")); Assert.False(TodayService.Sees(As(AppRoles.Warehouse), "draft-inv"));
        Assert.True(TodayService.Sees(As(AppRoles.Accountant), "draft-inv")); Assert.False(TodayService.Sees(As(AppRoles.Sales), "ncr"));
        Assert.True(TodayService.Sees(As(AppRoles.Quality), "ncr")); Assert.False(TodayService.Sees(As(AppRoles.Quality), "no-such-key"));
        Assert.True(TodayService.Rank("danger") < TodayService.Rank("warning") && TodayService.Rank("warning") < TodayService.Rank("info"));
    }

    [Fact]
    public async Task Build_CountsOverdueOrders_PerRole_AndHomeRenders()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<TodayService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "TD" + tag, Name = "Khách hôm nay", IsCustomer = true }; var sup = new Partner { Code = "TS" + tag, Name = "NCC hôm nay", IsVendor = true };
            db.AddRange(cust, sup); await db.SaveChangesAsync();
            var wh = await db.Warehouses.FirstAsync();
            var before = (await svc.BuildAsync(As(AppRoles.Warehouse))).ToDictionary(t => t.Key, t => t.Count);
            db.SalesOrders.Add(new SalesOrder { Number = "DBH-T" + tag, CustomerId = cust.Id, WarehouseId = wh.Id, Date = DateTime.Today.AddDays(-5), DeliveryDate = DateTime.Today.AddDays(-1), Status = SoStatus.Confirmed });
            db.PurchaseOrders.Add(new PurchaseOrder { Number = "DMH-T" + tag, VendorId = sup.Id, WarehouseId = wh.Id, Date = DateTime.Today.AddDays(-9), ExpectedDate = DateTime.Today.AddDays(-2), Status = PoStatus.Approved });
            db.Invoices.Add(new Invoice { Number = "HD-T" + tag, PartnerId = cust.Id, Direction = InvoiceDirection.Sales, Status = InvoiceStatus.Draft });
            await db.SaveChangesAsync();

            var wt = (await svc.BuildAsync(As(AppRoles.Warehouse))).ToDictionary(t => t.Key, t => t.Count);
            Assert.Equal(before.GetValueOrDefault("so-due") + 1, wt.GetValueOrDefault("so-due")); Assert.Equal(before.GetValueOrDefault("po-late") + 1, wt.GetValueOrDefault("po-late"));
            Assert.False(wt.ContainsKey("draft-inv"));   // thủ kho không thấy hóa đơn nháp
            Assert.DoesNotContain(await svc.BuildAsync(As(AppRoles.Warehouse), null, new HashSet<string> { "so", "po" }), t => t.Key is "so-due" or "po-late");   // chức năng bị chặn riêng thì không hiện việc
            var acc = await svc.BuildAsync(As(AppRoles.Accountant));
            Assert.Contains(acc, t => t.Key == "draft-inv" && t.Count >= 1); Assert.DoesNotContain(acc, t => t.Key == "so-due");
            var all = await svc.BuildAsync(As(AppRoles.Admin)); var ranks = all.Select(t => TodayService.Rank(t.Level)).ToList();
            Assert.Equal(ranks.OrderBy(x => x).ToList(), ranks);   // việc nghiêm trọng xếp trước
        }
        finally { await tx.RollbackAsync(); }
        var r = await admin.GetAsync("/"); Assert.True(r.StatusCode == HttpStatusCode.OK, ErpFixture.ErrorText(await r.Content.ReadAsStringAsync()));
    }
}
