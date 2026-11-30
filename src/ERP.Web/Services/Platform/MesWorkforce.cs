using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Hướng dẫn công việc chuẩn (SOP): chọn SOP phù hợp nhất cho một lệnh việc và ghi nhận công nhân đã đọc</summary>
public class SopService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user;
    public SopService(ErpDbContext db, CurrentUser user) { _db = db; _user = user; }

    /// <summary>SOP đang hiệu lực khớp cụ thể nhất (sản phẩm &gt; chuyền &gt; công đoạn); cùng mức thì lấy phiên bản cao nhất</summary>
    public async Task<Sop?> FindAsync(int? itemId, int? workCenterId, string? operationName, DateTime? on = null)
    {
        var d = (on ?? DateTime.Today).Date;
        var list = await _db.Sops.AsNoTracking().Include(s => s.Steps).Where(s => s.IsActive).ToListAsync();
        // SOP gắn với tài liệu kiểm soát chỉ được dùng khi có phiên bản tài liệu đang hiệu lực
        var linked = (await _db.ControlledDocs.AsNoTracking().Where(x => x.SopId != null).ToListAsync()).GroupBy(x => x.SopId!.Value)
            .ToDictionary(g => g.Key, g => g.Any(x => x.Status == ControlledDocStatus.Approved && (x.EffectiveFrom == null || x.EffectiveFrom <= d) && (x.EffectiveTo == null || x.EffectiveTo >= d)));
        return list.Where(s => (!linked.TryGetValue(s.Id, out var docOk) || docOk) && s.EffectiveOn(d) && (s.ItemId == null || s.ItemId == itemId) && (s.WorkCenterId == null || s.WorkCenterId == workCenterId)
                && (string.IsNullOrEmpty(s.OperationName) || string.Equals(s.OperationName, operationName, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => (s.ItemId != null ? 4 : 0) + (s.WorkCenterId != null ? 2 : 0) + (!string.IsNullOrEmpty(s.OperationName) ? 1 : 0)).ThenByDescending(s => s.Version).ThenByDescending(s => s.EffectiveFrom).ThenByDescending(s => s.Id).FirstOrDefault();
    }

    public async Task<bool> IsAckedAsync(int workJobId, int sopId) => await _db.SopAcks.AnyAsync(a => a.WorkJobId == workJobId && a.SopId == sopId);

    public async Task AckAsync(int workJobId, int sopId, string? clientRef)
    {
        if (clientRef != null && await _db.SopAcks.AnyAsync(a => a.ClientRef == clientRef)) return;
        if (!await _db.WorkJobs.AnyAsync(j => j.Id == workJobId)) throw new BusinessException("Không tìm thấy lệnh việc.");
        if (!await _db.Sops.AnyAsync(s => s.Id == sopId)) throw new BusinessException("Không tìm thấy SOP.");
        _db.SopAcks.Add(new SopAck { SopId = sopId, WorkJobId = workJobId, UserId = _user.Id, UserName = _user.Name, ClientRef = clientRef });
        await _db.SaveChangesAsync();
    }

    /// <summary>Lưu SOP và các bước (mỗi dòng một bước; dòng bắt đầu bằng "!" là bước quan trọng)</summary>
    public async Task<Sop> SaveAsync(int? id, Sop input, string stepsText)
    {
        input.Code = (input.Code ?? "").Trim(); input.Title = (input.Title ?? "").Trim();
        if (input.Code.Length == 0 || input.Title.Length == 0) throw new BusinessException("Nhập mã và tiêu đề SOP.");
        var steps = (stepsText ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (steps.Count == 0) throw new BusinessException("Nhập ít nhất một bước thao tác.");
        if (input.EffectiveFrom != null && input.EffectiveTo != null && input.EffectiveTo < input.EffectiveFrom) throw new BusinessException("Hiệu lực đến phải sau hiệu lực từ.");
        var s = id == null ? new Sop() : await _db.Sops.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy SOP.");
        if (await _db.Sops.AnyAsync(x => x.Code == input.Code && x.Version == input.Version && x.Id != (id ?? 0))) throw new BusinessException("Mã SOP và phiên bản đã tồn tại.");
        s.Code = input.Code; s.Title = input.Title; s.Version = input.Version < 1 ? 1 : input.Version; s.ItemId = input.ItemId; s.WorkCenterId = input.WorkCenterId;
        s.OperationName = string.IsNullOrWhiteSpace(input.OperationName) ? null : input.OperationName.Trim(); s.EffectiveFrom = input.EffectiveFrom; s.EffectiveTo = input.EffectiveTo;
        s.RequireAck = input.RequireAck; s.IsActive = input.IsActive;
        if (id == null) _db.Sops.Add(s); else _db.SopSteps.RemoveRange(s.Steps.ToList());
        s.Steps = steps.Select((t, i) => new SopStep { Seq = i + 1, IsCritical = t.StartsWith('!'), Text = (t.StartsWith('!') ? t[1..].Trim() : t) is { Length: > 500 } x ? x[..500] : (t.StartsWith('!') ? t[1..].Trim() : t) }).ToList();
        await _db.SaveChangesAsync();
        return s;
    }
}

/// <summary>Kỹ năng và chứng chỉ: kiểm tra điều kiện tay nghề của một người cho chuyền / công đoạn</summary>
public class SkillService
{
    private readonly ErpDbContext _db;
    public SkillService(ErpDbContext db) => _db = db;

    public async Task<List<string>> CheckAsync(int employeeId, int? workCenterId, string? operationName, DateTime? on = null)
    {
        var d = (on ?? DateTime.Today).Date;
        var reqs = (await _db.SkillRequirements.AsNoTracking().Include(r => r.Skill).Where(r => r.Skill!.IsActive && (r.WorkCenterId == null || r.WorkCenterId == workCenterId)).ToListAsync())
            .Where(r => string.IsNullOrEmpty(r.OperationName) || string.Equals(r.OperationName, operationName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (reqs.Count == 0) return new();
        var mine = (await _db.EmployeeSkills.AsNoTracking().Where(s => s.EmployeeId == employeeId).ToListAsync()).ToDictionary(s => s.SkillId);
        var res = new List<string>();
        foreach (var r in reqs.GroupBy(r => r.SkillId).Select(g => g.OrderByDescending(x => x.MinLevel).First()))
        {
            if (!mine.TryGetValue(r.SkillId, out var s)) res.Add($"Thiếu kỹ năng {r.Skill!.Name} (cần cấp {r.MinLevel})");
            else if (s.Level < r.MinLevel) res.Add($"Kỹ năng {r.Skill!.Name} cấp {s.Level}, yêu cầu cấp {r.MinLevel}");
            else if (s.ExpiryDate != null && s.ExpiryDate.Value.Date < d) res.Add($"Chứng chỉ {r.Skill!.Name} hết hạn {s.ExpiryDate:dd/MM/yyyy}");
        }
        return res;
    }

    public async Task SaveEmployeeSkillAsync(int employeeId, int skillId, int level, string? certNo, DateTime? issued, DateTime? expiry, string? note)
    {
        if (level < 1 || level > 5) throw new BusinessException("Cấp độ từ 1 đến 5.");
        if (expiry != null && issued != null && expiry < issued) throw new BusinessException("Ngày hết hạn phải sau ngày cấp.");
        if (!await _db.Employees.AnyAsync(e => e.Id == employeeId)) throw new BusinessException("Không tìm thấy nhân viên.");
        if (!await _db.Skills.AnyAsync(s => s.Id == skillId)) throw new BusinessException("Không tìm thấy kỹ năng.");
        var es = await _db.EmployeeSkills.FirstOrDefaultAsync(x => x.EmployeeId == employeeId && x.SkillId == skillId);
        if (es == null) _db.EmployeeSkills.Add(es = new EmployeeSkill { EmployeeId = employeeId, SkillId = skillId });
        es.Level = level; es.CertNo = certNo; es.IssuedDate = issued; es.ExpiryDate = expiry; es.Note = note;
        await _db.SaveChangesAsync();
    }
}

/// <summary>Phân công nhân sự theo chuyền, ngày, ca: kiểm tra trùng ca, nghỉ phép và điều kiện tay nghề</summary>
public class RosterService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly SkillService _skills;
    public RosterService(ErpDbContext db, CurrentUser user, SkillService skills) { _db = db; _user = user; _skills = skills; }

    public async Task<ShiftAssignment> AssignAsync(int employeeId, int workCenterId, DateTime date, string shift, string? operationName, string? note, bool overrideSkill)
    {
        date = date.Date; shift = (shift ?? "").Trim();
        if (shift.Length == 0) throw new BusinessException("Chọn ca.");
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId) ?? throw new BusinessException("Không tìm thấy nhân viên.");
        if (!emp.IsActive) throw new BusinessException("Nhân viên đã nghỉ việc.");
        var wc = await _db.WorkCenters.FindAsync(workCenterId) ?? throw new BusinessException("Không tìm thấy chuyền / máy.");
        var clash = await _db.ShiftAssignments.Include(a => a.WorkCenter).FirstOrDefaultAsync(a => a.EmployeeId == employeeId && a.Date == date && a.ShiftName == shift);
        if (clash != null) throw new BusinessException($"{emp.FullName} đã được phân công ca {shift} ngày {date:dd/MM} tại {clash.WorkCenter?.Code}.");
        var leave = await _db.LeaveRequests.AnyAsync(l => l.EmployeeId == employeeId && l.Status == LeaveStatus.Approved && l.FromDate <= date && l.ToDate >= date);
        if (leave) throw new BusinessException($"{emp.FullName} nghỉ phép đã duyệt ngày {date:dd/MM}.");
        var issues = await _skills.CheckAsync(employeeId, workCenterId, operationName, date);
        if (issues.Count > 0 && !overrideSkill) throw new BusinessException($"{emp.FullName} chưa đủ điều kiện tay nghề: {string.Join("; ", issues)}.");
        var a = new ShiftAssignment { EmployeeId = employeeId, WorkCenterId = workCenterId, Date = date, ShiftName = shift, OperationName = string.IsNullOrWhiteSpace(operationName) ? null : operationName.Trim(), Note = note, SkillOverride = issues.Count > 0, CreatedByName = _user.Name };
        _db.ShiftAssignments.Add(a);
        await _db.SaveChangesAsync();
        return a;
    }

    public async Task RemoveAsync(int id)
    {
        var a = await _db.ShiftAssignments.FindAsync(id) ?? throw new BusinessException("Không tìm thấy phân công.");
        _db.ShiftAssignments.Remove(a);
        await _db.SaveChangesAsync();
    }

    /// <summary>Sao chép phân công của một ngày sang ngày khác (bỏ qua người bị trùng ca, nghỉ phép hoặc thiếu tay nghề)</summary>
    public async Task<(int Copied, List<string> Skipped)> CopyDayAsync(DateTime from, DateTime to)
    {
        var src = await _db.ShiftAssignments.AsNoTracking().Include(a => a.Employee).Where(a => a.Date == from.Date).ToListAsync();
        if (src.Count == 0) throw new BusinessException("Ngày nguồn chưa có phân công.");
        if (from.Date == to.Date) throw new BusinessException("Chọn ngày đích khác ngày nguồn.");
        int n = 0; var skipped = new List<string>();
        foreach (var a in src)
        {
            try { await AssignAsync(a.EmployeeId, a.WorkCenterId, to, a.ShiftName, a.OperationName, a.Note, a.SkillOverride); n++; }
            catch (BusinessException ex) { foreach (var e in _db.ChangeTracker.Entries<ShiftAssignment>().Where(e => e.State == EntityState.Added).ToList()) e.State = EntityState.Detached; skipped.Add(ex.Message); }
        }
        return (n, skipped);
    }

    /// <summary>Định biên chuẩn của chuyền (định mức riêng nếu có, không thì số công nhân khai báo)</summary>
    public async Task<Dictionary<int, int>> StandardCrewAsync()
    {
        var wcs = await _db.WorkCenters.AsNoTracking().Where(w => w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine).ToListAsync();
        var std = await _db.ResourceStandards.AsNoTracking().Where(s => s.ItemId == null).ToListAsync();
        return wcs.ToDictionary(w => w.Id, w => std.FirstOrDefault(s => s.WorkCenterId == w.Id)?.Crew ?? w.Workers);
    }
}

public record EmployeeProductivity(Employee Employee, decimal Minutes, decimal Good, decimal Scrap, int Jobs)
{
    public decimal PerHour => Minutes <= 0 ? 0 : Math.Round(Good / (Minutes / 60m), 2);
}

/// <summary>Ghi nhận công theo công việc, năng suất cá nhân và lương sản phẩm lấy từ sản lượng ghi nhận</summary>
public class LaborService
{
    private readonly ErpDbContext _db; private readonly SkillService _skills;
    public LaborService(ErpDbContext db, SkillService skills) { _db = db; _skills = skills; }

    private async Task<Employee> FindEmployeeAsync(string? key)
    {
        key = (key ?? "").Trim();
        if (key.Length == 0) throw new BusinessException("Nhập mã nhân viên.");
        var e = await _db.Employees.FirstOrDefaultAsync(x => x.Code == key) ?? throw new BusinessException($"Không có nhân viên mã {key}.");
        if (!e.IsActive) throw new BusinessException($"{e.FullName} đã nghỉ việc.");
        return e;
    }

    /// <summary>Công nhân vào việc: mở một dòng thời gian cho lệnh việc đang chạy. Đang làm việc khác thì tự kết thúc việc đó (chuyển việc).</summary>
    public async Task<WorkTimeEntry> ClockInAsync(string employeeCode, int jobId, DateTime? at, string? clientRef)
    {
        if (clientRef != null) { var dup = await _db.WorkTimeEntries.FirstOrDefaultAsync(x => x.ClientRef == clientRef); if (dup != null) return dup; }
        var e = await FindEmployeeAsync(employeeCode);
        var j = await _db.WorkJobs.Include(x => x.Operation).FirstOrDefaultAsync(x => x.Id == jobId) ?? throw new BusinessException("Không tìm thấy lệnh việc.");
        if (j.Status != WorkJobStatus.InProgress) throw new BusinessException("Lệnh việc chưa chạy hoặc đã kết thúc.");
        var when = at ?? DateTime.Now;
        var issues = await _skills.CheckAsync(e.Id, j.WorkCenterId, j.Operation?.Name, when);
        if (issues.Count > 0) throw new BusinessException($"{e.FullName} chưa đủ điều kiện tay nghề: {string.Join("; ", issues)}.");
        var open = await _db.WorkTimeEntries.Where(x => x.EmployeeId == e.Id && x.EndAt == null).ToListAsync();
        if (open.Any(x => x.WorkJobId == jobId)) return open.First(x => x.WorkJobId == jobId);
        foreach (var o in open) Close(o, when);
        var wt = new WorkTimeEntry { EmployeeId = e.Id, WorkJobId = jobId, ProductionOrderId = j.ProductionOrderId, WorkCenterId = j.WorkCenterId, OperationName = j.Operation?.Name, ShiftName = j.Shift, StartAt = when, ClientRef = clientRef };
        _db.WorkTimeEntries.Add(wt);
        await _db.SaveChangesAsync();
        return wt;
    }

    private static void Close(WorkTimeEntry w, DateTime at)
    {
        w.EndAt = at < w.StartAt ? w.StartAt : at;
        w.Minutes = Math.Round((decimal)(w.EndAt.Value - w.StartAt).TotalMinutes, 2);
    }

    public async Task<WorkTimeEntry?> ClockOutAsync(string employeeCode, DateTime? at)
    {
        var e = await _db.Employees.FirstOrDefaultAsync(x => x.Code == (employeeCode ?? "").Trim()) ?? throw new BusinessException($"Không có nhân viên mã {employeeCode}.");
        var w = await _db.WorkTimeEntries.Where(x => x.EmployeeId == e.Id && x.EndAt == null).OrderByDescending(x => x.StartAt).FirstOrDefaultAsync();
        if (w == null) return null;   // đã ra việc (đồng bộ lại)
        Close(w, at ?? DateTime.Now);
        await _db.SaveChangesAsync();
        return w;
    }

    /// <summary>Sản lượng vừa ghi được chia đều cho những người đang làm lệnh việc (để tính năng suất và lương sản phẩm)</summary>
    public async Task AttributeAsync(int jobId, decimal good, decimal scrap)
    {
        if (good <= 0 && scrap <= 0) return;
        var open = await _db.WorkTimeEntries.Where(x => x.WorkJobId == jobId && x.EndAt == null).ToListAsync();
        if (open.Count == 0) return;
        foreach (var w in open) { w.GoodQty += Math.Round(good / open.Count, 3); w.ScrapQty += Math.Round(scrap / open.Count, 3); }
        await _db.SaveChangesAsync();
    }

    public async Task<List<EmployeeProductivity>> ProductivityAsync(DateTime from, DateTime to, int? workCenterId = null)
    {
        var end = to.Date.AddDays(1);
        var q = _db.WorkTimeEntries.AsNoTracking().Include(w => w.Employee).Where(w => w.StartAt >= from.Date && w.StartAt < end && w.EndAt != null);
        if (workCenterId != null) q = q.Where(w => w.WorkCenterId == workCenterId);
        return (await q.ToListAsync()).GroupBy(w => w.EmployeeId).Select(g => new EmployeeProductivity(g.First().Employee!, g.Sum(w => w.Minutes), g.Sum(w => w.GoodQty), g.Sum(w => w.ScrapQty), g.Select(w => w.WorkJobId).Distinct().Count()))
            .OrderByDescending(p => p.Good).ToList();
    }

    // ------------------------------------------------------------------ lương sản phẩm
    public async Task<decimal?> RateForAsync(int? itemId, string? operationName, DateTime date)
    {
        var rules = await _db.PieceRateRules.AsNoTracking().Where(r => r.IsActive && r.EffectiveFrom <= date.Date).ToListAsync();
        return rules.Where(r => (r.ItemId == null || r.ItemId == itemId) && (string.IsNullOrEmpty(r.OperationName) || string.Equals(r.OperationName, operationName, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => (r.ItemId != null ? 2 : 0) + (!string.IsNullOrEmpty(r.OperationName) ? 1 : 0)).ThenByDescending(r => r.EffectiveFrom).Select(r => (decimal?)r.Rate).FirstOrDefault();
    }

    public record PieceResult(int Created, decimal Amount, int Skipped, List<string> NoRate);

    /// <summary>Sinh dòng lương sản phẩm cho tháng từ thời gian làm việc đã kết thúc có sản lượng; chạy lại không tạo trùng</summary>
    public async Task<PieceResult> GeneratePieceEntriesAsync(int year, int month)
    {
        var from = new DateTime(year, month, 1); var to = from.AddMonths(1);
        var done = (await _db.PieceRateEntries.Where(p => p.WorkTimeEntryId != null).Select(p => p.WorkTimeEntryId!.Value).ToListAsync()).ToHashSet();
        var entries = await _db.WorkTimeEntries.Include(w => w.WorkJob).ThenInclude(j => j!.ProductionOrder).Where(w => w.StartAt >= from && w.StartAt < to && w.EndAt != null && w.GoodQty > 0).ToListAsync();
        int created = 0, skipped = 0; decimal amount = 0; var noRate = new List<string>();
        foreach (var w in entries.Where(w => !done.Contains(w.Id)))
        {
            var itemId = w.WorkJob?.ProductionOrder?.ItemId;
            var rate = await RateForAsync(itemId, w.OperationName, w.StartAt);
            if (rate == null) { skipped++; var k = $"{w.WorkJob?.ProductionOrder?.Number} · {w.OperationName}"; if (!noRate.Contains(k)) noRate.Add(k); continue; }
            _db.PieceRateEntries.Add(new PieceRateEntry { EmployeeId = w.EmployeeId, Date = w.StartAt.Date, ItemId = itemId, Description = $"{w.WorkJob?.Number} {w.OperationName}".Trim(), Quantity = w.GoodQty, Rate = rate.Value, WorkTimeEntryId = w.Id });
            created++; amount += Math.Round(w.GoodQty * rate.Value, 0);
        }
        if (created > 0) await _db.SaveChangesAsync();
        return new PieceResult(created, amount, skipped, noRate);
    }
}
