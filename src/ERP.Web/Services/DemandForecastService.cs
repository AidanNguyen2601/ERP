using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Dự báo nhu cầu theo tháng từ lịch sử đơn bán: tự chọn phương pháp (trung bình trượt, san bằng mũ, theo mùa) có sai số kiểm thử ngược thấp nhất</summary>
public class DemandForecastService
{
    private readonly ErpDbContext _db;
    public DemandForecastService(ErpDbContext db) => _db = db;

    public record Result(int ItemId, string Code, string Name, string Method, decimal Error, decimal[] History, decimal[] Forecast);

    /// <summary>Số lượng đặt theo tháng (đơn bán không hủy, tính theo ngày đơn) trong <paramref name="months"/> tháng gần nhất tính tới tháng trước</summary>
    public async Task<Dictionary<int, decimal[]>> HistoryAsync(int months, string? search = null)
    {
        var end = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); var start = end.AddMonths(-months);
        var q = _db.SalesOrderLines.Where(l => l.SalesOrder!.Status != SoStatus.Cancelled && l.SalesOrder.Status != SoStatus.Draft && l.SalesOrder.Date >= start && l.SalesOrder.Date < end);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(l => l.Item!.Code.Contains(search) || l.Item.Name.Contains(search));
        var rows = await q.Select(l => new { l.ItemId, l.SalesOrder!.Date.Year, l.SalesOrder.Date.Month, l.Quantity }).ToListAsync();
        var res = new Dictionary<int, decimal[]>();
        foreach (var g in rows.GroupBy(r => r.ItemId))
        {
            var a = new decimal[months];
            foreach (var r in g) { var idx = (r.Year - start.Year) * 12 + r.Month - start.Month; if (idx >= 0 && idx < months) a[idx] += r.Quantity; }
            res[g.Key] = a;
        }
        return res;
    }

    // ------------------------------------------------------------------ phương pháp
    public static decimal[] MovingAverage(decimal[] h, int horizon, int window = 3)
    {
        var buf = h.ToList(); var o = new decimal[horizon];
        for (var i = 0; i < horizon; i++) { var w = buf.Skip(Math.Max(0, buf.Count - window)).ToList(); var v = w.Count == 0 ? 0 : w.Average(); o[i] = Math.Round(v, 3); buf.Add(v); }
        return o;
    }

    public static decimal Smooth(decimal[] h, decimal alpha)
    {
        if (h.Length == 0) return 0; var s = h[0];
        for (var i = 1; i < h.Length; i++) s = alpha * h[i] + (1 - alpha) * s;
        return s;
    }
    public static decimal[] Exponential(decimal[] h, int horizon, decimal alpha) { var s = Math.Round(Smooth(h, alpha), 3); return Enumerable.Repeat(s, horizon).ToArray(); }

    /// <summary>Theo mùa: mức trung bình gần nhất × chỉ số mùa của tháng tương ứng (cần ít nhất 24 tháng lịch sử); <paramref name="lastIndex"/> là tháng đầu tiên của chuỗi để tính tháng lịch</summary>
    public static decimal[]? Seasonal(decimal[] h, int horizon, DateTime firstMonth)
    {
        if (h.Length < 24) return null;
        var avg = h.Average(); if (avg <= 0) return null;
        var idx = new decimal[12]; var cnt = new int[12];
        for (var i = 0; i < h.Length; i++) { var m = firstMonth.AddMonths(i).Month - 1; idx[m] += h[i] / avg; cnt[m]++; }
        for (var m = 0; m < 12; m++) idx[m] = cnt[m] == 0 ? 1 : idx[m] / cnt[m];
        var level = h.Skip(h.Length - 12).Average() / Math.Max(0.0001m, Enumerable.Range(h.Length - 12, 12).Average(i => idx[firstMonth.AddMonths(i).Month - 1]));
        var o = new decimal[horizon];
        for (var i = 0; i < horizon; i++) o[i] = Math.Round(level * idx[firstMonth.AddMonths(h.Length + i).Month - 1], 3);
        return o;
    }

    /// <summary>Sai số tuyệt đối tổng / tổng thực tế (WAPE) khi dự báo 1 bước cuốn chiếu trên <paramref name="test"/> tháng cuối</summary>
    private static decimal Backtest(decimal[] h, int test, Func<decimal[], decimal> oneStep)
    {
        decimal err = 0, act = 0;
        for (var t = h.Length - test; t < h.Length; t++) { var f = oneStep(h[..t]); err += Math.Abs(f - h[t]); act += h[t]; }
        return act <= 0 ? 1m : Math.Round(err / act, 4);
    }

    public static Result Build(int itemId, string code, string name, decimal[] hist, DateTime firstMonth, int horizon)
    {
        var test = Math.Min(6, Math.Max(0, hist.Length - 4));
        if (hist.Sum() <= 0 || test < 2) return new Result(itemId, code, name, "Chưa đủ dữ liệu", 1m, hist, new decimal[horizon]);
        var cand = new List<(string Name, decimal Err, decimal[] F)>
        {
            ("Trung bình trượt 3 tháng", Backtest(hist, test, p => MovingAverage(p, 1)[0]), MovingAverage(hist, horizon)),
            ("San bằng mũ α=0,2", Backtest(hist, test, p => Smooth(p, 0.2m)), Exponential(hist, horizon, 0.2m)),
            ("San bằng mũ α=0,5", Backtest(hist, test, p => Smooth(p, 0.5m)), Exponential(hist, horizon, 0.5m)),
        };
        var seas = Seasonal(hist, horizon, firstMonth);
        if (seas != null) cand.Add(("Theo mùa", Backtest(hist, test, p => p.Length >= 24 ? (Seasonal(p, 1, firstMonth)?[0] ?? 0) : p.Average()), seas));
        var best = cand.OrderBy(c => c.Err).First();
        return new Result(itemId, code, name, best.Name, best.Err, hist, best.F);
    }

    public async Task<List<Result>> RunAsync(int historyMonths, int horizon, string? search = null)
    {
        var hist = await HistoryAsync(historyMonths, search); var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-historyMonths);
        var items = await _db.Items.Where(i => hist.Keys.Contains(i.Id)).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();
        return items.OrderBy(i => i.Code).Select(i => Build(i.Id, i.Code, i.Name, hist[i.Id], first, horizon)).ToList();
    }

    /// <summary>Đổ dự báo vào các dòng kế hoạch tổng thể: dự báo ngoài đơn hàng đã xác nhận = max(0, dự báo − đơn đang mở giao trong tháng). Trả về số dòng cập nhật</summary>
    public async Task<int> ApplyToMpsAsync(int planId, int historyMonths = 24)
    {
        var lines = await _db.MpsLines.Where(l => l.MpsPlanId == planId).ToListAsync(); if (lines.Count == 0) return 0;
        var horizon = Math.Max(1, lines.Max(l => (l.Period.Year - DateTime.Today.Year) * 12 + l.Period.Month - DateTime.Today.Month) + 1);
        var hist = await HistoryAsync(historyMonths); var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-historyMonths);
        var open = await _db.SalesOrderLines.Where(l => (l.SalesOrder!.Status == SoStatus.Confirmed || l.SalesOrder.Status == SoStatus.PartiallyDelivered) && l.Quantity > l.DeliveredQty)
            .Select(l => new { l.ItemId, l.SalesOrder!.DeliveryDate, Rem = l.Quantity - l.DeliveredQty }).ToListAsync();
        var n = 0; var cache = new Dictionary<int, Result>();
        foreach (var l in lines)
        {
            if (!hist.TryGetValue(l.ItemId, out var h)) continue;
            if (!cache.TryGetValue(l.ItemId, out var r)) { r = Build(l.ItemId, "", "", h, first, horizon); cache[l.ItemId] = r; }
            var k = (l.Period.Year - DateTime.Today.Year) * 12 + l.Period.Month - DateTime.Today.Month;   // 0 = tháng hiện tại; dự báo bắt đầu từ tháng hiện tại
            if (k < 0 || k >= r.Forecast.Length) continue;
            var ordered = open.Where(o => o.ItemId == l.ItemId && o.DeliveryDate.Year == l.Period.Year && o.DeliveryDate.Month == l.Period.Month).Sum(o => o.Rem);
            l.ForecastQty = Math.Max(0, Math.Round(r.Forecast[k] - ordered, 0)); n++;
        }
        await _db.SaveChangesAsync();
        return n;
    }
}
