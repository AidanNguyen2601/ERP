using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Giữ lô / biệt trữ: lô bị giữ không được xuất kho (bán, cấp cho sản xuất) cho tới khi được giải phóng</summary>
public class LotHoldService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly NotificationService _notify;
    public LotHoldService(ErpDbContext db, CurrentUser user, NotificationService notify) { _db = db; _user = user; _notify = notify; }

    public async Task<LotHold> HoldAsync(int? itemId, string lotNo, string reason, LotHoldSource source, string? refType = null, int? refId = null)
    {
        lotNo = (lotNo ?? "").Trim();
        if (lotNo.Length == 0) throw new BusinessException("Nhập số lô cần giữ.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do giữ lô.");
        var dup = await _db.LotHolds.FirstOrDefaultAsync(h => h.Active && h.LotNo == lotNo && h.ItemId == itemId && h.RefType == refType && h.RefId == refId);
        if (dup != null) return dup;
        var h = new LotHold { ItemId = itemId, LotNo = lotNo, Reason = reason.Trim().Length > 300 ? reason.Trim()[..300] : reason.Trim(), Source = source, RefType = refType, RefId = refId, HeldByName = _user.Name };
        _db.LotHolds.Add(h);
        await _db.SaveChangesAsync();
        return h;
    }

    public async Task ReleaseAsync(int id, string? note)
    {
        var h = await _db.LotHolds.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lệnh giữ lô.");
        if (!h.Active) throw new BusinessException("Lô đã được giải phóng.");
        if (string.IsNullOrWhiteSpace(note)) throw new BusinessException("Nhập lý do giải phóng lô.");
        h.Active = false; h.ReleasedAt = DateTime.Now; h.ReleasedByName = _user.Name; h.ReleaseNote = note.Trim();
        await _db.SaveChangesAsync();
    }

    public async Task<int> ReleaseByRefAsync(string refType, int refId, string note)
    {
        var list = await _db.LotHolds.Where(h => h.Active && h.RefType == refType && h.RefId == refId).ToListAsync();
        foreach (var h in list) { h.Active = false; h.ReleasedAt = DateTime.Now; h.ReleasedByName = _user.Name; h.ReleaseNote = note; }
        if (list.Count > 0) await _db.SaveChangesAsync();
        return list.Count;
    }

    public async Task<bool> IsHeldAsync(int itemId, string lotNo) => await _db.LotHolds.AnyAsync(h => h.Active && h.LotNo == lotNo && (h.ItemId == null || h.ItemId == itemId));

    public Task NotifyQcFailAsync(QcInspection i, string? breach) =>
        _notify.NotifyAsync(new[] { AppRoles.Quality, AppRoles.Production, AppRoles.Admin }, null, $"Phiếu kiểm {i.Number} không đạt", $"{i.Item?.Name ?? ""} · lô {i.LotNo ?? "–"} · {i.RejectedQty.ToQty()} không đạt{(breach != null ? " · " + breach : "")}", $"/QcInspections/Details/{i.Id}", "danger", "MES");
}

public record IpqcTask(WorkJob Job, QcPlan Plan, DateTime? Last, DateTime Due, string State, int LateMinutes, int? OpenDraftId);

/// <summary>Kiểm tra trong quá trình (IPQC): lịch kiểm theo tần suất cho các lệnh việc đang chạy</summary>
public class IpqcService
{
    private readonly ErpDbContext _db; private readonly QualityService _qc;
    public IpqcService(ErpDbContext db, QualityService qc) { _db = db; _qc = qc; }

    private static bool Matches(QcPlan p, ProductionOrder po, string? op) =>
        (p.ItemId == po.ItemId || (p.ItemId == null && (p.ItemType == null || p.ItemType == po.Item?.Type))) && (string.IsNullOrEmpty(p.OperationName) || string.Equals(p.OperationName, op, StringComparison.OrdinalIgnoreCase));

    public async Task<List<IpqcTask>> DueAsync(DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        var plans = await _db.QcPlans.AsNoTracking().Where(p => p.IsActive && p.Stage == QcStage.InProcess && p.FrequencyMinutes > 0).ToListAsync();
        if (plans.Count == 0) return new();
        var jobs = await _db.WorkJobs.AsNoTracking().Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Include(j => j.Operation).Include(j => j.WorkCenter).Where(j => j.Status == WorkJobStatus.InProgress).ToListAsync();
        var orderIds = jobs.Select(j => j.ProductionOrderId).Distinct().ToList();
        var insp = await _db.QcInspections.AsNoTracking().Where(i => i.Origin == DocOrigin.Production && i.OriginId != null && orderIds.Contains(i.OriginId.Value) && i.QcPlanId != null).Select(i => new { i.Id, i.OriginId, i.QcPlanId, i.LotNo, i.ProductionOperationId, i.CreatedAt, i.Status }).ToListAsync();
        var res = new List<IpqcTask>();
        foreach (var j in jobs)
            foreach (var p in plans.Where(p => Matches(p, j.ProductionOrder!, j.Operation?.Name)))
            {
                var mine = insp.Where(i => i.OriginId == j.ProductionOrderId && i.QcPlanId == p.Id && (i.LotNo == j.LotNo || i.ProductionOperationId == j.ProductionOperationId)).OrderByDescending(i => i.CreatedAt).ToList();
                var last = mine.Select(i => (DateTime?)i.CreatedAt).FirstOrDefault();
                var due = (last ?? j.StartedAt ?? j.PlannedStart).AddMinutes(p.FrequencyMinutes);
                var grace = Math.Min(30, Math.Max(1, p.FrequencyMinutes / 2));
                var late = (int)(now - due).TotalMinutes;
                var open = mine.FirstOrDefault(i => i.Status == QcStatus.Draft)?.Id;
                res.Add(new IpqcTask(j, p, last, due, now < due ? "ok" : late <= grace ? "due" : "overdue", Math.Max(0, late), open));
            }
        return res.OrderByDescending(t => t.State == "overdue").ThenByDescending(t => t.State == "due").ThenBy(t => t.Due).ToList();
    }

    /// <summary>Lập phiếu kiểm trong quá trình cho lệnh việc (chép tiêu chí từ kế hoạch, lấy mẫu theo kế hoạch); đã có phiếu nháp thì trả lại phiếu đó</summary>
    public async Task<QcInspection> CreateAsync(int jobId, int planId)
    {
        var j = await _db.WorkJobs.Include(x => x.ProductionOrder).ThenInclude(p => p!.Item).Include(x => x.Operation).FirstOrDefaultAsync(x => x.Id == jobId) ?? throw new BusinessException("Không tìm thấy lệnh việc.");
        var plan = await _db.QcPlans.FirstOrDefaultAsync(p => p.Id == planId && p.IsActive && p.Stage == QcStage.InProcess) ?? throw new BusinessException("Không tìm thấy kế hoạch kiểm tra trong quá trình.");
        var po = j.ProductionOrder!;
        if (!Matches(plan, po, j.Operation?.Name)) throw new BusinessException("Kế hoạch kiểm tra không áp dụng cho lệnh việc này.");
        var draft = await _db.QcInspections.FirstOrDefaultAsync(i => i.Status == QcStatus.Draft && i.QcPlanId == plan.Id && i.OriginId == po.Id && i.Origin == DocOrigin.Production && i.LotNo == j.LotNo);
        if (draft != null) return draft;
        var lot = j.GoodQty > 0 ? j.GoodQty : j.PlannedQty;
        var i2 = await _qc.DraftAsync(QcStage.InProcess, po.Item!, lot, DocOrigin.Production, po.Number, po.Id, null, po.MaterialWarehouseId, plan.Id, j.LotNo, j.ProductionOperationId, j.Operation?.Name);
        i2.Number = await _qc.NextInspectionNumberAsync(DateTime.Today);
        _db.QcInspections.Add(i2);
        await _db.SaveChangesAsync();
        await _qc.ApplyHoldAsync(i2);
        return i2;
    }
}

/// <summary>Điểm kiểm soát tới hạn (CCP / HACCP): sai lệch bắt buộc xử lý, tự giữ lô, theo dõi giám sát đúng tần suất</summary>
public class CcpService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly LotHoldService _holds; private readonly NotificationService _notify;
    public CcpService(ErpDbContext db, CurrentUser user, LotHoldService holds, NotificationService notify) { _db = db; _user = user; _holds = holds; _notify = notify; }

    public async Task<CcpDeviation> OpenAsync(ProcessSpec spec, ProcessReading rd, WorkJob? job, ProductionOrder? po)
    {
        var limit = $"{spec.MinValue?.ToString("0.##") ?? "–"} … {spec.MaxValue?.ToString("0.##") ?? "–"} {spec.Unit}".Trim();
        var dev = new CcpDeviation
        {
            ProcessReadingId = rd.Id, ProductionOrderId = po?.Id, WorkJobId = job?.Id, WorkCenterId = rd.WorkCenterId, LotNo = job?.LotNo, Parameter = spec.Parameter, Value = rd.Value, Limit = limit, Hazard = spec.Hazard, OpenedAt = rd.At
        };
        _db.CcpDeviations.Add(dev);
        await _db.SaveChangesAsync();
        if (job?.LotNo != null && po != null)
        {
            var h = await _holds.HoldAsync(po.ItemId, job.LotNo, $"CCP {spec.Parameter} = {rd.Value:0.##} vượt giới hạn {limit}", LotHoldSource.Ccp, "CcpDeviation", dev.Id);
            dev.LotHoldId = h.Id; await _db.SaveChangesAsync();
        }
        var wc = rd.WorkCenterId == null ? null : await _db.WorkCenters.FindAsync(rd.WorkCenterId);
        await _notify.NotifyAsync(new[] { AppRoles.Quality, AppRoles.Production, AppRoles.Admin }, null, $"CCP vượt giới hạn: {spec.Parameter} tại {wc?.Code}",
            $"Đo {rd.Value:0.##} (giới hạn {limit}){(spec.Hazard != null ? " · mối nguy: " + spec.Hazard : "")}{(job?.LotNo != null ? " · lô " + job.LotNo + " bị giữ" : "")}. Khắc phục: {spec.CorrectiveAction ?? "theo kế hoạch HACCP"}", "/QcMes/Ccp", "danger", "MES");
        return dev;
    }

    public async Task CloseAsync(int id, CcpDecision decision, string? action)
    {
        var d = await _db.CcpDeviations.FindAsync(id) ?? throw new BusinessException("Không tìm thấy sai lệch CCP.");
        if (!d.Open) throw new BusinessException("Sai lệch đã được đóng.");
        if (string.IsNullOrWhiteSpace(action) || action.Trim().Length < 5) throw new BusinessException("Ghi nhận hành động khắc phục đã thực hiện.");
        d.Open = false; d.Decision = decision; d.Action = action.Trim().Length > 500 ? action.Trim()[..500] : action.Trim(); d.ClosedAt = DateTime.Now; d.ClosedByName = _user.Name;
        if (decision == CcpDecision.Release) await _holds.ReleaseByRefAsync("CcpDeviation", d.Id, $"CCP: {d.Action}");
        await _db.SaveChangesAsync();
    }

    public record CcpMonitor(ProcessSpec Spec, WorkCenter Center, DateTime? Last, int SinceMinutes, bool Overdue);

    /// <summary>Giám sát CCP đúng tần suất: chuyền có lệnh việc đang chạy phải có số đo mới trong chu kỳ</summary>
    public async Task<List<CcpMonitor>> MonitoringAsync(DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        var specs = await _db.ProcessSpecs.AsNoTracking().Where(s => s.IsCcp && s.MonitorEveryMinutes > 0).ToListAsync();
        if (specs.Count == 0) return new();
        var running = await _db.WorkJobs.AsNoTracking().Where(j => j.Status == WorkJobStatus.InProgress && j.WorkCenterId != null).GroupBy(j => j.WorkCenterId!.Value).Select(g => new { Wc = g.Key, Start = g.Min(j => j.StartedAt) }).ToListAsync();
        var wcs = await _db.WorkCenters.AsNoTracking().ToDictionaryAsync(w => w.Id);
        var from = now.AddDays(-2);
        var readings = await _db.ProcessReadings.AsNoTracking().Where(r => r.At >= from).Select(r => new { r.WorkCenterId, r.Parameter, r.At }).ToListAsync();
        var res = new List<CcpMonitor>();
        foreach (var s in specs)
            foreach (var r in running.Where(r => s.WorkCenterId == null || s.WorkCenterId == r.Wc))
            {
                var last = readings.Where(x => x.WorkCenterId == r.Wc && x.Parameter == s.Parameter).Select(x => (DateTime?)x.At).DefaultIfEmpty(null).Max();
                var since = (int)(now - (last ?? r.Start ?? now)).TotalMinutes;
                res.Add(new CcpMonitor(s, wcs[r.Wc], last, since, since > s.MonitorEveryMinutes));
            }
        return res.OrderByDescending(m => m.Overdue).ThenBy(m => m.Center.Code).ToList();
    }
}

public record SpcPoint(DateTime At, decimal Value, string? Lot, string? Signal);
public class SpcResult
{
    public string Parameter = ""; public string? Unit; public string Source = "process";
    public List<SpcPoint> Points = new();
    public int N; public decimal Mean, Sd, Min, Max, MrBar, Ucl, Lcl;
    public decimal? Usl, Lsl, Target, Cp, Cpk;
    public int OutOfSpec, OutOfControl;
    public List<string> Signals = new();
}

/// <summary>Kiểm soát quá trình bằng thống kê (SPC): biểu đồ kiểm soát cá nhân (I-MR), năng lực quá trình Cp / Cpk và các quy tắc phát hiện bất thường</summary>
public class SpcService
{
    private readonly ErpDbContext _db;
    public SpcService(ErpDbContext db) => _db = db;

    public async Task<List<string>> ParametersAsync()
    {
        var p = await _db.ProcessReadings.AsNoTracking().Select(r => r.Parameter).Distinct().ToListAsync();
        var q = await _db.QcInspectionLines.AsNoTracking().Where(l => l.MeasuredValue != null && l.QcInspection!.Status == QcStatus.Completed).Select(l => l.Name).Distinct().ToListAsync();
        return p.Concat(q).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
    }

    public async Task<SpcResult> AnalyzeAsync(string parameter, string source, int? workCenterId, DateTime from, DateTime to)
    {
        var end = to.Date.AddDays(1); var r = new SpcResult { Parameter = parameter, Source = source };
        var raw = new List<(DateTime At, decimal V, string? Lot)>();
        if (source == "qc")
        {
            var rows = await _db.QcInspectionLines.AsNoTracking().Include(l => l.QcInspection).Where(l => l.Name == parameter && l.MeasuredValue != null && l.QcInspection!.Status == QcStatus.Completed && l.QcInspection.Date >= from.Date && l.QcInspection.Date < end).ToListAsync();
            raw = rows.Select(l => (l.QcInspection!.CompletedAt ?? l.QcInspection.Date, l.MeasuredValue!.Value, l.QcInspection.LotNo)).ToList();
            var last = rows.OrderByDescending(l => l.QcInspection!.Date).FirstOrDefault();
            r.Unit = last?.Unit; r.Lsl = last?.MinValue; r.Usl = last?.MaxValue;
        }
        else
        {
            var q = _db.ProcessReadings.AsNoTracking().Where(x => x.Parameter == parameter && x.At >= from.Date && x.At < end);
            if (workCenterId != null) q = q.Where(x => x.WorkCenterId == workCenterId);
            var rows = await q.ToListAsync();
            raw = rows.Select(x => (x.At, x.Value, x.LotNo)).ToList();
            r.Unit = rows.Select(x => x.Unit).FirstOrDefault(u => u != null);
            var specs = await _db.ProcessSpecs.AsNoTracking().Where(s => s.Parameter == parameter && (workCenterId == null || s.WorkCenterId == null || s.WorkCenterId == workCenterId)).ToListAsync();
            var spec = specs.OrderByDescending(s => (s.WorkCenterId != null ? 1 : 0) + (s.BomId != null ? 1 : 0)).FirstOrDefault();
            if (spec != null) { r.Lsl = spec.MinValue; r.Usl = spec.MaxValue; r.Target = spec.Target; r.Unit ??= spec.Unit; }
        }
        raw = raw.OrderBy(x => x.At).ToList();
        r.N = raw.Count;
        if (r.N == 0) return r;
        var vals = raw.Select(x => x.V).ToList();
        r.Mean = vals.Average(); r.Min = vals.Min(); r.Max = vals.Max();
        r.Sd = r.N > 1 ? (decimal)Math.Sqrt(vals.Sum(v => Math.Pow((double)(v - r.Mean), 2)) / (r.N - 1)) : 0;
        r.MrBar = r.N > 1 ? Enumerable.Range(1, r.N - 1).Select(i => Math.Abs(vals[i] - vals[i - 1])).Average() : 0;
        r.Ucl = r.Mean + 2.66m * r.MrBar; r.Lcl = r.Mean - 2.66m * r.MrBar;
        if (r.Sd > 0)
        {
            if (r.Usl != null && r.Lsl != null) r.Cp = Math.Round((r.Usl.Value - r.Lsl.Value) / (6 * r.Sd), 2);
            var cands = new List<decimal>();
            if (r.Usl != null) cands.Add((r.Usl.Value - r.Mean) / (3 * r.Sd));
            if (r.Lsl != null) cands.Add((r.Mean - r.Lsl.Value) / (3 * r.Sd));
            if (cands.Count > 0) r.Cpk = Math.Round(cands.Min(), 2);
        }
        var sig = new string?[r.N];
        void Mark(int i, string s) { sig[i] = sig[i] == null ? s : sig[i] + "; " + s; }
        for (var i = 0; i < r.N; i++)
        {
            if (r.MrBar > 0 && (vals[i] > r.Ucl || vals[i] < r.Lcl)) { Mark(i, "Vượt giới hạn kiểm soát"); r.OutOfControl++; }
            if ((r.Usl != null && vals[i] > r.Usl) || (r.Lsl != null && vals[i] < r.Lsl)) { Mark(i, "Ngoài giới hạn kỹ thuật"); r.OutOfSpec++; }
        }
        // 7 điểm liên tiếp cùng một phía đường trung bình
        for (var i = 6; i < r.N; i++)
        {
            var seg = vals.Skip(i - 6).Take(7).ToList();
            if (seg.All(v => v > r.Mean) || seg.All(v => v < r.Mean)) { Mark(i, "7 điểm liên tiếp cùng phía trung bình"); r.Signals.Add($"7 điểm liên tiếp cùng phía trung bình, kết thúc {raw[i].At:dd/MM HH:mm}"); }
        }
        // 6 điểm liên tiếp tăng hoặc giảm
        for (var i = 5; i < r.N; i++)
        {
            var inc = true; var dec = true;
            for (var k = i - 5; k < i; k++) { if (!(vals[k + 1] > vals[k])) inc = false; if (!(vals[k + 1] < vals[k])) dec = false; }
            if (inc || dec) { Mark(i, inc ? "6 điểm liên tiếp tăng" : "6 điểm liên tiếp giảm"); r.Signals.Add($"{(inc ? "6 điểm liên tiếp tăng" : "6 điểm liên tiếp giảm")}, kết thúc {raw[i].At:dd/MM HH:mm}"); }
        }
        if (r.OutOfControl > 0) r.Signals.Insert(0, $"{r.OutOfControl} điểm vượt giới hạn kiểm soát");
        if (r.OutOfSpec > 0) r.Signals.Insert(0, $"{r.OutOfSpec} điểm ngoài giới hạn kỹ thuật");
        if (r.Cpk != null && r.Cpk < 1.33m) r.Signals.Add($"Cpk {r.Cpk:0.00} thấp hơn 1,33 – năng lực quá trình chưa đạt yêu cầu");
        r.Points = raw.Select((x, i) => new SpcPoint(x.At, x.V, x.Lot, sig[i])).ToList();
        return r;
    }

    /// <summary>Biểu đồ kiểm soát dạng SVG: đường trung bình, UCL / LCL, giới hạn kỹ thuật, điểm bất thường tô đỏ</summary>
    public static string Svg(SpcResult r, int w = 920, int h = 280)
    {
        if (r.N == 0) return "";
        var ci = CultureInfo.InvariantCulture; const int padL = 52, padR = 70, padT = 14, padB = 22;
        var lo = new[] { r.Min, r.Lcl, r.Lsl ?? r.Min }.Min(); var hi = new[] { r.Max, r.Ucl, r.Usl ?? r.Max }.Max();
        if (hi - lo < 0.0001m) { hi += 1; lo -= 1; }
        var pad = (hi - lo) * 0.05m; lo -= pad; hi += pad;
        double X(int i) => padL + (r.N == 1 ? (w - padL - padR) / 2.0 : (w - padL - padR) * (double)i / (r.N - 1));
        double Y(decimal v) => padT + (h - padT - padB) * (double)((hi - v) / (hi - lo));
        string F(double d) => d.ToString("0.#", ci);
        var sb = new StringBuilder($"<svg viewBox=\"0 0 {w} {h}\" width=\"100%\" role=\"img\" style=\"max-width:{w}px\"><rect x=\"0\" y=\"0\" width=\"{w}\" height=\"{h}\" fill=\"none\"/>");
        void Line(decimal v, string color, string label, bool dash = true)
        {
            var y = Y(v);
            sb.Append($"<line x1=\"{padL}\" x2=\"{w - padR}\" y1=\"{F(y)}\" y2=\"{F(y)}\" stroke=\"{color}\" stroke-width=\"1\"{(dash ? " stroke-dasharray=\"5 4\"" : "")}/><text x=\"{w - padR + 4}\" y=\"{F(y + 4)}\" font-size=\"11\" fill=\"{color}\">{label} {v.ToString("0.##", ci)}</text>");
        }
        Line(r.Mean, "#198754", "TB", false);
        if (r.MrBar > 0) { Line(r.Ucl, "#fd7e14", "UCL"); Line(r.Lcl, "#fd7e14", "LCL"); }
        if (r.Usl != null) Line(r.Usl.Value, "#dc3545", "USL", false);
        if (r.Lsl != null) Line(r.Lsl.Value, "#dc3545", "LSL", false);
        sb.Append("<polyline fill=\"none\" stroke=\"#0d6efd\" stroke-width=\"1.5\" points=\"" + string.Join(" ", r.Points.Select((p, i) => $"{F(X(i))},{F(Y(p.Value))}")) + "\"/>");
        for (var i = 0; i < r.N; i++)
        {
            var p = r.Points[i];
            sb.Append($"<circle cx=\"{F(X(i))}\" cy=\"{F(Y(p.Value))}\" r=\"{(p.Signal != null ? 4 : 2.5)}\" fill=\"{(p.Signal != null ? "#dc3545" : "#0d6efd")}\"><title>{p.At:dd/MM HH:mm} · {p.Value.ToString("0.##", ci)}{(p.Lot != null ? " · lô " + System.Net.WebUtility.HtmlEncode(p.Lot) : "")}{(p.Signal != null ? " · " + p.Signal : "")}</title></circle>");
        }
        return sb.Append("</svg>").ToString();
    }
}
