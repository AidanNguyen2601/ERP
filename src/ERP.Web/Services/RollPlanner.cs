namespace ERP.Web.Services;

/// <summary>Nhu cầu chạy máy sóng của một đơn: tấm có khổ ngang cuộn (WidthMm) và dài dọc cuộn (LengthMm)</summary>
public record RollDemand(int Id, string Board, string Label, decimal WidthMm, decimal LengthMm, decimal Sheets, DateTime? Due);

public record RollLine(RollDemand Demand, int Ups, decimal Sheets)
{
    public decimal Over(decimal need) => Math.Max(0, Sheets - need);
}

/// <summary>Một lượt chạy: khổ cuộn, chiều dài chạy và các đơn ghép cạnh nhau theo chiều ngang</summary>
public record RollRun(string Board, decimal RollMm, decimal RunMeters, List<RollLine> Lines, decimal EdgeMm)
{
    public decimal UsedMm => Lines.Sum(l => l.Ups * l.Demand.WidthMm);
    public decimal TrimMm => RollMm - UsedMm;
    public decimal TrimPct => RollMm == 0 ? 0 : Math.Round(TrimMm * 100m / RollMm, 1);
    public decimal TrimM2 => Math.Round(TrimMm / 1000m * RunMeters, 1);
    public int TotalUps => Lines.Sum(l => l.Ups);
}

public record RollPlan(List<RollRun> Runs, List<RollDemand> Unfit, decimal TrimM2, decimal BaselineTrimM2)
{
    public decimal SavedM2 => BaselineTrimM2 - TrimM2;
}

/// <summary>
/// Ghép các đơn cùng loại giấy (cùng sóng, giấy mặt, giấy sóng) lên chung một lượt chạy máy sóng để giảm phần xén bỏ.
/// Mỗi lượt: chọn đơn gấp nhất làm đơn chính, thử từng khổ cuộn, xếp tối đa số tấm song song cho đơn chính rồi lấp phần khổ còn lại bằng các đơn khác
/// (chỉ lấp khi số tấm không vượt nhu cầu quá dung sai), chọn khổ cuộn có tỷ lệ xén thấp nhất. Là gợi ý, không thay đổi lệnh sản xuất.
/// </summary>
public static class RollPlanner
{
    public static RollPlan Plan(IEnumerable<RollDemand> demands, IReadOnlyList<decimal> rolls, decimal edgeMm, int maxUps, decimal tolPct)
    {
        var runs = new List<RollRun>(); var unfit = new List<RollDemand>(); decimal baseline = 0;
        var rollList = rolls.Where(r => r > 0).OrderBy(r => r).ToList();
        var maxRoll = rollList.Count == 0 ? 0 : rollList.Max();
        maxUps = Math.Max(1, maxUps);
        foreach (var board in demands.Where(d => d.Sheets > 0).GroupBy(d => d.Board).OrderBy(g => g.Key))
        {
            var rem = new Dictionary<int, decimal>(); var all = new List<RollDemand>();
            foreach (var d in board)
            {
                if (d.WidthMm <= 0 || d.LengthMm <= 0 || d.WidthMm > maxRoll - edgeMm) { unfit.Add(d); continue; }
                rem[d.Id] = d.Sheets; all.Add(d); baseline += Alone(d, rollList, edgeMm, maxUps);
            }
            while (rem.Values.Any(v => v > 0))
            {
                var main = all.Where(d => rem[d.Id] > 0).OrderBy(d => d.Due ?? DateTime.MaxValue).ThenByDescending(d => rem[d.Id] * d.LengthMm).First();
                RollRun? best = null;
                foreach (var r in rollList)
                {
                    var avail = r - edgeMm; if (main.WidthMm > avail) continue;
                    var u1 = (int)Math.Min(maxUps, Math.Floor(avail / main.WidthMm));
                    var perUp1 = Math.Ceiling(rem[main.Id] / u1);
                    var meters = perUp1 * main.LengthMm / 1000m;
                    var lines = new List<RollLine> { new(main, u1, u1 * perUp1) };
                    var left = avail - u1 * main.WidthMm; var ups = u1;
                    foreach (var o in all.Where(d => d.Id != main.Id && rem[d.Id] > 0).OrderByDescending(d => d.WidthMm).ThenBy(d => d.Due ?? DateTime.MaxValue))
                    {
                        var perUp = Math.Floor(meters * 1000m / o.LengthMm); if (perUp < 1) continue;
                        var fit = (int)Math.Floor(left / o.WidthMm);
                        var cap = (int)Math.Floor(rem[o.Id] * (1 + tolPct / 100m) / perUp);
                        var u = Math.Min(Math.Min(fit, cap), maxUps - ups); if (u < 1) continue;
                        lines.Add(new RollLine(o, u, u * perUp)); left -= u * o.WidthMm; ups += u;
                    }
                    var run = new RollRun(board.Key, r, meters, lines, edgeMm);
                    if (best == null || run.TrimPct < best.TrimPct || (run.TrimPct == best.TrimPct && run.Lines.Count > best.Lines.Count)) best = run;
                }
                if (best == null) { rem[main.Id] = 0; unfit.Add(main); continue; }
                runs.Add(best);
                foreach (var l in best.Lines) rem[l.Demand.Id] = Math.Max(0, rem[l.Demand.Id] - l.Sheets);
            }
        }
        return new RollPlan(runs, unfit, Math.Round(runs.Sum(r => r.TrimM2), 1), Math.Round(baseline, 1));
    }

    /// <summary>Phần xén (m²) nếu đơn chạy riêng trên khổ cuộn tốt nhất</summary>
    private static decimal Alone(RollDemand d, List<decimal> rolls, decimal edge, int maxUps)
    {
        decimal best = decimal.MaxValue;
        foreach (var r in rolls)
        {
            var avail = r - edge; if (d.WidthMm > avail) continue;
            var u = (int)Math.Min(maxUps, Math.Floor(avail / d.WidthMm));
            var meters = Math.Ceiling(d.Sheets / u) * d.LengthMm / 1000m;
            var trimM2 = (r - u * d.WidthMm) / 1000m * meters;
            if (trimM2 < best) best = trimM2;
        }
        return best == decimal.MaxValue ? 0 : best;
    }
}
