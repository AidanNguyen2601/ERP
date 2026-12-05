using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record ConsignLine(int ItemId, decimal Qty, decimal Price = 0, IReadOnlyList<string>? Serials = null);

public record ConsignRow(Partner Partner, Warehouse Warehouse, Item Item, decimal OnHand, decimal Value, decimal Sent, decimal Sold, decimal Returned, DateTime? LastSent, DateTime? LastSold, int IdleDays, bool Idle, IReadOnlyList<string>? Serials = null);

/// <summary>
/// Hàng ký gửi: mỗi khách / đại lý có một kho ký gửi. Gửi hàng và nhận lại là phiếu chuyển kho (giá trị vẫn là tồn kho của mình, chưa có doanh thu);
/// khi khách báo bán thì lập đơn bán xuất từ kho ký gửi, từ đó mới ghi doanh thu và giá vốn.
/// </summary>
public class ConsignmentService
{
    private readonly ErpDbContext _db; private readonly InventoryService _inv; private readonly SalesService _sales; private readonly CurrentUser _user; private readonly SettingsService _set;
    public ConsignmentService(ErpDbContext db, InventoryService inv, SalesService sales, CurrentUser user, SettingsService set) { _db = db; _inv = inv; _sales = sales; _user = user; _set = set; }

    public async Task<int> IdleDaysAsync() => (int)await _set.DecAsync("Consign.IdleDays", 60);

    public async Task<Warehouse> GetOrCreateWarehouseAsync(int partnerId)
    {
        var p = await _db.Partners.FindAsync(partnerId) ?? throw new BusinessException("Không tìm thấy khách hàng.");
        if (!p.IsCustomer) throw new BusinessException("Chỉ ký gửi cho khách hàng.");
        var w = await _db.Warehouses.FirstOrDefaultAsync(x => x.ConsignmentPartnerId == partnerId);
        if (w != null) return w;
        var code = ("KG-" + p.Code); if (code.Length > 20) code = code[..20];
        if (await _db.Warehouses.AnyAsync(x => x.Code == code)) code = code[..Math.Min(code.Length, 15)] + "-" + p.Id;
        w = new Warehouse { Code = code, Name = "Ký gửi – " + p.Name, Address = p.Address, ConsignmentPartnerId = partnerId };
        _db.Warehouses.Add(w); await _db.SaveChangesAsync(); return w;
    }

    /// <summary>Hàng theo serial: số lượng = số serial nhập; hàng khác không nhập serial</summary>
    public static List<ConsignLine> Normalize(IEnumerable<ConsignLine> lines, IDictionary<int, Item> items)
    {
        var res = new List<ConsignLine>();
        foreach (var l in lines)
        {
            var sn = (l.Serials ?? new List<string>()).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            var isSerial = items.TryGetValue(l.ItemId, out var it) && it.TrackMode == TrackMode.Serial;
            if (isSerial)
            {
                if (sn.Count == 0) throw new BusinessException($"{it!.Code} quản lý theo serial: nhập các số serial (mỗi dòng một số).");
                if (sn.Distinct(StringComparer.OrdinalIgnoreCase).Count() != sn.Count) throw new BusinessException($"{it!.Code}: có số serial nhập trùng.");
                res.Add(l with { Qty = sn.Count, Serials = sn });
            }
            else if (sn.Count > 0) throw new BusinessException($"{items[l.ItemId].Code} không quản lý theo serial.");
            else res.Add(l);
        }
        return res;
    }

    private async Task<Dictionary<int, Item>> CheckLinesAsync(IList<ConsignLine> lines)
    {
        if (lines.Count == 0 || lines.Any(l => l.Qty <= 0 && (l.Serials == null || l.Serials.Count == 0))) throw new BusinessException("Nhập ít nhất một mặt hàng với số lượng lớn hơn 0.");
        if (lines.GroupBy(l => l.ItemId).Any(g => g.Count() > 1)) throw new BusinessException("Mỗi mặt hàng chỉ nhập một dòng.");
        var ids = lines.Select(l => l.ItemId).ToList();
        var items = await _db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        if (items.Count != ids.Count) throw new BusinessException("Có mặt hàng không tồn tại.");
        var bad = items.Values.FirstOrDefault(i => !i.IsStocked);
        if (bad != null) throw new BusinessException($"{bad.Code}: hàng dịch vụ không ký gửi được.");
        return items;
    }

    /// <summary>Kiểm tra dòng nhập, chuẩn hóa hàng serial và kiểm tra các số serial đang có ở kho xuất</summary>
    private async Task<(Dictionary<int, Item> Items, List<ConsignLine> Lines)> PrepareAsync(IList<ConsignLine> lines, int sourceWarehouseId)
    {
        var items = await CheckLinesAsync(lines); var norm = Normalize(lines, items);
        foreach (var l in norm.Where(l => l.Serials != null))
        {
            var have = await _db.StockLots.Where(s => s.ItemId == l.ItemId && s.WarehouseId == sourceWarehouseId && s.Quantity > 0 && l.Serials!.Contains(s.LotNo)).Select(s => s.LotNo).ToListAsync();
            var missing = l.Serials!.Where(s => !have.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
            if (missing.Count > 0) throw new BusinessException($"{items[l.ItemId].Code}: số serial {string.Join(", ", missing)} không có ở kho xuất.");
        }
        return (items, norm);
    }

    private async Task<InventoryDoc> TransferAsync(int from, int to, DateTime date, IEnumerable<ConsignLine> lines, string reason, string reference)
    {
        var doc = new InventoryDoc { Type = InvDocType.Transfer, Date = date, WarehouseId = from, ToWarehouseId = to, Origin = DocOrigin.Consignment, OriginRef = reference, Reason = reason, CreatedById = _user.Id, Number = await _inv.NextNumberAsync(InvDocType.Transfer, date) };
        foreach (var l in lines)
            if (l.Serials != null) foreach (var s in l.Serials) doc.Lines.Add(new InventoryDocLine { ItemId = l.ItemId, Quantity = 1, LotNo = s });
            else doc.Lines.Add(new InventoryDocLine { ItemId = l.ItemId, Quantity = l.Qty });
        await _inv.PostAsync(doc); return doc;
    }

    public async Task<InventoryDoc> SendAsync(int partnerId, int fromWarehouseId, DateTime date, IList<ConsignLine> lines)
    {
        var from = await _db.Warehouses.FindAsync(fromWarehouseId) ?? throw new BusinessException("Chọn kho xuất.");
        if (from.ConsignmentPartnerId != null) throw new BusinessException("Kho xuất phải là kho của mình, không phải kho ký gửi.");
        var cw = await GetOrCreateWarehouseAsync(partnerId);
        var (_, norm) = await PrepareAsync(lines, from.Id);
        return await TransferAsync(from.Id, cw.Id, date, norm, $"Gửi hàng ký gửi cho {cw.Name}", cw.Code);
    }

    public async Task<InventoryDoc> ReturnAsync(int partnerId, int toWarehouseId, DateTime date, IList<ConsignLine> lines)
    {
        var to = await _db.Warehouses.FindAsync(toWarehouseId) ?? throw new BusinessException("Chọn kho nhận lại.");
        if (to.ConsignmentPartnerId != null) throw new BusinessException("Kho nhận lại phải là kho của mình.");
        var cw = await GetOrCreateWarehouseAsync(partnerId);
        var (_, norm) = await PrepareAsync(lines, cw.Id);
        return await TransferAsync(cw.Id, to.Id, date, norm, $"Nhận lại hàng ký gửi từ {cw.Name}", cw.Code);
    }

    /// <summary>Khách báo đã bán: lập đơn bán xuất từ kho ký gửi (ghi doanh thu và giá vốn) và hóa đơn nháp</summary>
    public async Task<(SalesOrder Order, Invoice Invoice)> SellOutAsync(int partnerId, DateTime date, IList<ConsignLine> lines, bool canOverride)
    {
        var cw = await GetOrCreateWarehouseAsync(partnerId);
        var (items, norm) = await PrepareAsync(lines, cw.Id); lines = norm;
        var have = await _inv.OnHandAsync(cw.Id, lines.Select(l => l.ItemId));
        var lack = lines.Where(l => have.GetValueOrDefault(l.ItemId) < l.Qty).Select(l => $"{items[l.ItemId].Code} (còn {have.GetValueOrDefault(l.ItemId).ToQty()} tại khách, báo bán {l.Qty.ToQty()})").ToList();
        if (lack.Any()) throw new BusinessException("Khách báo bán nhiều hơn hàng đang ký gửi: " + string.Join("; ", lack));
        var so = new SalesOrder { Date = date, CustomerId = partnerId, WarehouseId = cw.Id, DeliveryDate = date, Status = SoStatus.Draft, CreatedById = _user.Id, Note = "Khách báo bán hàng ký gửi", Number = await DocNumbers.NextAsync(_db.SalesOrders.Select(x => x.Number), "DBH", date) };
        foreach (var l in lines) so.Lines.Add(new SalesOrderLine { ItemId = l.ItemId, Quantity = l.Qty, UnitPrice = l.Price > 0 ? l.Price : items[l.ItemId].SalePrice, VatRate = items[l.ItemId].VatRate });
        SalesService.Recalc(so); _db.SalesOrders.Add(so); await _db.SaveChangesAsync();
        await _sales.ConfirmAsync(so, canOverride);
        so = await _db.SalesOrders.Include(x => x.Lines).ThenInclude(l => l.Item).FirstAsync(x => x.Id == so.Id);
        var serials = lines.Where(l => l.Serials != null).ToDictionary(l => l.ItemId, l => (IList<string>)l.Serials!.ToList());
        await _sales.DeliverAsync(so, date, so.Lines.ToDictionary(l => l.Id, l => l.Quantity), serials.Count == 0 ? null : serials);
        var inv = await _sales.CreateInvoiceAsync(so, date);
        return (so, inv);
    }

    public async Task<List<ConsignRow>> PositionAsync(int? partnerId = null, DateTime? now = null)
    {
        var today = (now ?? DateTime.Today).Date; var idleLimit = await IdleDaysAsync();
        var whs = await _db.Warehouses.AsNoTracking().Where(w => w.ConsignmentPartnerId != null && (partnerId == null || w.ConsignmentPartnerId == partnerId)).ToListAsync();
        var ids = whs.Select(w => w.Id).ToList(); if (ids.Count == 0) return new();
        var partners = await _db.Partners.AsNoTracking().ToDictionaryAsync(p => p.Id);
        var stock = await _db.StockLevels.AsNoTracking().Include(s => s.Item).Where(s => ids.Contains(s.WarehouseId) && s.Quantity != 0).ToListAsync();
        var lines = await _db.InventoryDocLines.AsNoTracking().Where(l => l.InventoryDoc!.Status == DocStatus.Posted && (ids.Contains(l.InventoryDoc.WarehouseId) || (l.InventoryDoc.ToWarehouseId != null && ids.Contains(l.InventoryDoc.ToWarehouseId.Value))))
            .Select(l => new { l.ItemId, l.Quantity, l.InventoryDoc!.Type, l.InventoryDoc.WarehouseId, l.InventoryDoc.ToWarehouseId, l.InventoryDoc.Date }).ToListAsync();
        var items = await _db.Items.AsNoTracking().ToDictionaryAsync(i => i.Id);
        var serLots = await _db.StockLots.AsNoTracking().Where(l => ids.Contains(l.WarehouseId) && l.Quantity > 0 && l.Item!.TrackMode == TrackMode.Serial).Select(l => new { l.WarehouseId, l.ItemId, l.LotNo }).ToListAsync();
        var keys = stock.Select(s => (s.WarehouseId, s.ItemId)).Union(lines.Select(l => (ids.Contains(l.WarehouseId) ? l.WarehouseId : l.ToWarehouseId!.Value, l.ItemId))).Distinct().ToList();
        var res = new List<ConsignRow>();
        foreach (var (wid, itemId) in keys)
        {
            var w = whs.First(x => x.Id == wid); var it = items[itemId];
            var sent = lines.Where(l => l.Type == InvDocType.Transfer && l.ToWarehouseId == wid && l.ItemId == itemId).ToList();
            var ret = lines.Where(l => l.Type == InvDocType.Transfer && l.WarehouseId == wid && l.ItemId == itemId).ToList();
            var sold = lines.Where(l => l.Type == InvDocType.Issue && l.WarehouseId == wid && l.ItemId == itemId).ToList();
            var onHand = stock.FirstOrDefault(s => s.WarehouseId == wid && s.ItemId == itemId)?.Quantity ?? 0;
            DateTime? lastSent = sent.Count == 0 ? null : sent.Max(x => x.Date); DateTime? lastSold = sold.Count == 0 ? null : sold.Max(x => x.Date);
            var since = lastSold ?? lastSent; var idle = onHand > 0 && since != null ? (today - since.Value.Date).Days : 0;
            res.Add(new ConsignRow(partners[w.ConsignmentPartnerId!.Value], w, it, onHand, Math.Round(onHand * it.AvgCost, 0), sent.Sum(x => x.Quantity), sold.Sum(x => x.Quantity), ret.Sum(x => x.Quantity), lastSent, lastSold, idle, onHand > 0 && idle >= idleLimit, it.TrackMode == TrackMode.Serial ? serLots.Where(s => s.WarehouseId == wid && s.ItemId == itemId).Select(s => s.LotNo).OrderBy(s => s).ToList() : null));
        }
        return res.OrderBy(r => r.Partner.Name).ThenBy(r => r.Item.Code).ToList();
    }
}
