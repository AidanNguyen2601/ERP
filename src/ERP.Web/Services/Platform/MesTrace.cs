using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record CodeContext(string? Workshop, string? Line, string? Order, string? Item, DateTime Date);

/// <summary>Sinh mã lô / mẻ thành phẩm và pallet tự động theo quy tắc: thẻ {WS} {LN} {PO} {ITEM} {DATE:yyMMdd} {SEQ:000}; số thứ tự tăng riêng cho từng tiền tố mã</summary>
public class LotCodeService
{
    public const string DefaultLot = "{WS}-{LN}-{DATE:yyMMdd}-{SEQ:000}";
    public const string DefaultPallet = "PL-{WS}-{DATE:yyMMdd}-{SEQ:0000}";
    private static readonly Regex Token = new(@"\{(WS|LN|PO|ITEM|DATE|SEQ)(?::([^}]*))?\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly ErpDbContext _db;
    public LotCodeService(ErpDbContext db) => _db = db;

    public static string Default(LotCodeKind k) => k == LotCodeKind.Pallet ? DefaultPallet : DefaultLot;

    private static string Clean(string? s, string fallback) { var t = Regex.Replace((s ?? "").Trim(), @"[^A-Za-z0-9._/\-]+", "-").Trim('-'); return t.Length == 0 ? fallback : t; }

    /// <summary>Kiểm tra quy tắc: phải có đúng một thẻ {SEQ:...}</summary>
    public static void Validate(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) throw new BusinessException("Nhập quy tắc đặt mã.");
        var seq = Token.Matches(pattern).Count(m => m.Groups[1].Value.Equals("SEQ", StringComparison.OrdinalIgnoreCase));
        if (seq != 1) throw new BusinessException("Quy tắc phải có đúng một thẻ số thứ tự {SEQ:000}.");
        if (pattern.Length > 80) throw new BusinessException("Quy tắc tối đa 80 ký tự.");
        try { DateTime.Now.ToString(Token.Matches(pattern).Where(m => m.Groups[1].Value.Equals("DATE", StringComparison.OrdinalIgnoreCase)).Select(m => m.Groups[2].Value).FirstOrDefault() is { Length: > 0 } f ? f : "yyMMdd", CultureInfo.InvariantCulture); }
        catch (FormatException) { throw new BusinessException("Định dạng ngày trong {DATE:...} không hợp lệ."); }
    }

    /// <summary>Thay các thẻ (trừ SEQ → "#") và trả về chuỗi cùng độ rộng số thứ tự</summary>
    public static (string Template, int Width) Render(string pattern, CodeContext c)
    {
        var width = 3;
        var t = Token.Replace(pattern, m =>
        {
            var arg = m.Groups[2].Value;
            switch (m.Groups[1].Value.ToUpperInvariant())
            {
                case "WS": return Clean(c.Workshop, "XX");
                case "LN": return Clean(c.Line, "LN");
                case "PO": return Clean(c.Order, "PO");
                case "ITEM": return Clean(c.Item, "ITEM");
                case "DATE": return c.Date.ToString(string.IsNullOrEmpty(arg) ? "yyMMdd" : arg, CultureInfo.InvariantCulture);
                default: width = Math.Clamp(arg.Length == 0 ? 3 : arg.Length, 1, 8); return "#";
            }
        });
        return (t, width);
    }

    public async Task<string> PatternAsync(LotCodeKind kind) => (await _db.LotCodeRules.AsNoTracking().FirstOrDefaultAsync(r => r.Kind == kind))?.Pattern ?? Default(kind);

    /// <summary>Mã kế tiếp theo quy tắc hiện hành. Số thứ tự được cấp riêng theo tiền tố nên hai chuyền / hai ngày không dùng chung số.</summary>
    public async Task<string> NextAsync(LotCodeKind kind, CodeContext ctx)
    {
        var (tpl, width) = Render(await PatternAsync(kind), ctx);
        var key = tpl.Length > 100 ? tpl[..100] : tpl;
        for (var attempt = 0; ; attempt++)
        {
            var row = await _db.LotCodeCounters.FirstOrDefaultAsync(x => x.Key == key);
            var isNew = row == null;
            row ??= _db.LotCodeCounters.Add(new LotCodeCounter { Key = key }).Entity;
            row.LastNo++;
            try { await _db.SaveChangesAsync(); return tpl.Replace("#", row.LastNo.ToString("D" + width, CultureInfo.InvariantCulture)); }
            catch (DbUpdateException) when (attempt < 5)
            {
                _db.Entry(row).State = EntityState.Detached;   // hai người cùng lấy số: thử lại với số mới nhất
            }
        }
    }

    public async Task SaveRuleAsync(LotCodeKind kind, string pattern)
    {
        pattern = (pattern ?? "").Trim(); Validate(pattern);
        var r = await _db.LotCodeRules.FirstOrDefaultAsync(x => x.Kind == kind);
        if (r == null) _db.LotCodeRules.Add(new LotCodeRule { Kind = kind, Pattern = pattern }); else r.Pattern = pattern;
        await _db.SaveChangesAsync();
    }
}

public record TraceCustomer(string Partner, string Doc, DateTime Date, decimal Qty);
public record TraceFg(string LotNo, string ItemCode, string ItemName, decimal Produced, string OrderNo, int OrderId, DateTime? Date, List<TraceCustomer> Customers, int Readings, int OutOfSpec, string Via);
public record TraceRm(string ItemCode, string ItemName, string LotNo, decimal Qty, string Source, string? Supplier, DateTime? Received, DateTime? Expiry, string? Doc, string UsedFor);
public record TraceResult(string Query, List<TraceFg> Batches, List<TraceRm> Materials, List<TraceFg> Forward, List<TraceRm> Origin)
{
    public bool Found => Batches.Count > 0 || Materials.Count > 0 || Forward.Count > 0 || Origin.Count > 0;
}

/// <summary>Truy xuất nguồn gốc: ngược từ lô thành phẩm tới lô NVL và nhà cung cấp; xuôi từ lô NVL tới lô thành phẩm và khách hàng</summary>
public class TraceService
{
    private readonly ErpDbContext _db;
    public TraceService(ErpDbContext db) => _db = db;

    public async Task<TraceResult> TraceAsync(string lot)
    {
        lot = (lot ?? "").Trim();
        if (lot.Length == 0) return new TraceResult("", new(), new(), new(), new());
        var batches = await BatchesOfLotAsync(lot);
        var materials = batches.Count == 0 ? new List<TraceRm>() : await MaterialsOfAsync(batches, lot);
        var (origin, forward) = await ForwardAsync(lot);
        return new TraceResult(lot, batches, materials, forward, origin);
    }

    // ------------------------------------------------------------------ lô thành phẩm / bán thành phẩm
    private async Task<List<ProductionOrder>> OrdersByNumbersAsync(IEnumerable<string> numbers)
    {
        var ns = numbers.Distinct().ToList();
        return ns.Count == 0 ? new() : await _db.ProductionOrders.Include(p => p.Item).Include(p => p.Operations).Where(p => ns.Contains(p.Number)).ToListAsync();
    }

    private async Task<List<TraceFg>> BatchesOfLotAsync(string lot)
    {
        var res = new List<TraceFg>();
        var jobs = await _db.WorkJobs.AsNoTracking().Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Include(j => j.ProductionOrder).ThenInclude(p => p!.Operations)
            .Where(j => j.LotNo == lot && j.Status != WorkJobStatus.Cancelled).ToListAsync();
        foreach (var g in jobs.GroupBy(j => j.ProductionOrderId))
        {
            var po = g.First().ProductionOrder!;
            var finalOp = po.Operations.OrderBy(o => o.Seq).LastOrDefault();
            var final = g.Where(j => finalOp == null || j.ProductionOperationId == finalOp.Id).ToList();
            res.Add(await BuildFgAsync(lot, po, final.Sum(j => j.GoodQty), final.Count > 0 ? final.Max(j => j.FinishedAt ?? j.StartedAt) : null, "Mẻ sản xuất"));
        }
        // lô nhập kho từ lệnh sản xuất (kể cả lô không đi qua điều độ)
        var receipts = await _db.StockLotMoves.AsNoTracking().Where(m => m.LotNo == lot && m.Quantity > 0 && m.OriginRef != null).ToListAsync();
        var known = res.Select(r => r.OrderNo).ToHashSet();
        var pos = await OrdersByNumbersAsync(receipts.Select(m => m.OriginRef!).Where(n => !known.Contains(n)));
        foreach (var po in pos.Where(p => receipts.Any(m => m.OriginRef == p.Number && m.ItemId == p.ItemId)))
            res.Add(await BuildFgAsync(lot, po, receipts.Where(m => m.OriginRef == po.Number && m.ItemId == po.ItemId).Sum(m => m.Quantity), receipts.First(m => m.OriginRef == po.Number).Date, "Nhập kho từ lệnh"));
        return res;
    }

    private async Task<TraceFg> BuildFgAsync(string lot, ProductionOrder po, decimal produced, DateTime? date, string via)
    {
        var moves = await _db.StockLotMoves.AsNoTracking().Where(m => m.LotNo == lot && m.Quantity < 0).ToListAsync();
        var docIds = moves.Select(m => m.InventoryDocId).Distinct().ToList();
        var sales = (await _db.InventoryDocs.AsNoTracking().Include(d => d.Partner).Where(d => docIds.Contains(d.Id) && d.Origin == DocOrigin.Sales).ToListAsync()).ToDictionary(d => d.Id);
        var customers = moves.Where(m => sales.ContainsKey(m.InventoryDocId)).Select(m => new TraceCustomer(sales[m.InventoryDocId].Partner?.Name ?? "(không rõ)", sales[m.InventoryDocId].Number, m.Date, -m.Quantity)).OrderBy(c => c.Date).ToList();
        var rd = await _db.ProcessReadings.AsNoTracking().Where(r => r.LotNo == lot).Select(r => r.OutOfSpec).ToListAsync();
        return new TraceFg(lot, po.Item?.Code ?? "", po.Item?.Name ?? "", produced, po.Number, po.Id, date, customers, rd.Count, rd.Count(x => x), via);
    }

    // ------------------------------------------------------------------ truy ngược: NVL đã dùng
    private async Task<List<ProductionOrder>> WithChildrenAsync(IEnumerable<int> orderIds)
    {
        var ids = orderIds.ToHashSet(); var frontier = ids.ToList();
        for (var depth = 0; depth < 3 && frontier.Count > 0; depth++)
        {
            var kids = await _db.ProductionOrders.AsNoTracking().Where(p => p.ParentOrderId != null && frontier.Contains(p.ParentOrderId.Value)).Select(p => p.Id).ToListAsync();
            frontier = kids.Where(k => ids.Add(k)).ToList();
        }
        return await _db.ProductionOrders.AsNoTracking().Include(p => p.Item).Where(p => ids.Contains(p.Id)).ToListAsync();
    }

    private async Task<List<TraceRm>> MaterialsOfAsync(List<TraceFg> batches, string lot)
    {
        var orders = await WithChildrenAsync(batches.Select(b => b.OrderId));
        var ids = orders.Select(o => o.Id).ToList(); var nums = orders.Select(o => o.Number).ToList();
        var links = await _db.LotLinks.AsNoTracking().Include(l => l.Item).Where(l => ids.Contains(l.ProductionOrderId)).ToListAsync();
        var rows = new List<(int ItemId, string Lot, decimal Qty, string Source, string Used, string? Doc)>();
        var rootIds = batches.Select(b => b.OrderId).ToHashSet();
        var linkedKeys = links.Select(l => (l.ItemId, l.RmLotNo)).ToHashSet();   // lô đã gắn với một mẻ cụ thể (kể cả mẻ khác) thì không đưa vào phần "theo lệnh"
        foreach (var l in links)
        {
            var root = rootIds.Contains(l.ProductionOrderId);
            if (root && l.FgLotNo != null && l.FgLotNo != lot) continue;   // NVL của mẻ khác trong cùng lệnh
            rows.Add((l.ItemId, l.RmLotNo, l.Qty, (l.FgLotNo != null ? "Theo mẻ (" : "Theo lệnh (") + l.Source + ")", orders.First(o => o.Id == l.ProductionOrderId).Number, null));
        }
        // NVL xuất kho cho lệnh nhưng chưa gắn mẻ: lấy theo phiếu xuất của lệnh (truy theo lệnh)
        var covered = rows.Select(r => (r.ItemId, r.Lot)).Concat(linkedKeys).ToHashSet();
        var issues = await _db.StockLotMoves.AsNoTracking().Where(m => m.Quantity < 0 && m.OriginRef != null && nums.Contains(m.OriginRef!)).ToListAsync();
        var fgItems = orders.Select(o => o.ItemId).ToHashSet();
        foreach (var m in issues.Where(m => !fgItems.Contains(m.ItemId) && !covered.Contains((m.ItemId, m.LotNo))))
            rows.Add((m.ItemId, m.LotNo, -m.Quantity, "Theo lệnh (phiếu xuất kho)", m.OriginRef!, m.DocNumber));
        return await ToRmAsync(rows);
    }

    private async Task<List<TraceRm>> ToRmAsync(List<(int ItemId, string Lot, decimal Qty, string Source, string Used, string? Doc)> rows)
    {
        if (rows.Count == 0) return new();
        var itemIds = rows.Select(r => r.ItemId).Distinct().ToList(); var lots = rows.Select(r => r.Lot).Distinct().ToList();
        var items = await _db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        var stock = await _db.StockLots.AsNoTracking().Where(l => itemIds.Contains(l.ItemId) && lots.Contains(l.LotNo)).ToListAsync();
        var recv = await _db.StockLotMoves.AsNoTracking().Include(m => m.Partner).Where(m => itemIds.Contains(m.ItemId) && lots.Contains(m.LotNo) && m.Quantity > 0).ToListAsync();
        var pids = stock.Where(s => s.PartnerId != null).Select(s => s.PartnerId!.Value).Distinct().ToList();
        var partners = await _db.Partners.AsNoTracking().Where(p => pids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name);
        return rows.GroupBy(r => (r.ItemId, r.Lot, r.Source, r.Used)).Select(g =>
        {
            var first = recv.Where(m => m.ItemId == g.Key.ItemId && m.LotNo == g.Key.Lot).OrderBy(m => m.Date).FirstOrDefault();
            var sl = stock.FirstOrDefault(s => s.ItemId == g.Key.ItemId && s.LotNo == g.Key.Lot);
            var supplier = sl?.PartnerId != null && partners.TryGetValue(sl.PartnerId.Value, out var pn) ? pn : first?.Partner?.Name;
            var it = items[g.Key.ItemId];
            return new TraceRm(it.Code, it.Name, g.Key.Lot, g.Sum(x => x.Qty), g.Key.Source, supplier, sl?.ReceivedDate ?? first?.Date, sl?.ExpiryDate ?? first?.ExpiryDate, sl?.SourceDoc ?? first?.DocNumber, g.Key.Used);
        }).OrderBy(r => r.ItemCode).ThenBy(r => r.LotNo).ToList();
    }

    // ------------------------------------------------------------------ truy xuôi: lô NVL đi vào những lô thành phẩm nào, bán cho ai
    private async Task<(List<TraceRm> Origin, List<TraceFg> Forward)> ForwardAsync(string rmLot)
    {
        var forward = new List<TraceFg>(); var seenLots = new HashSet<string> { rmLot }; var origins = new List<TraceRm>();
        var frontier = new List<string> { rmLot };
        for (var hop = 0; hop < 3 && frontier.Count > 0; hop++)
        {
            var next = new List<string>();
            foreach (var cur in frontier)
            {
                var found = new Dictionary<(int OrderId, string FgLot), (decimal Qty, string Via)>();
                var orders = new Dictionary<int, ProductionOrder>();
                // 1. liên kết theo mẻ
                var links = await _db.LotLinks.AsNoTracking().Where(l => l.RmLotNo == cur).ToListAsync();
                var linkOrders = await OrdersByIdsAsync(links.Select(l => l.ProductionOrderId));
                foreach (var l in links.Where(l => l.FgLotNo != null)) { orders[l.ProductionOrderId] = linkOrders[l.ProductionOrderId]; found[(l.ProductionOrderId, l.FgLotNo!)] = (found.GetValueOrDefault((l.ProductionOrderId, l.FgLotNo!)).Qty + l.Qty, "Theo mẻ"); }
                // 2. theo lệnh: phiếu xuất kho NVL của lệnh sản xuất
                var moves = await _db.StockLotMoves.AsNoTracking().Where(m => m.LotNo == cur && m.Quantity < 0 && m.OriginRef != null).ToListAsync();
                var docIds = moves.Select(m => m.InventoryDocId).Distinct().ToList();
                var prodDocs = (await _db.InventoryDocs.AsNoTracking().Where(d => docIds.Contains(d.Id) && d.Origin == DocOrigin.Production).Select(d => d.Id).ToListAsync()).ToHashSet();
                var byNo = await OrdersByNumbersAsync(moves.Where(m => prodDocs.Contains(m.InventoryDocId)).Select(m => m.OriginRef!));
                foreach (var po in byNo)
                {
                    if (links.Any(l => l.ProductionOrderId == po.Id && l.FgLotNo != null)) continue;   // đã có liên kết theo mẻ chính xác hơn
                    var used = moves.Where(m => m.OriginRef == po.Number).Sum(m => -m.Quantity);
                    var finalOp = po.Operations.OrderBy(o => o.Seq).LastOrDefault();
                    var jobLots = await _db.WorkJobs.AsNoTracking().Where(j => j.ProductionOrderId == po.Id && j.LotNo != null && j.Status != WorkJobStatus.Cancelled && (finalOp == null || j.ProductionOperationId == finalOp.Id)).Select(j => new { j.LotNo, j.GoodQty }).ToListAsync();
                    var fgLots = jobLots.GroupBy(j => j.LotNo!).Select(g => (Lot: g.Key, Qty: g.Sum(x => x.GoodQty))).ToList();
                    var rec = await _db.StockLotMoves.AsNoTracking().Where(m => m.OriginRef == po.Number && m.ItemId == po.ItemId && m.Quantity > 0).ToListAsync();
                    foreach (var r in rec.GroupBy(m => m.LotNo)) if (fgLots.All(f => f.Lot != r.Key)) fgLots.Add((r.Key, r.Sum(m => m.Quantity)));
                    orders[po.Id] = po;
                    foreach (var f in fgLots) found[(po.Id, f.Lot)] = (f.Qty, "Theo lệnh");
                    if (fgLots.Count == 0) origins.Add(new TraceRm(po.Item?.Code ?? "", po.Item?.Name ?? "", cur, used, "Theo lệnh", null, null, null, po.Number, po.Number));
                }
                foreach (var ((orderId, fgLot), (qty, via)) in found)
                {
                    if (!seenLots.Add(fgLot) && forward.Any(f => f.LotNo == fgLot && f.OrderId == orderId)) continue;
                    forward.Add(await BuildFgAsync(fgLot, orders[orderId], qty, null, via + (hop > 0 ? " (qua bán thành phẩm)" : "")));
                    next.Add(fgLot);
                }
            }
            frontier = next.Distinct().ToList();
        }
        return (origins, forward);
    }

    private async Task<Dictionary<int, ProductionOrder>> OrdersByIdsAsync(IEnumerable<int> ids)
    {
        var l = ids.Distinct().ToList();
        return l.Count == 0 ? new() : await _db.ProductionOrders.AsNoTracking().Include(p => p.Item).Include(p => p.Operations).Where(p => l.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
    }

    // ------------------------------------------------------------------ bán thành phẩm theo lô
    public record SemiLot(StockLot Lot, decimal Received, decimal Consumed, string? Source);

    public async Task<List<SemiLot>> SemiFinishedLotsAsync(int? itemId, bool onlyInStock)
    {
        var lots = await _db.StockLots.AsNoTracking().Include(l => l.Item).Include(l => l.Warehouse).Where(l => l.Item!.Type == ItemType.SemiFinished && (itemId == null || l.ItemId == itemId)).OrderBy(l => l.Item!.Code).ThenBy(l => l.LotNo).ToListAsync();
        if (onlyInStock) lots = lots.Where(l => l.Quantity > 0).ToList();
        var names = lots.Select(l => l.LotNo).Distinct().ToList();
        var moves = await _db.StockLotMoves.AsNoTracking().Where(m => names.Contains(m.LotNo)).ToListAsync();
        return lots.Select(l =>
        {
            var mv = moves.Where(m => m.LotNo == l.LotNo && m.ItemId == l.ItemId && m.WarehouseId == l.WarehouseId).ToList();
            return new SemiLot(l, mv.Where(m => m.Quantity > 0).Sum(m => m.Quantity), -mv.Where(m => m.Quantity < 0).Sum(m => m.Quantity), l.SourceDoc);
        }).Take(500).ToList();
    }
}

/// <summary>Đóng pallet thành phẩm theo lô: mã pallet sinh tự động theo quy tắc, gắn với lô của mẻ</summary>
public class PalletService
{
    private readonly ErpDbContext _db; private readonly LotCodeService _codes;
    public PalletService(ErpDbContext db, LotCodeService codes) { _db = db; _codes = codes; }

    public async Task<Pallet> CreateAsync(int workJobId, decimal qty, string? note)
    {
        var job = await _db.WorkJobs.Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Include(j => j.Workshop).Include(j => j.WorkCenter).FirstOrDefaultAsync(j => j.Id == workJobId) ?? throw new BusinessException("Không tìm thấy lệnh việc.");
        var po = job.ProductionOrder!;
        if (string.IsNullOrEmpty(job.LotNo)) throw new BusinessException("Lệnh việc chưa có số lô.");
        if (qty <= 0) throw new BusinessException("Số lượng trên pallet phải lớn hơn 0.");
        var packed = await _db.PalletItems.Where(i => i.LotNo == job.LotNo && i.ItemId == po.ItemId).SumAsync(i => (decimal?)i.Quantity) ?? 0;
        if (packed + qty > job.GoodQty + 0.0005m) throw new BusinessException($"Vượt số lượng đạt của lô: đã đạt {job.GoodQty:0.###}, đã xếp pallet {packed:0.###}.");
        var wh = po.FinishedWarehouseId ?? po.MaterialWarehouseId ?? throw new BusinessException("Lệnh chưa có kho thành phẩm.");
        var code = await _codes.NextAsync(LotCodeKind.Pallet, new CodeContext(job.Workshop?.Code, job.WorkCenter?.Code, po.Number, po.Item?.Code, DateTime.Today));
        var p = new Pallet { Code = code, WarehouseId = wh, Note = note };
        p.Items.Add(new PalletItem { ItemId = po.ItemId, LotNo = job.LotNo, Quantity = qty });
        _db.Pallets.Add(p);
        await _db.SaveChangesAsync();
        return p;
    }
}
