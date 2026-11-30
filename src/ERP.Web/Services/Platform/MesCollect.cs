using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record ScanOutcome(bool Ok, string Kind, string Message, int? JobId = null, int? WorkCenterId = null, string? ItemName = null, decimal Qty = 0);
public record DeviceReading(string? Tag, decimal? Value, string? Text, DateTime? At, string? Uid, string? Reason);
public record IngestResult(int Accepted, int Duplicates, int Ignored, List<string> Notes);
public record ShopState(WorkCenter Center, ResourceState State, string Detail, DateTime? Since, List<WorkJob> Jobs, decimal TodayGood, decimal TodayScrap,
    List<DowntimeReason> Reasons, List<ProcessSpec> Specs, DateTime At, List<ScrapReason> ScrapReasons,
    Dictionary<int, SopView> Sops, Dictionary<int, List<string>> Crew);
public record SopView(int Id, string Code, string Title, int Version, bool RequireAck, bool Acked, List<(string Text, bool Critical)> Steps);
public record ShopAction(string? Uid, string Type, int? JobId, int? WorkCenterId, decimal Good, decimal Scrap, decimal Minutes, int Workers, bool Finish,
    int? ReasonId, string? Parameter, decimal Value, string? Code, decimal Qty, DateTime? At, string? Note, int? ScrapReasonId = null, int? SopId = null);
public record ShopActionResult(string? Uid, bool Ok, string Message);

/// <summary>Thu thập dữ liệu tại xưởng: màn hình công nhân (sản lượng, dừng máy theo danh mục, thông số quy trình, quét mã) và đồng bộ khi có mạng trở lại</summary>
public class ShopFloorService
{
    public const string ScreenSource = "Màn hình xưởng";
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly DispatchService _disp; private readonly ResourceStateService _state; private readonly NotificationService _notify;
    private readonly CcpService _ccp; private readonly SopService _sops; private readonly LaborService _labor; private readonly MesMaintenanceService _maint; private readonly AndonService _andon;
    public ShopFloorService(ErpDbContext db, CurrentUser user, DispatchService disp, ResourceStateService state, NotificationService notify, CcpService ccp, SopService sops, LaborService labor, MesMaintenanceService maint, AndonService andon)
    { _db = db; _user = user; _disp = disp; _state = state; _notify = notify; _ccp = ccp; _sops = sops; _labor = labor; _maint = maint; _andon = andon; }

    // ------------------------------------------------------------------ trạng thái màn hình
    public async Task<ShopState> StateAsync(int workCenterId)
    {
        var wc = await _db.WorkCenters.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workCenterId) ?? throw new BusinessException("Không tìm thấy chuyền / máy.");
        var snap = (await _state.SnapshotAsync()).FirstOrDefault(s => s.Center.Id == workCenterId);
        var jobs = await _db.WorkJobs.AsNoTracking().Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Include(j => j.Operation)
            .Where(j => j.WorkCenterId == workCenterId && (j.Status == WorkJobStatus.Dispatched || j.Status == WorkJobStatus.InProgress) && j.PlannedStart < DateTime.Now.AddDays(2))
            .OrderBy(j => j.Status == WorkJobStatus.InProgress ? 0 : 1).ThenBy(j => j.PlannedStart).Take(30).ToListAsync();
        var today = DateTime.Today;
        var outs = await _db.ProductionOutputs.Where(o => o.WorkCenterId == workCenterId && o.Date == today).Select(o => new { o.GoodQty, o.ScrapQty }).ToListAsync();
        var reasons = await _db.DowntimeReasons.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.SortOrder).ThenBy(r => r.Name).ToListAsync();
        var specs = await _db.ProcessSpecs.AsNoTracking().Where(s => s.WorkCenterId == null || s.WorkCenterId == workCenterId).OrderBy(s => s.Parameter).ToListAsync();
        var scrapReasons = await _db.ScrapReasons.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Category).ThenBy(r => r.Name).ToListAsync();
        var sops = new Dictionary<int, SopView>(); var crew = new Dictionary<int, List<string>>();
        var jobIds = jobs.Select(j => j.Id).ToList();
        foreach (var g in (await _db.WorkTimeEntries.AsNoTracking().Include(w => w.Employee).Where(w => jobIds.Contains(w.WorkJobId) && w.EndAt == null).ToListAsync()).GroupBy(w => w.WorkJobId))
            crew[g.Key] = g.Select(w => $"{w.Employee?.Code} {w.Employee?.FullName}").ToList();
        foreach (var j in jobs)
        {
            var sop = await _sops.FindAsync(j.ProductionOrder?.ItemId, j.WorkCenterId, j.Operation?.Name);
            if (sop != null) sops[j.Id] = new SopView(sop.Id, sop.Code, sop.Title, sop.Version, sop.RequireAck, await _sops.IsAckedAsync(j.Id, sop.Id), sop.Steps.OrderBy(x => x.Seq).Select(x => (x.Text, x.IsCritical)).ToList());
        }
        return new ShopState(wc, snap?.State ?? ResourceState.Waiting, snap?.Detail ?? "", snap?.Since, jobs, outs.Sum(o => o.GoodQty), outs.Sum(o => o.ScrapQty), reasons, specs, DateTime.Now, scrapReasons, sops, crew);
    }

    // ------------------------------------------------------------------ thao tác
    /// <summary>Số phút làm việc ước tính từ lần ghi gần nhất (hoặc lúc bắt đầu) đến thời điểm ghi, tối đa 8 giờ</summary>
    public async Task<decimal> EstimateMinutesAsync(WorkJob j, DateTime at)
    {
        var last = await _db.ProductionOutputs.Where(o => o.ProductionOrderId == j.ProductionOrderId && o.WorkCenterId == j.WorkCenterId && o.ProductionOperationId == j.ProductionOperationId)
            .OrderByDescending(o => o.CreatedAt).Select(o => (DateTime?)o.CreatedAt).FirstOrDefaultAsync();
        var from = new[] { last, j.StartedAt }.Where(x => x != null).Select(x => x!.Value).DefaultIfEmpty(at).Max();
        return Math.Round(Math.Clamp((decimal)(at - from).TotalMinutes, 0, 480), 0);
    }

    public Task StartJobAsync(int jobId) => _disp.StartAsync(jobId);

    public async Task ReportAsync(int jobId, decimal good, decimal scrap, decimal minutes, int workers, bool finish, string? note, string? clientRef, DateTime? at = null, int? scrapReasonId = null)
    {
        if (minutes <= 0 && good + scrap > 0)
        {
            var j = await _db.WorkJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == jobId);
            if (j != null) minutes = await EstimateMinutesAsync(j, at ?? DateTime.Now);
        }
        var existed = clientRef != null && await _db.ProductionOutputs.AnyAsync(o => o.ClientRef == clientRef);
        await _disp.ReportAsync(jobId, good, scrap, minutes, workers < 1 ? 1 : workers, finish, note, clientRef, ScreenSource, scrapReasonId);
        if (!existed) await _labor.AttributeAsync(jobId, good, scrap);
    }

    /// <summary>Dừng máy theo danh mục nguyên nhân (nhóm bảo trì theo kế hoạch → trạng thái Bảo trì, còn lại → Dừng)</summary>
    public async Task StopAsync(int workCenterId, int reasonId, DateTime? at, string? source = null)
    {
        var r = await _db.DowntimeReasons.FindAsync(reasonId) ?? throw new BusinessException("Chọn nguyên nhân dừng trong danh mục.");
        var when = at ?? DateTime.Now;
        if (await _db.ResourceStatusLogs.AnyAsync(l => l.WorkCenterId == workCenterId && l.StartedAt == when && l.DowntimeReasonId == reasonId)) return;   // đã nhận
        var st = r.Category == DowntimeCategory.Planned ? ResourceState.Maintenance : ResourceState.Down;
        await _state.SetStateAsync(workCenterId, st, r.Name, null, r.Id, when, source ?? ScreenSource);
        if (r.Category == DowntimeCategory.Breakdown)   // sự cố hỏng máy: tự lập yêu cầu sửa chữa cho bộ phận bảo trì
        {
            var log = await _db.ResourceStatusLogs.Where(l => l.WorkCenterId == workCenterId && l.StartedAt == when && l.DowntimeReasonId == r.Id).OrderByDescending(l => l.Id).FirstOrDefaultAsync();
            if (log != null) { try { await _maint.RepairFromDowntimeAsync(log.Id); } catch (BusinessException) { } }
        }
    }

    public Task ResumeAsync(int workCenterId, DateTime? at) => _state.SetStateAsync(workCenterId, ResourceState.Running, null, null, null, at, ScreenSource);

    // ------------------------------------------------------------------ thông số quy trình
    public async Task<ProcessReading?> RecordParameterAsync(int? jobId, int? workCenterId, string parameter, decimal value, DateTime? at, string? clientRef, string source = "Nhập tay", int? deviceId = null)
    {
        parameter = (parameter ?? "").Trim();
        if (parameter.Length == 0) throw new BusinessException("Nhập tên thông số.");
        if (clientRef != null && await _db.ProcessReadings.AnyAsync(r => r.ClientRef == clientRef)) return null;
        WorkJob? job = jobId == null ? null : await _db.WorkJobs.Include(j => j.ProductionOrder).FirstOrDefaultAsync(j => j.Id == jobId);
        if (jobId != null && job == null) throw new BusinessException("Không tìm thấy lệnh việc.");
        var wcId = workCenterId ?? job?.WorkCenterId;
        var itemId = job?.ProductionOrder?.ItemId;
        var bomId = job?.ProductionOrder?.BomId;
        var specs = await _db.ProcessSpecs.Where(s => s.Parameter == parameter && (s.WorkCenterId == null || s.WorkCenterId == wcId) && (s.ItemId == null || s.ItemId == itemId) && (s.BomId == null || s.BomId == bomId)).ToListAsync();
        var spec = specs.OrderByDescending(s => (s.BomId != null ? 4 : 0) + (s.ItemId != null ? 2 : 0) + (s.WorkCenterId != null ? 1 : 0)).FirstOrDefault();
        var oos = spec != null && ((spec.MinValue != null && value < spec.MinValue) || (spec.MaxValue != null && value > spec.MaxValue));
        var rd = new ProcessReading
        {
            At = at ?? DateTime.Now, ProductionOrderId = job?.ProductionOrderId, WorkJobId = job?.Id, WorkCenterId = wcId, DeviceId = deviceId, Parameter = parameter, Value = value,
            Unit = spec?.Unit, OutOfSpec = oos, Source = source, ClientRef = clientRef, LotNo = job?.LotNo
        };
        _db.ProcessReadings.Add(rd);
        await _db.SaveChangesAsync();
        if (oos && spec!.IsCcp) await _ccp.OpenAsync(spec, rd, job, job?.ProductionOrder);
        else if (oos)
        {
            var wc = wcId == null ? null : await _db.WorkCenters.FindAsync(wcId);
            var title = $"Thông số {parameter} ngoài giới hạn tại {wc?.Code}";
            if (!await _db.Notifications.AnyAsync(n => n.Source == "MES" && n.Title == title && n.CreatedAt >= DateTime.Now.AddMinutes(-10)))   // không báo lặp mỗi lần đo
            await _notify.NotifyAsync(new[] { AppRoles.Production, AppRoles.Quality, AppRoles.Admin }, null, title,
                $"Đo được {value:0.##} {spec!.Unit} (cho phép {spec.MinValue?.ToString("0.##") ?? "–"} … {spec.MaxValue?.ToString("0.##") ?? "–"}){(job != null ? " · lô " + job.LotNo : "")}", "/Collect/Parameters", "danger", "MES");
        }
        return rd;
    }

    // ------------------------------------------------------------------ quét mã
    private async Task<WorkJob?> CurrentJobAsync(int? workCenterId) =>
        workCenterId == null ? null : await _db.WorkJobs.Include(j => j.ProductionOrder).ThenInclude(p => p!.Lines)
            .Where(j => j.WorkCenterId == workCenterId && j.Status == WorkJobStatus.InProgress).OrderBy(j => j.StartedAt).FirstOrDefaultAsync();

    public async Task<ScanOutcome> ScanAsync(string code, int? workCenterId, decimal qty, string? clientRef, string source = "Màn hình xưởng")
    {
        code = (code ?? "").Trim();
        if (code.Length == 0) throw new BusinessException("Chưa có mã.");
        if (qty <= 0) qty = 1;
        if (clientRef != null)
        {
            var dup = await _db.ScanLogs.AsNoTracking().FirstOrDefaultAsync(s => s.ClientRef == clientRef);
            if (dup != null) return new ScanOutcome(dup.Ok, dup.Kind, dup.Message ?? "", dup.WorkJobId, dup.WorkCenterId, null, dup.Qty);
        }
        var o = await ResolveAsync(code, workCenterId, qty, clientRef, source);
        _db.ScanLogs.Add(new ScanLog { Code = code.Length > 80 ? code[..80] : code, Kind = o.Kind, WorkJobId = o.JobId, WorkCenterId = o.WorkCenterId ?? workCenterId, Ok = o.Ok, Message = o.Message.Length > 300 ? o.Message[..300] : o.Message, Qty = o.Qty, UserId = _user.Id, UserName = _user.Name, ClientRef = clientRef });
        await _db.SaveChangesAsync();
        return o;
    }

    private async Task<ScanOutcome> ResolveAsync(string code, int? wcId, decimal qty, string? clientRef, string source)
    {
        // 1. số lệnh việc, 2. số lô của lệnh việc
        var job = await _db.WorkJobs.Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Include(j => j.Operation).FirstOrDefaultAsync(j => j.Number == code);
        if (job != null) return new ScanOutcome(true, "Lệnh việc", $"{job.Number} · {job.ProductionOrder?.Item?.Name} · {job.Operation?.Name} · {job.PlannedQty:0.###} ({job.Status.GetDisplayName()})", job.Id, job.WorkCenterId);
        var lots = await _db.WorkJobs.Include(j => j.ProductionOrder).ThenInclude(p => p!.Item).Where(j => j.LotNo == code && (j.Status == WorkJobStatus.Dispatched || j.Status == WorkJobStatus.InProgress)).OrderBy(j => j.PlannedStart).ToListAsync();
        if (lots.Count > 0)
        {
            var pick = lots.FirstOrDefault(j => j.WorkCenterId == wcId) ?? lots[0];
            return new ScanOutcome(true, "Lô", $"Lô {code}: {pick.ProductionOrder?.Item?.Name}, lệnh việc {pick.Number} tại chuyền {(pick.WorkCenterId == wcId ? "này" : "khác")}", pick.Id, pick.WorkCenterId);
        }
        // 3. chuyền / máy
        var wc = await _db.WorkCenters.FirstOrDefaultAsync(w => w.Code == code && w.IsActive);
        if (wc != null) return new ScanOutcome(true, "Chuyền / máy", $"{wc.Code} – {wc.Name}", null, wc.Id);
        // 3b. số lô NVL: ghi nhận lô đã dùng cho mẻ đang chạy (liên kết lô NVL với lô thành phẩm)
        var stockLot = await _db.StockLots.Include(l => l.Item).Where(l => l.LotNo == code && l.Quantity > 0).OrderByDescending(l => l.ReceivedDate).FirstOrDefaultAsync();
        if (stockLot != null)
        {
            var cur = await CurrentJobAsync(wcId);
            if (cur == null) return new ScanOutcome(false, "Lô NVL", $"Lô {code} ({stockLot.Item?.Code}): chưa có lệnh việc đang chạy ở chuyền này.", null, wcId, stockLot.Item?.Name);
            var po = cur.ProductionOrder!;
            if (po.Lines.All(l => l.ItemId != stockLot.ItemId)) return new ScanOutcome(false, "Lô NVL", $"Sai vật tư: {stockLot.Item?.Code} {stockLot.Item?.Name} không thuộc định mức lệnh {po.Number}", cur.Id, wcId, stockLot.Item?.Name, qty);
            var same = clientRef != null && await _db.LotLinks.AnyAsync(l => l.ClientRef == clientRef);
            if (!same) _db.LotLinks.Add(new LotLink { ProductionOrderId = po.Id, WorkJobId = cur.Id, FgLotNo = cur.LotNo, FgItemId = po.ItemId, ItemId = stockLot.ItemId, RmLotNo = stockLot.LotNo, Qty = qty, Source = "Quét lô", UserName = _user.Name, ClientRef = clientRef });
            return new ScanOutcome(true, "Lô NVL", $"Đã gắn lô {stockLot.LotNo} ({stockLot.Item?.Name}, {qty:0.###}) vào mẻ {cur.LotNo}", cur.Id, wcId, stockLot.Item?.Name, qty);
        }
        // 4. hàng hóa: thành phẩm của lệnh đang chạy → ghi sản lượng; vật tư → kiểm tra thuộc định mức
        var item = await _db.Items.FirstOrDefaultAsync(i => i.IsActive && (i.Code == code || i.Barcode == code));
        if (item != null)
        {
            var cur = await CurrentJobAsync(wcId);
            if (cur == null) return new ScanOutcome(false, "Hàng hóa", $"{item.Code} {item.Name}: chưa có lệnh việc đang chạy ở chuyền này.", null, wcId, item.Name);
            var po = cur.ProductionOrder!;
            if (item.Id == po.ItemId)
            {
                await ReportAsync(cur.Id, qty, 0, 0, 1, false, "Quét thành phẩm", clientRef, null);
                return new ScanOutcome(true, "Thành phẩm", $"Đã ghi +{qty:0.###} {item.Name} cho {cur.Number}", cur.Id, wcId, item.Name, qty);
            }
            if (po.Lines.Any(l => l.ItemId == item.Id))
                return new ScanOutcome(true, "Vật tư", $"Đúng vật tư: {item.Code} {item.Name} thuộc định mức lệnh {po.Number}", cur.Id, wcId, item.Name, qty);
            return new ScanOutcome(false, "Vật tư", $"Sai vật tư: {item.Code} {item.Name} không thuộc định mức lệnh {po.Number}", cur.Id, wcId, item.Name, qty);
        }
        return new ScanOutcome(false, "Không rõ", $"Không nhận ra mã \"{code}\" (lệnh việc, lô, chuyền, mã hàng).");
    }

    // ------------------------------------------------------------------ đồng bộ hàng đợi offline
    public async Task<List<ShopActionResult>> SyncAsync(IEnumerable<ShopAction> actions)
    {
        var res = new List<ShopActionResult>();
        foreach (var a in actions.OrderBy(x => x.At ?? DateTime.MaxValue))
        {
            try
            {
                var at = a.At != null && a.At <= DateTime.Now.AddMinutes(5) ? a.At : null;
                switch ((a.Type ?? "").ToLowerInvariant())
                {
                    case "start": await StartJobAsync(a.JobId ?? throw new BusinessException("Thiếu lệnh việc.")); break;
                    case "report": await ReportAsync(a.JobId ?? throw new BusinessException("Thiếu lệnh việc."), a.Good, a.Scrap, a.Minutes, a.Workers, a.Finish, a.Note, a.Uid, at, a.ScrapReasonId); break;
                    case "stop": await StopAsync(a.WorkCenterId ?? throw new BusinessException("Thiếu chuyền."), a.ReasonId ?? throw new BusinessException("Chọn nguyên nhân dừng."), at); break;
                    case "resume": await ResumeAsync(a.WorkCenterId ?? throw new BusinessException("Thiếu chuyền."), at); break;
                    case "andon": await _andon.RaiseAsync(a.WorkCenterId ?? throw new BusinessException("Thiếu chuyền."), Enum.TryParse<AndonKind>(a.Code, out var ak) ? ak : AndonKind.Supervisor, a.Note, a.Uid, at); break;
                    case "sop": await _sops.AckAsync(a.JobId ?? throw new BusinessException("Thiếu lệnh việc."), a.SopId ?? throw new BusinessException("Thiếu SOP."), a.Uid); break;
                    case "crewin": await _labor.ClockInAsync(a.Code ?? "", a.JobId ?? throw new BusinessException("Thiếu lệnh việc."), at, a.Uid); break;
                    case "crewout": await _labor.ClockOutAsync(a.Code ?? "", at); break;
                    case "param": await RecordParameterAsync(a.JobId, a.WorkCenterId, a.Parameter ?? "", a.Value, at, a.Uid, ScreenSource); break;
                    case "scan": { var o = await ScanAsync(a.Code ?? "", a.WorkCenterId, a.Qty, a.Uid); res.Add(new ShopActionResult(a.Uid, o.Ok, o.Message)); continue; }
                    default: throw new BusinessException("Loại thao tác không hợp lệ.");
                }
                res.Add(new ShopActionResult(a.Uid, true, "OK"));
            }
            catch (BusinessException ex)
            {
                foreach (var e in _db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList()) e.State = EntityState.Detached;
                res.Add(new ShopActionResult(a.Uid, false, ex.Message));
            }
        }
        return res;
    }
}

/// <summary>Nhận dữ liệu tự động từ thiết bị (PLC, cảm biến, bộ đếm, đồng hồ đo) qua API: trạng thái chạy / dừng, đếm sản phẩm, thông số quy trình</summary>
public class DeviceIngestService
{
    public const string DeviceSource = "Thiết bị";
    public const string AutoReasonCode = "AUTO";
    private readonly ErpDbContext _db; private readonly ShopFloorService _shop; private readonly DispatchService _disp; private readonly ResourceStateService _state;
    public DeviceIngestService(ErpDbContext db, ShopFloorService shop, DispatchService disp, ResourceStateService state) { _db = db; _shop = shop; _disp = disp; _state = state; }

    private static bool? ParseState(DeviceReading r)
    {
        var t = r.Text?.Trim().ToLowerInvariant();
        if (t is "run" or "running" or "on" or "1" or "chay" or "chạy") return true;
        if (t is "stop" or "stopped" or "down" or "off" or "0" or "dung" or "dừng") return false;
        if (r.Value == null) return null;
        return r.Value != 0;
    }

    public async Task<IngestResult> IngestAsync(string deviceCode, IList<DeviceReading> rows)
    {
        if (rows == null || rows.Count > 5000) throw new BusinessException("Gửi tối đa 5.000 giá trị mỗi lần.");
        var dev = await _db.MesDevices.FirstOrDefaultAsync(d => d.Code == (deviceCode ?? "").Trim()) ?? throw new BusinessException("Thiết bị chưa được khai báo trong MES.");
        if (!dev.IsActive) throw new BusinessException("Thiết bị đã ngừng sử dụng.");
        int ok = 0, dup = 0, ign = 0; var notes = new List<string>();
        var now = DateTime.Now;
        foreach (var r in rows.OrderBy(x => x.At ?? now))
        {
            var tag = (r.Tag ?? "").Trim().ToLowerInvariant();
            if (tag.Length == 0) { ign++; notes.Add("Bỏ qua giá trị không có tag."); continue; }
            var at = r.At != null && r.At <= now.AddMinutes(5) ? r.At.Value : now;
            var uid = string.IsNullOrWhiteSpace(r.Uid) ? $"D{dev.Id}-{tag}-{at:yyyyMMddHHmmssfff}" : r.Uid.Trim();
            if (uid.Length > 40) uid = uid[..40];
            if (dev.LastSeenAt == null || at > dev.LastSeenAt) { dev.LastSeenAt = at; dev.LastValue = Cut($"{tag}={(r.Value?.ToString("0.###") ?? r.Text)}", 100); }
            try
            {
                switch (tag)
                {
                    case "heartbeat": ok++; break;
                    case "state":
                        {
                            var run = ParseState(r);
                            if (run == null || dev.WorkCenterId == null) { ign++; notes.Add($"{tag}: thiếu giá trị hoặc thiết bị chưa gắn chuyền / máy."); break; }
                            var wcId = dev.WorkCenterId.Value;
                            if (run == false)
                            {
                                if (await _db.ResourceStatusLogs.AnyAsync(l => l.WorkCenterId == wcId && l.StartedAt == at)) { dup++; break; }
                                var open = await _db.ResourceStatusLogs.Where(l => l.WorkCenterId == wcId && l.EndedAt == null).FirstOrDefaultAsync();
                                if (open != null && open.StartedAt >= at) { dup++; break; }
                                var code = string.IsNullOrWhiteSpace(r.Reason) ? AutoReasonCode : r.Reason.Trim();
                                var reason = await _db.DowntimeReasons.FirstOrDefaultAsync(x => x.Code == code) ?? await EnsureAutoReasonAsync();
                                if (open != null && open.State != ResourceState.Running && open.Source != DeviceSource) { ign++; notes.Add("Đang có trạng thái đặt tay, bỏ qua tín hiệu dừng."); break; }
                                await _shop.StopAsync(wcId, reason.Id, at, DeviceSource);
                                ok++;
                            }
                            else
                            {
                                var open = await _db.ResourceStatusLogs.Where(l => l.WorkCenterId == wcId && l.EndedAt == null).FirstOrDefaultAsync();
                                if (open == null) { dup++; break; }
                                if (open.Source != DeviceSource) { ign++; notes.Add("Trạng thái dừng do người đặt, không tự chạy lại."); break; }
                                await _state.SetStateAsync(wcId, ResourceState.Running, null, null, null, at, DeviceSource);
                                ok++;
                            }
                            break;
                        }
                    case "good" or "scrap":
                        {
                            var q = r.Value ?? 0;
                            if (q <= 0 || dev.WorkCenterId == null) { ign++; notes.Add($"{tag}: số lượng phải lớn hơn 0 và thiết bị phải gắn chuyền / máy."); break; }
                            if (await _db.ProductionOutputs.AnyAsync(o => o.ClientRef == uid)) { dup++; break; }
                            var job = await _db.WorkJobs.Where(j => j.WorkCenterId == dev.WorkCenterId && j.Status == WorkJobStatus.InProgress).OrderBy(j => j.StartedAt).FirstOrDefaultAsync();
                            if (job == null) { ign++; notes.Add($"{tag} {q:0.###}: chuyền không có lệnh việc đang chạy."); break; }
                            await _disp.ReportAsync(job.Id, tag == "good" ? q : 0, tag == "scrap" ? q : 0, 0, 1, false, "Thiết bị " + dev.Code, uid, DeviceSource);
                            ok++;
                            break;
                        }
                    default:
                        {
                            if (r.Value == null) { ign++; notes.Add($"{tag}: thiếu giá trị."); break; }
                            if (await _db.ProcessReadings.AnyAsync(x => x.ClientRef == uid)) { dup++; break; }
                            var job = dev.WorkCenterId == null ? null : await _db.WorkJobs.Where(j => j.WorkCenterId == dev.WorkCenterId && j.Status == WorkJobStatus.InProgress).OrderBy(j => j.StartedAt).FirstOrDefaultAsync();
                            await _shop.RecordParameterAsync(job?.Id, dev.WorkCenterId, tag, r.Value.Value, at, uid, DeviceSource, dev.Id);
                            ok++;
                            break;
                        }
                }
            }
            catch (BusinessException ex)
            {
                foreach (var e in _db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified && e.Entity is not MesDevice).ToList()) e.State = EntityState.Detached;
                ign++; notes.Add($"{tag}: {ex.Message}");
            }
        }
        await _db.SaveChangesAsync();
        return new IngestResult(ok, dup, ign, notes.Distinct().Take(20).ToList());
    }

    private static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    private async Task<DowntimeReason> EnsureAutoReasonAsync()
    {
        var r = await _db.DowntimeReasons.FirstOrDefaultAsync(x => x.Code == AutoReasonCode);
        if (r != null) return r;
        r = new DowntimeReason { Code = AutoReasonCode, Name = "Dừng không rõ lý do (thiết bị tự ghi)", Category = DowntimeCategory.Other, SortOrder = 999 };
        _db.DowntimeReasons.Add(r); await _db.SaveChangesAsync();
        return r;
    }
}
