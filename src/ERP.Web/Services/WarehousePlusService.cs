using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Kho nâng cao: lấy hàng theo đợt (gom nhiều phiếu xuất, đi theo thứ tự vị trí), cross-dock (hàng nhập chuyển thẳng ra xuất) và đóng gói kiện có mã SSCC để in tem</summary>
public class WarehousePlusService
{
    private readonly ErpDbContext _db; private readonly StockCenterService _stock; private readonly CurrentUser _user;
    public WarehousePlusService(ErpDbContext db, StockCenterService stock, CurrentUser user) { _db = db; _stock = stock; _user = user; }

    public record WaveRow(string Bin, int ItemId, string Item, string? Lot, decimal Quantity, string Docs, bool Done, int[] TaskIds);
    public record PackProgress(int ItemId, string Item, decimal DocQty, decimal Packed) { public decimal Remaining => DocQty - Packed; }

    // ------------------------------------------------------------------ lấy hàng theo đợt
    public async Task<PickWave> CreateWaveAsync(int warehouseId, IEnumerable<int> docIds, string? note)
    {
        var ids = docIds.Distinct().ToList();
        if (ids.Count == 0) throw new BusinessException("Chọn ít nhất một phiếu xuất.");
        var docs = await _db.InventoryDocs.Where(d => ids.Contains(d.Id)).ToListAsync();
        if (docs.Count != ids.Count) throw new BusinessException("Không tìm thấy phiếu kho đã chọn.");
        foreach (var d in docs)
        {
            if (d.WarehouseId != warehouseId) throw new BusinessException($"Phiếu {d.Number} không thuộc kho của đợt.");
            if (d.Status != DocStatus.Draft || d.Type is not (InvDocType.Issue or InvDocType.Transfer)) throw new BusinessException($"Phiếu {d.Number} phải là phiếu xuất / chuyển đi còn nháp.");
            if (await _db.PickWaveDocs.AnyAsync(w => w.InventoryDocId == d.Id && w.PickWave!.Status == WaveStatus.Open)) throw new BusinessException($"Phiếu {d.Number} đã nằm trong một đợt lấy hàng đang soạn.");
        }
        var wave = new PickWave { WarehouseId = warehouseId, Note = note, CreatedBy = _user.Name, BranchId = docs[0].BranchId };
        wave.Number = await DocNumbers.NextAsync(_db.PickWaves.Select(w => w.Number), "SL", DateTime.Today);
        foreach (var d in docs) wave.Docs.Add(new PickWaveDoc { InventoryDocId = d.Id });
        _db.PickWaves.Add(wave); await _db.SaveChangesAsync();
        var made = 0; foreach (var d in docs) made += await _stock.GenerateTasksAsync(d.Id);
        if (made == 0) throw new BusinessException("Các phiếu đã chọn không có dòng nào cần lấy hàng (đã có công việc hoặc hàng đã dành cho cross-dock).");
        return wave;
    }

    /// <summary>Danh sách soạn hàng gộp: cùng vị trí, mặt hàng, lô của nhiều phiếu thành một dòng, sắp theo mã vị trí để đi một lượt</summary>
    public async Task<List<WaveRow>> PickListAsync(int waveId)
    {
        var docIds = await _db.PickWaveDocs.Where(w => w.PickWaveId == waveId).Select(w => w.InventoryDocId).ToListAsync();
        var tasks = await _db.WarehouseTasks.AsNoTracking().Include(t => t.Item).Include(t => t.FromBin).Include(t => t.InventoryDoc)
            .Where(t => t.Kind == WhTaskKind.Pick && t.InventoryDocId != null && docIds.Contains(t.InventoryDocId.Value) && t.Status != WhTaskStatus.Cancelled).ToListAsync();
        return tasks.GroupBy(t => new { t.FromBinId, t.ItemId, t.LotNo })
            .Select(g => new WaveRow(g.First().FromBin?.Code ?? "", g.Key.ItemId, $"{g.First().Item!.Code} {g.First().Item!.Name}", g.Key.LotNo, g.Sum(x => x.Quantity),
                string.Join(", ", g.Select(x => x.InventoryDoc!.Number).Distinct()), g.All(x => x.Status == WhTaskStatus.Done), g.Select(x => x.Id).ToArray()))
            .OrderBy(r => r.Bin == "").ThenBy(r => r.Bin, StringComparer.Ordinal).ThenBy(r => r.Item, StringComparer.Ordinal).ToList();
    }

    public async Task CompleteWaveAsync(int waveId)
    {
        var wave = await _db.PickWaves.FirstOrDefaultAsync(w => w.Id == waveId) ?? throw new BusinessException("Không tìm thấy đợt lấy hàng.");
        if (wave.Status != WaveStatus.Open) throw new BusinessException("Đợt lấy hàng đã hoàn thành hoặc đã hủy.");
        foreach (var id in await WaveTaskIds(waveId, WhTaskStatus.Open)) await _stock.ConfirmTaskAsync(id, null, null);
        wave.Status = WaveStatus.Done; wave.DoneAt = DateTime.Now; await _db.SaveChangesAsync();
    }

    public async Task CancelWaveAsync(int waveId)
    {
        var wave = await _db.PickWaves.FirstOrDefaultAsync(w => w.Id == waveId) ?? throw new BusinessException("Không tìm thấy đợt lấy hàng.");
        if (wave.Status != WaveStatus.Open) throw new BusinessException("Chỉ hủy được đợt đang soạn.");
        foreach (var id in await WaveTaskIds(waveId, WhTaskStatus.Open)) await _stock.CancelTaskAsync(id);
        wave.Status = WaveStatus.Cancelled; await _db.SaveChangesAsync();
    }

    private Task<List<int>> WaveTaskIds(int waveId, WhTaskStatus status) =>
        (from t in _db.WarehouseTasks join w in _db.PickWaveDocs on t.InventoryDocId equals (int?)w.InventoryDocId
         where w.PickWaveId == waveId && t.Kind == WhTaskKind.Pick && t.Status == status select t.Id).ToListAsync();

    // ------------------------------------------------------------------ cross-dock
    private async Task<decimal> DocQty(int docId, int itemId) => await _db.InventoryDocLines.Where(l => l.InventoryDocId == docId && l.ItemId == itemId).SumAsync(l => (decimal?)l.Quantity) ?? 0;

    public async Task<CrossDock> CreateCrossDockAsync(int receiptDocId, int issueDocId, int itemId, decimal qty, string? note)
    {
        if (qty <= 0) throw new BusinessException("Nhập số lượng lớn hơn 0.");
        var rc = await _db.InventoryDocs.FindAsync(receiptDocId) ?? throw new BusinessException("Không tìm thấy phiếu nhập.");
        var iss = await _db.InventoryDocs.FindAsync(issueDocId) ?? throw new BusinessException("Không tìm thấy phiếu xuất.");
        if (rc.Type != InvDocType.Receipt || rc.Status != DocStatus.Posted) throw new BusinessException("Phiếu nhập phải đã ghi sổ (hàng đã về đến cửa kho).");
        if (iss.Type != InvDocType.Issue || iss.Status != DocStatus.Draft) throw new BusinessException("Phiếu xuất phải còn nháp.");
        if (rc.WarehouseId != iss.WarehouseId) throw new BusinessException("Phiếu nhập và phiếu xuất phải cùng kho.");
        var rcQty = await DocQty(rc.Id, itemId); var isQty = await DocQty(iss.Id, itemId);
        if (rcQty <= 0 || isQty <= 0) throw new BusinessException("Mặt hàng phải có trên cả phiếu nhập và phiếu xuất.");
        var usedRc = await _db.CrossDocks.Where(c => c.ReceiptDocId == rc.Id && c.ItemId == itemId && c.Status != CrossDockStatus.Cancelled).SumAsync(c => (decimal?)c.Quantity) ?? 0;
        var usedIs = await _db.CrossDocks.Where(c => c.IssueDocId == iss.Id && c.ItemId == itemId && c.Status != CrossDockStatus.Cancelled).SumAsync(c => (decimal?)c.Quantity) ?? 0;
        if (qty > rcQty - usedRc) throw new BusinessException($"Phiếu nhập chỉ còn {(rcQty - usedRc):0.##} chưa dành cho cross-dock.");
        if (qty > isQty - usedIs) throw new BusinessException($"Phiếu xuất chỉ còn cần {(isQty - usedIs):0.##}.");
        var c = new CrossDock { WarehouseId = rc.WarehouseId, ItemId = itemId, Quantity = qty, ReceiptDocId = rc.Id, IssueDocId = iss.Id, Note = note, CreatedBy = _user.Name, BranchId = rc.BranchId };
        c.Number = await DocNumbers.NextAsync(_db.CrossDocks.Select(x => x.Number), "CD", DateTime.Today);
        _db.CrossDocks.Add(c); await _db.SaveChangesAsync(); return c;
    }

    /// <summary>Hoàn tất khi phiếu xuất đã ghi sổ: hàng đã đi thẳng từ cửa nhập ra cửa xuất, không qua vị trí lưu kho</summary>
    public async Task CompleteCrossDockAsync(int id)
    {
        var c = await _db.CrossDocks.Include(x => x.IssueDoc).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy lệnh cross-dock.");
        if (c.Status != CrossDockStatus.Planned) throw new BusinessException("Lệnh đã hoàn tất hoặc đã hủy.");
        if (c.IssueDoc!.Status != DocStatus.Posted) throw new BusinessException("Ghi sổ phiếu xuất trước khi hoàn tất cross-dock.");
        c.Status = CrossDockStatus.Done; c.DoneAt = DateTime.Now; await _db.SaveChangesAsync();
    }

    public async Task CancelCrossDockAsync(int id)
    {
        var c = await _db.CrossDocks.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lệnh cross-dock.");
        if (c.Status != CrossDockStatus.Planned) throw new BusinessException("Chỉ hủy được lệnh đang chờ.");
        c.Status = CrossDockStatus.Cancelled; await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ đóng gói
    public async Task<PackUnit> CreatePackAsync(int docId, PackKind kind, decimal weightKg, string? note)
    {
        var doc = await _db.InventoryDocs.FindAsync(docId) ?? throw new BusinessException("Không tìm thấy phiếu xuất.");
        if (doc.Type != InvDocType.Issue || doc.Status == DocStatus.Cancelled) throw new BusinessException("Chỉ đóng gói cho phiếu xuất chưa hủy.");
        if (weightKg < 0) throw new BusinessException("Trọng lượng không hợp lệ.");
        var p = new PackUnit { InventoryDocId = docId, Kind = kind, WeightKg = weightKg, Note = note, CreatedBy = _user.Name, BranchId = doc.BranchId, Code = await NextSsccAsync() };
        _db.PackUnits.Add(p); await _db.SaveChangesAsync(); return p;
    }

    /// <summary>SSCC-18: chữ số mở rộng + tiền tố + số thứ tự 9 số + số kiểm tra (modulo 10 theo GS1)</summary>
    private async Task<string> NextSsccAsync()
    {
        var codes = await _db.PackUnits.Select(p => p.Code).ToListAsync();
        var max = codes.Where(c => c.Length == 18 && long.TryParse(c.Substring(8, 9), out _)).Select(c => long.Parse(c.Substring(8, 9))).DefaultIfEmpty(0).Max();
        var body = "08930000" + (max + 1).ToString("000000000");
        int sum = 0; for (var i = 0; i < 17; i++) sum += (body[i] - '0') * (i % 2 == 0 ? 3 : 1);
        return body + ((10 - sum % 10) % 10);
    }

    public async Task<List<PackProgress>> ProgressAsync(int docId)
    {
        var lines = await _db.InventoryDocLines.AsNoTracking().Include(l => l.Item).Where(l => l.InventoryDocId == docId).ToListAsync();
        var packed = await (from l in _db.PackLines join p in _db.PackUnits on l.PackUnitId equals p.Id where p.InventoryDocId == docId && p.Status != PackStatus.Cancelled
                            group l by l.ItemId into g select new { g.Key, Qty = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty);
        return lines.GroupBy(l => l.ItemId).Select(g => new PackProgress(g.Key, $"{g.First().Item!.Code} {g.First().Item!.Name}", g.Sum(x => x.Quantity), packed.GetValueOrDefault(g.Key))).ToList();
    }

    public async Task AddPackLineAsync(int packId, int itemId, decimal qty)
    {
        var p = await _db.PackUnits.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == packId) ?? throw new BusinessException("Không tìm thấy kiện hàng.");
        if (p.Status != PackStatus.Open) throw new BusinessException("Kiện đã niêm phong hoặc đã hủy.");
        if (qty <= 0) throw new BusinessException("Nhập số lượng lớn hơn 0.");
        var row = (await ProgressAsync(p.InventoryDocId)).FirstOrDefault(r => r.ItemId == itemId) ?? throw new BusinessException("Mặt hàng không có trên phiếu xuất.");
        if (qty > row.Remaining) throw new BusinessException($"Phiếu xuất chỉ còn {row.Remaining:0.##} chưa đóng gói cho mặt hàng này.");
        var line = p.Lines.FirstOrDefault(l => l.ItemId == itemId);
        if (line == null) _db.PackLines.Add(new PackLine { PackUnitId = p.Id, ItemId = itemId, Quantity = qty }); else line.Quantity += qty;
        await _db.SaveChangesAsync();
    }

    public async Task RemovePackLineAsync(int lineId)
    {
        var l = await _db.PackLines.Include(x => x.PackUnit).FirstOrDefaultAsync(x => x.Id == lineId) ?? throw new BusinessException("Không tìm thấy dòng.");
        if (l.PackUnit!.Status != PackStatus.Open) throw new BusinessException("Kiện đã niêm phong hoặc đã hủy.");
        _db.PackLines.Remove(l); await _db.SaveChangesAsync();
    }

    public async Task SealPackAsync(int packId)
    {
        var p = await _db.PackUnits.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == packId) ?? throw new BusinessException("Không tìm thấy kiện hàng.");
        if (p.Status != PackStatus.Open) throw new BusinessException("Kiện đã niêm phong hoặc đã hủy.");
        if (p.Lines.Count == 0) throw new BusinessException("Kiện chưa có hàng.");
        p.Status = PackStatus.Sealed; await _db.SaveChangesAsync();
    }

    public async Task CancelPackAsync(int packId)
    {
        var p = await _db.PackUnits.FindAsync(packId) ?? throw new BusinessException("Không tìm thấy kiện hàng.");
        if (p.Status == PackStatus.Cancelled) throw new BusinessException("Kiện đã hủy.");
        p.Status = PackStatus.Cancelled; await _db.SaveChangesAsync();
    }
}
