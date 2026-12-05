using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Một việc an toàn cần xử lý: kiểm tra PCCC đến hạn, trang bị / huấn luyện sắp hết hạn, sự cố chưa đóng</summary>
public record SafetyDue(string Group, string Level, string Title, string Detail, DateTime? Date, string Action);

public record SafetyStats(int Incidents, int LostTimeCases, int LostDays, int OpenIncidents, int? DaysSinceLostTime);

/// <summary>An toàn lao động và PCCC: sổ sự cố, lịch kiểm tra thiết bị chữa cháy, cấp trang bị bảo hộ, huấn luyện và nhắc đến hạn</summary>
public class SafetyService
{
    private readonly ErpDbContext _db; private readonly SettingsService _set; private readonly CurrentUser _user;
    public SafetyService(ErpDbContext db, SettingsService set, CurrentUser user) { _db = db; _set = set; _user = user; }

    public async Task<int> WarnDaysAsync() => (int)await _set.DecAsync("Safety.WarnDays", 30);

    // ------------------------------------------------------------ Sự cố
    public async Task<SafetyIncident> ReportAsync(SafetyIncident m)
    {
        if (string.IsNullOrWhiteSpace(m.Location)) throw new BusinessException("Nhập địa điểm xảy ra.");
        if (string.IsNullOrWhiteSpace(m.Description)) throw new BusinessException("Mô tả sự cố.");
        if (m.Date.Date > DateTime.Today) throw new BusinessException("Ngày xảy ra không được ở tương lai.");
        if (m.Kind == IncidentKind.LostTime && m.LostDays <= 0) throw new BusinessException("Tai nạn nghỉ việc phải ghi số ngày nghỉ.");
        if (m.Kind != IncidentKind.LostTime) m.LostDays = 0;
        if (m.EmployeeId != null && !await _db.Employees.AnyAsync(e => e.Id == m.EmployeeId)) throw new BusinessException("Không tìm thấy nhân viên.");
        m.Id = 0; m.Date = m.Date.Date; m.Status = IncidentStatus.Open; m.ClosedDate = null; m.ReportedBy = _user.Name;
        m.Number = await DocNumbers.NextAsync(_db.SafetyIncidents.Select(x => x.Number), "SC", m.Date);
        _db.SafetyIncidents.Add(m); await _db.SaveChangesAsync(); return m;
    }

    public async Task CloseIncidentAsync(int id, string? cause, string? corrective)
    {
        var m = await _db.SafetyIncidents.FindAsync(id) ?? throw new BusinessException("Không tìm thấy sự cố.");
        if (m.Status == IncidentStatus.Closed) throw new BusinessException("Sự cố đã đóng.");
        if (string.IsNullOrWhiteSpace(cause)) throw new BusinessException("Ghi nguyên nhân sự cố trước khi đóng.");
        if (string.IsNullOrWhiteSpace(corrective)) throw new BusinessException("Ghi biện pháp khắc phục trước khi đóng.");
        m.Cause = cause.Trim(); m.Corrective = corrective.Trim(); m.Status = IncidentStatus.Closed; m.ClosedDate = DateTime.Today; await _db.SaveChangesAsync();
    }

    public async Task<SafetyStats> StatsAsync(int year)
    {
        var from = new DateTime(year, 1, 1); var to = new DateTime(year, 12, 31);
        var list = await _db.SafetyIncidents.AsNoTracking().Where(i => i.Date >= from && i.Date <= to).ToListAsync();
        var lastLti = await _db.SafetyIncidents.Where(i => i.Kind == IncidentKind.LostTime || i.Severity >= IncidentSeverity.Serious).MaxAsync(i => (DateTime?)i.Date);
        return new SafetyStats(list.Count, list.Count(i => i.Kind == IncidentKind.LostTime), list.Sum(i => i.LostDays), await _db.SafetyIncidents.CountAsync(i => i.Status == IncidentStatus.Open), lastLti == null ? null : (int)(DateTime.Today - lastLti.Value.Date).TotalDays);
    }

    // ------------------------------------------------------------ Thiết bị PCCC
    public async Task<FireEquipment> SaveEquipmentAsync(FireEquipment m)
    {
        if (string.IsNullOrWhiteSpace(m.Code)) throw new BusinessException("Nhập mã thiết bị.");
        if (string.IsNullOrWhiteSpace(m.Location)) throw new BusinessException("Nhập vị trí đặt thiết bị.");
        if (m.InspectEveryDays <= 0) throw new BusinessException("Chu kỳ kiểm tra phải lớn hơn 0 ngày.");
        m.Code = m.Code.Trim();
        if (await _db.FireEquipments.AnyAsync(x => x.Code == m.Code && x.Id != m.Id)) throw new BusinessException($"Mã {m.Code} đã tồn tại.");
        if (m.Id == 0) _db.FireEquipments.Add(m);
        else
        {
            var t = await _db.FireEquipments.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy thiết bị.");
            t.Code = m.Code; t.Kind = m.Kind; t.Location = m.Location.Trim(); t.InspectEveryDays = m.InspectEveryDays; t.ExpiryDate = m.ExpiryDate; t.IsActive = m.IsActive; t.Note = m.Note;
        }
        await _db.SaveChangesAsync(); return m;
    }

    public async Task<FireInspection> InspectAsync(int equipmentId, DateTime date, bool passed, string? note, DateTime? newExpiry = null)
    {
        var e = await _db.FireEquipments.FindAsync(equipmentId) ?? throw new BusinessException("Không tìm thấy thiết bị.");
        if (date.Date > DateTime.Today) throw new BusinessException("Ngày kiểm tra không được ở tương lai.");
        if (!passed && string.IsNullOrWhiteSpace(note)) throw new BusinessException("Kiểm tra không đạt phải ghi lỗi phát hiện.");
        var i = new FireInspection { EquipmentId = equipmentId, Date = date.Date, Passed = passed, Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(), Inspector = _user.Name };
        _db.FireInspections.Add(i);
        if (e.LastInspected == null || date.Date >= e.LastInspected) { e.LastInspected = date.Date; e.LastPassed = passed; }
        if (newExpiry != null) e.ExpiryDate = newExpiry.Value.Date;
        await _db.SaveChangesAsync(); return i;
    }

    // ------------------------------------------------------------ Trang bị bảo hộ và huấn luyện
    public async Task<PpeIssue> IssuePpeAsync(PpeIssue m)
    {
        if (!await _db.Employees.AnyAsync(e => e.Id == m.EmployeeId)) throw new BusinessException("Chọn nhân viên.");
        if (string.IsNullOrWhiteSpace(m.Item)) throw new BusinessException("Nhập tên trang bị bảo hộ.");
        if (m.Quantity <= 0) throw new BusinessException("Số lượng phải lớn hơn 0.");
        if (m.ExpiryDate != null && m.ExpiryDate < m.IssuedDate) throw new BusinessException("Hạn thay phải sau ngày cấp.");
        m.Id = 0; m.Item = m.Item.Trim(); _db.PpeIssues.Add(m); await _db.SaveChangesAsync(); return m;
    }

    public async Task ReturnPpeAsync(int id, DateTime date)
    {
        var m = await _db.PpeIssues.FindAsync(id) ?? throw new BusinessException("Không tìm thấy phiếu cấp.");
        if (m.ReturnedDate != null) throw new BusinessException("Trang bị đã thu hồi.");
        m.ReturnedDate = date.Date; await _db.SaveChangesAsync();
    }

    public async Task<SafetyTraining> AddTrainingAsync(SafetyTraining m)
    {
        if (!await _db.Employees.AnyAsync(e => e.Id == m.EmployeeId)) throw new BusinessException("Chọn nhân viên.");
        if (string.IsNullOrWhiteSpace(m.Course)) throw new BusinessException("Nhập tên khóa huấn luyện.");
        if (m.ExpiryDate != null && m.ExpiryDate < m.TrainedDate) throw new BusinessException("Hạn huấn luyện lại phải sau ngày huấn luyện.");
        m.Id = 0; m.Course = m.Course.Trim(); _db.SafetyTrainings.Add(m); await _db.SaveChangesAsync(); return m;
    }

    // ------------------------------------------------------------ Việc đến hạn
    public async Task<List<SafetyDue>> DueAsync(DateTime today, int? warnDays = null)
    {
        var warn = warnDays ?? await WarnDaysAsync(); var lim = today.Date.AddDays(warn); var res = new List<SafetyDue>();
        foreach (var e in await _db.FireEquipments.AsNoTracking().Where(x => x.IsActive).ToListAsync())
        {
            var next = e.NextDue!.Value;
            if (!e.LastPassed) res.Add(new SafetyDue("PCCC", "danger", $"{e.Code} kiểm tra không đạt", $"{e.Kind.GetDisplayName()} · {e.Location} · cần sửa hoặc thay", e.LastInspected, "equipment"));
            else if (next.Date <= lim) res.Add(new SafetyDue("PCCC", next.Date < today.Date ? "danger" : "warning", next.Date < today.Date ? $"{e.Code} quá hạn kiểm tra {(today.Date - next.Date).Days} ngày" : $"{e.Code} đến hạn kiểm tra {next:dd/MM/yyyy}", $"{e.Kind.GetDisplayName()} · {e.Location}", next, "equipment"));
            if (e.ExpiryDate != null && e.ExpiryDate.Value.Date <= lim) res.Add(new SafetyDue("PCCC", e.ExpiryDate.Value.Date < today.Date ? "danger" : "warning", e.ExpiryDate.Value.Date < today.Date ? $"{e.Code} quá hạn nạp / thay" : $"{e.Code} sắp hết hạn nạp / thay {e.ExpiryDate:dd/MM/yyyy}", $"{e.Kind.GetDisplayName()} · {e.Location}", e.ExpiryDate, "equipment"));
        }
        foreach (var p in await _db.PpeIssues.AsNoTracking().Include(x => x.Employee).Where(x => x.ReturnedDate == null && x.ExpiryDate != null && x.ExpiryDate <= lim && x.Employee!.IsActive).OrderBy(x => x.ExpiryDate).ToListAsync())
            res.Add(new SafetyDue("Bảo hộ", p.ExpiryDate!.Value.Date < today.Date ? "danger" : "warning", p.ExpiryDate.Value.Date < today.Date ? $"{p.Item} của {p.Employee!.FullName} đã quá hạn thay" : $"{p.Item} của {p.Employee!.FullName} hết hạn {p.ExpiryDate:dd/MM/yyyy}", $"Cấp ngày {p.IssuedDate:dd/MM/yyyy}", p.ExpiryDate, "ppe"));
        // huấn luyện: chỉ tính lần mới nhất của mỗi nhân viên cho mỗi khóa
        var trainings = await _db.SafetyTrainings.AsNoTracking().Include(x => x.Employee).Where(x => x.Employee!.IsActive).ToListAsync();
        foreach (var t in trainings.GroupBy(x => new { x.EmployeeId, Course = x.Course.ToLower() }).Select(g => g.OrderByDescending(x => x.TrainedDate).ThenByDescending(x => x.Id).First()).Where(x => x.ExpiryDate != null && x.ExpiryDate.Value.Date <= lim).OrderBy(x => x.ExpiryDate))
            res.Add(new SafetyDue("Huấn luyện", t.ExpiryDate!.Value.Date < today.Date ? "danger" : "warning", t.ExpiryDate.Value.Date < today.Date ? $"{t.Employee!.FullName} quá hạn huấn luyện lại {t.Course}" : $"{t.Employee!.FullName} cần huấn luyện lại {t.Course} trước {t.ExpiryDate:dd/MM/yyyy}", t.CertificateNo ?? "", t.ExpiryDate, "training"));
        foreach (var i in await _db.SafetyIncidents.AsNoTracking().Where(x => x.Status == IncidentStatus.Open && (x.Severity >= IncidentSeverity.Serious || x.Date <= today.AddDays(-14))).OrderBy(x => x.Date).Take(30).ToListAsync())
            res.Add(new SafetyDue("Sự cố", i.Severity >= IncidentSeverity.Serious ? "danger" : "warning", $"Sự cố {i.Number} chưa đóng ({(today.Date - i.Date).Days} ngày)", $"{i.Kind.GetDisplayName()} · {i.Location}", i.Date, "incident"));
        return res.OrderBy(x => x.Level == "danger" ? 0 : 1).ThenBy(x => x.Date).ToList();
    }
}

/// <summary>Hồ sơ pháp lý, giấy phép của công ty và nhắc gia hạn</summary>
public class LicenseService
{
    private readonly ErpDbContext _db;
    public LicenseService(ErpDbContext db) => _db = db;

    public async Task<CompanyLicense> SaveAsync(CompanyLicense m)
    {
        if (string.IsNullOrWhiteSpace(m.Name)) throw new BusinessException("Nhập tên giấy phép.");
        if (m.IssuedDate != null && m.ExpiryDate != null && m.ExpiryDate < m.IssuedDate) throw new BusinessException("Ngày hết hạn phải sau ngày cấp.");
        if (m.OwnerId != null && !await _db.Users.AnyAsync(u => u.Id == m.OwnerId)) throw new BusinessException("Người phụ trách không hợp lệ.");
        CompanyLicense t;
        if (m.Id == 0) { t = new CompanyLicense(); _db.CompanyLicenses.Add(t); } else t = await _db.CompanyLicenses.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy giấy phép.");
        t.Name = m.Name.Trim(); t.Kind = m.Kind; t.Number = m.Number?.Trim(); t.Authority = m.Authority?.Trim(); t.IssuedDate = m.IssuedDate?.Date; t.ExpiryDate = m.ExpiryDate?.Date; t.OwnerId = m.OwnerId;
        t.AlertDays = m.AlertDays; t.Status = m.Status; t.Note = m.Note; t.FileLink = m.FileLink;
        await _db.SaveChangesAsync(); return t;
    }

    /// <summary>Gia hạn / cấp lại: cập nhật số, ngày cấp, ngày hết hạn mới và ghi lại lịch sử vào ghi chú</summary>
    public async Task<CompanyLicense> RenewAsync(int id, DateTime issued, DateTime? newExpiry, string? number)
    {
        var t = await _db.CompanyLicenses.FindAsync(id) ?? throw new BusinessException("Không tìm thấy giấy phép.");
        if (newExpiry != null && t.ExpiryDate != null && newExpiry <= t.ExpiryDate) throw new BusinessException("Ngày hết hạn mới phải sau ngày hết hạn hiện tại.");
        if (newExpiry != null && newExpiry < issued) throw new BusinessException("Ngày hết hạn phải sau ngày cấp.");
        var log = $"[{DateTime.Today:dd/MM/yyyy}] Gia hạn: số {t.Number} hết hạn {t.ExpiryDate:dd/MM/yyyy} → số {(string.IsNullOrWhiteSpace(number) ? t.Number : number.Trim())} hết hạn {(newExpiry == null ? "không thời hạn" : newExpiry.Value.ToString("dd/MM/yyyy"))}";
        t.Note = string.IsNullOrEmpty(t.Note) ? log : (t.Note + "\n" + log); if (t.Note.Length > 500) t.Note = t.Note[^500..];
        if (!string.IsNullOrWhiteSpace(number)) t.Number = number.Trim();
        t.IssuedDate = issued.Date; t.ExpiryDate = newExpiry?.Date; t.Status = LicenseStatus.Active; await _db.SaveChangesAsync(); return t;
    }

    public static string StateOf(CompanyLicense l, DateTime today)
    {
        if (l.Status == LicenseStatus.Ended) return "ended";
        var d = l.DaysLeft(today); if (d == null) return "ok";
        return d < 0 ? "expired" : d <= l.AlertDays ? "soon" : "ok";
    }

    public async Task<List<CompanyLicense>> DueAsync(DateTime today) =>
        (await _db.CompanyLicenses.AsNoTracking().Include(l => l.Owner).Where(l => l.Status != LicenseStatus.Ended && l.ExpiryDate != null).ToListAsync())
        .Where(l => StateOf(l, today) is "expired" or "soon").OrderBy(l => l.ExpiryDate).ToList();
}
