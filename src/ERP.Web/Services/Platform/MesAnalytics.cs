using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record OeeRow(WorkCenter Center, decimal BaseMinutes, decimal PlannedStops, decimal PlannedMinutes, decimal UnplannedMinutes, decimal RunMinutes, decimal Good, decimal Scrap, decimal IdealMinutes,
    decimal Availability, decimal Performance, decimal Quality)
{
    public decimal Oee => Availability * Performance * Quality;
}
public record OeeDay(DateTime Day, decimal Availability, decimal Performance, decimal Quality, decimal Oee);
public record OutputRow(string Key, decimal Planned, decimal Good, decimal Scrap, decimal PlannedMinutes, decimal ActualMinutes, int Jobs)
{
    public decimal Attainment => Planned <= 0 ? 0 : Good / Planned;
    public decimal ScrapRate => Good + Scrap <= 0 ? 0 : Scrap / (Good + Scrap);
    public decimal TimeEfficiency => ActualMinutes <= 0 ? 0 : PlannedMinutes / ActualMinutes;
}
public record ParetoItem(string Name, decimal Minutes, int Count, decimal Share, decimal Cumulative);
public record OpYield(string Operation, decimal Good, decimal Scrap) { public decimal Fpy => Good + Scrap <= 0 ? 1 : Good / (Good + Scrap); }
public record OrderYield(ProductionOrder Order, decimal Rty, int Operations);
public record InspectionStat(QcStage Stage, int Total, int Pass, int Conditional, int Fail, decimal LotQty, decimal RejectedQty)
{
    public decimal FirstPassRate => Total == 0 ? 0 : (decimal)Pass / Total;
    public decimal DefectRate => LotQty <= 0 ? 0 : RejectedQty / LotQty;
}
public record QualityReport(List<OpYield> Operations, List<OrderYield> Orders, List<InspectionStat> Inspections, List<ScrapRow> Reasons);

/// <summary>Phân tích hiệu suất sản xuất: OEE, báo cáo sản lượng so với kế hoạch, Pareto dừng máy, chất lượng và tỷ lệ đạt lần đầu</summary>
public class AnalyticsService
{
    private readonly ErpDbContext _db;
    public AnalyticsService(ErpDbContext db) => _db = db;

    private static decimal Overlap(DateTime aStart, DateTime? aEnd, DateTime from, DateTime to)
    {
        var s = aStart > from ? aStart : from; var e = (aEnd ?? DateTime.Now) < to ? (aEnd ?? DateTime.Now) : to;
        return e > s ? (decimal)(e - s).TotalMinutes : 0;
    }

    /// <summary>OEE = Sẵn sàng × Hiệu suất × Chất lượng. Thời gian kế hoạch lấy theo ngày làm việc ("calendar": các ngày trừ Chủ nhật; "active": chỉ ngày có sản lượng hoặc dừng máy) × giờ làm mỗi ngày,
    /// trừ thời gian dừng theo kế hoạch (nhóm "Bảo trì theo kế hoạch"). Hiệu suất = thời gian lý tưởng ÷ thời gian chạy, tối đa 100%.</summary>
    public async Task<List<OeeRow>> OeeAsync(DateTime from, DateTime to, string basis = "active", int? workCenterId = null)
    {
        var start = from.Date; var end = to.Date.AddDays(1);
        var wcs = await _db.WorkCenters.AsNoTracking().Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine) && (workCenterId == null || w.Id == workCenterId)).ToListAsync();
        var outs = await _db.ProductionOutputs.AsNoTracking().Include(o => o.ProductionOrder).Where(o => o.Date >= start && o.Date < end && o.WorkCenterId != null).ToListAsync();
        var logs = await _db.ResourceStatusLogs.AsNoTracking().Include(l => l.DowntimeReason).Where(l => l.StartedAt < end && (l.EndedAt == null || l.EndedAt >= start) && (l.State == ResourceState.Down || l.State == ResourceState.Maintenance)).ToListAsync();
        var stds = await _db.ResourceStandards.AsNoTracking().ToListAsync();
        var rows = new List<OeeRow>();
        foreach (var wc in wcs)
        {
            var wOut = outs.Where(o => o.WorkCenterId == wc.Id).ToList(); var wLogs = logs.Where(l => l.WorkCenterId == wc.Id).ToList();
            var days = new HashSet<DateTime>();
            if (basis == "calendar") { for (var d = start; d < end; d = d.AddDays(1)) if (d.DayOfWeek != DayOfWeek.Sunday) days.Add(d); }
            else
            {
                foreach (var o in wOut) days.Add(o.Date.Date);
                foreach (var l in wLogs) for (var d = l.StartedAt.Date < start ? start : l.StartedAt.Date; d < end && d <= (l.EndedAt ?? DateTime.Now).Date; d = d.AddDays(1)) days.Add(d);
            }
            if (days.Count == 0) continue;
            var baseMin = days.Count * wc.HoursPerDay * 60m;
            decimal planned = 0, unplanned = 0;
            foreach (var l in wLogs)
            {
                var m = Overlap(l.StartedAt, l.EndedAt, start, end);
                if (l.DowntimeReason?.Category == DowntimeCategory.Planned || l.State == ResourceState.Maintenance && l.DowntimeReasonId == null && false) planned += m; else unplanned += m;
            }
            var plannedTime = Math.Max(0, baseMin - planned);
            if (plannedTime <= 0) continue;
            unplanned = Math.Min(unplanned, plannedTime);
            var run = plannedTime - unplanned;
            decimal good = wOut.Sum(o => o.GoodQty), scrap = wOut.Sum(o => o.ScrapQty), ideal = 0;
            foreach (var g in wOut.GroupBy(o => o.ProductionOrder?.ItemId))
            {
                var std = stds.FirstOrDefault(s => s.WorkCenterId == wc.Id && s.ItemId == g.Key) ?? stds.FirstOrDefault(s => s.WorkCenterId == wc.Id && s.ItemId == null);
                var uph = std?.UnitsPerHour > 0 ? std.UnitsPerHour : wc.UnitsPerHour;
                if (uph > 0) ideal += (g.Sum(o => o.GoodQty + o.ScrapQty) / uph) * 60m;
            }
            var a = run / plannedTime;
            var p = run <= 0 ? 0 : Math.Min(1m, ideal / run);
            var q = good + scrap <= 0 ? 1 : good / (good + scrap);
            rows.Add(new OeeRow(wc, baseMin, planned, plannedTime, unplanned, run, good, scrap, ideal, a, p, q));
        }
        return rows.OrderBy(r => r.Center.Code).ToList();
    }

    public async Task<List<OeeDay>> OeeTrendAsync(int workCenterId, DateTime from, DateTime to)
    {
        var res = new List<OeeDay>();
        for (var d = from.Date; d <= to.Date && res.Count < 120; d = d.AddDays(1))
        {
            var r = (await OeeAsync(d, d, "active", workCenterId)).FirstOrDefault();
            if (r != null) res.Add(new OeeDay(d, r.Availability, r.Performance, r.Quality, r.Oee));
        }
        return res;
    }

    /// <summary>Thực tế so với kế hoạch theo chuyền, ca hoặc sản phẩm (đơn vị là lệnh việc đã phát xuống xưởng)</summary>
    public async Task<List<OutputRow>> OutputAsync(DateTime from, DateTime to, string dimension)
    {
        var end = to.Date.AddDays(1);
        var jobs = await _db.WorkJobs.AsNoTracking().Include(j => j.WorkCenter).Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Where(j => j.Status != WorkJobStatus.Cancelled && j.PlannedDate >= from.Date && j.PlannedDate < end).ToListAsync();
        string Key(WorkJob j) => dimension switch { "shift" => j.Shift, "product" => j.ProductionOrder?.Item?.Code + " " + j.ProductionOrder?.Item?.Name, _ => j.WorkCenter?.Code + " " + j.WorkCenter?.Name };
        return jobs.GroupBy(Key).Select(g => new OutputRow(g.Key ?? "", g.Sum(j => j.PlannedQty), g.Sum(j => j.GoodQty), g.Sum(j => j.ScrapQty), g.Sum(j => (decimal)(j.PlannedEnd - j.PlannedStart).TotalMinutes), g.Sum(j => j.Minutes), g.Count())).OrderBy(r => r.Key).ToList();
    }

    /// <summary>Pareto thời gian dừng theo nguyên nhân (danh mục) hoặc theo thiết bị (chuyền / máy)</summary>
    public async Task<List<ParetoItem>> ParetoAsync(DateTime from, DateTime to, string by)
    {
        var start = from.Date; var end = to.Date.AddDays(1);
        var logs = await _db.ResourceStatusLogs.AsNoTracking().Include(l => l.DowntimeReason).Include(l => l.WorkCenter).Where(l => l.StartedAt < end && (l.EndedAt == null || l.EndedAt >= start) && (l.State == ResourceState.Down || l.State == ResourceState.Maintenance)).ToListAsync();
        var groups = logs.GroupBy(l => by == "equipment" ? (l.WorkCenter?.Code + " " + l.WorkCenter?.Name) : (l.DowntimeReason?.Name ?? l.Reason ?? "(chưa ghi nguyên nhân)"))
            .Select(g => (Name: g.Key ?? "", Min: g.Sum(l => Overlap(l.StartedAt, l.EndedAt, start, end)), Cnt: g.Count())).Where(x => x.Min > 0).OrderByDescending(x => x.Min).ToList();
        var total = groups.Sum(x => x.Min); decimal cum = 0; var res = new List<ParetoItem>();
        foreach (var x in groups) { cum += x.Min; res.Add(new ParetoItem(x.Name, Math.Round(x.Min, 1), x.Cnt, total == 0 ? 0 : x.Min / total, total == 0 ? 0 : cum / total)); }
        return res;
    }

    /// <summary>Pareto dạng SVG: cột là phút dừng, đường là phần trăm lũy kế</summary>
    public static string ParetoSvg(List<ParetoItem> items, int w = 900, int h = 300)
    {
        if (items.Count == 0) return "";
        var ci = CultureInfo.InvariantCulture; const int pl = 48, pr = 44, pt = 14, pb = 92;
        var shown = items.Take(12).ToList(); var max = shown.Max(i => i.Minutes); if (max <= 0) max = 1;
        var bw = (w - pl - pr) / (double)shown.Count;
        string F(double d) => d.ToString("0.#", ci);
        var sb = new StringBuilder($"<svg viewBox=\"0 0 {w} {h}\" width=\"100%\" style=\"max-width:{w}px\" role=\"img\">");
        double Yv(decimal v) => pt + (h - pt - pb) * (1 - (double)(v / max)); double Yp(decimal p) => pt + (h - pt - pb) * (1 - (double)p);
        for (var i = 0; i <= 4; i++) { var y = pt + (h - pt - pb) * i / 4.0; sb.Append($"<line x1=\"{pl}\" x2=\"{w - pr}\" y1=\"{F(y)}\" y2=\"{F(y)}\" stroke=\"#ddd\"/><text x=\"{pl - 4}\" y=\"{F(y + 4)}\" font-size=\"10\" text-anchor=\"end\">{(max * (4 - i) / 4).ToString("0", ci)}</text><text x=\"{w - pr + 4}\" y=\"{F(y + 4)}\" font-size=\"10\">{(100 - i * 25)}%</text>"); }
        for (var i = 0; i < shown.Count; i++)
        {
            var it = shown[i]; var x = pl + i * bw; var y = Yv(it.Minutes);
            sb.Append($"<rect x=\"{F(x + 4)}\" y=\"{F(y)}\" width=\"{F(bw - 8)}\" height=\"{F(h - pb - y)}\" fill=\"#0d6efd\"><title>{System.Net.WebUtility.HtmlEncode(it.Name)}: {it.Minutes.ToString("0.#", ci)} phút ({(it.Share * 100).ToString("0.#", ci)}%)</title></rect>");
            sb.Append($"<text transform=\"translate({F(x + bw / 2)},{h - pb + 10}) rotate(40)\" font-size=\"10\">{System.Net.WebUtility.HtmlEncode(it.Name.Length > 22 ? it.Name[..22] + "…" : it.Name)}</text>");
        }
        sb.Append("<polyline fill=\"none\" stroke=\"#dc3545\" stroke-width=\"2\" points=\"" + string.Join(" ", shown.Select((it, i) => $"{F(pl + i * bw + bw / 2)},{F(Yp(it.Cumulative))}")) + "\"/>");
        foreach (var (it, i) in shown.Select((it, i) => (it, i))) sb.Append($"<circle cx=\"{F(pl + i * bw + bw / 2)}\" cy=\"{F(Yp(it.Cumulative))}\" r=\"3\" fill=\"#dc3545\"/>");
        return sb.Append("</svg>").ToString();
    }

    /// <summary>Tỷ lệ đạt lần đầu (FPY) theo công đoạn, năng suất qua mọi công đoạn (RTY) theo lệnh và kết quả kiểm tra chất lượng theo công đoạn kiểm</summary>
    public async Task<QualityReport> QualityAsync(DateTime from, DateTime to)
    {
        var start = from.Date; var end = to.Date.AddDays(1);
        var outs = await _db.ProductionOutputs.AsNoTracking().Include(o => o.Operation).Include(o => o.ScrapReason).Include(o => o.ProductionOrder).ThenInclude(p => p!.Item).Where(o => o.Date >= start && o.Date < end).ToListAsync();
        var ops = outs.GroupBy(o => o.Operation?.Name ?? "(không theo công đoạn)").Select(g => new OpYield(g.Key, g.Sum(o => o.GoodQty), g.Sum(o => o.ScrapQty))).Where(o => o.Good + o.Scrap > 0).OrderBy(o => o.Fpy).ToList();
        var orders = outs.Where(o => o.ProductionOperationId != null).GroupBy(o => o.ProductionOrderId).Select(g =>
        {
            var perOp = g.GroupBy(o => o.ProductionOperationId).Select(x => new { G = x.Sum(o => o.GoodQty), S = x.Sum(o => o.ScrapQty) }).Where(x => x.G + x.S > 0).ToList();
            var rty = perOp.Aggregate(1m, (acc, x) => acc * (x.G / (x.G + x.S)));
            return new OrderYield(g.First().ProductionOrder!, rty, perOp.Count);
        }).OrderBy(o => o.Rty).ToList();
        var insp = await _db.QcInspections.AsNoTracking().Where(i => i.Status == QcStatus.Completed && i.Date >= start && i.Date < end).ToListAsync();
        var stats = insp.GroupBy(i => i.Stage).Select(g => new InspectionStat(g.Key, g.Count(), g.Count(i => i.Result == QcResult.Pass), g.Count(i => i.Result == QcResult.Conditional), g.Count(i => i.Result == QcResult.Fail), g.Sum(i => i.LotQty), g.Sum(i => i.RejectedQty))).OrderBy(s => s.Stage).ToList();
        var reasons = outs.Where(o => o.ScrapQty > 0).GroupBy(o => o.ScrapReason?.Name ?? "(chưa ghi nguyên nhân)").Select(g => new ScrapRow(g.Key, 0, g.Sum(o => o.ScrapQty), g.Count())).OrderByDescending(r => r.Scrap).ToList();
        return new QualityReport(ops, orders, stats, reasons);
    }
}

public record AndonLine(WorkCenter Center, ResourceState State, string Detail, int Minutes, string? Job, string? Item, decimal Good, decimal Plan, decimal TodayGood, decimal TodayTarget, List<AndonCall> Calls);
public record AndonBoard(List<AndonLine> Lines, int Running, int Down, int Waiting, int Maintenance, int OpenCalls, int LateOrders, int OpenCcp, int OverdueIpqc, decimal? Oee, DateTime At);

/// <summary>Bảng Andon: trạng thái từng chuyền theo thời gian thực, gọi hỗ trợ từ chuyền và các chỉ số điều hành xưởng</summary>
public class AndonService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly ResourceStateService _state; private readonly NotificationService _notify; private readonly AnalyticsService _an; private readonly IpqcService _ipqc;
    public AndonService(ErpDbContext db, CurrentUser user, ResourceStateService state, NotificationService notify, AnalyticsService an, IpqcService ipqc) { _db = db; _user = user; _state = state; _notify = notify; _an = an; _ipqc = ipqc; }

    public async Task<AndonBoard> BoardAsync(ISet<int>? allowedCenters = null)
    {
        var snap = (await _state.SnapshotAsync()).Where(s => s.Center.Kind is ResourceKind.Line or ResourceKind.Machine && (allowedCenters == null || allowedCenters.Contains(s.Center.Id))).ToList();
        var today = DateTime.Today; var now = DateTime.Now;
        var calls = await _db.AndonCalls.AsNoTracking().Where(c => c.ResolvedAt == null).OrderBy(c => c.RaisedAt).ToListAsync();
        var running = (await _db.WorkJobs.AsNoTracking().Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Where(j => j.Status == WorkJobStatus.InProgress).ToListAsync()).GroupBy(j => j.WorkCenterId).ToDictionary(g => g.Key ?? 0, g => g.OrderBy(j => j.StartedAt).First());
        var target = (await _db.WorkJobs.AsNoTracking().Where(j => j.Status != WorkJobStatus.Cancelled && j.PlannedDate == today).GroupBy(j => j.WorkCenterId).Select(g => new { g.Key, Q = g.Sum(j => j.PlannedQty) }).ToListAsync()).ToDictionary(x => x.Key ?? 0, x => x.Q);
        var lines = snap.Select(s =>
        {
            running.TryGetValue(s.Center.Id, out var j);
            return new AndonLine(s.Center, s.State, s.Detail, s.Minutes, j?.Number, j?.ProductionOrder?.Item?.Name, j?.GoodQty ?? 0, j?.PlannedQty ?? 0, s.TodayGood, target.GetValueOrDefault(s.Center.Id), calls.Where(c => c.WorkCenterId == s.Center.Id).ToList());
        }).OrderBy(l => l.Center.Code).ToList();
        var late = (await ProgressCore.ComputeAsync(_db, DispatchService.DefaultTolerancePct, now)).Count(p => p.Health == "late");
        var oee = await _an.OeeAsync(today, today, "active");
        var ipqc = (await _ipqc.DueAsync(now)).Count(t => t.State == "overdue");
        return new AndonBoard(lines, lines.Count(l => l.State == ResourceState.Running), lines.Count(l => l.State == ResourceState.Down), lines.Count(l => l.State == ResourceState.Waiting), lines.Count(l => l.State == ResourceState.Maintenance),
            calls.Count, late, await _db.CcpDeviations.CountAsync(d => d.Open), ipqc, oee.Count == 0 ? null : Math.Round(oee.Sum(r => r.Oee * r.PlannedMinutes) / Math.Max(1, oee.Sum(r => r.PlannedMinutes)), 3), now);
    }

    public async Task<AndonCall> RaiseAsync(int workCenterId, AndonKind kind, string? message, string? clientRef, DateTime? at = null)
    {
        if (clientRef != null) { var dup = await _db.AndonCalls.FirstOrDefaultAsync(c => c.ClientRef == clientRef); if (dup != null) return dup; }
        var wc = await _db.WorkCenters.FindAsync(workCenterId) ?? throw new BusinessException("Không tìm thấy chuyền / máy.");
        var open = await _db.AndonCalls.FirstOrDefaultAsync(c => c.WorkCenterId == workCenterId && c.Kind == kind && c.ResolvedAt == null);
        if (open != null) return open;   // đã có cuộc gọi cùng loại đang chờ
        var call = new AndonCall { WorkCenterId = workCenterId, Kind = kind, Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim(), RaisedAt = at ?? DateTime.Now, RaisedByName = _user.Name, ClientRef = clientRef };
        _db.AndonCalls.Add(call);
        await _db.SaveChangesAsync();
        var roles = kind switch { AndonKind.Maintenance => new[] { AppRoles.Maintenance, AppRoles.Production, AppRoles.Admin }, AndonKind.Quality => new[] { AppRoles.Quality, AppRoles.Production, AppRoles.Admin }, AndonKind.Material => new[] { AppRoles.Warehouse, AppRoles.Production, AppRoles.Admin }, _ => new[] { AppRoles.Production, AppRoles.Admin } };
        await _notify.NotifyAsync(roles, null, $"Andon: {wc.Code} gọi {kind.GetDisplayName().ToLower()}", call.Message, "/Andon", "danger", "MES");
        return call;
    }

    public async Task AckAsync(int id)
    {
        var c = await _db.AndonCalls.FindAsync(id) ?? throw new BusinessException("Không tìm thấy cuộc gọi.");
        if (c.ResolvedAt != null) throw new BusinessException("Cuộc gọi đã được xử lý.");
        if (c.AckedAt != null) return;
        c.AckedAt = DateTime.Now; c.AckedByName = _user.Name;
        await _db.SaveChangesAsync();
    }

    public async Task ResolveAsync(int id)
    {
        var c = await _db.AndonCalls.FindAsync(id) ?? throw new BusinessException("Không tìm thấy cuộc gọi.");
        if (c.ResolvedAt != null) return;
        c.AckedAt ??= DateTime.Now; c.AckedByName ??= _user.Name; c.ResolvedAt = DateTime.Now; c.ResolvedByName = _user.Name;
        await _db.SaveChangesAsync();
    }
}

public record MesReconRow(ProductionOrder Order, decimal MesGood, decimal ErpCompleted, decimal ErpReceived, decimal MaterialRequired, decimal MaterialIssued, decimal IssuedPosted, List<string> Flags);
public record IntegrationSummary(int OrdersReleased, int Outputs, int IssueDocs, int ReceiptDocs, int ScaleTickets, int ApiClients);

/// <summary>Đối soát MES với ERP (ISA-95): lệnh sản xuất xuống xưởng, kết quả về ERP (sản lượng, tiêu hao, phế phẩm, nhập kho thành phẩm), xuất NVL và nhập kho theo lệnh</summary>
public class IntegrationService
{
    private readonly ErpDbContext _db;
    public IntegrationService(ErpDbContext db) => _db = db;

    public async Task<IntegrationSummary> SummaryAsync(DateTime from, DateTime to)
    {
        var start = from.Date; var end = to.Date.AddDays(1);
        return new IntegrationSummary(
            await _db.ProductionOrders.CountAsync(p => p.Status == ProductionStatus.Released || p.Status == ProductionStatus.InProgress),
            await _db.ProductionOutputs.CountAsync(o => o.Date >= start && o.Date < end),
            await _db.InventoryDocs.CountAsync(d => d.Origin == DocOrigin.Production && d.Type == InvDocType.Issue && d.Date >= start && d.Date < end),
            await _db.InventoryDocs.CountAsync(d => d.Origin == DocOrigin.Production && d.Type == InvDocType.Receipt && d.Date >= start && d.Date < end),
            await _db.ScaleTickets.CountAsync(t => t.WeighedAt >= start && t.WeighedAt < end),
            await _db.ApiClients.CountAsync(c => c.IsActive));
    }

    public async Task<List<MesReconRow>> ReconcileAsync(DateTime from, DateTime to)
    {
        var start = from.Date; var end = to.Date.AddDays(1);
        var orders = await _db.ProductionOrders.AsNoTracking().Include(p => p.Item).Include(p => p.Lines).Include(p => p.Operations).Include(p => p.Outputs)
            .Where(p => p.Status != ProductionStatus.Cancelled && p.Status != ProductionStatus.Draft && ((p.StartDate >= start && p.StartDate < end) || (p.CompletedDate >= start && p.CompletedDate < end))).AsSplitQuery().OrderBy(p => p.Number).ToListAsync();
        var ids = orders.Select(o => o.Id).ToList();
        var docs = await _db.InventoryDocLines.AsNoTracking().Where(l => l.InventoryDoc!.Origin == DocOrigin.Production && l.InventoryDoc.Status == DocStatus.Posted && l.InventoryDoc.OriginId != null && ids.Contains(l.InventoryDoc.OriginId.Value))
            .Select(l => new { Order = l.InventoryDoc!.OriginId!.Value, l.InventoryDoc.Type, l.ItemId, l.Quantity }).ToListAsync();
        var res = new List<MesReconRow>();
        foreach (var po in orders)
        {
            var mine = docs.Where(d => d.Order == po.Id).ToList();
            var mesGood = ManufacturingService.RecordedGood(po);
            var received = mine.Where(d => d.Type == InvDocType.Receipt && d.ItemId == po.ItemId).Sum(d => d.Quantity);
            var rmIssued = mine.Where(d => d.Type == InvDocType.Issue && d.ItemId != po.ItemId).Sum(d => d.Quantity) - mine.Where(d => d.Type == InvDocType.Receipt && d.ItemId != po.ItemId).Sum(d => d.Quantity);
            var req = po.Lines.Sum(l => l.RequiredQty); var iss = po.Lines.Sum(l => l.IssuedQty);
            var flags = new List<string>();
            if (po.Status is ProductionStatus.Completed or ProductionStatus.Closed)
            {
                if (mesGood > 0 && Math.Abs(mesGood - po.CompletedQty) > 0.0005m) flags.Add($"Sản lượng MES ({mesGood:0.###}) khác số hoàn thành ({po.CompletedQty:0.###})");
                if (Math.Abs(received - po.CompletedQty) > 0.0005m) flags.Add($"Nhập kho ({received:0.###}) khác số hoàn thành ({po.CompletedQty:0.###})");
            }
            if (Math.Abs(rmIssued - iss) > 0.0005m) flags.Add($"NVL ghi trên lệnh ({iss:0.###}) khác phiếu kho ròng ({rmIssued:0.###})");
            if (po.Status is ProductionStatus.InProgress && po.Operations.Any() && po.Outputs.Count == 0 && iss > 0) flags.Add("Đã xuất NVL nhưng chưa có sản lượng ghi nhận");
            res.Add(new MesReconRow(po, mesGood, po.CompletedQty, received, req, iss, rmIssued, flags));
        }
        return res;
    }
}

public record ActualCost(decimal Labor, decimal Overhead, decimal Hours, string Basis, bool HasMesData);

/// <summary>Chi phí nhân công và sản xuất chung thực tế của lệnh từ dữ liệu MES (giờ làm của công nhân, giờ máy) × đơn giá của chuyền, để đẩy vào giá thành</summary>
public class ActualCostService
{
    private readonly ErpDbContext _db;
    public ActualCostService(ErpDbContext db) => _db = db;

    public async Task<ActualCost> ComputeAsync(ProductionOrder po)
    {
        var outs = await _db.ProductionOutputs.AsNoTracking().Where(o => o.ProductionOrderId == po.Id && o.WorkCenterId != null).ToListAsync();
        var wcs = await _db.WorkCenters.AsNoTracking().ToDictionaryAsync(w => w.Id);
        var times = await _db.WorkTimeEntries.AsNoTracking().Where(w => w.ProductionOrderId == po.Id && w.EndAt != null && w.WorkCenterId != null).ToListAsync();
        if (outs.Count == 0 && times.Count == 0) return new ActualCost(0, 0, 0, "", false);
        var overhead = outs.Sum(o => o.Minutes / 60m * wcs[o.WorkCenterId!.Value].OverheadRatePerHour);
        decimal labor; string basis;
        if (times.Count > 0) { labor = times.Sum(w => w.Minutes / 60m * wcs[w.WorkCenterId!.Value].LaborRatePerHour); basis = "giờ làm thực tế của công nhân (vào / ra việc) × đơn giá nhân công của chuyền, giờ máy × đơn giá SXC"; }
        else { labor = outs.Sum(o => o.Minutes / 60m * Math.Max(1, o.Workers) * wcs[o.WorkCenterId!.Value].LaborRatePerHour); basis = "giờ máy × số công nhân ghi nhận × đơn giá nhân công của chuyền, giờ máy × đơn giá SXC"; }
        return new ActualCost(Math.Round(labor, 0), Math.Round(overhead, 0), outs.Sum(o => o.Minutes) / 60m, basis, true);
    }
}

/// <summary>Phân quyền theo xưởng: người dùng được gán xưởng chỉ thấy chuyền, máy thuộc các xưởng đó; người dùng không có dòng nào (hoặc quản trị) thấy tất cả</summary>
public class WorkshopScope
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user;
    public WorkshopScope(ErpDbContext db, CurrentUser user) { _db = db; _user = user; }

    /// <summary>Mã các chuyền / máy / xưởng được phép; null = không giới hạn</summary>
    public async Task<HashSet<int>?> AllowedCentersAsync()
    {
        if (_user.Id == null || _user.Principal?.IsInRole(AppRoles.Admin) == true) return null;
        var shops = await _db.WorkshopAccesses.AsNoTracking().Where(a => a.UserId == _user.Id).Select(a => a.WorkCenterId).ToListAsync();
        if (shops.Count == 0) return null;
        var set = (await _db.WorkCenters.AsNoTracking().Where(w => shops.Contains(w.Id) || (w.ParentId != null && shops.Contains(w.ParentId.Value))).Select(w => w.Id).ToListAsync()).ToHashSet();
        return set;
    }

    public async Task EnsureAsync(int? workCenterId)
    {
        var allowed = await AllowedCentersAsync();
        if (allowed == null || workCenterId == null) return;
        if (!allowed.Contains(workCenterId.Value)) throw new BusinessException("Bạn không có quyền với xưởng này.");
    }

    public async Task SaveAsync(int userId, IEnumerable<int> workshopIds)
    {
        var want = workshopIds.Distinct().ToList();
        var have = await _db.WorkshopAccesses.Where(a => a.UserId == userId).ToListAsync();
        _db.WorkshopAccesses.RemoveRange(have.Where(a => !want.Contains(a.WorkCenterId)));
        foreach (var w in want.Where(w => have.All(a => a.WorkCenterId != w))) _db.WorkshopAccesses.Add(new WorkshopAccess { UserId = userId, WorkCenterId = w });
        await _db.SaveChangesAsync();
    }
}
