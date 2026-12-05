using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Một nhóm việc cần làm hôm nay của người dùng (Level: danger | warning | info)</summary>
public record TodayTask(string Key, string Title, int Count, string Level, string Url, string? Hint = null);

/// <summary>
/// Việc cần làm hôm nay theo vai trò: gom chứng từ chờ duyệt, đơn quá hạn, công nợ đến hạn, lô sắp hết hạn... thành một danh sách ngắn trên trang chủ.
/// Chỉ hiện những việc thuộc vai trò của người dùng và chỉ khi có việc.
/// </summary>
public class TodayService
{
    private readonly ErpDbContext _db; private readonly AlertService _alerts; private readonly WorkflowService _wf; private readonly CollectionService _collect;
    public TodayService(ErpDbContext db, AlertService alerts, WorkflowService wf, CollectionService collect) { _db = db; _alerts = alerts; _wf = wf; _collect = collect; }

    /// <summary>Vai trò xem từng loại việc</summary>
    public static readonly Dictionary<string, string> RolesOf = new()
    {
        ["approvals"] = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales + "," + AppRoles.Purchasing + "," + AppRoles.Warehouse + "," + AppRoles.Production + "," + AppRoles.Quality + "," + AppRoles.Maintenance,
        ["collect"] = AppRoles.FinanceView + "," + AppRoles.Sales,
        ["ar-due"] = AppRoles.FinanceView + "," + AppRoles.Sales,
        ["ap-due"] = AppRoles.FinanceView + "," + AppRoles.Purchasing,
        ["so-due"] = AppRoles.Admin + "," + AppRoles.Sales + "," + AppRoles.Warehouse + "," + AppRoles.Director,
        ["po-late"] = AppRoles.Admin + "," + AppRoles.Purchasing + "," + AppRoles.Warehouse + "," + AppRoles.Director,
        ["low-stock"] = AppRoles.Admin + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing,
        ["draft-inv"] = AppRoles.Accounting,
        ["credit"] = AppRoles.FinanceView + "," + AppRoles.Sales,
        ["crm-tasks"] = AppRoles.Admin + "," + AppRoles.Sales,
        ["quotes"] = AppRoles.Admin + "," + AppRoles.Sales,
        ["prod-late"] = AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Director,
        ["mes-delay"] = AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Director,
        ["complaints"] = AppRoles.Admin + "," + AppRoles.Quality + "," + AppRoles.Sales + "," + AppRoles.Director,
        ["ncr"] = AppRoles.Admin + "," + AppRoles.Quality,
        ["maintenance"] = AppRoles.Admin + "," + AppRoles.Maintenance + "," + AppRoles.Production,
        ["expense-approve"] = AppRoles.Approvers,
        ["expense-pay"] = AppRoles.Accounting,
        ["confirm"] = AppRoles.FinanceView + "," + AppRoles.Sales,
        ["safety"] = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Quality,
        ["licenses"] = AppRoles.FinanceView,
        ["dock"] = AppRoles.Admin + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing,
    };

    public static bool Sees(ClaimsPrincipal u, string key) => RolesOf.TryGetValue(key, out var r) && u.InAny(r);

    public static int Rank(string level) => level switch { "danger" => 0, "warning" => 1, _ => 2 };

    public static readonly Dictionary<string, string> MenuKeyOf = new()
    {
        ["approvals"] = "approvals", ["collect"] = "ar-collect", ["so-due"] = "so", ["po-late"] = "po", ["draft-inv"] = "inv-sales", ["prod-late"] = "mo", ["complaints"] = "pack-complaints", ["ncr"] = "qc-ncrs",
        ["ar-due"] = "ar", ["ap-due"] = "ap", ["low-stock"] = "stock-alerts", ["credit"] = "report-alerts", ["crm-tasks"] = "crm", ["quotes"] = "quotes", ["mes-delay"] = "mfg-alerts", ["maintenance"] = "mt-plans",
        ["expense-approve"] = "expenses", ["expense-pay"] = "expenses", ["confirm"] = "ar-confirm", ["safety"] = "safety", ["licenses"] = "licenses", ["dock"] = "dock"
    };

    /// <param name="denied">Chức năng bị chặn riêng cho người dùng (ghi đè phân quyền): các việc thuộc chức năng đó không hiện</param>
    public async Task<List<TodayTask>> BuildAsync(ClaimsPrincipal u, DateTime? now = null, ISet<string>? denied = null)
    {
        var today = (now ?? DateTime.Today).Date; var list = new List<TodayTask>();
        void Add(string key, string title, int n, string level, string url, string? hint = null) { if (n > 0 && Sees(u, key) && !(denied != null && MenuKeyOf.TryGetValue(key, out var mk) && denied.Contains(mk))) list.Add(new TodayTask(key, title, n, level, url, hint)); }

        if (Sees(u, "approvals")) { var inbox = await _wf.InboxAsync(u); Add("approvals", "Chứng từ chờ bạn duyệt", inbox.Count, inbox.Any(r => (today - r.RequestedAt.Date).Days > 3) ? "danger" : "warning", "/Approvals", inbox.Count == 0 ? null : $"cũ nhất {(today - inbox.Min(r => r.RequestedAt).Date).Days} ngày"); }
        if (Sees(u, "collect"))
        {
            var w = (await _collect.WorklistAsync(null, today)).ToList();
            Add("collect", "Khách lỡ hẹn hoặc hẹn thanh toán hôm nay", w.Count(x => x.State is "broken" or "today"), "danger", "/Collections", "thu nợ");
            Add("collect", "Khách nợ quá hạn chưa liên hệ", w.Count(x => x.State == "never"), "warning", "/Collections", "thu nợ");
        }
        if (Sees(u, "so-due")) Add("so-due", "Đơn bán đến hạn giao hàng", await _db.SalesOrders.CountAsync(s => (s.Status == SoStatus.Confirmed || s.Status == SoStatus.PartiallyDelivered) && s.DeliveryDate <= today), "warning", "/SalesOrders");
        if (Sees(u, "po-late")) Add("po-late", "Đơn mua quá hạn chưa nhận đủ", await _db.PurchaseOrders.CountAsync(p => (p.Status == PoStatus.Approved || p.Status == PoStatus.PartiallyReceived) && p.ExpectedDate < today), "warning", "/PurchaseOrders");
        if (Sees(u, "draft-inv")) Add("draft-inv", "Hóa đơn nháp chưa phát hành", await _db.Invoices.CountAsync(i => i.Status == InvoiceStatus.Draft), "info", "/Invoices");
        if (Sees(u, "prod-late")) Add("prod-late", "Lệnh sản xuất quá hạn hoàn thành", await _db.ProductionOrders.CountAsync(p => (p.Status == ProductionStatus.Released || p.Status == ProductionStatus.InProgress) && p.DueDate < today), "danger", "/Production");
        if (Sees(u, "complaints")) Add("complaints", "Khiếu nại chất lượng chưa đóng", await _db.QualityComplaints.CountAsync(c => c.Status == ComplaintStatus.New || c.Status == ComplaintStatus.Investigating), "warning", "/Complaints");
        if (Sees(u, "ncr")) Add("ncr", "Hàng không đạt (NCR) đang xử lý", await _db.QcNonconformances.CountAsync(n => n.Status == NcrStatus.Open), "warning", "/QcNcrs");

        if (Sees(u, "expense-approve")) Add("expense-approve", "Bản kê chi phí chờ duyệt", await _db.ExpenseClaims.CountAsync(c => c.Status == ClaimStatus.Submitted), "warning", "/Expenses?status=2");
        if (Sees(u, "expense-pay")) Add("expense-pay", "Bản kê chi phí đã duyệt chờ thanh toán", await _db.ExpenseClaims.CountAsync(c => c.Status == ClaimStatus.Approved), "warning", "/Expenses?status=3");
        if (Sees(u, "confirm"))
        {
            var old = today.AddDays(-7);
            Add("confirm", "Biên bản đối chiếu công nợ khách báo chênh lệch hoặc quá 7 ngày chưa phản hồi", await _db.DebtConfirmations.CountAsync(c => (c.Status == ConfirmStatus.Disputed && !c.Resolved) || (c.Status == ConfirmStatus.Sent && c.SentAt < old)), "warning", "/DebtConfirm");
        }

        // các việc đã có sẵn quy tắc cảnh báo: đếm theo từng quy tắc (chỉ quy tắc đang bật)
        var keys = new[] { "ar-due", "ap-due", "low-stock", "credit", "crm-tasks", "quotes", "mes-delay", "maintenance", "safety", "licenses", "dock" }.Where(k => Sees(u, k)).ToList();
        if (keys.Count > 0)
        {
            var alerts = await _alerts.ComputeAsync(now);
            var titles = new Dictionary<string, (string Title, string Url)>
            {
                ["ar-due"] = ("Hóa đơn bán đến hạn / quá hạn thu", "/Receivables"), ["ap-due"] = ("Hóa đơn mua đến hạn / quá hạn trả", "/Debts?kind=ap"), ["low-stock"] = ("Hàng dưới tồn tối thiểu hoặc lô sắp hết hạn", "/Stock/Alerts"),
                ["credit"] = ("Khách vượt hạn mức công nợ", "/Alerts"), ["crm-tasks"] = ("Công việc CRM quá hạn", "/Crm"), ["quotes"] = ("Báo giá sắp hết hiệu lực", "/Quotes"),
                ["mes-delay"] = ("Lệnh sản xuất trễ tiến độ", "/MfgWorkflow/Alerts"), ["maintenance"] = ("Bảo dưỡng đến hạn hoặc thiết bị hỏng", "/MaintenancePlans"),
                ["safety"] = ("An toàn lao động & PCCC đến hạn", "/Safety"), ["licenses"] = ("Giấy phép sắp hoặc đã hết hạn", "/Licenses"), ["dock"] = ("Xe nhận / giao hàng chưa đến theo lịch", "/Dock")
            };
            foreach (var k in keys)
            {
                var items = alerts.Where(a => a.RuleKey == k).ToList();
                Add(k, titles[k].Title, items.Count, items.Any(a => a.Level == "danger") ? "danger" : "warning", titles[k].Url, items.Count == 0 ? null : items[0].Detail);
            }
        }
        return list.OrderBy(t => Rank(t.Level)).ThenByDescending(t => t.Count).ToList();
    }
}
