using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record WidgetDef(string Key, string Title, string Category, string Kind, int DefaultW, string[] Opts, Func<ClaimsPrincipal, bool> Allow, string? Url);

public class DashWidget
{
    public string Id { get; set; } = "";
    public string Key { get; set; } = "";
    public int W { get; set; } = 4;
    public int H { get; set; } = 1;
    public string? Title { get; set; }
    public int Days { get; set; } = 30;
    public int Top { get; set; } = 5;
    public string Chart { get; set; } = "auto";
    /// <summary>Ngưỡng màu cho KPI / đồng hồ: Dir = high (càng cao càng tốt) hoặc low (càng thấp càng tốt); dưới Bad là đỏ, dưới Warn là vàng.</summary>
    public decimal? Warn { get; set; }
    public decimal? Bad { get; set; }
    public string Dir { get; set; } = "high";
    /// <summary>Lọc widget MES theo xưởng / chuyền (0 = tất cả xưởng được phép)</summary>
    public int Workshop { get; set; }
}

public class DashLayout
{
    public int V { get; set; } = 1;
    public int Refresh { get; set; } = 60;
    public List<DashWidget> Widgets { get; set; } = new();
}

/// <summary>Dashboard tùy chỉnh theo dạng widget: danh mục widget theo vai trò, bố cục lưu theo từng người dùng, mẫu bố cục và dữ liệu từng widget</summary>
public class DashboardService
{
    public const string PrefKey = "dashboard.layout.v1";
    public const int MaxWidgets = 40;
    public static readonly int[] Widths = { 3, 4, 6, 8, 12 };
    public static readonly int[] DaysOptions = { 1, 7, 14, 30, 90, 180, 365 };
    public static readonly int[] RefreshOptions = { 0, 30, 60, 300 };
    public static readonly string[] Charts = { "auto", "bar", "line", "table" };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly WorkshopScope _scope;
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly AccountingService _acc; private readonly AlertService _alerts; private readonly AnalyticsService _an;
    private readonly AndonService _andon; private readonly IpqcService _ipqc; private readonly MesMaintenanceService _mm;
    public DashboardService(ErpDbContext db, CurrentUser user, AccountingService acc, AlertService alerts, AnalyticsService an, AndonService andon, IpqcService ipqc, MesMaintenanceService mm, WorkshopScope scope)
    { _db = db; _user = user; _acc = acc; _alerts = alerts; _an = an; _andon = andon; _ipqc = ipqc; _mm = mm; _scope = scope; }

    // ------------------------------------------------------------------ danh mục widget
    private static bool Fin(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView);
    private static bool Any(ClaimsPrincipal u) => true;
    private static Func<ClaimsPrincipal, bool> Roles(params string[] r) => u => u.InAny(string.Join(",", r));
    private static readonly string MesView = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance;
    private static bool Mes(ClaimsPrincipal u) => u.InAny(MesView);

    public static readonly WidgetDef[] Catalog =
    {
        // Tài chính
        new("fin.revenue", "Doanh thu tháng này", "Tài chính", "kpi", 3, new[] { "target" }, Fin, "/Executive"),
        new("fin.gross", "Lãi gộp tháng này", "Tài chính", "kpi", 3, new[] { "target" }, Fin, "/Executive"),
        new("fin.cash", "Tiền mặt & tiền gửi", "Tài chính", "kpi", 3, new[] { "target" }, Fin, "/Cash/Flow"),
        new("fin.receivable", "Phải thu khách hàng", "Tài chính", "kpi", 3, new[] { "target" }, Fin, "/Debts"),
        new("fin.payable", "Phải trả nhà cung cấp", "Tài chính", "kpi", 3, new[] { "target" }, Fin, "/Debts"),
        new("fin.revenue-trend", "Doanh thu & chi phí theo tháng", "Tài chính", "multi", 8, new[] { "days", "chart" }, Fin, "/Executive"),
        new("fin.aging", "Tuổi nợ phải thu", "Tài chính", "bars", 4, new[] { "chart" }, Fin, "/Debts"),
        new("fin.top-customers", "Khách hàng doanh thu cao nhất", "Tài chính", "table", 6, new[] { "days", "top", "chart" }, Fin, "/Partners"),
        new("fin.overdue-invoices", "Hóa đơn bán quá hạn", "Tài chính", "table", 6, new[] { "top" }, Fin, "/Invoices"),
        // Kho, bán, mua
        new("inv.value", "Giá trị tồn kho", "Kho & thương mại", "kpi", 3, new[] { "target" }, Roles(AppRoles.FinanceView, AppRoles.Warehouse, AppRoles.Purchasing, AppRoles.Production), "/Stock"),
        new("inv.lowstock", "Hàng dưới tồn tối thiểu", "Kho & thương mại", "list", 4, new[] { "top" }, Roles(AppRoles.FinanceView, AppRoles.Warehouse, AppRoles.Purchasing, AppRoles.Production), "/Stock/Alerts"),
        new("sales.to-deliver", "Đơn bán chờ giao", "Kho & thương mại", "kpi", 3, new[] { "target" }, Roles(AppRoles.FinanceView, AppRoles.Sales, AppRoles.Warehouse), "/SalesOrders"),
        new("sales.pipeline", "Cơ hội bán hàng đang mở", "Kho & thương mại", "kpi", 3, new[] { "target" }, Roles(AppRoles.FinanceView, AppRoles.Sales), "/Crm"),
        new("po.pending", "Đơn mua chờ duyệt", "Kho & thương mại", "kpi", 3, new[] { "target" }, Roles(AppRoles.FinanceView, AppRoles.Purchasing), "/PurchaseOrders"),
        new("approvals.pending", "Chứng từ chờ phê duyệt", "Kho & thương mại", "kpi", 3, new[] { "target" }, Roles(AppRoles.FinanceView), "/Approvals"),
        // Sản xuất
        new("prod.open", "Lệnh sản xuất đang mở", "Sản xuất", "kpi", 3, new[] { "target" }, Mes, "/Production"),
        new("prod.progress", "Lệnh trễ hoặc chậm tiến độ", "Sản xuất", "list", 4, new[] { "top" }, Mes, "/Dispatch/Progress"),
        new("prod.output-day", "Sản lượng đạt theo ngày", "Sản xuất", "multi", 6, new[] { "days", "chart" }, Mes, "/Production/Outputs"),
        new("prod.scrap", "Tỷ lệ phế phẩm", "Sản xuất", "kpi", 3, new[] { "days", "target" }, Mes, "/Material/Waste"),
        // MES
        new("mes.lines", "Trạng thái chuyền", "MES", "tiles", 12, new[] { "workshop" }, Mes, "/Mes/Status"),
        new("mes.oee", "OEE", "MES", "gauge", 4, new[] { "days", "target", "workshop" }, Mes, "/Analytics/Oee"),
        new("mes.oee-trend", "Xu hướng OEE theo ngày", "MES", "multi", 8, new[] { "days", "chart", "workshop" }, Mes, "/Analytics/Oee"),
        new("mes.pareto", "Pareto nguyên nhân dừng máy", "MES", "bars", 6, new[] { "days", "top", "chart" }, Mes, "/Analytics/Pareto"),
        new("mes.fpy", "Tỷ lệ đạt lần đầu theo công đoạn", "MES", "bars", 6, new[] { "days", "top", "chart" }, Mes, "/Analytics/Quality"),
        new("mes.andon", "Cuộc gọi hỗ trợ Andon", "MES", "list", 4, new[] { "top", "workshop" }, Mes, "/Andon"),
        new("mes.ccp", "Sai lệch CCP chưa xử lý", "MES", "kpi", 3, new[] { "target" }, Mes, "/QcMes/Ccp"),
        new("mes.ipqc", "Kiểm tra IPQC quá hạn", "MES", "kpi", 3, new[] { "target" }, Mes, "/QcMes/Ipqc"),
        new("mes.material", "Yêu cầu NVL đang xử lý", "MES", "kpi", 3, new[] { "target" }, Mes, "/Material"),
        new("mes.maint-hours", "Bảo dưỡng theo giờ chạy sắp đến hạn", "MES", "list", 4, new[] { "top" }, Mes, "/MesMaint/HourPlans"),
        new("mes.devices", "Thiết bị kết nối", "MES", "kpi", 3, new[] { "target" }, Mes, "/Collect/Devices"),
        // Nhân sự, bảo trì, cảnh báo
        new("hr.headcount", "Nhân sự đang làm việc", "Nhân sự & bảo trì", "kpi", 3, new[] { "target" }, Roles(AppRoles.FinanceView), "/Hr"),
        new("hr.certs", "Chứng chỉ kỹ năng sắp hết hạn", "Nhân sự & bảo trì", "list", 4, new[] { "top" }, Mes, "/Labor/Skills"),
        new("mt.down", "Thiết bị đang dừng", "Nhân sự & bảo trì", "kpi", 3, new[] { "target" }, Mes, "/Equipment"),
        new("mt.overdue", "Kế hoạch bảo dưỡng quá hạn", "Nhân sự & bảo trì", "kpi", 3, new[] { "target" }, Mes, "/MaintenancePlans"),
        new("alerts.list", "Cảnh báo tự động", "Cảnh báo", "list", 4, new[] { "top" }, Any, "/Alerts"),
        new("alerts.count", "Số cảnh báo cần xử lý", "Cảnh báo", "kpi", 3, new[] { "target" }, Any, "/Alerts"),
    };

    public static WidgetDef? Find(string key) => Catalog.FirstOrDefault(d => d.Key == key);
    public static IEnumerable<WidgetDef> Allowed(ClaimsPrincipal u) => Catalog.Where(d => d.Allow(u));

    // ------------------------------------------------------------------ mẫu bố cục
    public static readonly (string Key, string Name, (string Key, int W, int H, int Days, int Top, string Chart)[] Items)[] Presets =
    {
        ("executive", "Điều hành", new[] { ("fin.revenue", 3, 1, 30, 5, "auto"), ("fin.gross", 3, 1, 30, 5, "auto"), ("fin.cash", 3, 1, 30, 5, "auto"), ("fin.receivable", 3, 1, 30, 5, "auto"), ("fin.revenue-trend", 8, 2, 180, 5, "bar"), ("alerts.list", 4, 2, 30, 6, "auto"), ("fin.aging", 4, 1, 30, 5, "bar"), ("fin.top-customers", 4, 1, 365, 5, "table"), ("inv.lowstock", 4, 1, 30, 5, "auto") }),
        ("production", "Sản xuất & MES", new[] { ("mes.lines", 12, 1, 30, 5, "auto"), ("mes.oee", 4, 1, 7, 5, "auto"), ("mes.oee-trend", 8, 1, 14, 5, "line"), ("prod.progress", 4, 1, 30, 6, "auto"), ("mes.pareto", 4, 1, 30, 6, "bar"), ("mes.andon", 4, 1, 30, 6, "auto"), ("mes.ccp", 3, 1, 30, 5, "auto"), ("mes.ipqc", 3, 1, 30, 5, "auto"), ("mes.material", 3, 1, 30, 5, "auto"), ("prod.scrap", 3, 1, 30, 5, "auto") }),
        ("quality", "Chất lượng", new[] { ("mes.fpy", 6, 1, 30, 8, "bar"), ("mes.pareto", 6, 1, 30, 8, "bar"), ("mes.ccp", 3, 1, 30, 5, "auto"), ("mes.ipqc", 3, 1, 30, 5, "auto"), ("prod.scrap", 3, 1, 30, 5, "auto"), ("mes.oee", 3, 1, 30, 5, "auto"), ("alerts.list", 6, 1, 30, 6, "auto"), ("hr.certs", 6, 1, 30, 6, "auto") }),
        ("warehouse", "Kho & mua hàng", new[] { ("inv.value", 3, 1, 30, 5, "auto"), ("po.pending", 3, 1, 30, 5, "auto"), ("sales.to-deliver", 3, 1, 30, 5, "auto"), ("mes.material", 3, 1, 30, 5, "auto"), ("inv.lowstock", 6, 2, 30, 10, "auto"), ("alerts.list", 6, 2, 30, 8, "auto") }),
    };

    private static DashLayout BuildPreset(string key, ClaimsPrincipal u)
    {
        var p = Presets.FirstOrDefault(x => x.Key == key);
        var l = new DashLayout();
        foreach (var (k, w, h, days, top, chart) in p.Items ?? Array.Empty<(string, int, int, int, int, string)>())
        {
            var d = Find(k); if (d == null || !d.Allow(u)) continue;
            l.Widgets.Add(new DashWidget { Id = "w" + (l.Widgets.Count + 1), Key = k, W = w, H = h, Days = days, Top = top, Chart = chart });
        }
        return l;
    }

    /// <summary>Bố cục mặc định theo vai trò: tài chính → Điều hành, sản xuất / chất lượng / bảo trì → Sản xuất & MES, kho / mua → Kho & mua hàng, còn lại → các cảnh báo</summary>
    public static DashLayout DefaultFor(ClaimsPrincipal u)
    {
        var key = Fin(u) ? "executive" : u.InAny(AppRoles.Production + "," + AppRoles.Quality + "," + AppRoles.Maintenance) ? "production" : u.InAny(AppRoles.Warehouse + "," + AppRoles.Purchasing) ? "warehouse" : "";
        var l = key == "" ? new DashLayout() : BuildPreset(key, u);
        if (l.Widgets.Count == 0)
            foreach (var k in new[] { "alerts.list", "alerts.count", "inv.lowstock" }) { var d = Find(k)!; if (d.Allow(u)) l.Widgets.Add(new DashWidget { Id = "w" + (l.Widgets.Count + 1), Key = k, W = d.DefaultW, Top = 6 }); }
        return l;
    }

    public static DashLayout ApplyPreset(string key, ClaimsPrincipal u)
    {
        if (!Presets.Any(p => p.Key == key)) throw new BusinessException("Không có mẫu bố cục này.");
        return BuildPreset(key, u);
    }

    // ------------------------------------------------------------------ lưu và đọc bố cục
    /// <summary>Chuẩn hóa bố cục do người dùng gửi lên: bỏ widget không có hoặc không đủ quyền, ép các giá trị về tập hợp cho phép</summary>
    private static decimal? Limit(decimal? v) => v is { } x && Math.Abs(x) <= 1_000_000_000_000_000m ? x : null;

    public static DashLayout Normalize(DashLayout? input, ClaimsPrincipal u)
    {
        var res = new DashLayout { Refresh = input != null && RefreshOptions.Contains(input.Refresh) ? input.Refresh : 60 };
        var ids = new HashSet<string>();
        foreach (var w in (input?.Widgets ?? new()).Take(MaxWidgets * 2))
        {
            var def = Find(w.Key ?? ""); if (def == null || !def.Allow(u)) continue;
            if (res.Widgets.Count >= MaxWidgets) break;
            var id = new string((w.Id ?? "").Where(char.IsLetterOrDigit).Take(20).ToArray());
            if (id.Length == 0 || !ids.Add(id)) { var n = res.Widgets.Count + 1; id = "w" + n; while (!ids.Add(id)) id += "x"; }
            var title = string.IsNullOrWhiteSpace(w.Title) ? null : w.Title.Trim();
            res.Widgets.Add(new DashWidget
            {
                Id = id, Key = def.Key, W = Widths.Contains(w.W) ? w.W : def.DefaultW, H = Math.Clamp(w.H, 1, 3), Title = title != null && title.Length > 60 ? title[..60] : title,
                Days = DaysOptions.Contains(w.Days) ? w.Days : 30, Top = Math.Clamp(w.Top, 3, 20), Chart = Charts.Contains(w.Chart ?? "") ? w.Chart! : "auto",
                Warn = Limit(w.Warn), Bad = Limit(w.Bad), Dir = w.Dir == "low" ? "low" : "high", Workshop = Math.Max(0, w.Workshop)
            });
        }
        return res;
    }

    public async Task<DashLayout> LoadAsync(ClaimsPrincipal u)
    {
        if (_user.Id != null)
        {
            var p = await _db.UserPreferences.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == _user.Id && x.Key == PrefKey);
            if (p != null)
            {
                try { var l = JsonSerializer.Deserialize<DashLayout>(p.Value, Json); if (l != null) return Normalize(l, u); } catch { }
            }
        }
        var role = u.FindFirst(ClaimTypes.Role)?.Value;
        if (!string.IsNullOrEmpty(role))
        {
            var rl = await _db.DashboardRoleLayouts.AsNoTracking().FirstOrDefaultAsync(x => x.Role == role);
            if (rl != null)
            {
                try { var l = JsonSerializer.Deserialize<DashLayout>(rl.LayoutJson, Json); if (l != null) return Normalize(l, u); } catch { }
            }
        }
        return DefaultFor(u);
    }

    // ------------------------------------------------------------------ bố cục mặc định theo vai trò
    public static readonly string[] RoleList = { AppRoles.Admin, AppRoles.Director, AppRoles.Accountant, AppRoles.Sales, AppRoles.Purchasing, AppRoles.Warehouse, AppRoles.Production, AppRoles.Quality, AppRoles.Maintenance };

    public async Task<HashSet<string>> RolesWithDefaultAsync() => (await _db.DashboardRoleLayouts.AsNoTracking().Select(x => x.Role).ToListAsync()).ToHashSet();

    /// <summary>Đặt bố cục làm mặc định cho một vai trò; applyNow = true thì xóa bố cục cá nhân của mọi người dùng vai trò đó để họ dùng ngay bố cục này. Trả về số người bị ghi đè.</summary>
    public async Task<int> SetRoleDefaultAsync(string role, DashLayout layout, bool applyNow, ClaimsPrincipal by)
    {
        if (!RoleList.Contains(role)) throw new BusinessException("Vai trò không hợp lệ.");
        var norm = Normalize(layout, by);
        if (norm.Widgets.Count == 0) throw new BusinessException("Bố cục đang trống – hãy thêm widget trước khi đặt làm mặc định.");
        var row = await _db.DashboardRoleLayouts.FirstOrDefaultAsync(x => x.Role == role);
        if (row == null) _db.DashboardRoleLayouts.Add(row = new DashboardRoleLayout { Role = role });
        row.LayoutJson = JsonSerializer.Serialize(norm, Json); row.UpdatedAt = DateTime.Now; row.UpdatedById = _user.Id;
        await _db.SaveChangesAsync();
        return applyNow ? await ResetRoleUsersAsync(role) : 0;
    }

    public async Task ClearRoleDefaultAsync(string role) => await _db.DashboardRoleLayouts.Where(x => x.Role == role).ExecuteDeleteAsync();

    private async Task<int> ResetRoleUsersAsync(string role) =>
        await _db.UserPreferences.Where(p => p.Key == PrefKey && _db.Users.Any(u => u.Id == p.UserId && u.Role == role)).ExecuteDeleteAsync();

    public async Task SaveAsync(DashLayout layout, ClaimsPrincipal u)
    {
        if (_user.Id == null) throw new BusinessException("Cần đăng nhập để lưu bố cục.");
        var norm = Normalize(layout, u);
        var p = await _db.UserPreferences.FirstOrDefaultAsync(x => x.UserId == _user.Id && x.Key == PrefKey);
        if (p == null) _db.UserPreferences.Add(p = new UserPreference { UserId = _user.Id.Value, Key = PrefKey });
        p.Value = JsonSerializer.Serialize(norm, Json); p.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync();
    }

    public async Task ResetAsync()
    {
        if (_user.Id == null) return;
        await _db.UserPreferences.Where(x => x.UserId == _user.Id && x.Key == PrefKey).ExecuteDeleteAsync();
    }

    // ------------------------------------------------------------------ dữ liệu widget
    private static object Kpi(string value, string? sub = null, string tone = "", string? url = null, decimal? delta = null, decimal? raw = null) => new { kind = "kpi", value, sub, tone, url, delta, raw = raw ?? (MergeFieldEngine.TryNumber(value, out var n) ? n : (decimal?)null) };
    private static object Bars(IEnumerable<(string Label, decimal Value, string Text)> items, string? url = null, string tone = "") => new { kind = "bars", items = items.Select(i => new { label = i.Label, value = i.Value, text = i.Text }), url, tone };
    private static object Multi(IEnumerable<string> labels, IEnumerable<(string Name, IEnumerable<decimal> Values, IEnumerable<string> Text)> series, string? url = null) =>
        new { kind = "multi", labels, series = series.Select(s => new { name = s.Name, values = s.Values, text = s.Text }), url };
    private static object Table(string[] cols, IEnumerable<string[]> rows, string? url = null) => new { kind = "table", cols, rows, url };
    private static object ListOf<TSub>(IEnumerable<(string Text, TSub Sub, string Tone, string? Url)> items, string? url = null) where TSub : class? => new { kind = "list", items = items.Select(i => new { text = i.Text, sub = i.Sub, tone = i.Tone, url = i.Url }), url };

    private static int Months(int days) => days >= 365 ? 12 : days >= 180 ? 6 : days >= 90 ? 3 : 6;

    /// <summary>Dữ liệu một widget; áp ngưỡng màu của người dùng cho KPI / đồng hồ. expand = true khi xem chi tiết (nhiều dòng hơn).</summary>
    public async Task<object> DataAsync(string key, DashWidget cfg, Func<string, string> T, bool expand = false)
    {
        var obj = await BuildAsync(key, cfg, T, expand);
        if (cfg.Warn == null && cfg.Bad == null) return obj;
        var node = JsonSerializer.SerializeToNode(obj, Json) as JsonObject;
        if (node == null) return obj;
        decimal? raw = null;
        try { if (node["raw"] is JsonNode rn) raw = rn.GetValue<decimal>(); } catch { }
        if (raw == null) return obj;
        node["tone"] = Tone(raw.Value, cfg);
        return node;
    }

    /// <summary>Màu theo ngưỡng: high = càng cao càng tốt (dưới Bad đỏ, dưới Warn vàng); low = càng thấp càng tốt (trên Bad đỏ, trên Warn vàng).</summary>
    public static string Tone(decimal value, DashWidget cfg)
    {
        if (cfg.Dir == "low") return cfg.Bad is { } b && value > b ? "bad" : cfg.Warn is { } w && value > w ? "warn" : "good";
        return cfg.Bad is { } b2 && value < b2 ? "bad" : cfg.Warn is { } w2 && value < w2 ? "warn" : "good";
    }

    /// <summary>Các chuyền / máy được xem: giao của quyền theo xưởng của người dùng và xưởng đang lọc trên widget (null = không giới hạn).</summary>
    private async Task<HashSet<int>?> CentersAsync(int workshop)
    {
        var allowed = await _scope.AllowedCentersAsync();
        if (workshop <= 0) return allowed;
        var level1 = await _db.WorkCenters.AsNoTracking().Where(w => w.ParentId == workshop).Select(w => w.Id).ToListAsync();
        var level2 = await _db.WorkCenters.AsNoTracking().Where(w => w.ParentId != null && level1.Contains(w.ParentId.Value)).Select(w => w.Id).ToListAsync();
        var ids = new HashSet<int>(level1.Concat(level2)) { workshop };
        return allowed == null ? ids : ids.Where(allowed.Contains).ToHashSet();
    }

    private async Task<object> BuildAsync(string key, DashWidget cfg, Func<string, string> T, bool expand)
    {
        var u = _user.Principal ?? throw new BusinessException("Cần đăng nhập.");
        var def = Find(key) ?? throw new BusinessException("Widget không tồn tại.");
        if (!def.Allow(u)) throw new BusinessException("Bạn không có quyền xem widget này.");
        var today = DateTime.Today; var m0 = new DateTime(today.Year, today.Month, 1); var days = DaysOptions.Contains(cfg.Days) ? cfg.Days : 30; var top = Math.Clamp(cfg.Top, 3, expand ? 100 : 20);
        var from = today.AddDays(-(days - 1));
        switch (key)
        {
            case "fin.revenue":
                {
                    var rev = -await _acc.MovementAsync("511", m0, today); var prev = -await _acc.MovementAsync("511", m0.AddMonths(-1), m0.AddDays(-1));
                    var delta = prev == 0 ? (decimal?)null : Math.Round((rev - prev) / prev * 100, 1);
                    return Kpi(rev.ToShortMoney(), prev == 0 ? T("Tháng trước chưa có doanh thu") : $"{T("Tháng trước")} {prev.ToShortMoney()}", delta >= 0 ? "good" : "bad", def.Url, delta, rev);
                }
            case "fin.gross":
                {
                    var rev = -await _acc.MovementAsync("511", m0, today); var gp = rev - await _acc.MovementAsync("632", m0, today);
                    return Kpi(gp.ToShortMoney(), rev == 0 ? null : $"{T("Biên lãi gộp")} {Math.Round(gp / rev * 100, 1)}%", gp >= 0 ? "good" : "bad", def.Url, null, gp);
                }
            case "fin.cash": { var cash = await _acc.BalanceAsync("111") + await _acc.BalanceAsync("112"); return Kpi(cash.ToShortMoney(), T("Quỹ tiền mặt và tài khoản ngân hàng"), "", def.Url, null, cash); }
            case "fin.receivable":
                {
                    var open = await _db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.DueDate < today).Select(i => i.Total - i.PaidAmount).ToListAsync();
                    var ar = await _acc.BalanceAsync("131"); return Kpi(ar.ToShortMoney(), $"{T("Quá hạn")} {open.Sum().ToShortMoney()}", open.Sum() > 0 ? "bad" : "", def.Url, null, ar);
                }
            case "fin.payable": { var ap = -await _acc.BalanceAsync("331"); return Kpi(ap.ToShortMoney(), null, "", def.Url, null, ap); }
            case "fin.revenue-trend":
                {
                    var n = Months(days); var labels = new List<string>(); var rv = new List<decimal>(); var cs = new List<decimal>();
                    for (var i = n - 1; i >= 0; i--)
                    {
                        var f = m0.AddMonths(-i); var t = f.AddMonths(1).AddDays(-1);
                        labels.Add(f.ToString("MM/yy")); rv.Add(-await _acc.MovementAsync("511", f, t));
                        cs.Add(await _acc.MovementAsync("632", f, t) + await _acc.MovementAsync("641", f, t) + await _acc.MovementAsync("642", f, t));
                    }
                    return Multi(labels, new[] { (T("Doanh thu"), (IEnumerable<decimal>)rv, rv.Select(x => x.ToShortMoney())), (T("Chi phí"), (IEnumerable<decimal>)cs, cs.Select(x => x.ToShortMoney())) }, def.Url);
                }
            case "fin.aging":
                {
                    var invs = await _db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total).Select(i => new { Out = i.Total - i.PaidAmount, i.DueDate }).ToListAsync();
                    decimal S(Func<int, bool> f) => invs.Where(i => f((today - i.DueDate).Days)).Sum(i => i.Out);
                    var rows = new[] { (T("Trong hạn"), S(d => d <= 0)), ("1–30 " + T("ngày"), S(d => d is >= 1 and <= 30)), ("31–60 " + T("ngày"), S(d => d is > 30 and <= 60)), ("> 60 " + T("ngày"), S(d => d > 60)) };
                    return Bars(rows.Select(r => (r.Item1, r.Item2, r.Item2.ToShortMoney())), def.Url, "warn");
                }
            case "fin.top-customers":
                {
                    var inv = await _db.Invoices.Include(i => i.Partner).Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.Date >= from).ToListAsync();
                    var g = inv.GroupBy(i => i.Partner?.Name ?? "?").Select(x => (Name: x.Key, Value: x.Sum(i => i.Subtotal), Count: x.Count())).OrderByDescending(x => x.Value).Take(top).ToList();
                    return new { kind = "table", cols = new[] { T("Khách hàng"), T("Số hóa đơn"), T("Doanh thu") }, rows = g.Select(x => new[] { x.Name, x.Count.ToString(), x.Value.ToShortMoney() }), bars = g.Select(x => new { label = x.Name, value = x.Value, text = x.Value.ToShortMoney() }), url = def.Url };
                }
            case "fin.overdue-invoices":
                {
                    var inv = await _db.Invoices.Include(i => i.Partner).Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.DueDate < today).OrderBy(i => i.DueDate).Take(top).ToListAsync();
                    return new { kind = "table", cols = new[] { T("Hóa đơn"), T("Khách hàng"), T("Còn nợ"), T("Quá hạn") }, rows = inv.Select(i => new[] { i.InvoiceNo ?? i.Number, i.Partner?.Name ?? "", (i.Total - i.PaidAmount).ToShortMoney(), $"{(today - i.DueDate).Days} {T("ngày")}" }), links = inv.Select(i => "/Invoices/Details/" + i.Id), url = def.Url };
                }
            case "inv.value":
                {
                    var v = await _db.StockLevels.Where(s => s.Item!.Type != ItemType.Service).SumAsync(s => (decimal?)(s.Quantity * s.Item!.AvgCost)) ?? 0;
                    return Kpi(v.ToShortMoney(), null, "", def.Url, null, v);
                }
            case "inv.lowstock":
                {
                    var low = await _db.Items.Where(i => i.IsActive && i.MinStock > 0 && i.Type != ItemType.Service).Select(i => new { i.Code, i.Name, i.MinStock, i.Unit, On = _db.StockLevels.Where(s => s.ItemId == i.Id).Sum(s => (decimal?)s.Quantity) ?? 0 }).ToListAsync();
                    var l = low.Where(x => x.On < x.MinStock).OrderBy(x => x.On / x.MinStock).Take(top).ToList();
                    return ListOf(l.Select(x => ($"{x.Code} {x.Name}", $"{T("Tồn")} {x.On:0.##} / {T("tối thiểu")} {x.MinStock:0.##} {x.Unit}", "bad", (string?)null)), def.Url);
                }
            case "sales.to-deliver": return Kpi((await _db.SalesOrders.CountAsync(s => s.Status == SoStatus.Confirmed || s.Status == SoStatus.PartiallyDelivered)).ToString(), null, "", def.Url);
            case "sales.pipeline":
                {
                    var o = await _db.Opportunities.Where(x => x.Stage != OppStage.Won && x.Stage != OppStage.Lost).Select(x => new { x.Amount, x.Probability }).ToListAsync();
                    return Kpi(o.Sum(x => x.Amount).ToShortMoney(), $"{o.Count} {T("cơ hội")} · {T("quy đổi")} {o.Sum(x => x.Amount * x.Probability / 100m).ToShortMoney()}", "", def.Url, null, o.Sum(x => x.Amount));
                }
            case "po.pending": return Kpi((await _db.PurchaseOrders.CountAsync(p => p.Status == PoStatus.PendingApproval)).ToString(), null, "", def.Url);
            case "approvals.pending": { var n = await _db.ApprovalRequests.CountAsync(a => a.Status == ApprovalStatus.Pending); return Kpi(n.ToString(), null, n > 0 ? "warn" : "", def.Url); }
            case "prod.open":
                {
                    var open = new[] { ProductionStatus.Draft, ProductionStatus.Released, ProductionStatus.InProgress };
                    var po = await _db.ProductionOrders.Where(p => open.Contains(p.Status)).Select(p => new { p.Quantity, p.CompletedQty }).ToListAsync();
                    return Kpi(po.Count.ToString(), $"{T("Kế hoạch")} {po.Sum(p => p.Quantity):0.##} · {T("đã hoàn thành")} {po.Sum(p => p.CompletedQty):0.##}", "", def.Url);
                }
            case "prod.progress":
                {
                    var p = (await ProgressCore.ComputeAsync(_db, DispatchService.DefaultTolerancePct, DateTime.Now)).Where(x => x.Health != "ok").OrderByDescending(x => x.Health == "late").Take(top).ToList();
                    return ListOf(p.Select(x => ($"{x.Order.Number} · {x.Order.Item?.Name}", x.Reason is { } r ? T(r) : null, x.Health == "late" ? "bad" : "warn", (string?)$"/Production/Details/{x.Order.Id}")), def.Url);
                }
            case "prod.output-day":
                {
                    var rows = await _db.ProductionOutputs.Where(o => o.Date >= from).GroupBy(o => o.Date).Select(g => new { Day = g.Key, Good = g.Sum(o => o.GoodQty), Scrap = g.Sum(o => o.ScrapQty) }).ToListAsync();
                    var span = Math.Min(days, 31); var labels = new List<string>(); var good = new List<decimal>(); var scrap = new List<decimal>();
                    for (var i = span - 1; i >= 0; i--) { var d = today.AddDays(-i); var r = rows.FirstOrDefault(x => x.Day.Date == d); labels.Add(d.ToString("dd/MM")); good.Add(r?.Good ?? 0); scrap.Add(r?.Scrap ?? 0); }
                    return Multi(labels, new[] { (T("Đạt"), (IEnumerable<decimal>)good, good.Select(x => x.ToString("0.##"))), (T("Lỗi"), (IEnumerable<decimal>)scrap, scrap.Select(x => x.ToString("0.##"))) }, def.Url);
                }
            case "prod.scrap":
                {
                    var o = await _db.ProductionOutputs.Where(x => x.Date >= from).Select(x => new { x.GoodQty, x.ScrapQty }).ToListAsync();
                    var g = o.Sum(x => x.GoodQty); var s = o.Sum(x => x.ScrapQty); var rate = g + s == 0 ? 0 : s / (g + s) * 100;
                    return Kpi($"{rate:0.#}%", $"{s:0.##} {T("lỗi")} / {(g + s):0.##} {T("sản phẩm")}", rate > 5 ? "bad" : "good", def.Url);
                }
            case "mes.lines":
                {
                    var b = await _andon.BoardAsync(await CentersAsync(cfg.Workshop));
                    return new { kind = "tiles", url = def.Url, summary = new { running = b.Running, down = b.Down, waiting = b.Waiting, maintenance = b.Maintenance }, items = b.Lines.Select(l => new { code = l.Center.Code, name = l.Center.Name, state = (int)l.State, stateName = T(l.State.GetDisplayName()), job = l.Job, item = l.Item, pct = l.Plan > 0 ? Math.Min(100, (int)(l.Good * 100 / l.Plan)) : 0, calls = l.Calls.Count }) };
                }
            case "mes.oee":
                {
                    var cs = await CentersAsync(cfg.Workshop); var rows = (await _an.OeeAsync(from, today, "active")).Where(r => cs == null || cs.Contains(r.Center.Id)).ToList(); var plan = rows.Sum(r => r.PlannedMinutes);
                    decimal W(Func<OeeRow, decimal> g) => plan <= 0 ? 0 : rows.Sum(r => g(r) * r.PlannedMinutes) / plan;
                    var oee = W(r => r.Oee);
                    return new { kind = "gauge", raw = Math.Round(oee * 100, 1), value = oee, text = $"{oee * 100:0.#}%", sub = rows.Count == 0 ? T("Chưa có dữ liệu") : $"{rows.Count} {T("chuyền")}", tone = oee >= 0.85m ? "good" : oee >= 0.6m ? "warn" : "bad", url = def.Url,
                        parts = new[] { new { label = T("Sẵn sàng"), text = $"{W(r => r.Availability) * 100:0.#}%" }, new { label = T("Hiệu suất"), text = $"{W(r => r.Performance) * 100:0.#}%" }, new { label = T("Chất lượng"), text = $"{W(r => r.Quality) * 100:0.#}%" } } };
                }
            case "mes.oee-trend":
                {
                    var span = Math.Min(days, 30); var labels = new List<string>(); var vals = new List<decimal>(); var cs2 = await CentersAsync(cfg.Workshop);
                    for (var i = span - 1; i >= 0; i--)
                    {
                        var d = today.AddDays(-i); var rows = (await _an.OeeAsync(d, d, "active")).Where(r => cs2 == null || cs2.Contains(r.Center.Id)).ToList(); var pl = rows.Sum(r => r.PlannedMinutes);
                        labels.Add(d.ToString("dd/MM")); vals.Add(pl <= 0 ? 0 : Math.Round(rows.Sum(r => r.Oee * r.PlannedMinutes) / pl * 100, 1));
                    }
                    return Multi(labels, new[] { ("OEE %", (IEnumerable<decimal>)vals, vals.Select(x => x + "%")) }, def.Url);
                }
            case "mes.pareto":
                {
                    var p = (await _an.ParetoAsync(from, today, "reason")).Take(top).ToList();
                    return Bars(p.Select(x => (T(x.Name), x.Minutes, $"{x.Minutes / 60m:0.#} {T("giờ")}")), def.Url, "bad");
                }
            case "mes.fpy":
                {
                    var q = (await _an.QualityAsync(from, today)).Operations.Take(top).ToList();
                    return Bars(q.Select(x => (x.Operation, x.Fpy * 100, $"{x.Fpy * 100:0.#}%")), def.Url, "good");
                }
            case "mes.andon":
                {
                    var cs3 = await CentersAsync(cfg.Workshop); var calls = await _db.AndonCalls.AsNoTracking().Include(c => c.WorkCenter).Where(c => c.ResolvedAt == null && (cs3 == null || cs3.Contains(c.WorkCenterId))).OrderBy(c => c.RaisedAt).Take(top).ToListAsync();
                    return ListOf(calls.Select(c => ($"{c.WorkCenter?.Code} · {T(c.Kind.GetDisplayName())}", $"{c.Message} · {(int)(DateTime.Now - c.RaisedAt).TotalMinutes} {T("phút")}{(c.AckedAt != null ? " · " + T("Đã nhận") : "")}", "bad", (string?)null)), def.Url);
                }
            case "mes.ccp":
                {
                    var n = await _db.CcpDeviations.CountAsync(d => d.Open); var h = await _db.LotHolds.CountAsync(x => x.Active);
                    return Kpi(n.ToString(), $"{h} {T("lô đang bị giữ")}", n > 0 ? "bad" : "good", def.Url);
                }
            case "mes.ipqc": { var n = (await _ipqc.DueAsync()).Count(t => t.State == "overdue"); return Kpi(n.ToString(), null, n > 0 ? "warn" : "good", def.Url); }
            case "mes.material":
                {
                    var open = await _db.MaterialRequests.Where(r => r.Status == MaterialRequestStatus.Pending || r.Status == MaterialRequestStatus.Approved || r.Status == MaterialRequestStatus.Issued).Select(r => r.Status).ToListAsync();
                    return Kpi(open.Count.ToString(), $"{open.Count(s => s == MaterialRequestStatus.Pending)} {T("chờ duyệt")} · {open.Count(s => s == MaterialRequestStatus.Approved)} {T("chờ xuất kho")}", "", def.Url);
                }
            case "mes.maint-hours":
                {
                    var l = (await _mm.HourPlansAsync()).Where(x => x.State != "ok").Take(top).ToList();
                    return ListOf(l.Select(x => ($"{x.Plan.Equipment?.Code} · {x.Plan.Title}", x.Remaining < 0 ? $"{T("Quá hạn")} {-x.Remaining:0.#} {T("giờ")}" : $"{T("Còn")} {x.Remaining:0.#} {T("giờ")}", x.State == "overdue" ? "bad" : "warn", (string?)null)), def.Url);
                }
            case "mes.devices":
                {
                    var d = await _db.MesDevices.AsNoTracking().Where(x => x.IsActive).ToListAsync();
                    var on = d.Count(x => x.Online);
                    return Kpi($"{on}/{d.Count}", $"{d.Count - on} {T("mất kết nối")}", d.Count - on > 0 ? "warn" : "good", def.Url, null, d.Count - on);
                }
            case "hr.headcount": return Kpi((await _db.Employees.CountAsync(e => e.IsActive)).ToString(), null, "", def.Url);
            case "hr.certs":
                {
                    var l = await _db.EmployeeSkills.AsNoTracking().Include(s => s.Employee).Include(s => s.Skill).Where(s => s.ExpiryDate != null && s.ExpiryDate <= today.AddDays(60) && s.Employee!.IsActive).OrderBy(s => s.ExpiryDate).Take(top).ToListAsync();
                    return ListOf(l.Select(s => ($"{s.Employee?.Code} {s.Employee?.FullName} · {s.Skill?.Name}", s.Expired ? $"{T("Đã hết hạn")} {s.ExpiryDate:dd/MM/yyyy}" : $"{T("Hết hạn")} {s.ExpiryDate:dd/MM/yyyy}", s.Expired ? "bad" : "warn", (string?)null)), def.Url);
                }
            case "mt.down": { var n = await _db.Equipments.CountAsync(e => e.Status == EquipmentStatus.Down); return Kpi(n.ToString(), null, n > 0 ? "bad" : "good", def.Url); }
            case "mt.overdue": { var n = await _db.MaintenancePlans.CountAsync(p => p.Status == MaintenancePlanStatus.Active && p.NextDueDate < today); return Kpi(n.ToString(), null, n > 0 ? "warn" : "good", def.Url); }
            case "alerts.list":
                {
                    var a = (await _alerts.ComputeAsync()).Take(top).ToList();
                    return ListOf(a.Select(x => (T(x.Title), T(x.Detail), x.Level, (string?)null)), def.Url);
                }
            case "alerts.count":
                {
                    var a = await _alerts.ComputeAsync(); var d = a.Count(x => x.Level == "danger");
                    return Kpi(a.Count.ToString(), $"{d} {T("nghiêm trọng")}", d > 0 ? "bad" : a.Count > 0 ? "warn" : "good", def.Url);
                }
        }
        throw new BusinessException("Widget chưa được hỗ trợ.");
    }
}
