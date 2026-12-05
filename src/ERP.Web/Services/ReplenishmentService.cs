using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record VendorOption(int VendorId, string Name, decimal Price, int LeadDays, string? Grade, string Source);

/// <summary>Một mặt hàng cần đặt: số lượng đề xuất sau khi làm tròn theo MOQ / bội số, nhà cung cấp gợi ý và các lựa chọn khác</summary>
public record ReplenishRow(ReorderRow Base, decimal OrderQty, VendorOption? Best, List<VendorOption> Options)
{
    public decimal Amount => Best == null ? 0 : Math.Round(OrderQty * Best.Price, 0);
}

/// <summary>Đề xuất đặt hàng thương mại: từ điểm đặt hàng đã có, làm tròn theo MOQ và bội số, chọn nhà cung cấp theo giá, xếp hạng, thời gian giao; lập đơn mua nháp theo từng nhà cung cấp.</summary>
public class ReplenishmentService
{
    private readonly ErpDbContext _db; private readonly StockPlanningService _plan; private readonly CurrentUser _user;
    public ReplenishmentService(ErpDbContext db, StockPlanningService plan, CurrentUser user) { _db = db; _plan = plan; _user = user; }

    /// <summary>Số lượng đặt: không dưới MOQ, làm tròn lên theo bội số</summary>
    public static decimal RoundOrder(decimal qty, decimal moq, decimal multiple)
    {
        if (qty <= 0) return 0;
        if (moq > 0 && qty < moq) qty = moq;
        if (multiple > 0) qty = Math.Ceiling(qty / multiple) * multiple;
        return qty;
    }

    public static int GradeRank(string? g) => (g ?? "").ToUpperInvariant() switch { "A" => 0, "B" => 1, "C" => 2, "D" => 3, _ => 2 };

    /// <summary>Chọn nhà cung cấp: giá thấp nhất; chênh dưới 2% thì ưu tiên xếp hạng tốt hơn, rồi giao nhanh hơn. Nhà cung cấp xếp hạng D bị loại nếu còn lựa chọn khác.</summary>
    public static VendorOption? Pick(IList<VendorOption> options)
    {
        if (options.Count == 0) return null;
        var pool = options.Where(o => GradeRank(o.Grade) < 3).ToList(); if (pool.Count == 0) pool = options.ToList();
        var min = pool.Min(o => o.Price);
        return pool.Where(o => o.Price <= min * 1.02m).OrderBy(o => GradeRank(o.Grade)).ThenBy(o => o.Price).ThenBy(o => o.LeadDays).First();
    }

    public async Task<List<ReplenishRow>> SuggestAsync(int days = 90, decimal z = 1.65m, int review = 14)
    {
        var rows = (await _plan.SuggestAsync(days, z, review)).Where(r => r.SuggestQty > 0).ToList();
        if (rows.Count == 0) return new();
        var today = DateTime.Today; var ids = rows.Select(r => r.Item.Id).ToList();
        var lines = await _db.PurchasePriceLines.AsNoTracking().Include(l => l.PurchasePriceList).ThenInclude(p => p!.Vendor)
            .Where(l => ids.Contains(l.ItemId) && l.PurchasePriceList!.IsActive && l.PurchasePriceList.VendorId != null && l.PurchasePriceList.ValidFrom <= today && (l.PurchasePriceList.ValidTo == null || l.PurchasePriceList.ValidTo >= today)).ToListAsync();
        // thời gian giao thực tế của từng nhà cung cấp: ngày đơn mua → ngày nhập kho
        var recv = await _db.InventoryDocs.AsNoTracking().Where(d => d.Origin == DocOrigin.Purchase && d.Status == DocStatus.Posted && d.OriginId != null).Select(d => new { d.OriginId, d.Date }).ToListAsync();
        var pos = await _db.PurchaseOrders.AsNoTracking().Select(p => new { p.Id, p.Date, p.VendorId }).ToDictionaryAsync(p => p.Id);
        var leadByVendor = recv.Where(r => pos.ContainsKey(r.OriginId!.Value) && pos[r.OriginId.Value].VendorId != null).GroupBy(r => r.OriginId!.Value).Select(g => (Vendor: pos[g.Key].VendorId!.Value, Days: Math.Max(1, (g.Min(x => x.Date) - pos[g.Key].Date).Days)))
            .GroupBy(x => x.Vendor).ToDictionary(g => g.Key, g => (int)Math.Ceiling(g.Average(x => x.Days)));
        var res = new List<ReplenishRow>();
        foreach (var r in rows)
        {
            var qty = RoundOrder(r.SuggestQty, r.Item.MinOrderQty, r.Item.OrderMultiple);
            var opts = new List<VendorOption>();
            foreach (var g in lines.Where(l => l.ItemId == r.Item.Id).GroupBy(l => l.PurchasePriceList!.VendorId!.Value))
            {
                var best = g.Where(l => l.MinQty <= qty).OrderByDescending(l => l.MinQty).ThenBy(l => l.Price).FirstOrDefault(); if (best == null) continue;
                var v = best.PurchasePriceList!.Vendor!;
                opts.Add(new VendorOption(v.Id, v.Name, best.Price, leadByVendor.GetValueOrDefault(v.Id, r.LeadDays), v.Grade, "Bảng giá mua " + best.PurchasePriceList.Code));
            }
            res.Add(new ReplenishRow(r, qty, Pick(opts), opts.OrderBy(o => o.Price).ToList()));
        }
        return res.OrderByDescending(x => x.Best != null).ThenBy(x => x.Base.Item.Code).ToList();
    }

    /// <summary>Lập đơn mua nháp, mỗi nhà cung cấp gợi ý một đơn. Mặt hàng chưa có nhà cung cấp trả về để xử lý riêng.</summary>
    public async Task<(List<PurchaseOrder> Orders, List<ReplenishRow> Skipped)> CreateOrdersAsync(IEnumerable<ReplenishRow> rows, int warehouseId)
    {
        if (!await _db.Warehouses.AnyAsync(w => w.Id == warehouseId && w.IsActive && w.ConsignmentPartnerId == null)) throw new BusinessException("Chọn kho nhận hàng.");
        var list = rows.ToList(); var skipped = list.Where(r => r.Best == null).ToList(); var orders = new List<PurchaseOrder>();
        foreach (var g in list.Where(r => r.Best != null).GroupBy(r => r.Best!.VendorId))
        {
            var lead = g.Max(r => r.Best!.LeadDays);
            var po = new PurchaseOrder { VendorId = g.Key, WarehouseId = warehouseId, Date = DateTime.Today, ExpectedDate = DateTime.Today.AddDays(lead), Status = PoStatus.Draft, CreatedById = _user.Id, Note = "Đề xuất đặt hàng theo điểm đặt hàng",
                Number = await DocNumbers.NextAsync(_db.PurchaseOrders.Select(x => x.Number), "DMH", DateTime.Today) };
            foreach (var r in g) po.Lines.Add(new PurchaseOrderLine { ItemId = r.Base.Item.Id, Quantity = r.OrderQty, UnitPrice = r.Best!.Price, VatRate = r.Base.Item.VatRate, EstimatedPrice = r.Best.Price });
            PurchaseService.Recalc(po); _db.PurchaseOrders.Add(po); orders.Add(po);
            await _db.SaveChangesAsync();
        }
        return (orders, skipped);
    }
}
