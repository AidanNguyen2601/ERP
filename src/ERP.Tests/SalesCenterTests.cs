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
public class SalesCenterTests
{
    private readonly ErpFixture _f;
    public SalesCenterTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public void Menu_HasSalesEntries()
    {
        var keys = Menu.Groups.First(g => g.Key == "sales").Items.Select(i => i.Key).ToHashSet();
        foreach (var k in new[] { "sales-types", "sales-org", "sales-groups", "sales-customers", "so", "sales-deliveries", "price-conditions", "price-sources", "price-formulas", "price-policies", "price-standard", "pricing", "price-discounts", "sales-rpt-ar-item", "sales-rpt-salesperson", "sales-rpt-customer", "sales-rpt-exec" }) Assert.Contains(k, keys);
    }

    [Fact]
    public void FormulaEngine_EvaluatesAndRejectsInvalid()
    {
        var v = new Dictionary<string, decimal> { ["BASE"] = 100_000, ["COST"] = 70_000, ["QTY"] = 10, ["DISC"] = 5, ["MARKUP"] = 20 };
        Assert.Equal(95_000m, PriceFormulaEngine.Evaluate("BASE * (1 - DISC / 100)", v));
        Assert.Equal(84_000m, PriceFormulaEngine.Evaluate("ROUND(COST * (1 + MARKUP / 100), -3)", v));
        Assert.Equal(70_000m, PriceFormulaEngine.Evaluate("MIN(BASE, COST)", v));
        Assert.Equal(100_000m, PriceFormulaEngine.Evaluate("max(base, cost)", v));
        Assert.Equal(-5m, PriceFormulaEngine.Evaluate("-DISC", v));
        Assert.Equal(7m, PriceFormulaEngine.Evaluate("1 + 2 * 3", v));
        Assert.Equal(9m, PriceFormulaEngine.Evaluate("(1 + 2) * 3", v));
        Assert.Equal(1.5m, PriceFormulaEngine.Evaluate("ROUND(1.45, 1)", v));
        foreach (var bad in new[] { "", "BASE +", "BASE * (1", "FOO + 1", "BASE / 0", "SYSTEM(1)", "BASE $ 2" }) Assert.Throws<BusinessException>(() => PriceFormulaEngine.Evaluate(bad, v));
        Assert.Null(PriceFormulaEngine.Validate("BASE * 2")); Assert.NotNull(PriceFormulaEngine.Validate("BASE *"));
    }

    [Fact]
    public async Task AllSalesPages_Render_Export_AndAreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var pages = new[] { "/SalesSetup/Crud?key=types", "/SalesSetup/Crud?key=org", "/SalesSetup/Crud?key=groups", "/SalesSetup/Crud?key=conditions", "/SalesSetup/Crud?key=sources", "/SalesSetup/Crud?key=formulas", "/SalesSetup/Crud?key=policies", "/SalesSetup/StandardPrices", "/SalesSetup/Discounts",
            "/SalesCenter/Deliveries", "/SalesCenter/ReceivableByItem", "/SalesCenter/BySalesperson", "/SalesCenter/ByCustomer", "/SalesCenter/Execution", "/Pricing", "/SalesOrders/Create" };
        foreach (var p in pages) { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        foreach (var p in new[] { "ReceivableByItem", "BySalesperson", "ByCustomer", "Execution" })
        { var r = await admin.GetAsync($"/SalesCenter/{p}?export=true"); Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType); }
        var types = WebUtility.HtmlDecode(await admin.GetStringAsync("/SalesSetup/Crud?key=types")); Assert.Contains("Bán buôn", types);           // dữ liệu mặc định
        Assert.Contains("PR00", WebUtility.HtmlDecode(await admin.GetStringAsync("/SalesSetup/Crud?key=conditions")));
        Assert.Contains("BÁO CÁO DOANH SỐ THEO NGƯỜI BÁN HÀNG", WebUtility.HtmlDecode(await admin.GetStringAsync("/SalesCenter/BySalesperson")));
        foreach (var u in new[] { "muahang", "qc" })
        {
            var c = await _f.LoginAsync(u);
            foreach (var p in new[] { "/SalesSetup/Crud?key=types", "/SalesSetup/StandardPrices", "/SalesCenter/BySalesperson" }) Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync(p)).StatusCode);
        }
    }

    [Fact]
    public async Task Catalogs_Crud_RejectDuplicates_GuardUsage_AndGroupMembers()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        int typeId = 0, orgA = 0, orgB = 0, groupId = 0, soId = 0, custId = 0;
        try
        {
            Task<HttpResponseMessage> Save(string key, int id, params (string, string)[] kv) => _f.PostAsync(admin, $"/SalesSetup/Crud?key={key}", "/SalesSetup/CrudSave", new[] { ("key", key), ("id", id.ToString()) }.Concat(kv).ToArray());
            await Save("types", 0, ("Code", "t" + tag), ("Name", "Loai " + tag), ("DefaultPaymentDays", "15"), ("IsActive", "true"));
            var t = await _f.WithDbAsync(db => db.SalesTypes.AsNoTracking().FirstAsync(x => x.Code == "T" + tag)); typeId = t.Id; Assert.Equal(15, t.DefaultPaymentDays);   // mã tự viết hoa
            await Save("types", 0, ("Code", "T" + tag), ("Name", "Trung ma"));
            Assert.Equal(1, await _f.WithDbAsync(db => db.SalesTypes.CountAsync(x => x.Code == "T" + tag)));
            await Save("types", 0, ("Code", "X" + tag), ("Name", ""));                                // thiếu tên: không lưu
            Assert.False(await _f.WithDbAsync(db => db.SalesTypes.AnyAsync(x => x.Code == "X" + tag)));
            // cơ cấu tổ chức: không cho đơn vị cha là đơn vị con của chính nó
            await Save("org", 0, ("Code", "O1" + tag), ("Name", "Khu vuc " + tag), ("Level", "2")); orgA = await _f.WithDbAsync(db => db.SalesOrgs.Where(o => o.Code == "O1" + tag).Select(o => o.Id).FirstAsync());
            await Save("org", 0, ("Code", "O2" + tag), ("Name", "Chi nhanh " + tag), ("Level", "3"), ("ParentId", orgA.ToString())); orgB = await _f.WithDbAsync(db => db.SalesOrgs.Where(o => o.Code == "O2" + tag).Select(o => o.Id).FirstAsync());
            await Save("org", orgA, ("Code", "O1" + tag), ("Name", "Khu vuc " + tag), ("Level", "2"), ("ParentId", orgB.ToString()), ("IsActive", "true"));
            Assert.Null((await _f.WithDbAsync(db => db.SalesOrgs.AsNoTracking().FirstAsync(o => o.Id == orgA))).ParentId);
            Assert.Equal(orgA, (await _f.WithDbAsync(db => db.SalesOrgs.AsNoTracking().FirstAsync(o => o.Id == orgB))).ParentId);
            // đơn vị còn đơn vị con thì không xóa được
            await _f.PostAsync(admin, "/SalesSetup/Crud?key=org", "/SalesSetup/CrudDelete", ("key", "org"), ("id", orgA.ToString()));
            Assert.True(await _f.WithDbAsync(db => db.SalesOrgs.AnyAsync(o => o.Id == orgA)));
            // nhóm bán hàng + thành viên
            await Save("groups", 0, ("Code", "G" + tag), ("Name", "Nhom " + tag), ("SalesOrgId", orgB.ToString()), ("IsActive", "true")); groupId = await _f.WithDbAsync(db => db.SalesGroups.Where(g => g.Code == "G" + tag).Select(g => g.Id).FirstAsync());
            var adminId = await _f.WithDbAsync(db => db.Users.Where(u => u.Username == "admin").Select(u => u.Id).FirstAsync());
            await _f.PostAsync(admin, $"/SalesSetup/GroupMembers/{groupId}", $"/SalesSetup/SaveMembers/{groupId}", ("userId", adminId.ToString()));
            Assert.Equal(1, await _f.WithDbAsync(db => db.SalesGroupMembers.CountAsync(m => m.SalesGroupId == groupId && m.UserId == adminId)));
            // loại bán hàng đã dùng trên đơn bán: không xóa được
            (soId, custId) = await _f.WithDbAsync(async db =>
            {
                var c = new Partner { Code = "KB" + tag, Name = "KH " + tag, IsCustomer = true }; db.Partners.Add(c); await db.SaveChangesAsync();
                var so = new SalesOrder { Number = "SO-" + tag, CustomerId = c.Id, WarehouseId = (await db.Warehouses.FirstAsync()).Id, SalesTypeId = typeId, SalesGroupId = groupId, Status = SoStatus.Draft }; db.SalesOrders.Add(so); await db.SaveChangesAsync(); return (so.Id, c.Id);
            });
            await _f.PostAsync(admin, "/SalesSetup/Crud?key=types", "/SalesSetup/CrudDelete", ("key", "types"), ("id", typeId.ToString()));
            Assert.True(await _f.WithDbAsync(db => db.SalesTypes.AnyAsync(x => x.Id == typeId)));
            await _f.PostAsync(admin, "/SalesSetup/Crud?key=groups", "/SalesSetup/CrudDelete", ("key", "groups"), ("id", groupId.ToString()));
            Assert.True(await _f.WithDbAsync(db => db.SalesGroups.AnyAsync(x => x.Id == groupId)));
            // công thức sai không lưu; công thức đúng lưu được
            await Save("formulas", 0, ("Code", "F" + tag), ("Name", "Sai"), ("Expression", "BASE *"));
            Assert.False(await _f.WithDbAsync(db => db.PriceFormulas.AnyAsync(x => x.Code == "F" + tag)));
            await Save("formulas", 0, ("Code", "F" + tag), ("Name", "Dung"), ("Expression", "BASE * 2"), ("IsActive", "true"));
            Assert.True(await _f.WithDbAsync(db => db.PriceFormulas.AnyAsync(x => x.Code == "F" + tag)));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.SalesOrders.Where(o => o.Id == soId).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == custId).ExecuteDeleteAsync();
                await db.SalesGroupMembers.Where(m => m.SalesGroupId == groupId).ExecuteDeleteAsync(); await db.SalesGroups.Where(g => g.Code == "G" + tag).ExecuteDeleteAsync();
                await db.SalesOrgs.Where(o => o.Code == "O2" + tag).ExecuteDeleteAsync(); await db.SalesOrgs.Where(o => o.Code == "O1" + tag).ExecuteDeleteAsync();
                await db.SalesTypes.Where(x => x.Code == "T" + tag).ExecuteDeleteAsync(); await db.PriceFormulas.Where(x => x.Code == "F" + tag).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task PricePolicy_UsesSourceFormulaAndDiscount_AndStandardPriceChangesAreLogged()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper(); var grp = "NH" + tag;
        int itemId = 0, custId = 0;
        try
        {
            (itemId, custId) = await _f.WithDbAsync(async db =>
            {
                var it = new Item { Code = "GP" + tag, Name = "Hang gia " + tag, Unit = "Cai", Type = ItemType.Merchandise, SalePrice = 100_000, AvgCost = 70_000 }; var c = new Partner { Code = "KG" + tag, Name = "KH gia " + tag, IsCustomer = true, PartnerGroup = grp };
                db.Items.Add(it); db.Partners.Add(c); await db.SaveChangesAsync();
                var pr = await db.PriceConditionTypes.FirstAsync(x => x.Code == "PR00"); var ck = await db.PriceConditionTypes.FirstAsync(x => x.Code == "K007");
                var src = await db.PriceDataSources.FirstAsync(x => x.Code == "COST"); var plus = await db.PriceFormulas.FirstAsync(x => x.Code == "COSTPLUS"); var pct = await db.PriceFormulas.FirstAsync(x => x.Code == "PCT");
                db.PricePolicies.Add(new PricePolicy { Code = "PP" + tag, Name = "Gia von cong 20", ConditionTypeId = pr.Id, DataSourceId = src.Id, FormulaId = plus.Id, Value = 20, PartnerGroup = grp, ValidFrom = DateTime.Today.AddDays(-1), Priority = 5 });
                db.PricePolicies.Add(new PricePolicy { Code = "PD" + tag, Name = "CK nhom " + tag, ConditionTypeId = ck.Id, FormulaId = pct.Id, Value = 5, PartnerGroup = grp, ValidFrom = DateTime.Today.AddDays(-1) });
                await db.SaveChangesAsync(); return (it.Id, c.Id);
            });
            var res = await Scoped(async (sp, db) => await sp.GetRequiredService<PricingService>().GetAsync(itemId, custId, 10, DateTime.Today));
            Assert.Equal(84_000m, res.Price); Assert.True(res.DiscountPct >= 5m); Assert.Contains("Chính sách giá", res.Source); Assert.Contains("CK", res.Source);
            // khách hàng nhóm khác: giá chuẩn, không chiết khấu
            var other = await _f.WithDbAsync(async db => { var c = new Partner { Code = "KO" + tag, Name = "KH khac " + tag, IsCustomer = true, PartnerGroup = "KHAC" }; db.Partners.Add(c); await db.SaveChangesAsync(); return c.Id; });
            try
            {
                var std = await Scoped(async (sp, db) => await sp.GetRequiredService<PricingService>().GetAsync(itemId, other, 10, DateTime.Today)); Assert.Equal(100_000m, std.Price); Assert.Equal(std.DiscountPct + 5m, res.DiscountPct);   // chiết khấu theo chính sách cộng thêm 5% (khuyến mại có sẵn trong dữ liệu mẫu áp dụng cho mọi nhóm)
                // chính sách hết hạn không áp dụng
                await _f.WithDbAsync(async db => { await db.PricePolicies.Where(p => p.Code == "PP" + tag).ExecuteUpdateAsync(s => s.SetProperty(p => p.ValidTo, DateTime.Today.AddDays(-1))); return 0; });
                Assert.Equal(100_000m, (await Scoped(async (sp, db) => await sp.GetRequiredService<PricingService>().GetAsync(itemId, custId, 10, DateTime.Today))).Price);
            }
            finally { await _f.WithDbAsync(async db => { await db.Partners.Where(p => p.Id == other).ExecuteDeleteAsync(); return 0; }); }

            // bảng giá chuẩn: đổi giá được ghi lịch sử, không đổi thì báo
            await _f.PostAsync(admin, $"/SalesSetup/StandardPrices?q=GP{tag}", "/SalesSetup/SavePrices", ("itemId", itemId.ToString()), ("price", "120000"), ("reason", "tang gia " + tag));
            Assert.Equal(120_000m, (await _f.WithDbAsync(db => db.Items.AsNoTracking().FirstAsync(i => i.Id == itemId))).SalePrice);
            var log = await _f.WithDbAsync(db => db.PriceChangeLogs.AsNoTracking().FirstAsync(l => l.ItemId == itemId)); Assert.Equal(100_000m, log.OldPrice); Assert.Equal(120_000m, log.NewPrice);
            Assert.Contains("tang gia " + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesSetup/StandardPrices?q=GP{tag}")));
            await _f.PostAsync(admin, $"/SalesSetup/StandardPrices?q=GP{tag}", "/SalesSetup/SavePrices", ("itemId", itemId.ToString()), ("price", "120000"));
            Assert.Equal(1, await _f.WithDbAsync(db => db.PriceChangeLogs.CountAsync(l => l.ItemId == itemId)));
            // chiết khấu
            await _f.PostAsync(admin, "/SalesSetup/Discounts", "/SalesSetup/DiscountSave", ("Id", "0"), ("Name", "CK thang " + tag), ("MinQty", "10"), ("DiscountPct", "7"), ("ValidFrom", DateTime.Today.ToString("yyyy-MM-dd")), ("IsActive", "true"));
            Assert.Contains("CK thang " + tag, WebUtility.HtmlDecode(await admin.GetStringAsync("/SalesSetup/Discounts")));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.Promotions.Where(p => p.Name == "CK thang " + tag).ExecuteDeleteAsync(); await db.PriceChangeLogs.Where(l => l.ItemId == itemId).ExecuteDeleteAsync();
                await db.PricePolicies.Where(p => p.Code == "PP" + tag || p.Code == "PD" + tag).ExecuteDeleteAsync(); await db.Items.Where(i => i.Id == itemId).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == custId).ExecuteDeleteAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task SalesReports_ReflectOrdersInvoicesTargetsAndReceivables()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..6].ToUpper(); var today = DateTime.Today;
        int itemId = 0, custId = 0, soId = 0, invId = 0, typeId = 0, groupId = 0, userId = 0; var userName = "";
        try
        {
            (itemId, custId, soId, invId, typeId, groupId, userId, userName) = await _f.WithDbAsync(async db =>
            {
                var u = await db.Users.FirstAsync(x => x.Username == "admin");
                var ty = new SalesType { Code = "RT" + tag, Name = "Loai bao cao " + tag }; var gr = new SalesGroup { Code = "RG" + tag, Name = "Nhom bao cao " + tag }; db.SalesTypes.Add(ty); db.SalesGroups.Add(gr);
                var it = new Item { Code = "RP" + tag, Name = "Hang bao cao " + tag, Unit = "Cai", Type = ItemType.Merchandise, SalePrice = 1_000_000 }; var c = new Partner { Code = "KR" + tag, Name = "KH bao cao " + tag, IsCustomer = true, PartnerGroup = "VIP" }; db.Items.Add(it); db.Partners.Add(c); await db.SaveChangesAsync();
                var so = new SalesOrder { Number = "SO-R" + tag, CustomerId = c.Id, WarehouseId = (await db.Warehouses.FirstAsync()).Id, Date = today, DeliveryDate = today.AddDays(-2), Status = SoStatus.PartiallyDelivered, SalespersonId = u.Id, SalesTypeId = ty.Id, SalesGroupId = gr.Id, Subtotal = 10_000_000, VatAmount = 1_000_000, Total = 11_000_000 };
                so.Lines.Add(new SalesOrderLine { ItemId = it.Id, Quantity = 10, UnitPrice = 1_000_000, VatRate = 10, DeliveredQty = 6, InvoicedQty = 6 }); db.SalesOrders.Add(so); await db.SaveChangesAsync();
                var inv = new Invoice { Direction = InvoiceDirection.Sales, Number = "HD-R" + tag, Series = "1C26T" + tag[..2], InvoiceNo = "6" + tag[2..].PadLeft(6, '0'), Date = today, DueDate = today.AddDays(-5), PartnerId = c.Id, SalesOrderId = so.Id, Status = InvoiceStatus.Issued, Subtotal = 6_000_000, VatAmount = 600_000, Total = 6_600_000, PaidAmount = 1_100_000 };
                inv.Lines.Add(new InvoiceLine { ItemId = it.Id, Description = "Hang", Quantity = 6, UnitPrice = 1_000_000, VatRate = 10, Amount = 6_000_000, VatAmount = 600_000 }); db.Invoices.Add(inv);
                db.SalesTargets.Add(new SalesTarget { UserId = u.Id, Year = today.Year, Month = today.Month, Amount = 20_000_000 });
                await db.SaveChangesAsync(); return (it.Id, c.Id, so.Id, inv.Id, ty.Id, gr.Id, u.Id, u.FullName);
            });
            // công nợ theo mặt hàng: còn phải thu 5.500.000 (6.600.000 − 1.100.000), quá hạn
            var ar = WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesCenter/ReceivableByItem?customerId={custId}"));
            Assert.Contains("RP" + tag, ar); Assert.Contains("5.500.000", ar); Assert.Contains("KH bao cao " + tag, ar);
            // doanh số theo người bán hàng, lọc theo loại / nhóm: doanh thu 6.000.000, chỉ tiêu và % đạt
            var sp = WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesCenter/BySalesperson?customerId={custId}&type={typeId}&groupBy={groupId}"));
            Assert.Contains(userName, sp); Assert.Contains("6.000.000", sp); Assert.Contains("10.000.000", sp); Assert.Contains("20.000.000", sp); Assert.Contains("Nhóm bán hàng", sp);
            var spOther = WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesCenter/BySalesperson?customerId={custId}&type={typeId + 99999}"));
            Assert.DoesNotContain("6.000.000", spOther);
            // doanh số theo khách hàng: đã thu 1.100.000, còn 5.500.000
            var bc = WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesCenter/ByCustomer?customerId={custId}"));
            Assert.Contains("KH bao cao " + tag, bc); Assert.Contains("6.000.000", bc); Assert.Contains("1.100.000", bc); Assert.Contains("5.500.000", bc);
            // thực hiện đơn: đã giao 60%, trễ hạn
            var ex = WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesCenter/Execution?customerId={custId}&from={today.AddDays(-1):yyyy-MM-dd}&to={today:yyyy-MM-dd}"));
            Assert.Contains("SO-R" + tag, ex); Assert.Contains("60", ex);
            // lệnh giao hàng: đơn còn hàng phải giao hiện ở danh sách chờ
            Assert.Contains("SO-R" + tag, WebUtility.HtmlDecode(await admin.GetStringAsync($"/SalesCenter/Deliveries?customerId={custId}")));
            // đơn bán lưu loại / nhóm bán hàng khi lập từ form
            Assert.Contains("Loại bán hàng", WebUtility.HtmlDecode(await admin.GetStringAsync("/SalesOrders/Create")));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.SalesTargets.Where(t => t.UserId == userId && t.Amount == 20_000_000 && t.Year == today.Year && t.Month == today.Month).ExecuteDeleteAsync();
                await db.InvoiceLines.Where(l => l.InvoiceId == invId).ExecuteDeleteAsync(); await db.Invoices.Where(i => i.Id == invId).ExecuteDeleteAsync();
                await db.SalesOrderLines.Where(l => l.SalesOrderId == soId).ExecuteDeleteAsync(); await db.SalesOrders.Where(o => o.Id == soId).ExecuteDeleteAsync();
                await db.Items.Where(i => i.Id == itemId).ExecuteDeleteAsync(); await db.Partners.Where(p => p.Id == custId).ExecuteDeleteAsync();
                await db.SalesTypes.Where(x => x.Id == typeId).ExecuteDeleteAsync(); await db.SalesGroups.Where(x => x.Id == groupId).ExecuteDeleteAsync(); return 0;
            });
        }
    }
}
