using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

/// <summary>Quản lý kho nâng cao: yêu cầu kho, cất hàng / lấy hàng, lịch sử vị trí, giá trung bình tháng, bàn giao ca, các báo cáo nhập xuất tồn</summary>
public class StockCenterService
{
    private readonly ErpDbContext _db; private readonly InventoryService _inv; private readonly StocktakeService _st; private readonly SettingsService _set; private readonly CurrentUser _user;
    public StockCenterService(ErpDbContext db, InventoryService inv, StocktakeService st, SettingsService set, CurrentUser user) { _db = db; _inv = inv; _st = st; _set = set; _user = user; }

    // ------------------------------------------------------------------ tham số
    public async Task<int> SlowDaysAsync() => Math.Max(1, (int)await _set.DecAsync("Inventory.SlowMovingDays", 90));
    public Task<bool> ApprovalRequiredAsync() => _set.BoolAsync("Inventory.RequestApproval", true);
    public async Task<string> PickStrategyAsync() => (await _set.GetAsync("Inventory.PickStrategy", "fefo")).ToLowerInvariant() == "fifo" ? "fifo" : "fefo";

    // ------------------------------------------------------------------ yêu cầu kho
    public record RequestLineInput(int ItemId, decimal Quantity, string? LotNo, string? Note);

    public async Task<WarehouseRequest> CreateRequestAsync(WarehouseRequest r, IEnumerable<RequestLineInput> lines)
    {
        var list = lines.Where(l => l.ItemId > 0 && l.Quantity != 0).ToList();
        if (r.WarehouseId <= 0 || await _db.Warehouses.FindAsync(r.WarehouseId) == null) throw new BusinessException("Chọn kho.");
        if (r.Type == WhRequestType.Transfer && (r.ToWarehouseId == null || r.ToWarehouseId == r.WarehouseId)) throw new BusinessException("Chọn kho nhận khác kho xuất.");
        if (r.Type != WhRequestType.Stocktake)
        {
            if (list.Count == 0) throw new BusinessException("Nhập ít nhất một dòng hàng.");
            if (list.Any(l => l.Quantity <= 0)) throw new BusinessException("Số lượng phải lớn hơn 0.");
            var ids = list.Select(l => l.ItemId).Distinct().ToList();
            var items = await _db.Items.Where(i => ids.Contains(i.Id)).ToListAsync();
            if (items.Count != ids.Count || items.Any(i => !i.IsStocked)) throw new BusinessException("Chỉ yêu cầu hàng hóa có quản lý tồn kho.");
        }
        if (r.Type != WhRequestType.Transfer) r.ToWarehouseId = null;
        r.Date = r.Date.Date; r.RequestedBy = _user.Name; r.Status = await ApprovalRequiredAsync() ? WhRequestStatus.Pending : WhRequestStatus.Approved;
        var prefix = r.Type switch { WhRequestType.Receipt => "YCN", WhRequestType.Issue => "YCX", WhRequestType.Transfer => "YCC", _ => "YCK" };
        r.Number = await DocNumbers.NextAsync(_db.WarehouseRequests.Select(x => x.Number), prefix, r.Date);
        foreach (var l in list) r.Lines.Add(new WarehouseRequestLine { ItemId = l.ItemId, Quantity = l.Quantity, LotNo = string.IsNullOrWhiteSpace(l.LotNo) ? null : l.LotNo.Trim(), Note = l.Note });
        _db.WarehouseRequests.Add(r); await _db.SaveChangesAsync();
        return r;
    }

    public async Task DecideAsync(int id, bool approve, string? note)
    {
        var r = await _db.WarehouseRequests.FindAsync(id) ?? throw new BusinessException("Không tìm thấy yêu cầu.");
        if (r.Status != WhRequestStatus.Pending) throw new BusinessException("Yêu cầu không ở trạng thái chờ duyệt.");
        if (!approve && string.IsNullOrWhiteSpace(note)) throw new BusinessException("Nhập lý do từ chối.");
        r.Status = approve ? WhRequestStatus.Approved : WhRequestStatus.Rejected; r.DecidedBy = _user.Name; r.DecidedAt = DateTime.Now; r.DecisionNote = note;
        await _db.SaveChangesAsync();
    }

    public async Task CancelRequestAsync(int id)
    {
        var r = await _db.WarehouseRequests.FindAsync(id) ?? throw new BusinessException("Không tìm thấy yêu cầu.");
        if (r.Status is WhRequestStatus.Fulfilled or WhRequestStatus.Cancelled) throw new BusinessException("Yêu cầu đã thực hiện hoặc đã hủy.");
        r.Status = WhRequestStatus.Cancelled; await _db.SaveChangesAsync();
    }

    /// <summary>Thực hiện yêu cầu đã duyệt: nhập / xuất / chuyển kho → tạo phiếu kho nháp để kho hoàn thiện và ghi sổ; kiểm kê → lập đợt kiểm kê</summary>
    public async Task<WarehouseRequest> FulfillAsync(int id)
    {
        var r = await _db.WarehouseRequests.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy yêu cầu.");
        if (r.Status != WhRequestStatus.Approved) throw new BusinessException("Chỉ thực hiện yêu cầu đã được duyệt.");
        if (r.Type == WhRequestType.Stocktake)
        {
            var st = await _st.CreateAsync(r.WarehouseId, DateTime.Today, null, $"Theo yêu cầu {r.Number}" + (string.IsNullOrWhiteSpace(r.Reason) ? "" : ": " + r.Reason));
            r.ResultStocktakeId = st.Id;
        }
        else
        {
            var type = r.Type switch { WhRequestType.Receipt => InvDocType.Receipt, WhRequestType.Issue => InvDocType.Issue, _ => InvDocType.Transfer };
            var ids = r.Lines.Select(l => l.ItemId).ToList();
            var items = await _db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
            var doc = new InventoryDoc { Type = type, Date = DateTime.Today, WarehouseId = r.WarehouseId, ToWarehouseId = r.Type == WhRequestType.Transfer ? r.ToWarehouseId : null, PartnerId = r.PartnerId,
                Reason = $"Theo yêu cầu {r.Number}" + (string.IsNullOrWhiteSpace(r.Reason) ? "" : ": " + r.Reason), Origin = DocOrigin.Manual, OriginRef = r.Number, CreatedById = _user.Id, Status = DocStatus.Draft, Number = await _inv.NextNumberAsync(type, DateTime.Today) };
            foreach (var l in r.Lines) doc.Lines.Add(new InventoryDocLine { ItemId = l.ItemId, Quantity = l.Quantity, LotNo = l.LotNo, UnitCost = type == InvDocType.Receipt ? items[l.ItemId].AvgCost : 0 });
            _db.InventoryDocs.Add(doc); await _db.SaveChangesAsync();
            r.ResultDocId = doc.Id;
        }
        r.Status = WhRequestStatus.Fulfilled; await _db.SaveChangesAsync();
        return r;
    }

    // ------------------------------------------------------------------ cất hàng / lấy hàng
    private async Task<decimal> UnassignedAsync(int itemId, int warehouseId)
    {
        var level = await _db.StockLevels.Where(s => s.ItemId == itemId && s.WarehouseId == warehouseId).SumAsync(s => (decimal?)s.Quantity) ?? 0;
        var inBins = await _db.StockBins.Where(s => s.ItemId == itemId && s.WarehouseId == warehouseId).SumAsync(s => (decimal?)s.Quantity) ?? 0;
        return level - inBins;
    }

    /// <summary>Gợi ý vị trí cất: vị trí đang chứa cùng mặt hàng (nhiều nhất) → vị trí còn trống → vị trí đầu tiên theo mã</summary>
    public async Task<int?> SuggestPutawayBinAsync(int itemId, int warehouseId)
    {
        var same = await _db.StockBins.Where(s => s.ItemId == itemId && s.WarehouseId == warehouseId && s.Quantity > 0).OrderByDescending(s => s.Quantity).Select(s => (int?)s.BinId).FirstOrDefaultAsync();
        if (same != null) return same;
        var empty = await _db.BinLocations.Where(b => b.WarehouseId == warehouseId && b.IsActive && !_db.StockBins.Any(s => s.BinId == b.Id && s.Quantity > 0)).OrderBy(b => b.Code).Select(b => (int?)b.Id).FirstOrDefaultAsync();
        return empty ?? await _db.BinLocations.Where(b => b.WarehouseId == warehouseId && b.IsActive).OrderBy(b => b.Code).Select(b => (int?)b.Id).FirstOrDefaultAsync();
    }

    /// <summary>Tạo công việc từ phiếu kho: phiếu nhập / chuyển đến đã ghi sổ → cất hàng; phiếu xuất / chuyển đi nháp → lấy hàng</summary>
    public async Task<int> GenerateTasksAsync(int docId)
    {
        var doc = await _db.InventoryDocs.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == docId) ?? throw new BusinessException("Không tìm thấy phiếu kho.");
        var kind = doc.Status == DocStatus.Posted && doc.Type is InvDocType.Receipt or InvDocType.Transfer ? WhTaskKind.Putaway
            : doc.Status == DocStatus.Draft && doc.Type is InvDocType.Issue or InvDocType.Transfer ? WhTaskKind.Pick
            : throw new BusinessException("Cất hàng tạo từ phiếu nhập / chuyển đến đã ghi sổ; lấy hàng tạo từ phiếu xuất / chuyển đi còn nháp.");
        var created = 0; var strategy = await PickStrategyAsync();
        foreach (var l in doc.Lines.Where(x => x.Quantity > 0))
        {
            if (await _db.WarehouseTasks.AnyAsync(t => t.InventoryDocLineId == l.Id && t.Status == WhTaskStatus.Open)) continue;
            var item = await _db.Items.FindAsync(l.ItemId); if (item == null || !item.IsStocked) continue;
            var t = new WarehouseTask { Kind = kind, ItemId = l.ItemId, LotNo = l.LotNo, InventoryDocId = doc.Id, InventoryDocLineId = l.Id, CreatedBy = _user.Name, BranchId = doc.BranchId };
            if (kind == WhTaskKind.Putaway)
            {
                t.WarehouseId = doc.Type == InvDocType.Transfer ? doc.ToWarehouseId!.Value : doc.WarehouseId;
                if ((doc.Type == InvDocType.Transfer ? l.ToBinId : l.BinId) != null) continue;   // đã chỉ định vị trí ngay khi lập phiếu
                var pending = await _db.WarehouseTasks.Where(x => x.Kind == WhTaskKind.Putaway && x.Status == WhTaskStatus.Open && x.ItemId == l.ItemId && x.WarehouseId == t.WarehouseId).SumAsync(x => (decimal?)x.Quantity) ?? 0;
                var dockReserved = await _db.CrossDocks.Where(c => c.ReceiptDocId == doc.Id && c.ItemId == l.ItemId && c.Status == CrossDockStatus.Planned).SumAsync(c => (decimal?)c.Quantity) ?? 0;   // phần dành cho cross-dock không cất vào kho
                t.Quantity = Math.Min(l.Quantity - dockReserved, await UnassignedAsync(l.ItemId, t.WarehouseId) - pending);
                if (t.Quantity <= 0) continue;
                t.ToBinId = await SuggestPutawayBinAsync(l.ItemId, t.WarehouseId);
            }
            else
            {
                t.WarehouseId = doc.WarehouseId;
                var dockOut = await _db.CrossDocks.Where(c => c.IssueDocId == doc.Id && c.ItemId == l.ItemId && c.Status == CrossDockStatus.Planned).SumAsync(c => (decimal?)c.Quantity) ?? 0;   // phần chuyển thẳng từ cửa nhập, không lấy từ vị trí
                t.Quantity = l.Quantity - dockOut; if (t.Quantity <= 0) continue;
                var cand = await _db.StockBins.Where(s => s.ItemId == l.ItemId && s.WarehouseId == t.WarehouseId && s.Quantity > 0).OrderByDescending(s => s.Quantity).ToListAsync();
                t.FromBinId = (cand.FirstOrDefault(s => s.Quantity >= l.Quantity) ?? cand.FirstOrDefault())?.BinId;
                if (t.LotNo == null && StockTracker.IsTracked(item))
                {
                    var lots = _db.StockLots.Where(s => s.ItemId == l.ItemId && s.WarehouseId == t.WarehouseId && s.Quantity > 0);
                    var ordered = strategy == "fefo" ? lots.OrderBy(s => s.ExpiryDate == null).ThenBy(s => s.ExpiryDate).ThenBy(s => s.ReceivedDate) : lots.OrderBy(s => s.ReceivedDate);
                    var all = await ordered.ToListAsync(); t.LotNo = (all.FirstOrDefault(s => s.Quantity >= l.Quantity) ?? all.FirstOrDefault())?.LotNo;
                }
            }
            t.Number = await DocNumbers.NextAsync(_db.WarehouseTasks.Select(x => x.Number), kind == WhTaskKind.Putaway ? "CH" : "LH", DateTime.Today);
            _db.WarehouseTasks.Add(t); await _db.SaveChangesAsync(); created++;
        }
        return created;
    }

    public async Task ConfirmTaskAsync(int taskId, int? binId, string? note)
    {
        var t = await _db.WarehouseTasks.FirstOrDefaultAsync(x => x.Id == taskId) ?? throw new BusinessException("Không tìm thấy công việc.");
        if (t.Status != WhTaskStatus.Open) throw new BusinessException("Công việc đã hoàn thành hoặc đã hủy.");
        var bin = binId ?? (t.Kind == WhTaskKind.Putaway ? t.ToBinId : t.FromBinId);
        if (bin != null)
        {
            var b = await _db.BinLocations.FindAsync(bin); if (b == null || b.WarehouseId != t.WarehouseId) throw new BusinessException("Vị trí không thuộc kho của công việc.");
        }
        if (t.Kind == WhTaskKind.Putaway)
        {
            if (bin == null) throw new BusinessException("Chọn vị trí cất hàng.");
            if (await UnassignedAsync(t.ItemId, t.WarehouseId) < t.Quantity) throw new BusinessException("Phần hàng chưa gán vị trí không còn đủ số lượng cất (đã được cất hoặc xuất đi).");
            var dst = await _db.StockBins.FirstOrDefaultAsync(s => s.ItemId == t.ItemId && s.WarehouseId == t.WarehouseId && s.BinId == bin);
            if (dst == null) _db.StockBins.Add(dst = new StockBin { ItemId = t.ItemId, WarehouseId = t.WarehouseId, BinId = bin.Value });
            dst.Quantity += t.Quantity; t.ToBinId = bin;
            _db.BinMoveLogs.Add(new BinMoveLog { ItemId = t.ItemId, WarehouseId = t.WarehouseId, LotNo = t.LotNo, ToBinId = bin, Quantity = t.Quantity, Source = t.Number, CreatedBy = _user.Name });
        }
        else
        {
            t.FromBinId = bin;
            if (t.InventoryDocLineId != null)
            {
                var line = await _db.InventoryDocLines.Include(l => l.InventoryDoc).FirstOrDefaultAsync(l => l.Id == t.InventoryDocLineId);
                if (line?.InventoryDoc?.Status == DocStatus.Cancelled) throw new BusinessException("Phiếu xuất đã hủy.");
                if (line?.InventoryDoc?.Status == DocStatus.Draft) { if (bin != null) line.BinId = bin; if (t.LotNo != null) line.LotNo = t.LotNo; }   // phiếu nháp: ghi vị trí / lô đã lấy để khi ghi sổ trừ đúng vị trí
            }
        }
        t.Status = WhTaskStatus.Done; t.DoneAt = DateTime.Now; t.DoneBy = _user.Name; if (!string.IsNullOrWhiteSpace(note)) t.Note = note;
        await _db.SaveChangesAsync();
    }

    public async Task CancelTaskAsync(int taskId)
    {
        var t = await _db.WarehouseTasks.FindAsync(taskId) ?? throw new BusinessException("Không tìm thấy công việc.");
        if (t.Status != WhTaskStatus.Open) throw new BusinessException("Chỉ hủy được công việc đang chờ.");
        t.Status = WhTaskStatus.Cancelled; await _db.SaveChangesAsync();
    }

    public async Task LogBinMoveAsync(int itemId, int warehouseId, int? from, int? to, decimal qty, string source)
    {
        _db.BinMoveLogs.Add(new BinMoveLog { ItemId = itemId, WarehouseId = warehouseId, FromBinId = from, ToBinId = to, Quantity = qty, Source = source, CreatedBy = _user.Name });
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ job giá trung bình tháng
    /// <summary>Tính giá bình quân gia quyền theo tháng của từng mặt hàng (toàn công ty, không tính chuyển kho) và so với giá xuất đã ghi sổ trong tháng</summary>
    public async Task<AvgCostRun> RunAvgCostJobAsync(int year, int month)
    {
        if (month is < 1 or > 12) throw new BusinessException("Tháng không hợp lệ.");
        var start = new DateTime(year, month, 1); var end = start.AddMonths(1).AddDays(-1);
        if (end > DateTime.Today) throw new BusinessException("Chỉ chạy cho tháng đã kết thúc.");
        foreach (var old in await _db.AvgCostRuns.Where(r => r.Year == year && r.Month == month).ToListAsync())
        {
            await _db.AvgCostLines.Where(l => l.AvgCostRunId == old.Id).ExecuteDeleteAsync(); _db.AvgCostRuns.Remove(old);
        }
        var moves = await (from m in _db.StockMoves.AsNoTracking() join d in _db.InventoryDocs.AsNoTracking() on m.InventoryDocId equals d.Id where m.Date <= end && d.Type != InvDocType.Transfer
                           select new { m.ItemId, m.Date, m.Quantity, m.Amount }).ToListAsync();
        var items = await _db.Items.AsNoTracking().Where(i => i.Type != ItemType.Service).ToDictionaryAsync(i => i.Id);
        var run = new AvgCostRun { Year = year, Month = month, CreatedBy = _user.Name };
        _db.AvgCostRuns.Add(run); await _db.SaveChangesAsync();
        foreach (var g in moves.GroupBy(m => m.ItemId))
        {
            if (!items.TryGetValue(g.Key, out var it)) continue;
            var op = g.Where(m => m.Date < start).ToList(); var cur = g.Where(m => m.Date >= start).ToList();
            if (!cur.Any()) continue;
            decimal oq = op.Sum(m => m.Quantity), ov = op.Sum(m => m.Amount), iq = cur.Where(m => m.Quantity > 0).Sum(m => m.Quantity), iv = cur.Where(m => m.Quantity > 0).Sum(m => m.Amount);
            decimal xq = -cur.Where(m => m.Quantity < 0).Sum(m => m.Quantity), xb = -cur.Where(m => m.Quantity < 0).Sum(m => m.Amount);
            if (oq < 0) { oq = 0; ov = 0; }
            var avg = oq + iq > 0 ? Math.Round((ov + iv) / (oq + iq), 2) : it.AvgCost;
            var line = new AvgCostLine { AvgCostRunId = run.Id, ItemId = g.Key, OpeningQty = oq, OpeningValue = ov, InQty = iq, InValue = iv, AvgCost = avg, IssueQty = xq, IssueBooked = xb, IssueAtAvg = Math.Round(xq * avg, 0) };
            run.IssueBooked += xb; run.IssueAtAvg += line.IssueAtAvg; run.ItemCount++;
            _db.AvgCostLines.Add(line);
        }
        await _db.SaveChangesAsync();
        return run;
    }

    // ------------------------------------------------------------------ bàn giao ca
    public async Task<ShiftHandover> CreateHandoverAsync(int warehouseId, string shift, string toUser, string? note, bool includeStock)
    {
        if (await _db.Warehouses.FindAsync(warehouseId) == null) throw new BusinessException("Chọn kho.");
        if (string.IsNullOrWhiteSpace(shift)) throw new BusinessException("Chọn ca.");
        if (string.IsNullOrWhiteSpace(toUser)) throw new BusinessException("Nhập người nhận ca.");
        var last = await _db.ShiftHandovers.Where(h => h.WarehouseId == warehouseId).OrderByDescending(h => h.HandedAt).Select(h => (DateTime?)h.HandedAt).FirstOrDefaultAsync();
        var start = last ?? DateTime.Today;
        var h = new ShiftHandover { WarehouseId = warehouseId, Date = DateTime.Today, Shift = shift.Trim(), FromUser = _user.Name ?? "", ToUser = toUser.Trim(), Note = note, PeriodStart = start, HandedAt = DateTime.Now };
        h.DocsPosted = await _db.InventoryDocs.CountAsync(d => d.Status == DocStatus.Posted && d.CreatedAt >= start && (d.WarehouseId == warehouseId || d.ToWarehouseId == warehouseId));
        h.TasksDone = await _db.WarehouseTasks.CountAsync(t => t.WarehouseId == warehouseId && t.Status == WhTaskStatus.Done && t.DoneAt >= start);
        h.TasksOpen = await _db.WarehouseTasks.CountAsync(t => t.WarehouseId == warehouseId && t.Status == WhTaskStatus.Open);
        h.RequestsOpen = await _db.WarehouseRequests.CountAsync(r => r.WarehouseId == warehouseId && (r.Status == WhRequestStatus.Pending || r.Status == WhRequestStatus.Approved));
        h.Number = await DocNumbers.NextAsync(_db.ShiftHandovers.Select(x => x.Number), "BG", DateTime.Today);
        if (includeStock)
            foreach (var s in await _db.StockLevels.Where(s => s.WarehouseId == warehouseId && s.Quantity != 0).Include(s => s.Item).OrderBy(s => s.Item!.Code).ToListAsync()) h.Lines.Add(new ShiftHandoverLine { ItemId = s.ItemId, Quantity = s.Quantity });
        _db.ShiftHandovers.Add(h); await _db.SaveChangesAsync();
        return h;
    }

    public async Task ReceiveHandoverAsync(int id, IDictionary<int, decimal?> counted, string? note)
    {
        var h = await _db.ShiftHandovers.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy biên bản.");
        if (h.Status == HandoverStatus.Received) throw new BusinessException("Biên bản đã được nhận ca.");
        foreach (var l in h.Lines) l.ReceivedQty = counted.TryGetValue(l.Id, out var q) && q != null ? q : l.Quantity;
        h.Status = HandoverStatus.Received; h.ReceivedAt = DateTime.Now; h.ReceiveNote = note;
        await _db.SaveChangesAsync();
    }
}
