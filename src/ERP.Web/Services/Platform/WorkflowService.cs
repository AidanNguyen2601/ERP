using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>
/// Luồng phê duyệt nhiều cấp cấu hình được (không cần lập trình): quy tắc theo loại chứng từ, giá trị, chi nhánh → các cấp duyệt theo vai trò / người cụ thể.
/// </summary>
public class WorkflowService
{
    private readonly ErpDbContext _db;
    private readonly CurrentUser _user;
    private readonly NotificationService _notify;
    public WorkflowService(ErpDbContext db, CurrentUser user, NotificationService notify) { _db = db; _user = user; _notify = notify; }

    private Task NotifyApproversAsync(ApprovalRequest req) =>
        _notify.NotifyAsync(Current(req).Select(s => s.ApproverRole), Current(req).FirstOrDefault(s => s.ApproverUserId != null)?.ApproverUserId,
            $"Chờ bạn duyệt: {req.DocType.GetDisplayName()} {req.DocNumber}", $"{req.Summary} · {req.Amount:N0} đ", "/Approvals", "warning", "Phê duyệt", req.RequestedById);

    public Task<bool> HasRulesAsync(ApprovalDocType type) => _db.ApprovalRules.AnyAsync(r => r.DocType == type && r.IsActive);

    public async Task<List<ApprovalRule>> MatchAsync(ApprovalDocType type, decimal amount, int? branchId) =>
        (await _db.ApprovalRules.Where(r => r.DocType == type && r.IsActive && r.MinAmount <= amount && (r.BranchId == null || r.BranchId == branchId)).ToListAsync())
        .OrderBy(r => r.Level).ThenBy(r => r.Id).ToList();

    public Task<ApprovalRequest?> LatestAsync(ApprovalDocType type, int docId) =>
        _db.ApprovalRequests.Include(r => r.Steps).Where(r => r.DocType == type && r.DocId == docId).OrderByDescending(r => r.Id).FirstOrDefaultAsync();

    public async Task<bool> IsApprovedAsync(ApprovalDocType type, int docId) => (await LatestAsync(type, docId))?.Status == ApprovalStatus.Approved;
    public async Task<bool> IsPendingAsync(ApprovalDocType type, int docId) => (await LatestAsync(type, docId))?.Status == ApprovalStatus.Pending;

    /// <summary>Tạo yêu cầu duyệt; null nếu không có quy tắc nào áp dụng (không cần duyệt)</summary>
    public async Task<ApprovalRequest?> StartAsync(ApprovalDocType type, int docId, string number, decimal amount, string summary, int? branchId)
    {
        var rules = await MatchAsync(type, amount, branchId);
        if (rules.Count == 0) return null;
        foreach (var old in await _db.ApprovalRequests.Where(r => r.DocType == type && r.DocId == docId && r.Status == ApprovalStatus.Pending).ToListAsync())
            old.Status = ApprovalStatus.Cancelled;
        var req = new ApprovalRequest
        {
            DocType = type, DocId = docId, DocNumber = number, Amount = amount, Summary = summary.Length > 300 ? summary[..300] : summary, BranchId = branchId,
            RequestedById = _user.Id, CurrentLevel = rules.Min(r => r.Level)
        };
        foreach (var r in rules) req.Steps.Add(new ApprovalStep { Level = r.Level, Name = r.Name, ApproverRole = r.ApproverRole, ApproverUserId = r.ApproverUserId });
        _db.ApprovalRequests.Add(req);
        await _db.SaveChangesAsync();
        await _db.LogAsync("Gửi duyệt", type.ToString(), type.GetDisplayName(), docId, number, $"{{\"Giá trị\":[null,{amount}],\"Số cấp\":[null,{req.Steps.Select(s => s.Level).Distinct().Count()}]}}");
        await NotifyApproversAsync(req);
        return req;
    }

    public static bool CanAct(ApprovalStep s, ClaimsPrincipal u) =>
        s.Status == ApprovalStatus.Pending && (u.IsAdmin() || (s.ApproverUserId.HasValue ? s.ApproverUserId == u.GetUserId() : !string.IsNullOrEmpty(s.ApproverRole) && u.IsInRole(s.ApproverRole)));

    /// <summary>Người dùng có quyền xử lý bước này không: theo quy tắc, theo ủy quyền đang hiệu lực, hoặc vai trò leo thang khi bước đã quá hạn</summary>
    public async Task<bool> CanActAsync(ApprovalStep s, ClaimsPrincipal u)
    {
        if (CanAct(s, u)) return true;
        if (s.Status != ApprovalStatus.Pending) return false;
        var me = u.GetUserId(); var today = DateTime.Today;
        if (s.EscalatedAt != null)
        {
            var role = await _db.SystemSettings.Where(x => x.Key == EscalateRoleKey).Select(x => x.Value).FirstOrDefaultAsync();
            if (!string.IsNullOrEmpty(role) && u.IsInRole(role)) return true;
        }
        var from = await _db.ApprovalDelegations.Where(d => d.IsActive && d.ToUserId == me && d.FromDate <= today && d.ToDate >= today).Select(d => d.FromUserId).ToListAsync();
        if (from.Count == 0) return false;
        if (s.ApproverUserId.HasValue) return from.Contains(s.ApproverUserId.Value);
        if (string.IsNullOrEmpty(s.ApproverRole)) return false;
        return await _db.Users.AnyAsync(x => from.Contains(x.Id) && x.Role == s.ApproverRole);
    }

    public const string SlaHoursKey = "Approval.SlaHours", EscalateRoleKey = "Approval.EscalateRole";

    /// <summary>Quá hạn xử lý (theo giờ SLA cấu hình): nhắc người duyệt, rồi báo vai trò leo thang và cho phép vai trò đó duyệt. Trả về (số nhắc, số leo thang)</summary>
    public async Task<(int Reminded, int Escalated)> RunSlaAsync()
    {
        var sla = (int)await DecSettingAsync(SlaHoursKey); if (sla <= 0) return (0, 0);
        var role = await _db.SystemSettings.Where(x => x.Key == EscalateRoleKey).Select(x => x.Value).FirstOrDefaultAsync();
        var now = DateTime.Now; int rem = 0, esc = 0;
        var pending = await _db.ApprovalRequests.Include(r => r.Steps).Where(r => r.Status == ApprovalStatus.Pending).ToListAsync();
        foreach (var r in pending)
        {
            var since = r.Steps.Where(x => x.Level < r.CurrentLevel && x.ActedAt != null).Select(x => x.ActedAt).Max() ?? r.RequestedAt;
            if ((now - since).TotalHours < sla) continue;
            var cur = Current(r).ToList();
            if (cur.Count == 0) continue;
            if (cur.All(s => s.RemindedAt != null && (now - s.RemindedAt.Value).TotalHours < 24 && (s.EscalatedAt != null || string.IsNullOrEmpty(role)))) continue;
            await _notify.NotifyAsync(cur.Select(s => s.ApproverRole), cur.FirstOrDefault(s => s.ApproverUserId != null)?.ApproverUserId,
                $"Quá hạn duyệt: {r.DocType.GetDisplayName()} {r.DocNumber}", $"Chờ duyệt hơn {sla} giờ · {r.Amount:N0} đ", "/Approvals", "danger", "Phê duyệt");
            foreach (var s in cur) s.RemindedAt = now;
            rem++;
            if (!string.IsNullOrEmpty(role) && cur.Any(s => s.EscalatedAt == null))
            {
                foreach (var s in cur) s.EscalatedAt ??= now;
                await _notify.NotifyAsync(new[] { role }, null, $"Leo thang duyệt: {r.DocType.GetDisplayName()} {r.DocNumber}", $"Đã quá {sla} giờ chưa được duyệt — bạn có thể duyệt thay · {r.Amount:N0} đ", "/Approvals", "danger", "Phê duyệt");
                esc++;
            }
        }
        await _db.SaveChangesAsync();
        return (rem, esc);
    }

    private async Task<decimal> DecSettingAsync(string key) =>
        decimal.TryParse(await _db.SystemSettings.Where(x => x.Key == key).Select(x => x.Value).FirstOrDefaultAsync(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;

    public static IEnumerable<ApprovalStep> Current(ApprovalRequest r) => r.Steps.Where(s => s.Level == r.CurrentLevel && s.Status == ApprovalStatus.Pending);

    public static string Describe(ApprovalRequest r) =>
        r.Status != ApprovalStatus.Pending ? r.Status.GetDisplayName()
        : $"Chờ duyệt cấp {r.CurrentLevel}/{r.Steps.Max(s => s.Level)}: " + string.Join(", ", Current(r).Select(s => s.Name + (s.ApproverRole != null ? $" ({AppRoles.DisplayName(s.ApproverRole)})" : "")));

    /// <summary>Duyệt / từ chối bước hiện tại. Trả về trạng thái yêu cầu sau thao tác. Không có người dùng (tác vụ hệ thống) thì duyệt hết.</summary>
    public async Task<ApprovalStatus> ActAsync(ApprovalRequest req, bool approve, string? comment)
    {
        if (req.Status != ApprovalStatus.Pending) throw new BusinessException("Yêu cầu duyệt đã kết thúc.");
        var u = _user.Principal;
        if (u != null && req.RequestedById != null && req.RequestedById == _user.Id && await _db.SystemSettings.AnyAsync(s => s.Key == "Security.SeparationOfDuties" && s.Value == "true")) throw new BusinessException("Phân tách nhiệm vụ: người lập chứng từ không được tự duyệt chính chứng từ của mình.");
        var steps = Current(req).ToList();
        var mine = new List<ApprovalStep>(); if (u == null) mine = steps; else foreach (var st in steps) if (await CanActAsync(st, u)) mine.Add(st);
        if (mine.Count == 0) throw new BusinessException("Bạn không phải người duyệt của cấp hiện tại (" + string.Join(", ", steps.Select(s => s.Name)) + ").");
        foreach (var s in u == null ? req.Steps.Where(x => x.Status == ApprovalStatus.Pending).ToList() : mine.Take(1).ToList())
        {
            s.Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
            s.ActedById = _user.Id; s.ActedByName = _user.Name; s.ActedAt = DateTime.Now; s.Comment = comment;
        }
        if (!approve)
        {
            req.Status = ApprovalStatus.Rejected; req.CompletedAt = DateTime.Now;
            foreach (var s in req.Steps.Where(x => x.Status == ApprovalStatus.Pending)) s.Status = ApprovalStatus.Cancelled;
        }
        else if (!Current(req).Any())
        {
            var next = req.Steps.Where(x => x.Status == ApprovalStatus.Pending).Select(x => x.Level).DefaultIfEmpty(0).Min();
            if (next == 0) { req.Status = ApprovalStatus.Approved; req.CompletedAt = DateTime.Now; }
            else req.CurrentLevel = next;
        }
        await _db.SaveChangesAsync();
        await _db.LogAsync(approve ? "Duyệt" : "Từ chối", req.DocType.ToString(), req.DocType.GetDisplayName(), req.DocId, req.DocNumber,
            comment == null ? null : System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?[]> { ["Ý kiến"] = new object?[] { null, comment } }));
        if (req.Status == ApprovalStatus.Pending) await NotifyApproversAsync(req);
        else if (req.RequestedById != null)
            await _notify.NotifyAsync(Array.Empty<string?>(), req.RequestedById, $"{req.DocType.GetDisplayName()} {req.DocNumber} {(req.Status == ApprovalStatus.Approved ? "đã được duyệt" : "bị từ chối")}", comment, null, req.Status == ApprovalStatus.Approved ? "success" : "danger", "Phê duyệt");
        return req.Status;
    }

    /// <summary>Các yêu cầu đang chờ người dùng duyệt</summary>
    public async Task<List<ApprovalRequest>> InboxAsync(ClaimsPrincipal u)
    {
        var pending = await _db.ApprovalRequests.Include(r => r.Steps).Include(r => r.RequestedBy).Where(r => r.Status == ApprovalStatus.Pending).OrderBy(r => r.RequestedAt).ToListAsync();
        var res = new List<ApprovalRequest>(); foreach (var r in pending) { foreach (var s in Current(r)) if (await CanActAsync(s, u)) { res.Add(r); break; } } return res;
    }
}
