using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record AbcInput(int ItemId, decimal Value, decimal[] MonthlyQty);

/// <summary>Kết quả phân loại một mặt hàng: A/B/C theo giá trị xuất dùng, X/Y/Z theo độ biến động nhu cầu (hệ số biến thiên CV)</summary>
public record AbcRow(Item Item, decimal Value, decimal SharePct, decimal CumPct, string Abc, decimal Mean, decimal Cv, string Xyz, decimal OnHand, decimal StockValue, int MonthsWithDemand)
{
    public string Cell => Abc + Xyz;
}

public record AbcStrategy(string Cell, string Title, string Policy);

/// <summary>
/// Phân tích ABC/XYZ hàng tồn kho theo xuất kho 12 tháng gần nhất: ABC theo tỷ trọng giá trị xuất dùng lũy kế (A ≈ 80%, B ≈ 15%, C ≈ 5%),
/// XYZ theo hệ số biến thiên của số lượng xuất từng tháng (X ổn định, Y biến động vừa, Z thất thường), kèm chiến lược tồn kho cho từng ô.
/// </summary>
public class AbcXyzService
{
    private readonly ErpDbContext _db; private readonly SettingsService _set;
    public AbcXyzService(ErpDbContext db, SettingsService set) { _db = db; _set = set; }

    public async Task<(decimal A, decimal B)> AbcCutsAsync() => (await _set.DecAsync("Abc.CutA", 80), await _set.DecAsync("Abc.CutB", 95));
    public async Task<(decimal X, decimal Y)> XyzCutsAsync() => (await _set.DecAsync("Abc.CvX", 0.5m), await _set.DecAsync("Abc.CvY", 1m));

    public static decimal CvOf(decimal[] qty)
    {
        if (qty.Length == 0) return 0;
        var mean = qty.Average(); if (mean <= 0) return 0;
        var variance = qty.Sum(q => (q - mean) * (q - mean)) / qty.Length;
        return Math.Round((decimal)Math.Sqrt((double)variance) / mean, 3);
    }

    public static string XyzOf(decimal cv, decimal cvX, decimal cvY) => cv <= cvX ? "X" : cv <= cvY ? "Y" : "Z";

    /// <summary>Mặt hàng xếp theo giá trị giảm dần; hạng A khi giá trị lũy kế TRƯỚC mặt hàng còn dưới ngưỡng A, hạng B khi còn dưới ngưỡng B, còn lại C. Hàng không phát sinh xuất là C/Z</summary>
    public static List<(int ItemId, decimal Value, decimal SharePct, decimal CumPct, string Abc, decimal Mean, decimal Cv, string Xyz, int Months)> Classify(IEnumerable<AbcInput> input, decimal cutA, decimal cutB, decimal cvX, decimal cvY)
    {
        var list = input.OrderByDescending(i => i.Value).ThenBy(i => i.ItemId).ToList();
        var total = list.Sum(i => i.Value); decimal cum = 0;
        var res = new List<(int, decimal, decimal, decimal, string, decimal, decimal, string, int)>();
        foreach (var i in list)
        {
            var before = total > 0 ? cum * 100m / total : 100m;
            var abc = i.Value <= 0 ? "C" : before < cutA ? "A" : before < cutB ? "B" : "C";
            cum += i.Value; var share = total > 0 ? i.Value * 100m / total : 0;
            var cv = CvOf(i.MonthlyQty); var months = i.MonthlyQty.Count(q => q > 0);
            res.Add((i.ItemId, i.Value, Math.Round(share, 2), Math.Round(total > 0 ? cum * 100m / total : 0, 2), abc, i.MonthlyQty.Length == 0 ? 0 : Math.Round(i.MonthlyQty.Average(), 2), cv, months == 0 ? "Z" : XyzOf(cv, cvX, cvY), months));
        }
        return res;
    }

    public static readonly AbcStrategy[] Strategies =
    {
        new("AX", "Giá trị cao, nhu cầu đều", "Tồn kho tinh gọn, đặt hàng thường xuyên theo nhu cầu (just-in-time, kanban); tồn an toàn thấp; ký hợp đồng khung với nhà cung cấp."),
        new("AY", "Giá trị cao, nhu cầu biến động vừa", "Dự báo hàng tháng, tồn an toàn vừa phải; theo dõi sát và rà soát điểm đặt hàng mỗi chu kỳ."),
        new("AZ", "Giá trị cao, nhu cầu thất thường", "Rủi ro lớn: đặt theo đơn hoặc theo dự án, thỏa thuận với khách về thời gian giao; không giữ tồn lớn, cân nhắc nhà cung cấp dự phòng."),
        new("BX", "Giá trị vừa, nhu cầu đều", "Đặt theo điểm đặt hàng tự động, lượng đặt kinh tế; kiểm tra tồn định kỳ hàng tháng."),
        new("BY", "Giá trị vừa, nhu cầu biến động vừa", "Tồn an toàn theo thống kê (Z-score), rà soát hàng quý."),
        new("BZ", "Giá trị vừa, nhu cầu thất thường", "Giữ tồn tối thiểu hoặc đặt khi có đơn; xem xét loại khỏi danh mục nếu ít phát sinh."),
        new("CX", "Giá trị thấp, nhu cầu đều", "Đặt số lượng lớn, tần suất thấp để giảm chi phí đặt hàng; có thể dùng hai ngăn (two-bin)."),
        new("CY", "Giá trị thấp, nhu cầu biến động vừa", "Tồn an toàn rộng rãi cho đỡ phải theo dõi; kiểm tra tồn nửa năm một lần."),
        new("CZ", "Giá trị thấp, nhu cầu thất thường", "Chỉ mua khi cần hoặc ngừng quản lý chi tiết; xử lý hàng tồn chậm luân chuyển."),
    };

    public async Task<List<AbcRow>> AnalyzeAsync(int months, DateTime? asOf = null)
    {
        months = Math.Clamp(months, 3, 36);
        var end = (asOf ?? DateTime.Today).Date; var start = new DateTime(end.Year, end.Month, 1).AddMonths(-(months - 1));
        var moves = await _db.InventoryDocLines.AsNoTracking().Where(l => l.InventoryDoc!.Type == InvDocType.Issue && l.InventoryDoc.Status == DocStatus.Posted && l.InventoryDoc.Date >= start && l.InventoryDoc.Date <= end)
            .Select(l => new { l.ItemId, l.InventoryDoc!.Date, l.Quantity, l.Amount }).ToListAsync();
        var items = await _db.Items.AsNoTracking().Where(i => i.IsActive && i.Type != ItemType.Service).ToListAsync();
        var stock = (await _db.StockLevels.AsNoTracking().GroupBy(s => s.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        var byItem = moves.GroupBy(m => m.ItemId).ToDictionary(g => g.Key, g => g.ToList());
        var input = items.Select(it =>
        {
            var qty = new decimal[months]; decimal value = 0;
            if (byItem.TryGetValue(it.Id, out var ms)) foreach (var m in ms) { var k = (m.Date.Year - start.Year) * 12 + m.Date.Month - start.Month; if (k >= 0 && k < months) qty[k] += m.Quantity; value += m.Amount; }
            return new AbcInput(it.Id, value, qty);
        }).ToList();
        var (a, b) = await AbcCutsAsync(); var (x, y) = await XyzCutsAsync();
        var byId = items.ToDictionary(i => i.Id);
        return Classify(input, a, b, x, y).Select(r =>
        {
            var q = stock.GetValueOrDefault(r.ItemId); var it = byId[r.ItemId];
            return new AbcRow(it, r.Value, r.SharePct, r.CumPct, r.Abc, r.Mean, r.Cv, r.Xyz, q, Math.Round(q * it.AvgCost, 0), r.Months);
        }).ToList();
    }
}
