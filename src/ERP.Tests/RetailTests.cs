using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

/// <summary>Bán lẻ: bán tại quầy, tích / dùng điểm, trả hàng trong ca, kết ca lập hóa đơn tổng hợp và phiếu thu, điều chuyển cửa hàng</summary>
[Collection("erp")]
public class RetailTests
{
    private readonly ErpFixture _f;
    public RetailTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Pos_Checkout_Points_Refund_CloseShift_Posts()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<RetailService>(); var inv = sp.GetRequiredService<InventoryService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var capital = await db.Accounts.Where(a => a.IsPostable && a.IsActive && (a.Code.StartsWith("4111") || a.Code.StartsWith("711"))).OrderBy(a => a.Code).Select(a => a.Id).FirstAsync();
            var wh1 = new Warehouse { Code = "C1" + tag, Name = "Cửa hàng 1 " + tag, IsActive = true };
            var wh2 = new Warehouse { Code = "C2" + tag, Name = "Cửa hàng 2 " + tag, IsActive = true };
            var a = new Item { Code = "RA" + tag, Name = "Nước rửa chén " + tag, Unit = "Chai", Type = ItemType.Merchandise, SalePrice = 30_000, VatRate = 10, AvgCost = 20_000 };
            var b = new Item { Code = "RB" + tag, Name = "Gạo 5kg " + tag, Unit = "Túi", Type = ItemType.Merchandise, SalePrice = 100_000, VatRate = 5, AvgCost = 80_000 };
            db.AddRange(wh1, wh2, a, b); await db.SaveChangesAsync();
            var rc = new InventoryDoc { Type = InvDocType.Receipt, Date = DateTime.Today, WarehouseId = wh1.Id, CounterAccountId = capital, Reason = "Tồn đầu", Number = await inv.NextNumberAsync(InvDocType.Receipt, DateTime.Today) };
            rc.Lines.Add(new InventoryDocLine { ItemId = a.Id, Quantity = 50, UnitCost = 20_000 }); rc.Lines.Add(new InventoryDocLine { ItemId = b.Id, Quantity = 20, UnitCost = 80_000 });
            db.InventoryDocs.Add(rc); await db.SaveChangesAsync(); await inv.PostAsync(rc);

            var s1 = await svc.SaveStoreAsync(new RetailStore { Code = "S1" + tag, Name = "Cửa hàng 1", WarehouseId = wh1.Id, SpendPerPoint = 10_000, PointValue = 1_000 });
            var s2 = await svc.SaveStoreAsync(new RetailStore { Code = "S2" + tag, Name = "Cửa hàng 2", WarehouseId = wh2.Id });
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveStoreAsync(new RetailStore { Code = "S3" + tag, Name = "Trùng kho", WarehouseId = wh1.Id }));
            var phone = "09" + Random.Shared.Next(10_000_000, 99_999_999);
            var mem = await svc.SaveMemberAsync(new LoyaltyMember { Phone = phone, Name = "Chị Lan" });
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveMemberAsync(new LoyaltyMember { Phone = phone, Name = "Trùng" }));

            var shift = await svc.OpenShiftAsync(s1.Id, 500_000);
            await Assert.ThrowsAsync<BusinessException>(() => svc.OpenShiftAsync(s1.Id, 0));   // một ca mở mỗi cửa hàng

            // Hóa đơn 1: 2 chai (10%) + 1 túi gạo (5%) → tiền hàng 160.000, thuế 6.000 + 5.000 = 11.000, tổng 171.000; trả tiền mặt 200.000
            var cart = new[] { new PosLineIn(a.Id, 2), new PosLineIn(b.Id, 1) };
            var q = await svc.QuoteAsync(s1.Id, cart, mem.Id, 0);
            Assert.Equal(160_000m, q.Subtotal); Assert.Equal(11_000m, q.Vat); Assert.Equal(171_000m, q.Total); Assert.Equal(17, q.PointsEarned);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CheckoutAsync(shift.Id, cart, mem.Id, 0, 100_000, 0, 0));   // thiếu tiền
            await Assert.ThrowsAsync<BusinessException>(() => svc.QuoteAsync(s1.Id, cart, mem.Id, 5));                         // chưa có điểm
            var r1 = await svc.CheckoutAsync(shift.Id, cart, mem.Id, 0, 200_000, 0, 0);
            Assert.Equal(29_000m, r1.Change); Assert.StartsWith("BL", r1.Sale.Number);
            Assert.Equal(48m, await db.StockLevels.Where(l => l.ItemId == a.Id && l.WarehouseId == wh1.Id).Select(l => l.Quantity).SingleAsync());
            Assert.Equal(17, (await db.LoyaltyMembers.AsNoTracking().SingleAsync(m => m.Id == mem.Id)).Points);
            Assert.Equal(40_000m, (await db.PosSaleLines.AsNoTracking().SingleAsync(l => l.SaleId == r1.Sale.Id && l.ItemId == a.Id)).Cost);

            // Hóa đơn 2: dùng 10 điểm (giảm 10.000), trả thẻ toàn bộ
            var r2 = await svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(b.Id, 1) }, mem.Id, 10, 0, 94_500, 0);
            Assert.Equal(90_000m, r2.Sale.Subtotal); Assert.Equal(4_500m, r2.Sale.VatAmount); Assert.Equal(94_500m, r2.Sale.Total);
            Assert.Equal(17 - 10 + 9, (await db.LoyaltyMembers.AsNoTracking().SingleAsync(m => m.Id == mem.Id)).Points);

            // Hóa đơn 3 rồi trả hàng trong ca: tồn và tiền mặt trên sổ trở lại
            var r3 = await svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(a.Id, 3) }, null, 0, 99_000, 0, 0);
            await Assert.ThrowsAsync<BusinessException>(() => svc.RefundAsync(r3.Sale.Id, null, PosPayMethod.Cash, " "));
            var line3 = r3.Sale.Lines.Single();
            await Assert.ThrowsAsync<BusinessException>(() => svc.RefundAsync(r3.Sale.Id, new Dictionary<int, decimal> { [line3.Id] = 4 }, PosPayMethod.Cash, "quá số đã mua"));
            var part = await svc.RefundAsync(r3.Sale.Id, new Dictionary<int, decimal> { [line3.Id] = 1 }, PosPayMethod.Cash, "Một chai bị rò");
            Assert.Equal(33_000m, part.Total); Assert.Equal(PosSaleStatus.PartlyRefunded, (await db.PosSales.AsNoTracking().SingleAsync(s => s.Id == r3.Sale.Id)).Status);
            var rest = await svc.RefundAsync(r3.Sale.Id, null, PosPayMethod.Cash, "Khách đổi ý");
            Assert.Equal(66_000m, rest.Total);
            await Assert.ThrowsAsync<BusinessException>(() => svc.RefundAsync(r3.Sale.Id, null, PosPayMethod.Cash, "lần 2"));
            Assert.Equal(48m, await db.StockLevels.Where(l => l.ItemId == a.Id && l.WarehouseId == wh1.Id).Select(l => l.Quantity).SingleAsync());
            Assert.Equal(500_000m + 171_000m, (await db.PosShifts.AsNoTracking().SingleAsync(x => x.Id == shift.Id)).ExpectedCash);

            // Kết ca: hóa đơn tổng hợp đã phát hành, thu đủ bằng phiếu thu tiền mặt và ngân hàng
            var closed = await svc.CloseShiftAsync(shift.Id, 670_000, "Thiếu 1.000 tiền lẻ");
            Assert.Equal(-1_000m, closed.Difference);
            var invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == closed.InvoiceId);
            Assert.Equal(InvoiceStatus.Issued, invoice.Status);
            Assert.Equal(171_000m + 94_500m, invoice.Total); Assert.Equal(15_500m, invoice.VatAmount);
            Assert.Equal(invoice.Total, invoice.PaidAmount);
            Assert.Equal(2, await db.PaymentAllocations.CountAsync(p => p.InvoiceId == invoice.Id));
            var dv = await db.CashVouchers.AsNoTracking().Include(v => v.CounterAccount).SingleAsync(v => v.Id == closed.DifferenceVoucherId);
            Assert.Equal(CashVoucherType.Payment, dv.Type); Assert.Equal(1_000m, dv.Amount); Assert.Equal("1381", dv.CounterAccount!.Code);   // tiền thiếu chờ xử lý

            // Trả hàng sau khi kết ca: hóa đơn điều chỉnh giảm, nhập lại kho, chuyển khoản trả khách
            var lineA = r1.Sale.Lines.Single(l => l.ItemId == a.Id);
            await Assert.ThrowsAsync<BusinessException>(() => svc.RefundAsync(r1.Sale.Id, new Dictionary<int, decimal> { [lineA.Id] = 1 }, PosPayMethod.Cash, "không có ca mở"));
            var after = await svc.RefundAsync(r1.Sale.Id, new Dictionary<int, decimal> { [lineA.Id] = 1 }, PosPayMethod.Transfer, "Chai bị rò");
            Assert.True(after.AfterClose); Assert.Equal(33_000m, after.Total);
            var note = await db.SalesCreditNotes.AsNoTracking().SingleAsync(n => n.Id == after.CreditNoteId);
            Assert.Equal(30_000m, note.Subtotal); Assert.Equal(3_000m, note.VatAmount); Assert.Equal(0m, note.Unapplied); Assert.Equal(after.ReturnDocId, note.InventoryDocId);
            Assert.NotNull(after.PaymentVoucherId);
            Assert.Equal(49m, await db.StockLevels.Where(l => l.ItemId == a.Id && l.WarehouseId == wh1.Id).Select(l => l.Quantity).SingleAsync());
            Assert.Equal(16 - 3, (await db.LoyaltyMembers.AsNoTracking().SingleAsync(m => m.Id == mem.Id)).Points);   // thu hồi điểm tích tương ứng
            await Assert.ThrowsAsync<BusinessException>(async () => await sp.GetRequiredService<SalesCreditService>().CancelAsync(await db.SalesCreditNotes.Include(n => n.Lines).SingleAsync(n => n.Id == note.Id), "thử hủy"));

            // Hủy phiếu trả hàng sau kết ca (lập nhầm): hàng rút lại, hóa đơn điều chỉnh và phiếu chi bị hủy, điểm và hóa đơn bán lẻ trở lại
            await svc.CancelRefundAsync(after.Id, "Lập nhầm");
            Assert.Equal(DocStatus.Cancelled, (await db.SalesCreditNotes.AsNoTracking().SingleAsync(n => n.Id == note.Id)).Status);
            Assert.Equal(DocStatus.Cancelled, (await db.CashVouchers.AsNoTracking().SingleAsync(v => v.Id == after.PaymentVoucherId)).Status);
            Assert.Equal(48m, await db.StockLevels.AsNoTracking().Where(l => l.ItemId == a.Id && l.WarehouseId == wh1.Id).Select(l => l.Quantity).SingleAsync());
            Assert.Equal(16, (await db.LoyaltyMembers.AsNoTracking().SingleAsync(m => m.Id == mem.Id)).Points);
            Assert.Equal(PosSaleStatus.Completed, (await db.PosSales.AsNoTracking().SingleAsync(s => s.Id == r1.Sale.Id)).Status);
            var invAfter = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == closed.InvoiceId);
            Assert.Equal(invAfter.Total, invAfter.PaidAmount);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CancelRefundAsync(after.Id, "lần 2"));
            after = await svc.RefundAsync(r1.Sale.Id, new Dictionary<int, decimal> { [lineA.Id] = 1 }, PosPayMethod.Transfer, "Chai bị rò");

            // Kế toán xử lý tiền thiếu: ghi chi phí khác
            var settled = await svc.SettleDifferenceAsync(shift.Id, false, "Biên bản 01");
            Assert.NotNull(settled.DiffSettleJournalId);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SettleDifferenceAsync(shift.Id, false, null));
            await Assert.ThrowsAsync<BusinessException>(() => svc.CheckoutAsync(shift.Id, cart, null, 0, 999_999, 0, 0));

            // Điều chuyển giữa cửa hàng
            await Assert.ThrowsAsync<BusinessException>(() => svc.TransferAsync(s1.Id, s2.Id, a.Id, 1000, null));   // không đủ tồn
            await svc.TransferAsync(s1.Id, s2.Id, a.Id, 6, "Bổ sung kệ");
            var (_, rows) = await svc.StockByStoreAsync("RA" + tag);
            var row = Assert.Single(rows);
            Assert.Equal(43m, row.ByStore[s1.Id]); Assert.Equal(6m, row.ByStore[s2.Id]);

            var (stores, top, _) = await svc.ReportAsync(DateTime.Today, DateTime.Today, s1.Id);
            var st = Assert.Single(stores);
            Assert.Equal(2, st.Receipts); Assert.Equal(2, st.Refunds); Assert.Equal(220_000m, st.Revenue); Assert.Equal(180_000m, st.Cost);

            // Sổ cái vẫn khớp với kho, công nợ, tiền, thuế, doanh thu, giá vốn
            var recon = await sp.GetRequiredService<ReconciliationService>().RunAsync();
            var touched = new[] { "C1", "C2", "C3", "C5", "C9", "C10", "C11", "D6" };   // các mục bán lẻ tác động; mục khác có thể lệch do test khác chạy cùng cơ sở dữ liệu
            var bad = recon.Where(x => touched.Contains(x.Code) && !x.Ok).Select(x => x.Code + " " + x.Title).ToList();
            Assert.True(bad.Count == 0, "Đối chiếu lệch: " + string.Join("; ", bad));
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public void NetFromGross_MatchesInvoiceVatRounding()
    {
        Assert.Equal(220_000m, RetailService.NetFromGross(231_000, 5));
        Assert.Equal(5_000m, RetailService.NetFromGross(5_500, 10));
        foreach (var r in new[] { 5, 8, 10 })
            for (decimal g = 1; g <= 3_000; g++)
            {
                var n = RetailService.NetFromGross(g, r);
                Assert.True(n + Math.Round(n * r / 100m, 0) <= g && n + 1 + Math.Round((n + 1) * r / 100m, 0) > g, $"g={g} r={r} n={n}");
            }
    }

    [Fact]
    public async Task VatInclusivePrices_Offline_Lots()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<RetailService>(); var inv = sp.GetRequiredService<InventoryService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var capital = await db.Accounts.Where(a => a.IsPostable && a.IsActive && (a.Code.StartsWith("4111") || a.Code.StartsWith("711"))).OrderBy(a => a.Code).Select(a => a.Id).FirstAsync();
            var wh = new Warehouse { Code = "V" + tag, Name = "Siêu thị " + tag, IsActive = true };
            var a = new Item { Code = "VA" + tag, Name = "Bánh quy " + tag, Unit = "Hộp", Type = ItemType.Merchandise, SalePrice = 30_000, VatRate = 10, AvgCost = 20_000 };
            var milk = new Item { Code = "VM" + tag, Name = "Sữa chua " + tag, Unit = "Hộp", Type = ItemType.Merchandise, SalePrice = 10_000, VatRate = 5, AvgCost = 6_000, TrackMode = TrackMode.Lot, TrackExpiry = true };
            db.AddRange(wh, a, milk); await db.SaveChangesAsync();
            var rc = new InventoryDoc { Type = InvDocType.Receipt, Date = DateTime.Today, WarehouseId = wh.Id, CounterAccountId = capital, Reason = "Nhập", Number = await inv.NextNumberAsync(InvDocType.Receipt, DateTime.Today) };
            rc.Lines.Add(new InventoryDocLine { ItemId = a.Id, Quantity = 20, UnitCost = 20_000 });
            rc.Lines.Add(new InventoryDocLine { ItemId = milk.Id, Quantity = 5, UnitCost = 6_000, LotNo = "L1" + tag, ExpiryDate = DateTime.Today.AddDays(10) });
            rc.Lines.Add(new InventoryDocLine { ItemId = milk.Id, Quantity = 5, UnitCost = 6_000, LotNo = "L2" + tag, ExpiryDate = DateTime.Today.AddDays(30) });
            db.InventoryDocs.Add(rc); await db.SaveChangesAsync(); await inv.PostAsync(rc);
            var store = await svc.SaveStoreAsync(new RetailStore { Code = "V" + tag, Name = "Siêu thị", WarehouseId = wh.Id, PricesIncludeVat = true });
            var shift = await svc.OpenShiftAsync(store.Id, 0);

            // Giá niêm yết đã gồm thuế: 3 hộp × 33.000 = 99.000 = 90.000 + 9.000 thuế
            var q = await svc.QuoteAsync(store.Id, new[] { new PosLineIn(a.Id, 3) }, null, 0);
            Assert.True(q.IncludeVat); Assert.Equal(33_000m, q.Lines[0].UnitPrice); Assert.Equal(99_000m, q.Total); Assert.Equal(90_000m, q.Subtotal); Assert.Equal(9_000m, q.Vat);

            // Hàng theo lô: tự xuất lô hết hạn trước; lô bị giữ không bán được
            var s1 = await svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(milk.Id, 6) }, null, 0, 63_000, 0, 0);
            Assert.Equal(63_000m, s1.Sale.Total);
            var lots = await db.StockLots.AsNoTracking().Where(l => l.ItemId == milk.Id && l.WarehouseId == wh.Id).ToDictionaryAsync(l => l.LotNo, l => l.Quantity);
            Assert.Equal(0m, lots["L1" + tag]); Assert.Equal(4m, lots["L2" + tag]);
            await sp.GetRequiredService<LotHoldService>().HoldAsync(milk.Id, "L2" + tag, "Thu hồi thử", LotHoldSource.Manual);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(milk.Id, 1) }, null, 0, 20_000, 0, 0));
            var back = await svc.RefundAsync(s1.Sale.Id, new Dictionary<int, decimal> { [s1.Sale.Lines.Single().Id] = 2 }, PosPayMethod.Cash, "Hộp móp");
            Assert.Equal(2m, await db.StockLots.Where(l => l.ItemId == milk.Id && l.WarehouseId == wh.Id && l.LotNo == "L1" + tag).Select(l => l.Quantity).SingleAsync());   // về đúng lô đã xuất
            // Hủy phiếu trả hàng trong ca: hàng rút lại khỏi lô, tiền mặt trên sổ trở lại; rồi trả lại lần nữa
            var cashBefore = (await db.PosShifts.AsNoTracking().SingleAsync(x => x.Id == shift.Id)).ExpectedCash;
            await svc.CancelRefundAsync(back.Id, "Nhầm số lượng");
            Assert.Equal(0m, await db.StockLots.AsNoTracking().Where(l => l.ItemId == milk.Id && l.WarehouseId == wh.Id && l.LotNo == "L1" + tag).Select(l => l.Quantity).SingleAsync());
            Assert.Equal(cashBefore + back.Total, (await db.PosShifts.AsNoTracking().SingleAsync(x => x.Id == shift.Id)).ExpectedCash);
            back = await svc.RefundAsync(s1.Sale.Id, new Dictionary<int, decimal> { [s1.Sale.Lines.Single().Id] = 2 }, PosPayMethod.Cash, "Hộp móp");

            // Bán lúc mất mạng: giá theo danh mục máy, gửi lại cùng mã không ghi trùng
            var ref1 = "T-" + tag;
            await Assert.ThrowsAsync<BusinessException>(() => svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(a.Id, 2, 33_000) }, null, 5, 66_000, 0, 0, ref1, true));   // không dùng điểm
            var off = await svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(a.Id, 2, 33_000) }, null, 0, 70_000, 0, 0, ref1, true, DateTime.Now.AddMinutes(-30));
            Assert.True(off.Sale.Offline); Assert.Equal(66_000m, off.Sale.Total); Assert.Equal(4_000m, off.Change);
            var again = await svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(a.Id, 2, 33_000) }, null, 0, 70_000, 0, 0, ref1, true);
            Assert.True(again.Duplicate); Assert.Equal(off.Sale.Id, again.Sale.Id);
            Assert.Equal(1, await db.PosSales.CountAsync(s => s.ClientRef == ref1));

            // Ca lúc bán đã kết: hóa đơn ngoại tuyến gửi sau được ghi vào ca đang mở
            var closed = await svc.CloseShiftAsync(shift.Id, 63_000 + 70_000 - 4_000 - back.Total, null);
            Assert.Null(closed.DifferenceVoucherId);
            var invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == closed.InvoiceId);
            Assert.Equal(invoice.Total, invoice.PaidAmount); Assert.Equal(63_000m - back.Total + 66_000m, invoice.Total);
            var next = await svc.OpenShiftAsync(store.Id, 0);
            var late = await svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(a.Id, 1, 33_000) }, null, 0, 33_000, 0, 0, "T2-" + tag, true);
            Assert.Equal(next.Id, late.Sale.ShiftId);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CheckoutAsync(shift.Id, new[] { new PosLineIn(a.Id, 1) }, null, 0, 33_000, 0, 0));   // bán trực tuyến vào ca đã kết
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Pages_DemoData_AndAccess()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var url in new[] { "/Retail/Pos", "/Retail/Shifts", "/Retail/Members", "/Retail/Stock", "/Retail/Stores", "/Retail/Reports" })
        {
            var r = await admin.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        var store = await db.RetailStores.FirstAsync(s => s.Code == "CH-Q1");
        Assert.True((await admin.GetAsync($"/Retail/Pos?storeId={store.Id}")).IsSuccessStatusCode);
        var closed = await db.PosShifts.FirstAsync(s => s.Status == ShiftStatus.Closed);
        Assert.NotNull(closed.InvoiceId);
        Assert.True((await admin.GetAsync($"/Retail/ShiftDetails/{closed.Id}")).IsSuccessStatusCode);
        var sale = await db.PosSales.FirstAsync();
        Assert.True((await admin.GetAsync($"/Retail/Receipt/{sale.Id}")).IsSuccessStatusCode);
        var q = await admin.GetStringAsync($"/Retail/Quote?storeId={store.Id}&cart=999999999:1");
        Assert.Contains("error", q);

        var prod = await _f.LoginAsync("sanxuat");
        var denied = await prod.GetAsync("/Retail/Pos");
        Assert.True(denied.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect && denied.Headers.Location?.ToString().Contains("Retail/Pos") != true, $"{(int)denied.StatusCode} {denied.Headers.Location}");
    }

    [Fact]
    public async Task MobileApi_Retail_Checkout_Idempotent_AndPermissions()
    {
        if (!_f.Enabled) return;
        async Task<HttpClient> Api(string user)
        {
            var c = _f.NewClient();
            var r = await c.PostAsJsonAsync("/api/mobile/login", new { username = user, password = "Abc@123" });
            c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
            return c;
        }
        var api = await Api("admin");
        Assert.True((await api.GetFromJsonAsync<JsonElement>("/api/mobile/me")).GetProperty("features").GetProperty("retail").GetBoolean());
        var stores = await api.GetFromJsonAsync<JsonElement>("/api/mobile/retail/stores");
        var td = stores.EnumerateArray().First(s => s.GetProperty("code").GetString() == "CH-TD");
        Assert.True(td.GetProperty("includeVat").GetBoolean());
        var cat = await api.GetFromJsonAsync<JsonElement>($"/api/mobile/retail/{td.GetProperty("id").GetInt32()}/catalog");
        var shiftId = cat.GetProperty("shiftId").GetInt32();
        var water = cat.GetProperty("items").EnumerateArray().First(i => i.GetProperty("code").GetString() == "BL-NUOC");
        Assert.Equal(5_500m, water.GetProperty("price").GetDecimal());   // giá gồm thuế

        var quote = await api.PostAsJsonAsync($"/api/mobile/retail/{td.GetProperty("id").GetInt32()}/quote", new { lines = new[] { new { itemId = water.GetProperty("id").GetInt32(), quantity = 2 } }, phone = "", points = 0 });
        Assert.Equal(11_000m, (await quote.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("total").GetDecimal());
        var body = new { shiftId, clientRef = "API-" + Guid.NewGuid().ToString("N")[..8], lines = new[] { new { itemId = water.GetProperty("id").GetInt32(), qty = 2m, price = (decimal?)5_500 } }, phone = "0901000002", points = 0, cash = 20_000m, card = 0m, transfer = 0m, offline = true, at = DateTime.Now.AddMinutes(-5) };
        var first = await api.PostAsJsonAsync("/api/mobile/retail/checkout", body);
        Assert.True(first.IsSuccessStatusCode, await first.Content.ReadAsStringAsync());
        var r1 = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(9_000m, r1.GetProperty("change").GetDecimal());
        var second = await (await api.PostAsJsonAsync("/api/mobile/retail/checkout", body)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(second.GetProperty("duplicate").GetBoolean()); Assert.Equal(r1.GetProperty("id").GetInt32(), second.GetProperty("id").GetInt32());
        var bad = await api.PostAsJsonAsync("/api/mobile/retail/checkout", body with { clientRef = "API-X" + Guid.NewGuid().ToString("N")[..6], cash = 1_000m });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);   // thiếu tiền

        var wh = await Api("thukho");
        Assert.Equal(HttpStatusCode.Forbidden, (await wh.GetAsync("/api/mobile/retail/stores")).StatusCode);
    }
}
