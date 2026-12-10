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
public class WarehousePlusTests
{
    private readonly ErpFixture _f;
    public WarehousePlusTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Wave_CrossDock_Pack_Flow()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<WarehousePlusService>(); var stock = sp.GetRequiredService<StockCenterService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var wh = new Warehouse { Code = "W" + tag, Name = "Kho thử " + tag, IsActive = true };
            var i1 = new Item { Code = "A" + tag, Name = "Hàng 1", Unit = "Cái", Type = ItemType.Merchandise };
            var i2 = new Item { Code = "B" + tag, Name = "Hàng 2", Unit = "Cái", Type = ItemType.Merchandise };
            var i3 = new Item { Code = "C" + tag, Name = "Hàng 3", Unit = "Cái", Type = ItemType.Merchandise };
            db.AddRange(wh, i1, i2, i3); await db.SaveChangesAsync();
            var binA = new BinLocation { WarehouseId = wh.Id, Code = "A1" + tag }; var binB = new BinLocation { WarehouseId = wh.Id, Code = "B1" + tag }; var binC = new BinLocation { WarehouseId = wh.Id, Code = "C1" + tag };
            db.BinLocations.AddRange(binA, binB, binC); await db.SaveChangesAsync();
            db.StockBins.AddRange(new StockBin { ItemId = i1.Id, WarehouseId = wh.Id, BinId = binA.Id, Quantity = 20 }, new StockBin { ItemId = i2.Id, WarehouseId = wh.Id, BinId = binB.Id, Quantity = 10 });

            InventoryDoc Doc(InvDocType type, DocStatus st, params (Item I, decimal Q)[] lines)
            {
                var d = new InventoryDoc { Type = type, Number = (type == InvDocType.Issue ? "PX" : "PN") + tag + Guid.NewGuid().ToString("N")[..3], WarehouseId = wh.Id, Status = st };
                foreach (var l in lines) d.Lines.Add(new InventoryDocLine { ItemId = l.I.Id, Quantity = l.Q });
                db.InventoryDocs.Add(d); return d;
            }
            var d1 = Doc(InvDocType.Issue, DocStatus.Draft, (i1, 3), (i2, 2)); var d2 = Doc(InvDocType.Issue, DocStatus.Draft, (i1, 4));
            await db.SaveChangesAsync();

            // ---- lấy hàng theo đợt: gộp 2 phiếu, đi theo thứ tự vị trí
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateWaveAsync(wh.Id, Array.Empty<int>(), null));
            var wave = await svc.CreateWaveAsync(wh.Id, new[] { d1.Id, d2.Id }, "thử");
            Assert.StartsWith("SL", wave.Number);
            var rows = await svc.PickListAsync(wave.Id);
            Assert.Equal(2, rows.Count);
            Assert.Equal(binA.Code, rows[0].Bin); Assert.Equal(7m, rows[0].Quantity); Assert.Contains(d1.Number, rows[0].Docs); Assert.Contains(d2.Number, rows[0].Docs);
            Assert.Equal(binB.Code, rows[1].Bin); Assert.Equal(2m, rows[1].Quantity);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateWaveAsync(wh.Id, new[] { d1.Id }, null));   // phiếu đã nằm trong đợt đang soạn
            await svc.CompleteWaveAsync(wave.Id);
            Assert.Equal(WaveStatus.Done, (await db.PickWaves.FindAsync(wave.Id))!.Status);
            Assert.All(await svc.PickListAsync(wave.Id), r => Assert.True(r.Done));
            Assert.Equal(binA.Id, (await db.InventoryDocLines.FirstAsync(l => l.InventoryDocId == d1.Id && l.ItemId == i1.Id)).BinId);   // vị trí đã ghi vào dòng phiếu
            await Assert.ThrowsAsync<BusinessException>(() => svc.CompleteWaveAsync(wave.Id));

            // ---- cross-dock: phần dành sẵn không tạo việc cất / lấy; gợi ý vị trí ưu tiên vị trí trống
            var rc = Doc(InvDocType.Receipt, DocStatus.Posted, (i3, 10)); var d3 = Doc(InvDocType.Issue, DocStatus.Draft, (i3, 6));
            db.StockLevels.Add(new StockLevel { ItemId = i3.Id, WarehouseId = wh.Id, Quantity = 10 });
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateCrossDockAsync(rc.Id, d3.Id, i3.Id, 7, null));   // phiếu xuất chỉ cần 6
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateCrossDockAsync(rc.Id, d1.Id, i3.Id, 1, null));  // mặt hàng không có trên phiếu xuất
            var cd = await svc.CreateCrossDockAsync(rc.Id, d3.Id, i3.Id, 6, null);
            Assert.StartsWith("CD", cd.Number);
            await Assert.ThrowsAsync<BusinessException>(() => svc.CreateCrossDockAsync(rc.Id, d3.Id, i3.Id, 1, null));
            Assert.Equal(0, await stock.GenerateTasksAsync(d3.Id));                                                    // không lấy hàng từ vị trí
            Assert.Equal(1, await stock.GenerateTasksAsync(rc.Id));
            var put = await db.WarehouseTasks.FirstAsync(t => t.InventoryDocId == rc.Id);
            Assert.Equal(4m, put.Quantity);                                                                            // 10 nhập − 6 chuyển thẳng
            Assert.Equal(binC.Id, put.ToBinId);                                                                        // vị trí còn trống, không phải vị trí đã có hàng khác
            await Assert.ThrowsAsync<BusinessException>(() => svc.CompleteCrossDockAsync(cd.Id));                      // phiếu xuất chưa ghi sổ
            d3.Status = DocStatus.Posted; await db.SaveChangesAsync();
            await svc.CompleteCrossDockAsync(cd.Id);
            Assert.Equal(CrossDockStatus.Done, (await db.CrossDocks.FindAsync(cd.Id))!.Status);

            // ---- đóng gói: không vượt số lượng phiếu, mã SSCC hợp lệ
            var p1 = await svc.CreatePackAsync(d1.Id, PackKind.Carton, 12, null);
            Assert.Equal(18, p1.Code.Length);
            int sum = 0; for (var k = 0; k < 17; k++) sum += (p1.Code[k] - '0') * (k % 2 == 0 ? 3 : 1);
            Assert.Equal((10 - sum % 10) % 10, p1.Code[17] - '0');
            await svc.AddPackLineAsync(p1.Id, i1.Id, 2);
            await Assert.ThrowsAsync<BusinessException>(() => svc.AddPackLineAsync(p1.Id, i1.Id, 2));                  // phiếu chỉ có 3, đã đóng 2
            await Assert.ThrowsAsync<BusinessException>(() => svc.AddPackLineAsync(p1.Id, i3.Id, 1));                  // hàng không thuộc phiếu
            var p2 = await svc.CreatePackAsync(d1.Id, PackKind.Pallet, 0, null);
            Assert.NotEqual(p1.Code, p2.Code);
            await svc.AddPackLineAsync(p2.Id, i1.Id, 1); await svc.AddPackLineAsync(p2.Id, i2.Id, 2);
            Assert.All(await svc.ProgressAsync(d1.Id), r => Assert.Equal(0m, r.Remaining));
            var empty = await svc.CreatePackAsync(d1.Id, PackKind.Carton, 0, null);
            await Assert.ThrowsAsync<BusinessException>(() => svc.SealPackAsync(empty.Id));   // kiện rỗng
            await svc.SealPackAsync(p1.Id);
            await Assert.ThrowsAsync<BusinessException>(() => svc.AddPackLineAsync(p1.Id, i1.Id, 1));
            await svc.CancelPackAsync(p2.Id);
            Assert.Equal(1m, (await svc.ProgressAsync(d1.Id)).First(r => r.ItemId == i1.Id).Remaining);                // kiện hủy trả lại số lượng chưa đóng
        }
        finally { await tx.RollbackAsync(); }
    }

    [Fact]
    public async Task Pages_Render_And_AreRestricted()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var p in new[] { "/WarehousePlus/Waves", "/WarehousePlus/CrossDock", "/WarehousePlus/Pack" })
        { var r = await admin.GetAsync(p); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        using var scope = _f.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
        var open = await db.PickWaves.Include(w => w.Docs).FirstAsync(w => w.Status == WaveStatus.Open);
        Assert.Equal(2, open.Docs.Count);
        var rows = await scope.ServiceProvider.GetRequiredService<WarehousePlusService>().PickListAsync(open.Id);
        Assert.Contains(rows, r => r.Bin == "A1-01" && r.Quantity == 70m);                      // 30 + 40 thùng carton gộp một dòng
        Assert.Contains(await db.PickWaves.ToListAsync(), w => w.Status == WaveStatus.Done);
        Assert.Contains(await db.CrossDocks.ToListAsync(), c => c.Status == CrossDockStatus.Planned && c.Quantity == 40m);
        Assert.Contains(await db.WarehouseTasks.Where(t => t.Kind == WhTaskKind.Putaway && t.Status == WhTaskStatus.Open).ToListAsync(), t => t.Quantity == 30m);
        var packs = await db.PackUnits.ToListAsync(); Assert.Contains(packs, p => p.Status == PackStatus.Sealed); Assert.Contains(packs, p => p.Status == PackStatus.Open);
        foreach (var url in new[] { $"/WarehousePlus/WaveDetails/{open.Id}", $"/WarehousePlus/PackDetails/{packs[0].Id}", $"/WarehousePlus/PackLabel/{packs[0].Id}" })
        { var r = await admin.GetAsync(url); Assert.True(r.StatusCode == HttpStatusCode.OK, $"{url} → {r.StatusCode} {ErpFixture.ErrorText(await r.Content.ReadAsStringAsync())}"); }
        Assert.Contains(packs[0].Code, await admin.GetStringAsync($"/WarehousePlus/PackLabel/{packs[0].Id}"));
        var qc = await _f.LoginAsync("qc");
        Assert.NotEqual(HttpStatusCode.OK, (await qc.GetAsync("/WarehousePlus/Pack")).StatusCode);
    }
}
