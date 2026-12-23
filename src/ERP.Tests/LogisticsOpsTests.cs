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

/// <summary>Logistics vận hành: POD điện tử, thu hộ COD, phụ phí & giá hợp đồng, khoản thu/chi lô giao nhận, kho 3PL chi tiết, báo khách tự động</summary>
[Collection("erp")]
public class LogisticsOpsTests
{
    private readonly ErpFixture _f;
    public LogisticsOpsTests(ErpFixture f) => _f = f;

    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46, 0, 1, 0xFF, 0xD9 };
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };

    [Fact]
    public void ImageType_And_RateBreaks()
    {
        Assert.Equal("image/jpeg", LogisticsOpsService.ImageType(Jpeg));
        Assert.Equal("image/png", LogisticsOpsService.ImageType(Png));
        Assert.Null(LogisticsOpsService.ImageType(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 1, 2, 3 }));
        var r = new FreightRate { PerKg = 1000, PerCbm = 0, MinCharge = 100_000 };
        var breaks = new[] { new FreightRateBreak { FromKg = 1000, PerKg = 800 }, new FreightRateBreak { FromKg = 3000, PerKg = 600 } };
        Assert.Equal(500_000m, LogisticsService.Quote(r, 500, 0, breaks, 0));
        Assert.Equal(1_600_000m, LogisticsService.Quote(r, 2000, 0, breaks, 0));
        Assert.Equal(1_980_000m, LogisticsService.Quote(r, 3000, 0, breaks, 10));   // 3000 × 600 + 10% nhiên liệu
    }

    [Fact]
    public async Task Pod_Cod_Charges_Notices_Flow()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var ops = sp.GetRequiredService<LogisticsOpsService>(); var logi = sp.GetRequiredService<LogisticsService>();
        var inv = sp.GetRequiredService<InvoiceService>(); var notice = sp.GetRequiredService<TransportNoticeService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cash = await db.CashAccounts.Where(c => c.IsActive && c.Type == CashAccountType.Cash).Select(c => c.Id).FirstAsync();
            var cust = new Partner { Code = "OC" + tag, Name = "Shop online " + tag, IsCustomer = true };
            var other = new Partner { Code = "OX" + tag, Name = "Khách khác " + tag, IsCustomer = true };
            db.AddRange(cust, other); await db.SaveChangesAsync();

            // Giá hợp đồng riêng, nấc trọng lượng, phụ phí nhiên liệu theo giá dầu
            var rate = new FreightRate { Name = "HĐ " + tag, Origin = "Hà Nội", Destination = "Hải Phòng", PerKg = 1000, MinCharge = 200_000, CustomerId = cust.Id, UseFuelIndex = true };
            db.FreightRates.Add(rate); await db.SaveChangesAsync();
            await ops.SaveBreaksAsync(rate.Id, new[] { (1000m, 700m) });
            await ops.SaveFuelAsync(new FuelSurcharge { FromDate = DateTime.Today.AddDays(-1), DieselPrice = 21_000, Pct = 5 });
            await Assert.ThrowsAsync<BusinessException>(() => logi.SaveOrderAsync(new TransportOrder { CustomerId = other.Id, Origin = "Hà Nội", Destination = "Hải Phòng", WeightKg = 100, FreightRateId = rate.Id }));
            var o = await logi.SaveOrderAsync(new TransportOrder { CustomerId = cust.Id, Origin = "Hà Nội", Destination = "Hải Phòng", WeightKg = 1500, VolumeCbm = 3, FreightRateId = rate.Id, CodAmount = 2_500_000, VatRate = 8 });
            Assert.Equal(Math.Round(1500 * 700 * 1.05m, 0), o.Freight);

            // Phụ phí
            var wait = await ops.SaveSurchargeTypeAsync(new SurchargeType { Code = "CHO" + tag, Name = "Phí chờ", Basis = SurchargeBasis.PerUnit, Unit = "giờ", Rate = 100_000 });
            var pct = await ops.SaveSurchargeTypeAsync(new SurchargeType { Code = "QK" + tag, Name = "Hàng quá khổ", Basis = SurchargeBasis.Percent, Rate = 10 });
            await ops.AddChargeAsync(o.Id, wait.Id, null, 2, null);
            await ops.AddChargeAsync(o.Id, pct.Id, null, 1, null);
            var ch = await ops.AddChargeAsync(o.Id, null, "Phí cầu cảng", 1, 50_000);
            var freight = o.Freight;
            Assert.Equal(200_000m + Math.Round(freight * 0.1m, 0) + 50_000m, (await db.TransportOrders.AsNoTracking().SingleAsync(x => x.Id == o.Id)).ChargesTotal);
            await ops.RemoveChargeAsync(ch.Id);

            // Báo khách
            await notice.SaveAsync(new TransportNoticeSetting { CustomerId = cust.Id, Email = "kho@shop.test", OnPickedUp = true, OnDelivered = true, IsActive = true });
            await Assert.ThrowsAsync<BusinessException>(() => notice.SaveAsync(new TransportNoticeSetting { CustomerId = cust.Id, Email = "sai-email" }));
            // Đơn phải được xếp xe / giao nhà xe trước khi lấy hàng
            var carrier = new Partner { Code = "ON" + tag, Name = "Nhà xe " + tag, IsVendor = true };
            db.Partners.Add(carrier); await db.SaveChangesAsync();
            await sp.GetRequiredService<LogisticsPlusService>().SubcontractAsync(o.Id, carrier.Id, 1_000_000);
            await logi.TrackAsync(o.Id, TransportStatus.PickedUp, "Kho Long Biên", null);
            var mail = await db.EmailOutbox.AsNoTracking().Where(m => m.Source == TransportNoticeService.SourceOf(o.Id)).ToListAsync();
            Assert.Single(mail); Assert.Contains("Đã lấy hàng", mail[0].Subject); Assert.Equal("kho@shop.test", mail[0].ToAddresses);

            // POD điện tử: bắt buộc nhập tiền thu hộ, thu lệch phải có lý do; ảnh sai định dạng bị chặn
            await Assert.ThrowsAsync<BusinessException>(() => ops.ConfirmPodAsync(o.Id, new PodInput("Anh Tuấn", null, 20.86m, 106.68m, null, Jpeg, Png)));
            await Assert.ThrowsAsync<BusinessException>(() => ops.ConfirmPodAsync(o.Id, new PodInput("Anh Tuấn", null, 20.86m, 106.68m, 2_000_000, Jpeg, Png)));
            await Assert.ThrowsAsync<BusinessException>(() => ops.ConfirmPodAsync(o.Id, new PodInput("Anh Tuấn", null, 20.86m, 106.68m, 2_500_000, new byte[] { 1, 2, 3, 4 }, null)));
            await ops.ConfirmPodAsync(o.Id, new PodInput("Anh Tuấn", null, 20.86m, 106.68m, 2_500_000, Jpeg, Png));
            var done = await db.TransportOrders.AsNoTracking().SingleAsync(x => x.Id == o.Id);
            Assert.Equal(TransportStatus.Delivered, done.Status); Assert.Equal(2_500_000m, done.CodCollected); Assert.Equal(20.86m, done.PodLatitude);
            Assert.Equal(2, await db.PodAttachments.CountAsync(a => a.OrderId == o.Id));
            Assert.Equal(2, await db.EmailOutbox.CountAsync(m => m.Source == TransportNoticeService.SourceOf(o.Id)));   // thêm thư đã giao

            // Hóa đơn cước có phụ phí, phát hành để còn nợ cước
            var bill = await logi.InvoiceOrdersAsync(cust.Id, DateTime.Today);
            Assert.Equal(3, bill.Lines.Count);
            Assert.Equal(freight + done.ChargesTotal, bill.Subtotal);
            var full = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == bill.Id);
            await inv.IssueAsync(full);

            // COD: tài xế nộp tiền, trả chủ hàng cấn trừ cước còn nợ
            var group = (await ops.CodToRemitAsync()).Single(g => g.Orders.Any(x => x.Id == o.Id));
            var remit = await ops.RemitAsync(new[] { o.Id }, cash, group.Collector);
            Assert.Equal(2_500_000m, remit.Amount); Assert.NotNull(remit.CashVoucherId);
            await Assert.ThrowsAsync<BusinessException>(() => ops.RemitAsync(new[] { o.Id }, cash, null));   // đã nộp
            var due = (await ops.CodPayableAsync()).Single(d => d.Customer.Id == cust.Id);
            Assert.Equal(full.Total, due.UnpaidFreight);
            var pay = await ops.PayoutAsync(cust.Id, cash, true);
            Assert.Equal(full.Total, pay.FreightOffset); Assert.Equal(2_500_000m - full.Total, pay.Paid);
            Assert.Equal(full.Total, (await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == full.Id)).PaidAmount);
            Assert.DoesNotContain(await ops.CodPayableAsync(), d => d.Customer.Id == cust.Id);

            var recon = await sp.GetRequiredService<ReconciliationService>().RunAsync();
            var bad = recon.Where(x => new[] { "C3", "C5", "C9", "C10" }.Contains(x.Code) && !x.Ok).Select(x => x.Code + " " + x.Title).ToList();
            Assert.True(bad.Count == 0, "Đối chiếu lệch: " + string.Join("; ", bad));
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task JobCharges_And_Tpl_Flow()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var ops = sp.GetRequiredService<LogisticsOpsService>(); var logi = sp.GetRequiredService<LogisticsService>();
        var inv = sp.GetRequiredService<InvoiceService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var cust = new Partner { Code = "JC" + tag, Name = "Nhà nhập khẩu " + tag, IsCustomer = true };
            var line = new Partner { Code = "JL" + tag, Name = "Hãng tàu " + tag, IsVendor = true };
            db.AddRange(cust, line); await db.SaveChangesAsync();
            var job = new ForwardingJob { Number = "GN" + tag, CustomerId = cust.Id, Mode = ForwardMode.Sea, VatRate = 8 };
            db.ForwardingJobs.Add(job); await db.SaveChangesAsync();

            // Khoản thu / chi: ngoại tệ quy đổi, doanh thu / chi phí lô tự cộng
            await ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = true, Description = "Ocean freight", Currency = "USD", FcAmount = 500, ExchangeRate = 25_400, VatRate = 0 });
            await ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = true, Description = "Phí D/O", Currency = "VND", FcAmount = 1_000_000, VatRate = 8 });
            await Assert.ThrowsAsync<BusinessException>(() => ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = false, Description = "Cước tàu", Currency = "USD", FcAmount = 400, ExchangeRate = 25_400 }));   // thiếu nhà cung cấp
            await ops.SaveJobChargeAsync(new JobCharge { JobId = job.Id, IsRevenue = false, PartnerId = line.Id, Description = "Cước tàu", Currency = "USD", FcAmount = 400, ExchangeRate = 25_400, VatRate = 0 });
            var j = await db.ForwardingJobs.AsNoTracking().SingleAsync(x => x.Id == job.Id);
            Assert.Equal(12_700_000m + 1_000_000m, j.Revenue); Assert.Equal(10_160_000m, j.Cost);
            var sale = await logi.InvoiceForwardingAsync(job.Id, DateTime.Today);
            Assert.Equal(2, sale.Lines.Count); Assert.Equal(13_700_000m, sale.Subtotal); Assert.Equal(80_000m, sale.VatAmount);
            var buy = await ops.BillJobCostsAsync(job.Id, line.Id);
            Assert.Equal(InvoiceDirection.Purchase, buy.Direction); Assert.Equal(10_160_000m, buy.Subtotal);
            await Assert.ThrowsAsync<BusinessException>(() => ops.BillJobCostsAsync(job.Id, line.Id));
            await inv.DeleteDraftAsync(await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == buy.Id));
            Assert.True(await db.JobCharges.AnyAsync(c => c.JobId == job.Id && !c.IsRevenue && c.InvoiceId == null));

            // Kho 3PL: lệnh nhập có lô, quét mã vạch, xuất hết hạn trước, kiểm kê, dịch vụ cộng thêm, phí theo m³
            var owner = cust;
            var g = new ThirdPartyGoods { OwnerId = owner.Id, Sku = "SK" + tag, Name = "Sữa bột " + tag, Unit = "Thùng", Barcode = "893" + tag, CbmPerUnit = 0.05m, Location = "A-01" };
            db.ThirdPartyGoods.Add(g); await db.SaveChangesAsync();
            var start = DateTime.Today.AddDays(-3);
            db.StorageContracts.Add(new StorageContract { Code = "LK" + tag, CustomerId = owner.Id, CbmDayRate = 10_000, StartDate = start, VatRate = 8 });
            await db.SaveChangesAsync();
            await logi.MoveAsync(g.Id, StockMoveKind.In, start, 10, 1, "TON-DAU", null, "L0");   // tồn từ đầu kỳ để có phí theo m³
            var inOrder = await ops.CreateTplOrderAsync(owner.Id, TplOrderKind.In, start, "PO-1", null, new[]
            {
                new ThirdPartyOrderLine { GoodsId = g.Id, Quantity = 10, Pallets = 1, LotNo = "L1", ExpiryDate = DateTime.Today.AddDays(10), Bin = "A-01" },
                new ThirdPartyOrderLine { GoodsId = g.Id, Quantity = 10, Pallets = 1, LotNo = "L2", ExpiryDate = DateTime.Today.AddDays(60), Bin = "A-02" },
            });
            for (var i = 0; i < 10; i++) await ops.ScanAsync(inOrder.Id, g.Barcode!, 1);
            await ops.ScanAsync(inOrder.Id, g.Sku, 5);
            await Assert.ThrowsAsync<BusinessException>(() => ops.ScanAsync(inOrder.Id, "KHONGCO", 1));
            await Assert.ThrowsAsync<BusinessException>(() => ops.ScanAsync(inOrder.Id, g.Sku, 50));
            await ops.CompleteTplOrderAsync(inOrder.Id, useScanned: true);   // nhập 10 lô L1 + 5 lô L2
            var lots = (await ops.LotsAsync(owner.Id)).ToDictionary(l => l.LotNo!);
            Assert.Equal(10m, lots["L1"].Quantity); Assert.Equal(5m, lots["L2"].Quantity);
            await Assert.ThrowsAsync<BusinessException>(() => ops.CompleteTplOrderAsync(inOrder.Id, true));
            var outOrder = await ops.CreateTplOrderAsync(owner.Id, TplOrderKind.Out, DateTime.Today, "SO-9", null, new[] { new ThirdPartyOrderLine { GoodsId = g.Id, Quantity = 12, Pallets = 1 } });
            await ops.CompleteTplOrderAsync(outOrder.Id, useScanned: false);
            lots = (await ops.LotsAsync(owner.Id)).ToDictionary(l => l.LotNo!);
            Assert.False(lots.ContainsKey("L1")); Assert.Equal(3m, lots["L2"].Quantity);   // hết lô L1 trước rồi mới lấy L2
            Assert.Equal(-1m, await ops.CountAsync(g.Id, "L2", 2, "Móp 1 thùng"));
            await ops.AddServiceAsync(new ThirdPartyService { OwnerId = owner.Id, Date = DateTime.Today.AddDays(-1), Name = "Dán nhãn phụ", Quantity = 20, UnitPrice = 2_000 });
            var contract = await db.StorageContracts.SingleAsync(c => c.Code == "LK" + tag);
            var fee = await logi.CalcFeeAsync(contract, start, DateTime.Today.AddDays(-1));
            Assert.True(fee.CbmDays > 0); Assert.Equal(40_000m, fee.Services);
            var sinv = await logi.InvoiceStorageAsync(contract.Id, DateTime.Today.AddDays(-1));
            Assert.Contains(sinv.Lines, l => l.Description.StartsWith("Phí lưu kho theo thể tích"));
            Assert.Contains(sinv.Lines, l => l.Description.StartsWith("Dán nhãn phụ"));
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Pages_And_MobileApi()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var url in new[] { "/Transport/Pricing", "/Transport/Cod", "/Transport/Tpl", "/Transport/Notices", "/Logistics/Rates", "/Logistics/Storage", "/Logistics/Stock" })
        {
            var r = await admin.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        var (jobId, tplId, demoCod) = await _f.WithDbAsync(async db => (
            await db.ForwardingJobs.OrderBy(x => x.Id).Select(x => x.Id).FirstAsync(),
            await db.ThirdPartyOrders.Where(o => o.Status == TplOrderStatus.Open).OrderBy(o => o.Id).Select(o => o.Id).FirstAsync(),
            await db.TransportOrders.AnyAsync(o => o.Status == TransportStatus.InTransit && o.CodAmount > 0 && o.ChargesTotal > 0)));
        Assert.True(demoCod, "Dữ liệu mẫu: đơn đang giao có thu hộ và phụ phí");
        // Đơn riêng của test (không đụng dữ liệu mẫu): giao nhà xe, đã lấy hàng, có thu hộ
        int orderId;
        using (var scope = _f.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>(); var logi = scope.ServiceProvider.GetRequiredService<LogisticsService>();
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var c = new Partner { Code = "PA" + tag, Name = "Khách API " + tag, IsCustomer = true }; var v = new Partner { Code = "PV" + tag, Name = "Nhà xe API " + tag, IsVendor = true };
            db.AddRange(c, v); await db.SaveChangesAsync();
            var o = await logi.SaveOrderAsync(new TransportOrder { CustomerId = c.Id, Origin = "Hà Nội", Destination = "Nam Định", WeightKg = 200, Freight = 600_000, CodAmount = 1_200_000 });
            await scope.ServiceProvider.GetRequiredService<LogisticsPlusService>().SubcontractAsync(o.Id, v.Id, 400_000);
            await logi.TrackAsync(o.Id, TransportStatus.PickedUp, null, null);
            orderId = o.Id;
        }
        Assert.True((await admin.GetAsync($"/Transport/DebitNote/{jobId}")).IsSuccessStatusCode);
        Assert.True((await admin.GetAsync($"/Transport/TplOrder/{tplId}")).IsSuccessStatusCode);
        Assert.True((await admin.GetAsync($"/Logistics/OrderDetails/{orderId}")).IsSuccessStatusCode);

        var api = _f.NewClient();
        var login = await api.PostAsJsonAsync("/api/mobile/login", new { username = "admin", password = "Abc@123" });
        api.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        Assert.True((await api.GetFromJsonAsync<JsonElement>("/api/mobile/me")).GetProperty("features").GetProperty("tpl").GetBoolean());

        // 3PL: danh sách lệnh, quét mã
        var orders = await api.GetFromJsonAsync<JsonElement>("/api/mobile/tpl/orders");
        Assert.Contains(orders.EnumerateArray(), o => o.GetProperty("id").GetInt32() == tplId);
        var detail = await api.GetFromJsonAsync<JsonElement>($"/api/mobile/tpl/orders/{tplId}");
        var sku = detail.GetProperty("lines")[0].GetProperty("sku").GetString();
        var scan = await api.PostAsJsonAsync($"/api/mobile/tpl/orders/{tplId}/scan", new { code = sku, quantity = 1 });
        Assert.True(scan.IsSuccessStatusCode, await scan.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsJsonAsync($"/api/mobile/tpl/orders/{tplId}/scan", new { code = "KHONG-CO-MA", quantity = 1 })).StatusCode);

        // Tài xế xác nhận giao có ảnh, chữ ký, tọa độ, tiền thu hộ
        var cod = await _f.WithDbAsync(db => db.TransportOrders.Where(o => o.Id == orderId).Select(o => o.CodAmount).SingleAsync());
        var pod = await api.PostAsJsonAsync($"/api/mobile/driver/{orderId}/pod", new { receiver = "Chị Hạnh", note = "", latitude = 10.79m, longitude = 106.71m, codCollected = cod, photo = Convert.ToBase64String(Jpeg), signature = "data:image/png;base64," + Convert.ToBase64String(Png) });
        Assert.True(pod.IsSuccessStatusCode, await pod.Content.ReadAsStringAsync());
        Assert.Equal(2, await _f.WithDbAsync(db => db.PodAttachments.CountAsync(a => a.OrderId == orderId)));
        var photoId = await _f.WithDbAsync(db => db.PodAttachments.Where(a => a.OrderId == orderId && a.Kind == PodKind.Photo).Select(a => a.Id).FirstAsync());
        var img = await admin.GetAsync($"/Logistics/PodFile/{photoId}");
        Assert.Equal("image/jpeg", img.Content.Headers.ContentType?.MediaType);
        // khách xem ảnh qua trang tra cứu đúng mã
        var code = await _f.WithDbAsync(db => db.TransportOrders.Where(o => o.Id == orderId).Select(o => o.TrackingCode).SingleAsync());
        var anon = _f.NewClient();
        Assert.True((await anon.GetAsync($"/Track/Pod?code={code}&id={photoId}")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"/Track/Pod?code=SAIMA12345&id={photoId}")).StatusCode);
    }
}
