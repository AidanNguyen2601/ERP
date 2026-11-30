using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record DispatchOptions(decimal BatchSize = 0, bool ByShift = false, DateTime? StartFrom = null);
public record DispatchPlan(List<WorkJob> Jobs, List<string> Warnings);
public record JobLate(WorkJob Job, string Reason, int Minutes);

public record OrderProgress(ProductionOrder Order, DateTime Start, DateTime End, decimal PlannedPct, decimal ActualPct, decimal Good, DateTime? Eta,
    string Health, string? Reason, int JobsTotal, int JobsDone, int JobsOpen, int JobsLate);

public record CloseCheck(bool Ok, bool Blocking, string Text);

/// <summary>Điều độ sản xuất: phát lệnh xuống xưởng, chia mẻ / lô / ca, theo dõi tiến độ và cảnh báo trễ, kiểm tra điều kiện đóng lệnh</summary>
public class DispatchService
{
    public const decimal DefaultTolerancePct = 10;
    public const int StartGraceMinutes = 30;
    public const int MaxJobsPerOperation = 400;
    public static string Pct(decimal v) => ProgressCore.Pct(v);
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly ManufacturingService _mfg; private readonly ResourceStateService _state; private readonly LotCodeService _codes; private readonly SopService _sops;
    public DispatchService(ErpDbContext db, CurrentUser user, ManufacturingService mfg, ResourceStateService state, LotCodeService codes, SopService sops) { _db = db; _user = user; _mfg = mfg; _state = state; _codes = codes; _sops = sops; }

    // ------------------------------------------------------------------ ca làm việc
    public record ShiftDef(string Name, int StartMinute, int EndMinute)
    {
        public int Length => EndMinute - StartMinute + (EndMinute <= StartMinute ? 1440 : 0);
        public DateTime StartOn(DateTime day) => day.Date.AddMinutes(StartMinute);
        public DateTime EndOn(DateTime day) => StartOn(day).AddMinutes(Length);
    }

    public static readonly ShiftDef[] DefaultShifts = { new("Ca 1", 6 * 60, 14 * 60), new("Ca 2", 14 * 60, 22 * 60), new("Ca 3", 22 * 60, 6 * 60) };

    public async Task<List<ShiftDef>> ShiftsAsync()
    {
        var hr = (await _db.Shifts.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.StartMinute).ToListAsync())
            .Select(s => new ShiftDef(s.Name.Length > 20 ? s.Name[..20] : s.Name, s.StartMinute, s.EndMinute)).ToList();
        return hr.Count > 0 ? hr : DefaultShifts.ToList();
    }

    /// <summary>Ca chứa thời điểm t (ca đêm qua ngày thuộc về ngày bắt đầu ca); ngoài mọi ca thì lấy ca kế tiếp</summary>
    public static (ShiftDef Shift, DateTime Day) ShiftOf(DateTime t, IReadOnlyList<ShiftDef> shifts)
    {
        foreach (var day in new[] { t.Date, t.Date.AddDays(-1) })
            foreach (var s in shifts)
                if (t >= s.StartOn(day) && t < s.EndOn(day)) return (s, day);
        var candidates = new[] { t.Date, t.Date.AddDays(1) }.SelectMany(d => shifts.Select(s => (s, d))).Where(x => x.s.StartOn(x.d) >= t).OrderBy(x => x.s.StartOn(x.d)).First();
        return (candidates.s, candidates.d);
    }

    // ------------------------------------------------------------------ chia mẻ / lô / ca
    private static decimal HourlyRate(ProductionOrder po, ProductionOperation op, WorkCenter wc, ResourceStandard? std)
    {
        var r = std?.UnitsPerHour > 0 ? std.UnitsPerHour : wc.UnitsPerHour;
        if (r <= 0 && op.PlannedMinutes > 0) r = po.Quantity * 60m / op.PlannedMinutes;
        return r;
    }

    /// <summary>Tính trước các lệnh việc sẽ phát (chưa lưu): chia theo cỡ mẻ và / hoặc theo ca</summary>
    public async Task<DispatchPlan> PlanAsync(ProductionOrder po, DispatchOptions opt, IEnumerable<int>? operationIds = null)
    {
        var warnings = new List<string>(); var jobs = new List<WorkJob>();
        if (opt.BatchSize < 0) throw new BusinessException("Cỡ mẻ không âm.");
        var shifts = await ShiftsAsync();
        var allJobs = await _db.WorkJobs.AsNoTracking().Where(j => j.ProductionOrderId == po.Id).ToListAsync();
        var existing = allJobs.Where(j => j.Status != WorkJobStatus.Cancelled).ToList();
        var centers = await _db.WorkCenters.AsNoTracking().ToDictionaryAsync(c => c.Id);
        var stds = await _db.ResourceStandards.AsNoTracking().Where(s => s.ItemId == null || s.ItemId == po.ItemId).ToListAsync();
        var pick = operationIds?.ToHashSet();
        var ops = po.Operations.OrderBy(o => o.Seq).Where(o => pick == null || pick.Contains(o.Id)).ToList();
        if (ops.Count == 0) warnings.Add("Lệnh chưa có công đoạn (routing): không có gì để phát xuống xưởng.");
        var now = DateTime.Now;
        foreach (var op in ops)
        {
            var label = $"Công đoạn {op.Seq} {op.Name}";
            if (op.Status == OperationStatus.Done) { warnings.Add($"{label}: đã hoàn thành."); continue; }
            if (op.WorkCenterId == null || !centers.TryGetValue(op.WorkCenterId.Value, out var wc)) { warnings.Add($"{label}: chưa gán chuyền / máy."); continue; }
            var mine = existing.Where(j => j.ProductionOperationId == op.Id).ToList();
            var remaining = po.Quantity - mine.Sum(j => j.PlannedQty);
            if (remaining <= 0) { warnings.Add($"{label}: đã phát đủ số lượng."); continue; }
            var start = opt.StartFrom ?? op.PlannedStart ?? (po.StartDate.Date > now ? po.StartDate.Date : now);
            var end = op.PlannedEnd ?? start.AddMinutes((double)Math.Max(op.PlannedMinutes, 60));
            if (end <= start) end = start.AddMinutes(Math.Max((double)op.PlannedMinutes, 60));
            var batchNo = allJobs.Where(j => j.ProductionOperationId == op.Id).Select(j => j.BatchNo).DefaultIfEmpty(0).Max();
            var std = stds.Where(s => s.WorkCenterId == wc.Id).OrderByDescending(s => s.ItemId != null).FirstOrDefault();
            WorkCenter? shop = wc.Kind == ResourceKind.Workshop ? wc : wc.ParentId != null && centers.TryGetValue(wc.ParentId.Value, out var parent) ? parent : null;
            var made = 0;
            WorkJob New(decimal q, DateTime s, DateTime e, string shift, DateTime day)
            {
                if (++made > MaxJobsPerOperation) throw new BusinessException($"{label}: chia quá {MaxJobsPerOperation} lệnh việc – tăng cỡ mẻ hoặc bỏ chia theo ca.");
                batchNo++;
                return new WorkJob
                {
                    ProductionOrderId = po.Id, ProductionOperationId = op.Id, WorkCenterId = wc.Id, WorkshopId = shop?.Id, BatchNo = batchNo, LotNo = null,   // số lô được sinh theo quy tắc khi phát lệnh
                    Shift = shift, PlannedDate = day.Date, PlannedStart = s, PlannedEnd = e, PlannedQty = q, CreatedById = _user.Id
                };
            }
            var batch = opt.BatchSize > 0 ? opt.BatchSize : decimal.MaxValue;
            if (!opt.ByShift)
            {
                var chunks = new List<decimal>(); var left = remaining;
                while (left > 0)
                {
                    var q = Math.Min(left, batch); chunks.Add(q); left -= q;
                    if (chunks.Count > MaxJobsPerOperation) throw new BusinessException($"{label}: chia quá {MaxJobsPerOperation} mẻ – tăng cỡ mẻ.");
                }
                var span = end - start; decimal cum = 0;
                foreach (var q in chunks)
                {
                    var s = start + TimeSpan.FromTicks((long)(span.Ticks * (double)(cum / remaining)));
                    cum += q;
                    var e = start + TimeSpan.FromTicks((long)(span.Ticks * (double)(cum / remaining)));
                    var (sh, day) = ShiftOf(s, shifts);
                    jobs.Add(New(q, s, e, sh.Name, day));
                }
            }
            else
            {
                var rate = HourlyRate(po, op, wc, std);
                if (rate <= 0) { warnings.Add($"{label}: {wc.Code} chưa có năng suất định mức – không chia được theo ca."); continue; }
                var eff = wc.Efficiency > 0 ? wc.Efficiency / 100m : 1m;
                var left = remaining; var (cur, curDay) = ShiftOf(start, shifts); var cursor = start; var guard = 0;
                while (left > 0)
                {
                    if (++guard > MaxJobsPerOperation * 3) throw new BusinessException($"{label}: chia quá nhiều ca – tăng cỡ mẻ hoặc năng suất.");
                    var sEnd = cur.EndOn(curDay);
                    var from = cursor > cur.StartOn(curDay) ? cursor : cur.StartOn(curDay);
                    var hours = (decimal)(sEnd - from).TotalHours;
                    var cap = Math.Floor(hours * rate * eff * 1000m) / 1000m;
                    if (cap > 0)
                    {
                        var q = Math.Min(Math.Min(left, cap), batch);
                        var to = from.AddMinutes((double)(q / (rate * eff) * 60m));
                        jobs.Add(New(q, from, to, cur.Name, curDay));
                        left -= q; cursor = to;
                        if (left > 0 && q < cap) continue;   // cỡ mẻ nhỏ hơn năng lực ca: mẻ kế tiếp nối tiếp trong cùng ca
                    }
                    (cur, curDay) = ShiftOf(sEnd, shifts); cursor = cur.StartOn(curDay) > sEnd ? cur.StartOn(curDay) : sEnd;
                }
            }
        }
        return new DispatchPlan(jobs, warnings);
    }

    /// <summary>Phát lệnh xuống xưởng: sinh lệnh việc theo từng công đoạn, mẻ / lô / ca</summary>
    public async Task<DispatchPlan> DispatchAsync(ProductionOrder po, DispatchOptions opt, IEnumerable<int>? operationIds = null)
    {
        if (po.Status is not (ProductionStatus.Released or ProductionStatus.InProgress)) throw new BusinessException("Chỉ phát xuống xưởng lệnh sản xuất đã phát hoặc đang sản xuất.");
        var plan = await PlanAsync(po, opt, operationIds);
        if (plan.Jobs.Count == 0) throw new BusinessException(plan.Warnings.Count > 0 ? plan.Warnings[0] : "Không có lệnh việc nào để phát.");
        var head = $"LV{DateTime.Today:yyMM}-";
        var used = await _db.WorkJobs.IgnoreQueryFilters().Where(j => j.Number.StartsWith(head)).Select(j => j.Number).ToListAsync();
        var n = used.Select(x => int.TryParse(x[head.Length..], out var k) ? k : 0).DefaultIfEmpty(0).Max();
        await AssignLotsAsync(po, plan.Jobs);
        foreach (var j in plan.Jobs) { j.Number = $"{head}{++n:0000}"; _db.WorkJobs.Add(j); }
        await _db.SaveChangesAsync();
        return plan;
    }

    /// <summary>Gán số lô theo quy tắc đặt mã: các công đoạn của cùng một mẻ dùng chung một số lô (lấy chuyền / xưởng của công đoạn cuối); mẻ đã có số lô thì giữ nguyên</summary>
    private async Task AssignLotsAsync(ProductionOrder po, List<WorkJob> jobs)
    {
        var have = (await _db.WorkJobs.AsNoTracking().Where(j => j.ProductionOrderId == po.Id && j.LotNo != null).Select(j => new { j.BatchNo, j.LotNo }).ToListAsync())
            .GroupBy(j => j.BatchNo).ToDictionary(g => g.Key, g => g.First().LotNo!);
        var codes = await _db.WorkCenters.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code);
        var seqOf = po.Operations.ToDictionary(o => o.Id, o => o.Seq);
        var item = await _db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == po.ItemId);
        foreach (var g in jobs.GroupBy(j => j.BatchNo).OrderBy(g => g.Key))
        {
            if (!have.TryGetValue(g.Key, out var lot))
            {
                var last = g.OrderBy(j => j.ProductionOperationId != null && seqOf.TryGetValue(j.ProductionOperationId.Value, out var s) ? s : 0).Last();
                lot = await _codes.NextAsync(LotCodeKind.Lot, new CodeContext(last.WorkshopId != null ? codes.GetValueOrDefault(last.WorkshopId.Value) : null, last.WorkCenterId != null ? codes.GetValueOrDefault(last.WorkCenterId.Value) : null, po.Number, item?.Code, last.PlannedDate));
                have[g.Key] = lot;
            }
            foreach (var j in g) j.LotNo = lot;
        }
    }

    /// <summary>Thu hồi các lệnh việc chưa chạy của lệnh sản xuất (hoặc một công đoạn) để phát lại</summary>
    public async Task<int> RecallAsync(int orderId, int? operationId = null)
    {
        var jobs = await _db.WorkJobs.Where(j => j.ProductionOrderId == orderId && j.Status == WorkJobStatus.Dispatched && (operationId == null || j.ProductionOperationId == operationId)).ToListAsync();
        foreach (var j in jobs) { j.Status = WorkJobStatus.Cancelled; j.FinishedAt = DateTime.Now; }
        await _db.SaveChangesAsync();
        return jobs.Count;
    }

    // ------------------------------------------------------------------ thực thi tại xưởng
    private async Task<WorkJob> LoadJobAsync(int id) =>
        await _db.WorkJobs.Include(j => j.ProductionOrder).ThenInclude(p => p!.Operations)
            .Include(j => j.ProductionOrder).ThenInclude(p => p!.Lines)
            .FirstOrDefaultAsync(j => j.Id == id) ?? throw new BusinessException("Không tìm thấy lệnh việc.");

    public async Task StartAsync(int jobId)
    {
        var j = await LoadJobAsync(jobId);
        if (j.Status != WorkJobStatus.Dispatched) throw new BusinessException("Lệnh việc không ở trạng thái chờ chạy.");
        if (j.ProductionOrder!.Status is not (ProductionStatus.Released or ProductionStatus.InProgress)) throw new BusinessException("Lệnh sản xuất chưa được phát hoặc đã kết thúc.");
        if (j.WorkCenterId != null && await _db.WorkJobs.AnyAsync(x => x.Id != j.Id && x.WorkCenterId == j.WorkCenterId && x.Status == WorkJobStatus.InProgress))
            throw new BusinessException("Chuyền / máy đang chạy một lệnh việc khác – hoàn thành lệnh đó trước.");
        var opName = j.ProductionOperationId == null ? null : j.ProductionOrder.Operations.FirstOrDefault(o => o.Id == j.ProductionOperationId)?.Name;
        var sop = await _sops.FindAsync(j.ProductionOrder.ItemId, j.WorkCenterId, opName);
        if (sop is { RequireAck: true } && !await _sops.IsAckedAsync(j.Id, sop.Id)) throw new BusinessException($"Cần xác nhận đã đọc hướng dẫn công việc {sop.Code} trước khi bắt đầu.");
        if (j.ProductionOperationId != null)
        {
            var op = j.ProductionOrder.Operations.First(o => o.Id == j.ProductionOperationId);
            if (op.Status != OperationStatus.InProgress) await _state.StartOperationAsync(op.Id);
        }
        if (j.ProductionOrder.Status == ProductionStatus.Released) j.ProductionOrder.Status = ProductionStatus.InProgress;
        if (j.WorkCenterId != null && await _db.ResourceStatusLogs.AnyAsync(l => l.WorkCenterId == j.WorkCenterId && l.EndedAt == null && (l.State == ResourceState.Down || l.State == ResourceState.Maintenance)))
            throw new BusinessException("Nguồn lực đang dừng / bảo trì – chọn \"Chạy\" trước khi bắt đầu.");
        j.Status = WorkJobStatus.InProgress; j.StartedAt ??= DateTime.Now;
        await _db.SaveChangesAsync();
    }

    /// <summary>Báo kết quả của lệnh việc (ghi sản lượng vào lệnh sản xuất); finish = hoàn thành luôn lệnh việc</summary>
    public async Task ReportAsync(int jobId, decimal good, decimal scrap, decimal minutes, int workers, bool finish, string? note, string? clientRef = null, string source = "Điều độ", int? scrapReasonId = null)
    {
        if (clientRef != null && await _db.ProductionOutputs.AnyAsync(o => o.ClientRef == clientRef)) return;   // đã nhận (đồng bộ lại sau khi mất mạng)
        var j = await LoadJobAsync(jobId);
        if (!j.IsOpen) throw new BusinessException("Lệnh việc đã hoàn thành hoặc đã hủy.");
        if (good < 0 || scrap < 0 || minutes < 0) throw new BusinessException("Số lượng và thời gian không âm.");
        if (good + scrap <= 0 && !finish) throw new BusinessException("Nhập số lượng đạt hoặc số lượng lỗi.");
        if (j.Status == WorkJobStatus.Dispatched) { await StartAsync(jobId); j = await LoadJobAsync(jobId); }
        if (good + scrap > 0)
        {
            var outp = await _mfg.AddOutputAsync(j.ProductionOrder!, j.ProductionOperationId, DateTime.Today, j.Shift, j.WorkCenterId, good, scrap, minutes, workers, source, null,
                $"{j.Number}{(string.IsNullOrWhiteSpace(note) ? "" : " – " + note.Trim())}", j, scrapReasonId);
            outp.ClientRef = clientRef;
            j.GoodQty += good; j.ScrapQty += scrap; j.Minutes += minutes;
        }
        if (finish) { j.Status = WorkJobStatus.Done; j.FinishedAt = DateTime.Now; }
        await _db.SaveChangesAsync();
    }

    public async Task CancelAsync(int jobId)
    {
        var j = await _db.WorkJobs.FindAsync(jobId) ?? throw new BusinessException("Không tìm thấy lệnh việc.");
        if (j.Status != WorkJobStatus.Dispatched) throw new BusinessException("Chỉ hủy được lệnh việc chưa chạy.");
        j.Status = WorkJobStatus.Cancelled; j.FinishedAt = DateTime.Now;
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ theo dõi tiến độ & cảnh báo trễ
    public Task<List<OrderProgress>> ProgressAsync(decimal tolerancePct = DefaultTolerancePct, DateTime? now = null) => ProgressCore.ComputeAsync(_db, tolerancePct, now ?? DateTime.Now);
    public Task<List<JobLate>> LateJobsAsync(DateTime? now = null) => ProgressCore.LateJobsAsync(_db, now ?? DateTime.Now);

    // ------------------------------------------------------------------ hoàn thành & đóng lệnh
    public async Task<List<CloseCheck>> CloseChecksAsync(ProductionOrder po)
    {
        var list = new List<CloseCheck>();
        void Add(bool ok, string text, bool blocking = true) => list.Add(new CloseCheck(ok, blocking, text));
        Add(po.Status is ProductionStatus.Completed or ProductionStatus.Closed, "Lệnh đã hoàn thành (nhập kho thành phẩm, kết chuyển chi phí)");
        var childOpen = await _db.ProductionOrders.CountAsync(p => p.ParentOrderId == po.Id && p.Status != ProductionStatus.Completed && p.Status != ProductionStatus.Closed && p.Status != ProductionStatus.Cancelled);
        Add(childOpen == 0, childOpen == 0 ? "Các lệnh bán thành phẩm đã hoàn thành" : $"Còn {childOpen} lệnh bán thành phẩm chưa hoàn thành");
        var open = await _db.WorkJobs.CountAsync(j => j.ProductionOrderId == po.Id && (j.Status == WorkJobStatus.Dispatched || j.Status == WorkJobStatus.InProgress));
        Add(open == 0, open == 0 ? "Mọi lệnh việc tại xưởng đã hoàn thành hoặc hủy" : $"Còn {open} lệnh việc chưa hoàn thành tại xưởng");
        var opsOpen = po.Operations.Count(o => o.Status != OperationStatus.Done);
        Add(opsOpen == 0, opsOpen == 0 ? "Mọi công đoạn đã hoàn thành" : $"Còn {opsOpen} công đoạn chưa hoàn thành");
        var short1 = po.Lines.Count(l => l.IssuedQty < l.RequiredQty);
        Add(short1 == 0, short1 == 0 ? "Đã xuất đủ nguyên vật liệu theo định mức" : $"{short1} dòng nguyên vật liệu chưa xuất đủ");
        if (po.Operations.Any() || po.Outputs.Any())
        {
            var recorded = ManufacturingService.RecordedGood(po);
            var ok = recorded >= po.CompletedQty;
            Add(ok, ok ? $"Sản lượng ghi nhận ({recorded:0.###}) đủ so với số nhập kho ({po.CompletedQty:0.###})" : $"Sản lượng ghi nhận ({recorded:0.###}) ít hơn số nhập kho ({po.CompletedQty:0.###})", blocking: false);
        }
        var pct = po.Quantity > 0 ? po.CompletedQty / po.Quantity : 0;
        Add(pct >= 0.95m, pct >= 0.95m ? $"Đạt {DispatchService.Pct(pct)} số lượng kế hoạch" : $"Chỉ đạt {DispatchService.Pct(pct)} số lượng kế hoạch ({po.CompletedQty:0.###}/{po.Quantity:0.###})", blocking: false);
        var qcOpen = await _db.QcInspections.CountAsync(q => q.Origin == DocOrigin.Production && q.OriginId == po.Id && q.Status == QcStatus.Draft);
        Add(qcOpen == 0, qcOpen == 0 ? "Không còn phiếu kiểm tra chất lượng nháp" : $"Còn {qcOpen} phiếu kiểm tra chất lượng chưa kết luận");
        return list;
    }

    /// <summary>Đóng lệnh sau khi kiểm tra các điều kiện bắt buộc (cảnh báo mềm không chặn)</summary>
    public async Task CloseAsync(ProductionOrder po)
    {
        var bad = (await CloseChecksAsync(po)).Where(c => !c.Ok && c.Blocking).ToList();
        if (bad.Count > 0) throw new BusinessException("Chưa đủ điều kiện đóng lệnh: " + string.Join("; ", bad.Select(b => b.Text)) + ".");
        await _mfg.CloseAsync(po);
    }
}

/// <summary>Tính tiến độ và độ trễ dùng chung cho màn hình điều độ, cảnh báo và thông báo nền</summary>
public static class ProgressCore
{
    public static string Pct(decimal v) => $"{Math.Round(v * 100):0}%";
    public static async Task<List<OrderProgress>> ComputeAsync(ErpDbContext db, decimal tolerancePct, DateTime now)
    {
        var open = new[] { ProductionStatus.Released, ProductionStatus.InProgress };
        var orders = await db.ProductionOrders.Include(p => p.Item).Include(p => p.Operations).Include(p => p.Outputs).Where(p => open.Contains(p.Status)).OrderBy(p => p.DueDate).ToListAsync();
        var ids = orders.Select(o => o.Id).ToList();
        var jobs = (await db.WorkJobs.AsNoTracking().Where(j => ids.Contains(j.ProductionOrderId) && j.Status != WorkJobStatus.Cancelled).ToListAsync())
            .GroupBy(j => j.ProductionOrderId).ToDictionary(g => g.Key, g => g.ToList());
        var res = new List<OrderProgress>();
        foreach (var po in orders)
        {
            var planned = po.Operations.Where(o => o.PlannedStart != null && o.PlannedEnd != null).ToList();
            var js = jobs.GetValueOrDefault(po.Id) ?? new List<WorkJob>();
            var start = planned.Count > 0 ? planned.Min(o => o.PlannedStart!.Value) : js.Count > 0 ? js.Min(j => j.PlannedStart) : po.StartDate.Date;
            var end = planned.Count > 0 ? planned.Max(o => o.PlannedEnd!.Value) : js.Count > 0 ? js.Max(j => j.PlannedEnd) : po.DueDate.Date.AddDays(1);
            if (end <= start) end = start.AddHours(1);
            var due = po.DueDate.Date.AddDays(1);
            var good = ManufacturingService.RecordedGood(po);
            var actual = po.Quantity > 0 ? Math.Min(1m, good / po.Quantity) : 0;
            var plannedPct = now <= start ? 0m : now >= end ? 1m : (decimal)((now - start).TotalSeconds / (end - start).TotalSeconds);
            DateTime? eta = null;
            if (actual >= 1m) eta = now;
            else if (actual > 0 && now > start) eta = start + TimeSpan.FromSeconds((now - start).TotalSeconds / (double)actual);
            string health = "ok"; string? reason = null;
            if (actual < 1m)
            {
                if (now > due) { health = "late"; reason = $"Quá hạn hoàn thành {po.DueDate:dd/MM/yyyy}, mới đạt {Pct(actual)}"; }
                else if (now > end) { health = "late"; reason = $"Quá kế hoạch {end:dd/MM HH:mm}, mới đạt {Pct(actual)}"; }
                else if (eta != null && eta > due) { health = "late"; reason = $"Dự kiến xong {eta:dd/MM HH:mm}, trễ hạn {po.DueDate:dd/MM/yyyy}"; }
                else if (plannedPct - actual > tolerancePct / 100m) { health = "behind"; reason = $"Chậm so với kế hoạch: thực tế {Pct(actual)}, kế hoạch {Pct(plannedPct)}"; }
            }
            res.Add(new OrderProgress(po, start, end, plannedPct, actual, good, eta, health, reason, js.Count, js.Count(j => j.Status == WorkJobStatus.Done), js.Count(j => j.IsOpen), js.Count(j => IsLate(j, now) != null)));
        }
        return res;
    }

    public static string? IsLate(WorkJob j, DateTime now) =>
        j.Status == WorkJobStatus.Dispatched && now > j.PlannedStart.AddMinutes(DispatchService.StartGraceMinutes) ? "Chưa bắt đầu"
        : j.Status == WorkJobStatus.InProgress && now > j.PlannedEnd && j.GoodQty < j.PlannedQty ? "Quá giờ kế hoạch"
        : null;

    public static async Task<List<JobLate>> LateJobsAsync(ErpDbContext db, DateTime now)
    {
        var jobs = await db.WorkJobs.AsNoTracking().Include(j => j.ProductionOrder).Include(j => j.WorkCenter).Include(j => j.Operation)
            .Where(j => (j.Status == WorkJobStatus.Dispatched || j.Status == WorkJobStatus.InProgress) && j.PlannedEnd < now.AddDays(1)).OrderBy(j => j.PlannedStart).ToListAsync();
        return jobs.Select(j => (j, r: IsLate(j, now))).Where(x => x.r != null)
            .Select(x => new JobLate(x.j, x.r!, (int)(now - (x.j.Status == WorkJobStatus.Dispatched ? x.j.PlannedStart : x.j.PlannedEnd)).TotalMinutes)).ToList();
    }
}
