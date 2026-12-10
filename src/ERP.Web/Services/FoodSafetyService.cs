using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record ZoneStatus(StorageZone Zone, TempLog? Last, bool Overdue, int OpenExcursions);
public record StorageMismatch(StorageZone Zone, Item Item, decimal Quantity, string Problem);
public record YieldRow(YieldRecord Record, YieldStandard? Std, bool Low);
public record YieldSummary(Item Item, int Runs, decimal Input, decimal Output, decimal ByProduct, decimal Waste, decimal YieldPct, decimal? StdPct);

/// <summary>An toàn thực phẩm: thu hồi theo lô (giữ lô, truy xuất khách và lô liên quan), kho lạnh có nhiệt độ yêu cầu và sai lệch, hiệu suất sản xuất kèm sản phẩm phụ</summary>
public class FoodSafetyService
{
    private readonly ErpDbContext _db; private readonly TraceService _trace; private readonly LotHoldService _holds; private readonly InventoryService _inv; private readonly CurrentUser _user;
    public FoodSafetyService(ErpDbContext db, TraceService trace, LotHoldService holds, InventoryService inv, CurrentUser user) { _db = db; _trace = trace; _holds = holds; _inv = inv; _user = user; }

    // ------------------------------------------------------------------ thu hồi
    public async Task<RecallCase> OpenRecallAsync(int itemId, string lotNo, string reason, RecallClass cls)
    {
        lotNo = (lotNo ?? "").Trim();
        if (lotNo.Length == 0) throw new BusinessException("Nhập số lô cần thu hồi.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do thu hồi.");
        var item = await _db.Items.FindAsync(itemId) ?? throw new BusinessException("Không tìm thấy mặt hàng.");
        if (await _db.RecallCases.AnyAsync(r => r.ItemId == itemId && r.LotNo == lotNo && r.Status == RecallStatus.Open)) throw new BusinessException("Lô này đang có một vụ thu hồi chưa đóng.");
        var trace = await _trace.TraceAsync(lotNo);
        var onHand = await _db.StockLots.AsNoTracking().Include(l => l.Warehouse).Where(l => l.ItemId == itemId && l.LotNo == lotNo && l.Quantity > 0).ToListAsync();
        var shipped = await ShippedAsync(itemId, lotNo);
        if (onHand.Count == 0 && shipped.Count == 0 && !trace.Found) throw new BusinessException("Không tìm thấy lô này trong kho, phiếu xuất hoặc truy xuất sản xuất.");

        var c = new RecallCase { ItemId = itemId, LotNo = lotNo, Reason = reason.Trim(), Class = cls, CreatedBy = _user.Name };
        c.Number = await DocNumbers.NextAsync(_db.RecallCases.Select(x => x.Number), "TH", DateTime.Today);
        foreach (var l in onHand) c.Lines.Add(new RecallLine { Kind = RecallLineKind.OnHand, Target = "Kho " + l.Warehouse?.Name, LotNo = lotNo, ItemCode = item.Code, Quantity = l.Quantity });
        foreach (var s in shipped) c.Lines.Add(new RecallLine { Kind = RecallLineKind.Shipped, Target = s.Partner, PartnerId = s.PartnerId, DocNumber = s.Doc, LotNo = lotNo, ItemCode = item.Code, Quantity = s.Qty });
        _db.RecallCases.Add(c); await _db.SaveChangesAsync();
        await _holds.HoldAsync(itemId, lotNo, $"Thu hồi {c.Number}: {c.Reason}", LotHoldSource.Manual, "Recall", c.Id);

        // lô thành phẩm làm từ lô nguyên liệu này: giữ, liệt kê tồn kho và khách đã nhận
        foreach (var f in trace.Forward.Where(x => x.LotNo != lotNo))
        {
            var fi = await _db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Code == f.ItemCode); if (fi == null) continue;
            c.Lines.Add(new RecallLine { Kind = RecallLineKind.Related, Target = $"{f.ItemCode} {f.ItemName}", LotNo = f.LotNo, ItemCode = f.ItemCode, Quantity = f.Produced, DocNumber = f.OrderNo });
            foreach (var l in await _db.StockLots.AsNoTracking().Include(x => x.Warehouse).Where(x => x.ItemId == fi.Id && x.LotNo == f.LotNo && x.Quantity > 0).ToListAsync())
                c.Lines.Add(new RecallLine { Kind = RecallLineKind.OnHand, Target = "Kho " + l.Warehouse?.Name, LotNo = f.LotNo, ItemCode = f.ItemCode, Quantity = l.Quantity });
            foreach (var s in await ShippedAsync(fi.Id, f.LotNo)) c.Lines.Add(new RecallLine { Kind = RecallLineKind.Shipped, Target = s.Partner, PartnerId = s.PartnerId, DocNumber = s.Doc, LotNo = f.LotNo, ItemCode = f.ItemCode, Quantity = s.Qty });
            await _holds.HoldAsync(fi.Id, f.LotNo, $"Thu hồi {c.Number}: làm từ lô {lotNo}", LotHoldSource.Manual, "Recall", c.Id);
        }
        await _db.SaveChangesAsync();
        return c;
    }

    private record Shipment(string Partner, int? PartnerId, string Doc, decimal Qty);
    private async Task<List<Shipment>> ShippedAsync(int itemId, string lot)
    {
        var moves = await _db.StockLotMoves.AsNoTracking().Where(m => m.ItemId == itemId && m.LotNo == lot && m.Quantity < 0).ToListAsync();
        var ids = moves.Select(m => m.InventoryDocId).Distinct().ToList();
        var docs = (await _db.InventoryDocs.AsNoTracking().Include(d => d.Partner).Where(d => ids.Contains(d.Id) && d.Origin == DocOrigin.Sales).ToListAsync()).ToDictionary(d => d.Id);
        return moves.Where(m => docs.ContainsKey(m.InventoryDocId)).GroupBy(m => m.InventoryDocId).Select(g => { var d = docs[g.Key]; return new Shipment(d.Partner?.Name ?? "(không rõ)", d.PartnerId, d.Number, -g.Sum(x => x.Quantity)); }).ToList();
    }

    public async Task MarkLineAsync(int lineId, bool notified, decimal returnedQty, string? note)
    {
        var l = await _db.RecallLines.Include(x => x.RecallCase).FirstOrDefaultAsync(x => x.Id == lineId) ?? throw new BusinessException("Không tìm thấy dòng thu hồi.");
        if (l.RecallCase!.Status != RecallStatus.Open) throw new BusinessException("Vụ thu hồi đã đóng.");
        if (returnedQty < 0 || returnedQty > l.Quantity) throw new BusinessException("Số lượng trả về không hợp lệ (không vượt số lượng đã giao).");
        if (returnedQty > 0 && !notified) notified = true;
        l.Notified = notified; if (notified && l.NotifiedAt == null) l.NotifiedAt = DateTime.Now; if (!notified) l.NotifiedAt = null;
        l.ReturnedQty = returnedQty; if (note != null) l.Note = note.Trim().Length > 200 ? note.Trim()[..200] : note.Trim();
        await _db.SaveChangesAsync();
    }

    /// <summary>Đóng vụ thu hồi: mọi khách đã nhận hàng phải được thông báo; lô vẫn bị giữ (xử lý tiêu hủy) hoặc được giải phóng nếu kết luận không có vấn đề</summary>
    public async Task CloseRecallAsync(int id, bool release, string outcome)
    {
        var c = await _db.RecallCases.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy vụ thu hồi.");
        if (c.Status != RecallStatus.Open) throw new BusinessException("Vụ thu hồi đã đóng.");
        if (string.IsNullOrWhiteSpace(outcome) || outcome.Trim().Length < 5) throw new BusinessException("Ghi kết luận xử lý (tiêu hủy, tái chế, giải phóng…).");
        var pending = c.Lines.Count(l => l.Kind == RecallLineKind.Shipped && !l.Notified);
        if (pending > 0) throw new BusinessException($"Còn {pending} khách đã nhận hàng chưa được thông báo.");
        if (release) await _holds.ReleaseByRefAsync("Recall", c.Id, "Kết thúc thu hồi: " + outcome.Trim());
        c.Status = RecallStatus.Closed; c.Outcome = outcome.Trim().Length > 300 ? outcome.Trim()[..300] : outcome.Trim(); c.ClosedAt = DateTime.Now;
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ kho lạnh
    public async Task<StorageZone> SaveZoneAsync(StorageZone m)
    {
        m.Name = (m.Name ?? "").Trim();
        if (m.Name.Length == 0) throw new BusinessException("Nhập tên khu.");
        if (!await _db.Warehouses.AnyAsync(w => w.Id == m.WarehouseId)) throw new BusinessException("Chọn kho.");
        if (m.MinTemp >= m.MaxTemp) throw new BusinessException("Nhiệt độ thấp nhất phải nhỏ hơn nhiệt độ cao nhất.");
        if (m.CheckEveryHours is < 1 or > 168) throw new BusinessException("Chu kỳ đo từ 1 đến 168 giờ.");
        if (m.Id == 0) _db.StorageZones.Add(m);
        else { var e = await _db.StorageZones.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy khu."); e.WarehouseId = m.WarehouseId; e.Name = m.Name; e.MinTemp = m.MinTemp; e.MaxTemp = m.MaxTemp; e.CheckEveryHours = m.CheckEveryHours; e.IsActive = m.IsActive; m = e; }
        await _db.SaveChangesAsync(); return m;
    }

    public async Task<ItemStorage> SaveItemStorageAsync(ItemStorage m)
    {
        if (!await _db.Items.AnyAsync(i => i.Id == m.ItemId)) throw new BusinessException("Chọn mặt hàng.");
        if (m.MinTemp != null && m.MaxTemp != null && m.MinTemp >= m.MaxTemp) throw new BusinessException("Nhiệt độ thấp nhất phải nhỏ hơn nhiệt độ cao nhất.");
        if (m.MinTemp == null && m.MaxTemp == null && m.ShelfLifeDays == null) throw new BusinessException("Nhập khoảng nhiệt độ hoặc hạn dùng chuẩn.");
        var e = await _db.ItemStorages.FirstOrDefaultAsync(x => x.ItemId == m.ItemId);
        if (e == null) _db.ItemStorages.Add(e = m); else { e.MinTemp = m.MinTemp; e.MaxTemp = m.MaxTemp; e.ShelfLifeDays = m.ShelfLifeDays; e.Note = m.Note; }
        await _db.SaveChangesAsync(); return e;
    }

    public async Task<TempLog> LogTempAsync(int zoneId, decimal temp, DateTime? at)
    {
        var z = await _db.StorageZones.FindAsync(zoneId) ?? throw new BusinessException("Không tìm thấy khu bảo quản.");
        if (!z.IsActive) throw new BusinessException("Khu bảo quản đã ngừng dùng.");
        if (temp is < -80 or > 80) throw new BusinessException("Nhiệt độ không hợp lệ.");
        var when = at ?? DateTime.Now; if (when > DateTime.Now.AddMinutes(5)) throw new BusinessException("Không ghi số đo ở tương lai.");
        var ok = temp >= z.MinTemp && temp <= z.MaxTemp;
        var l = new TempLog { ZoneId = zoneId, At = when, Temperature = temp, InRange = ok, RecordedBy = _user.Name, Resolved = ok };
        _db.TempLogs.Add(l); await _db.SaveChangesAsync(); return l;
    }

    /// <summary>Lô đang tồn ở kho của khu mà mặt hàng có yêu cầu nhiệt độ không chứa số đo vừa rồi</summary>
    public async Task<List<(StockLot Lot, ItemStorage Spec)>> AffectedLotsAsync(int logId)
    {
        var lg = await _db.TempLogs.Include(x => x.Zone).FirstOrDefaultAsync(x => x.Id == logId) ?? throw new BusinessException("Không tìm thấy số đo.");
        var specs = await _db.ItemStorages.AsNoTracking().ToListAsync();
        var bad = specs.Where(s => (s.MinTemp != null && lg.Temperature < s.MinTemp) || (s.MaxTemp != null && lg.Temperature > s.MaxTemp)).ToDictionary(s => s.ItemId);
        if (bad.Count == 0) return new();
        var lots = await _db.StockLots.AsNoTracking().Include(l => l.Item).Where(l => l.WarehouseId == lg.Zone!.WarehouseId && l.Quantity > 0 && bad.Keys.Contains(l.ItemId)).ToListAsync();
        return lots.Select(l => (l, bad[l.ItemId])).ToList();
    }

    public async Task<int> HoldAffectedAsync(int logId)
    {
        var lg = await _db.TempLogs.FindAsync(logId) ?? throw new BusinessException("Không tìm thấy số đo.");
        if (lg.InRange) throw new BusinessException("Số đo trong giới hạn, không có sai lệch.");
        var affected = await AffectedLotsAsync(logId); var n = 0;
        foreach (var (lot, _) in affected) { await _holds.HoldAsync(lot.ItemId, lot.LotNo, $"Kho lạnh vượt nhiệt độ ({lg.Temperature:0.#}°C lúc {lg.At:dd/MM HH:mm})", LotHoldSource.Manual, "TempExcursion", lg.Id); n++; }
        lg.HeldLots = n; await _db.SaveChangesAsync(); return n;
    }

    public async Task ResolveTempAsync(int logId, string action, bool release)
    {
        var lg = await _db.TempLogs.FindAsync(logId) ?? throw new BusinessException("Không tìm thấy số đo.");
        if (lg.InRange || lg.Resolved) throw new BusinessException("Số đo không có sai lệch cần xử lý.");
        if (string.IsNullOrWhiteSpace(action) || action.Trim().Length < 5) throw new BusinessException("Ghi hành động khắc phục (sửa máy lạnh, kiểm tra cảm quan, loại bỏ…).");
        if (release) await _holds.ReleaseByRefAsync("TempExcursion", lg.Id, "Khắc phục kho lạnh: " + action.Trim());
        lg.Action = action.Trim().Length > 300 ? action.Trim()[..300] : action.Trim(); lg.Resolved = true; await _db.SaveChangesAsync();
    }

    public async Task<List<ZoneStatus>> ZonesAsync()
    {
        var zones = await _db.StorageZones.AsNoTracking().Include(z => z.Warehouse).Where(z => z.IsActive).OrderBy(z => z.Warehouse!.Code).ThenBy(z => z.Name).ToListAsync();
        var from = DateTime.Now.AddDays(-30);
        var logs = await _db.TempLogs.AsNoTracking().Where(l => l.At >= from).ToListAsync();
        return zones.Select(z => { var zl = logs.Where(l => l.ZoneId == z.Id).ToList(); var last = zl.OrderByDescending(l => l.At).FirstOrDefault();
            return new ZoneStatus(z, last, last == null || (DateTime.Now - last.At).TotalHours > z.CheckEveryHours, zl.Count(l => !l.InRange && !l.Resolved)); }).ToList();
    }

    /// <summary>Hàng đang tồn trong kho của khu mà yêu cầu nhiệt độ của hàng không nằm trong khoảng của khu</summary>
    public async Task<List<StorageMismatch>> MismatchesAsync()
    {
        var zones = await _db.StorageZones.AsNoTracking().Where(z => z.IsActive).ToListAsync();
        var specs = await _db.ItemStorages.AsNoTracking().Include(s => s.Item).ToListAsync();
        var res = new List<StorageMismatch>();
        foreach (var z in zones)
        {
            var stock = await _db.StockLevels.AsNoTracking().Where(s => s.WarehouseId == z.WarehouseId && s.Quantity > 0).ToDictionaryAsync(s => s.ItemId, s => s.Quantity);
            foreach (var s in specs.Where(s => stock.ContainsKey(s.ItemId)))
            {
                var lo = s.MinTemp != null && z.MinTemp < s.MinTemp; var hi = s.MaxTemp != null && z.MaxTemp > s.MaxTemp;
                if (lo || hi) res.Add(new StorageMismatch(z, s.Item!, stock[s.ItemId], $"Hàng cần {(s.MinTemp?.ToString("0.#") ?? "–")}…{(s.MaxTemp?.ToString("0.#") ?? "–")}°C, khu giữ {z.MinTemp:0.#}…{z.MaxTemp:0.#}°C"));
            }
        }
        return res;
    }

    // ------------------------------------------------------------------ hiệu suất
    public async Task<YieldStandard> SaveStandardAsync(YieldStandard m)
    {
        if (!await _db.Items.AnyAsync(i => i.Id == m.ItemId)) throw new BusinessException("Chọn thành phẩm.");
        if (m.StdYieldPct is <= 0 or > 100) throw new BusinessException("Tỷ lệ thu hồi chuẩn từ 1 đến 100%.");
        if (m.TolerancePct is < 0 or > 50) throw new BusinessException("Dung sai từ 0 đến 50 điểm phần trăm.");
        var e = await _db.YieldStandards.FirstOrDefaultAsync(x => x.ItemId == m.ItemId);
        if (e == null) _db.YieldStandards.Add(e = m); else { e.StdYieldPct = m.StdYieldPct; e.TolerancePct = m.TolerancePct; e.ByProductItemId = m.ByProductItemId; }
        await _db.SaveChangesAsync(); return e;
    }

    /// <summary>Ghi hiệu suất lệnh sản xuất; sản phẩm phụ (nếu có định mức) sinh phiếu nhập kho nháp để thủ kho định giá và ghi sổ</summary>
    public async Task<YieldRecord> RecordYieldAsync(int orderId, decimal input, decimal output, decimal byProduct, string? note)
    {
        var po = await _db.ProductionOrders.Include(p => p.Item).FirstOrDefaultAsync(p => p.Id == orderId) ?? throw new BusinessException("Không tìm thấy lệnh sản xuất.");
        if (input <= 0) throw new BusinessException("Nhập lượng nguyên liệu đưa vào.");
        if (output < 0 || byProduct < 0) throw new BusinessException("Số lượng không được âm.");
        if (output + byProduct > input) throw new BusinessException("Thành phẩm và sản phẩm phụ không thể lớn hơn nguyên liệu đưa vào.");
        if (await _db.YieldRecords.AnyAsync(y => y.ProductionOrderId == orderId)) throw new BusinessException("Lệnh này đã có bản ghi hiệu suất.");
        var std = await _db.YieldStandards.AsNoTracking().FirstOrDefaultAsync(s => s.ItemId == po.ItemId);
        if (byProduct > 0 && std?.ByProductItemId == null) throw new BusinessException("Thành phẩm chưa khai báo sản phẩm phụ trong định mức hiệu suất.");
        var y = new YieldRecord { ProductionOrderId = orderId, InputQty = input, OutputQty = output, ByProductQty = byProduct, ByProductItemId = byProduct > 0 ? std!.ByProductItemId : null, Note = note, CreatedBy = _user.Name };
        if (byProduct > 0 && po.FinishedWarehouseId != null)
        {
            var d = new InventoryDoc { Type = InvDocType.Receipt, Origin = DocOrigin.Production, OriginRef = po.Number, OriginId = po.Id, Date = DateTime.Today, WarehouseId = po.FinishedWarehouseId.Value,
                Reason = $"Nhập sản phẩm phụ từ lệnh {po.Number}", Number = await _inv.NextNumberAsync(InvDocType.Receipt, DateTime.Today), CreatedById = _user.Id };
            d.Lines.Add(new InventoryDocLine { ItemId = std!.ByProductItemId!.Value, Quantity = byProduct, UnitCost = 0 });
            _db.InventoryDocs.Add(d); await _db.SaveChangesAsync(); y.ReceiptDocId = d.Id;
        }
        _db.YieldRecords.Add(y); await _db.SaveChangesAsync(); return y;
    }

    public async Task<(List<YieldRow> Rows, List<YieldSummary> Summary)> YieldReportAsync(DateTime from, DateTime to)
    {
        var recs = await _db.YieldRecords.AsNoTracking().Include(y => y.ProductionOrder).ThenInclude(p => p!.Item).Where(y => y.Date >= from.Date && y.Date <= to.Date).OrderByDescending(y => y.Date).ThenByDescending(y => y.Id).ToListAsync();
        var stds = await _db.YieldStandards.AsNoTracking().ToDictionaryAsync(s => s.ItemId);
        var rows = recs.Select(r => { stds.TryGetValue(r.ProductionOrder!.ItemId, out var s); return new YieldRow(r, s, s != null && r.YieldPct < s.StdYieldPct - s.TolerancePct); }).ToList();
        var sum = recs.GroupBy(r => r.ProductionOrder!.Item!).Select(g => { var inp = g.Sum(x => x.InputQty); var o = g.Sum(x => x.OutputQty); stds.TryGetValue(g.Key.Id, out var s);
            return new YieldSummary(g.Key, g.Count(), inp, o, g.Sum(x => x.ByProductQty), g.Sum(x => x.WasteQty), inp == 0 ? 0 : Math.Round(o * 100 / inp, 1), s?.StdYieldPct); }).OrderBy(x => x.Item.Code).ToList();
        return (rows, sum);
    }
}
