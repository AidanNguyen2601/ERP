using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using ERP.Web.Models.Entities;

namespace ERP.Web.Infrastructure;

/// <summary>Ngữ cảnh trang hiện tại để xác định mục menu đang chọn</summary>
public class MenuContext
{
    public string Controller { get; init; } = "";
    public string Action { get; init; } = "";
    public IQueryCollection Query { get; init; } = default!;
    public bool Is(string c, string? a = null) => Controller == c && (a == null || Action == a);
    public string Q(string key) => Query[key].ToString();
    public bool QIs(string key, string val) => string.Equals(Q(key), val, StringComparison.OrdinalIgnoreCase);
}

public class MenuItem
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Icon { get; init; }
    public required string Controller { get; init; }
    public string Action { get; init; } = "Index";
    public object? Route { get; init; }
    public Func<ClaimsPrincipal, bool>? Visible { get; init; }
    public required Func<MenuContext, bool> Active { get; init; }
    public string Url(IUrlHelper url) => url.Action(Action, Controller, Route) ?? "/";
}

public class MenuGroup
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Icon { get; init; }
    /// <summary>Màu nền biểu tượng trên trang chủ</summary>
    public string Tint { get; init; } = "#eef4ff";
    public required MenuItem[] Items { get; init; }
}

/// <summary>Khối nghiệp vụ: tầng trên cùng của menu, gom các phân hệ (MenuGroup) cùng lĩnh vực. Chỉ dùng để trình bày, không ảnh hưởng quyền (quyền theo MenuItem.Key).</summary>
public class MenuArea
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Icon { get; init; }
    /// <summary>Key của các phân hệ thuộc khối, theo thứ tự hiển thị</summary>
    public required string[] Groups { get; init; }
}

/// <summary>Khai báo menu tập trung: dùng cho thanh menu (mọi vị trí), trang chủ và tính năng yêu thích</summary>
public static class Menu
{
    private static bool Fin(ClaimsPrincipal u) => u.SeesFinance();
    private static bool SalesV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales);
    private static bool LogiV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Sales + "," + AppRoles.Logistics);
    private static bool ConV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Purchasing + "," + AppRoles.Construction);
    private static bool RetailV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Warehouse + "," + AppRoles.Retail);
    private static bool FoodV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.QcInspectors + "," + AppRoles.Food);
    private static bool DistV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Distribution);
    private static bool SvcV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Services);
    private static bool HrV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Hr);
    private static bool PurV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Purchasing + "," + AppRoles.Warehouse);
    // Các hàm dưới phải khớp [Authorize] của controller tương ứng (MenuPermissionTests kiểm tra cho mọi vai trò)
    private static bool StockV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Purchasing + "," + AppRoles.Warehouse + "," + AppRoles.Production);
    private static bool FloorV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Warehouse);
    private static bool MfgV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production);
    private static bool MfgFlowV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Sales);
    private static bool MatV(ClaimsPrincipal u) => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance);
    private static bool Admin(ClaimsPrincipal u) => u.IsAdmin();

    public static readonly MenuItem Home = new()
    {
        Key = "home", Title = "Trang chủ", Icon = "bi-house-door", Controller = "Home", Active = m => m.Is("Home")
    };

    /// <summary>Mỗi phân hệ thuộc đúng một khối (có kiểm thử). Phân hệ chỉ dành cho một ngành đặt ở khối “Theo ngành”.</summary>
    public static readonly MenuArea[] Areas =
    {
        new() { Key = "trade", Title = "Mua – bán – kho", Icon = "bi-shop-window", Groups = new[] { "sales", "purchase", "stock" } },
        new() { Key = "factory", Title = "Sản xuất & chất lượng", Icon = "bi-building-gear", Groups = new[] { "mfg", "mes", "quality", "maint" } },
        new() { Key = "industry", Title = "Theo ngành", Icon = "bi-grid-3x3-gap", Groups = new[] { "packaging", "logistics", "distribution", "retail", "construction", "food", "services" } },
        new() { Key = "finance", Title = "Tài chính – kế toán", Icon = "bi-bank", Groups = new[] { "gl", "debts", "money", "invoices", "fa" } },
        new() { Key = "people", Title = "Nhân sự & hành chính", Icon = "bi-people", Groups = new[] { "hr" } },
        new() { Key = "admin", Title = "Báo cáo & quản trị", Icon = "bi-sliders", Groups = new[] { "reportcenter", "catalogs", "system" } },
    };

    public static readonly MenuGroup[] Groups =
    {
        new() { Key = "gl", Title = "Kế toán tổng hợp", Icon = "bi-journal-bookmark", Tint = "#eef4ff", Items = new MenuItem[]
        {
            new() { Key = "journals", Title = "Chứng từ kế toán", Icon = "bi-journal-text", Controller = "Journals", Visible = Fin, Active = m => m.Is("Journals") },
            new() { Key = "fx-reval", Title = "Đánh giá tỷ giá cuối kỳ", Icon = "bi-currency-exchange", Controller = "FxRevaluation", Visible = Fin, Active = m => m.Is("FxRevaluation") },
            new() { Key = "fx-position", Title = "Báo cáo vị thế ngoại tệ", Icon = "bi-currency-dollar", Controller = "FxPosition", Visible = Fin, Active = m => m.Is("FxPosition") },
            new() { Key = "periods", Title = "Khóa sổ & kết chuyển", Icon = "bi-lock", Controller = "Reports", Action = "Periods", Visible = Fin, Active = m => m.Is("Reports", "Periods") },
            new() { Key = "month-end", Title = "Danh sách chốt kỳ cuối tháng", Icon = "bi-list-check", Controller = "MonthEnd", Visible = Fin, Active = m => m.Is("MonthEnd") },
            new() { Key = "counter-split", Title = "Tách đối ứng", Icon = "bi-arrow-left-right", Controller = "CounterAccounts", Visible = Fin, Active = m => m.Is("CounterAccounts") },
            new() { Key = "gl-journal", Title = "Sổ nhật ký chung", Icon = "bi-journal-text", Controller = "StandardReports", Action = "GeneralJournal", Visible = Fin, Active = m => m.Is("StandardReports", "GeneralJournal") },
            new() { Key = "account-balances", Title = "Báo cáo số dư tài khoản", Icon = "bi-list-columns-reverse", Controller = "Reports", Action = "AccountBalances", Visible = Fin, Active = m => m.Is("Reports", "AccountBalances") },
            new() { Key = "trial-balance", Title = "Bảng cân đối số phát sinh", Icon = "bi-table", Controller = "Reports", Action = "TrialBalance", Visible = Fin, Active = m => m.Is("Reports", "TrialBalance") || m.Is("Reports", "Ledger") },
            new() { Key = "reports", Title = "Báo cáo tài chính", Icon = "bi-graph-up-arrow", Controller = "Reports", Action = "FinancialStatements", Visible = Fin, Active = m => m.Is("Reports", "FinancialStatements") || m.Is("Reports", "BalanceSheet") || m.Is("Reports", "IncomeStatement") || m.Is("StandardReports", "CashFlowStatement") || m.Is("StandardReports", "CashFlowIndirect") || m.Is("FinancialNotes") },
            new() { Key = "deferrals", Title = "Phân bổ chi phí trả trước, doanh thu chưa thực hiện", Icon = "bi-hourglass-split", Controller = "StandardReports", Action = "Deferrals", Visible = Fin, Active = m => m.Is("StandardReports", "Deferrals") },
            new() { Key = "reconcile", Title = "Đối chiếu phân hệ – kế toán", Icon = "bi-check2-square", Controller = "Reconciliation", Visible = Fin, Active = m => m.Is("Reconciliation") },
            new() { Key = "posting-rules", Title = "Cấu hình bút toán", Icon = "bi-sliders", Controller = "PostingRules", Visible = Fin, Active = m => m.Is("PostingRules") },
            new() { Key = "recurring", Title = "Bút toán định kỳ & phân bổ", Icon = "bi-arrow-repeat", Controller = "Recurring", Visible = Fin, Active = m => m.Is("Recurring") },
            new() { Key = "fx", Title = "Tiền tệ & tỷ giá", Icon = "bi-currency-exchange", Controller = "Settings", Action = "Currencies", Visible = Fin, Active = m => m.Is("Settings", "Currencies") },
            new() { Key = "budgets", Title = "Kế hoạch chi phí (ngân sách)", Icon = "bi-piggy-bank", Controller = "Budgets", Visible = Fin, Active = m => m.Is("Budgets") },
            new() { Key = "consolidation", Title = "Hợp nhất báo cáo", Icon = "bi-diagram-3-fill", Controller = "Group", Action = "Consolidation", Visible = Fin, Active = m => m.Is("Group", "Consolidation") },
            new() { Key = "standards", Title = "Báo cáo theo chuẩn mực khác", Icon = "bi-translate", Controller = "Group", Action = "Standards", Visible = Fin, Active = m => m.Is("Group", "Standards") },
        }},
        new() { Key = "debts", Title = "Phải thu · Phải trả", Icon = "bi-arrow-down-up", Tint = "#ecfdf5", Items = new MenuItem[]
        {
            new() { Key = "ar", Title = "Công nợ phải thu", Icon = "bi-box-arrow-in-down-left", Controller = "Debts", Route = new { kind = "ar" }, Visible = Fin, Active = m => m.Is("Debts") && (m.QIs("kind", "ar") || m.Q("kind") == "") },
            new() { Key = "ar-customers", Title = "Danh sách khách hàng", Icon = "bi-people", Controller = "Partners", Route = new { type = "customer" }, Visible = Fin, Active = m => false },
            new() { Key = "ar-transactions", Title = "Quản lý giao dịch phải thu", Icon = "bi-list-check", Controller = "Receivables", Action = "Transactions", Visible = Fin, Active = m => m.Is("Receivables", "Transactions") },
            new() { Key = "ar-adjust", Title = "Tăng / giảm công nợ phải thu", Icon = "bi-plus-slash-minus", Controller = "Receivables", Action = "Adjustments", Visible = Fin, Active = m => m.Is("Receivables", "Adjustments") || m.Is("Receivables", "AdjustCreate") },
            new() { Key = "ar-advances", Title = "Khách hàng trả trước & cấn trừ", Icon = "bi-piggy-bank", Controller = "Receivables", Action = "Advances", Visible = Fin, Active = m => m.Is("Receivables", "Advances") || m.Is("Receivables", "Apply") },
            new() { Key = "ar-collect", Title = "Thu nợ & hẹn thanh toán", Icon = "bi-telephone-outbound", Controller = "Collections", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales), Active = m => m.Is("Collections") },
            new() { Key = "ar-rebate", Title = "Chiết khấu doanh số cuối kỳ", Icon = "bi-percent", Controller = "Rebates", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales), Active = m => m.Is("Rebates") },
            new() { Key = "ar-confirm", Title = "Đối chiếu công nợ khách hàng", Icon = "bi-patch-check", Controller = "DebtConfirm", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales), Active = m => m.Is("DebtConfirm") },
            new() { Key = "ar-summary", Title = "Báo cáo tổng hợp công nợ phải thu", Icon = "bi-table", Controller = "Receivables", Action = "Summary", Visible = Fin, Active = m => m.Is("Receivables", "Summary") },
            new() { Key = "ar-ledger", Title = "Sổ chi tiết công nợ phải thu khách hàng", Icon = "bi-journal-text", Controller = "Receivables", Action = "Ledger", Visible = Fin, Active = m => m.Is("Receivables", "Ledger") },
            new() { Key = "ar-byaccount", Title = "Sổ chi tiết công nợ khách hàng nhóm theo tài khoản", Icon = "bi-collection", Controller = "Receivables", Action = "ByAccount", Visible = Fin, Active = m => m.Is("Receivables", "ByAccount") },
            new() { Key = "ar-aging", Title = "Sổ chi tiết công nợ phải thu theo tuổi nợ", Icon = "bi-hourglass-split", Controller = "Receivables", Action = "AgingDetail", Visible = Fin, Active = m => m.Is("Receivables", "AgingDetail") },
            new() { Key = "ar-salesinv", Title = "Bảng kê hóa đơn, chứng từ hàng hóa, dịch vụ bán ra", Icon = "bi-receipt", Controller = "Receivables", Action = "SalesInvoiceList", Visible = Fin, Active = m => m.Is("Receivables", "SalesInvoiceList") },
            new() { Key = "ap", Title = "Công nợ phải trả", Icon = "bi-box-arrow-up-right", Controller = "Debts", Route = new { kind = "ap" }, Visible = Fin, Active = m => m.Is("Debts") && m.QIs("kind", "ap") },
            new() { Key = "contracts", Title = "Hợp đồng", Icon = "bi-file-earmark-ruled", Controller = "Contracts", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Purchasing), Active = m => m.Is("Contracts") },
            new() { Key = "offsets", Title = "Bù trừ công nợ", Icon = "bi-arrow-left-right", Controller = "Offsets", Visible = Fin, Active = m => m.Is("Offsets", "Index") },
            new() { Key = "ap-schedule", Title = "Lịch thanh toán", Icon = "bi-calendar-week", Controller = "Offsets", Action = "Schedule", Visible = Fin, Active = m => m.Is("Offsets", "Schedule") },
        }},
        new() { Key = "fa", Title = "Tài sản cố định", Icon = "bi-building", Tint = "#fefce8", Items = new MenuItem[]
        {
            new() { Key = "fa-transactions", Title = "Danh sách giao dịch tài sản", Icon = "bi-list-ul", Controller = "AssetReports", Action = "Transactions", Visible = Fin, Active = m => m.Is("AssetReports", "Transactions") },
            new() { Key = "assets", Title = "Danh sách tài sản cố định", Icon = "bi-building", Controller = "Assets", Visible = Fin, Active = m => m.Is("Assets") && m.Action != "Depreciation" },
            new() { Key = "fa-depreciation", Title = "Khấu hao tài sản cố định", Icon = "bi-calculator", Controller = "Assets", Action = "Depreciation", Visible = Fin, Active = m => m.Is("Assets", "Depreciation") },
            new() { Key = "tools", Title = "Phân bổ công cụ dụng cụ", Icon = "bi-hammer", Controller = "Tools", Visible = Fin, Active = m => m.Is("Tools") && m.Action != "Transfers" },
            new() { Key = "fa-count", Title = "Kiểm kê tài sản", Icon = "bi-clipboard-check", Controller = "AssetCounts", Visible = Fin, Active = m => m.Is("AssetCounts") },
            new() { Key = "asset-transfer", Title = "Điều chuyển tài sản", Icon = "bi-truck-flatbed", Controller = "Tools", Action = "Transfers", Visible = Fin, Active = m => m.Is("Tools", "Transfers") },
            new() { Key = "fa-card", Title = "Thẻ tài sản", Icon = "bi-card-text", Controller = "AssetReports", Action = "Card", Visible = Fin, Active = m => m.Is("AssetReports", "Card") },
            new() { Key = "fa-ledger", Title = "Sổ tài sản", Icon = "bi-journal-text", Controller = "AssetReports", Action = "Ledger", Visible = Fin, Active = m => m.Is("AssetReports", "Ledger") },
            new() { Key = "fa-info", Title = "Bảng tổng hợp thông tin tài sản", Icon = "bi-table", Controller = "AssetReports", Action = "Info", Visible = Fin, Active = m => m.Is("AssetReports", "Info") },
            new() { Key = "fa-toolcalc", Title = "Bảng tính phân bổ công cụ dụng cụ", Icon = "bi-table", Controller = "AssetReports", Action = "ToolCalc", Visible = Fin, Active = m => m.Is("AssetReports", "ToolCalc") },
            new() { Key = "fa-depcalc", Title = "Bảng tính khấu hao tài sản cố định", Icon = "bi-table", Controller = "AssetReports", Action = "Depreciation", Visible = Fin, Active = m => m.Is("AssetReports", "Depreciation") },
            new() { Key = "fa-depgroup", Title = "Bảng tính khấu hao theo bộ phận / nhóm", Icon = "bi-diagram-3", Controller = "AssetReports", Action = "DepreciationByGroup", Visible = Fin, Active = m => m.Is("AssetReports", "DepreciationByGroup") },
            new() { Key = "fa-disposal", Title = "Bảng kê chi tiết đề nghị thanh lý TSCĐ", Icon = "bi-question-circle", Controller = "AssetReports", Action = "Disposals", Visible = Fin, Active = m => m.Is("AssetReports", "Disposals") },
            new() { Key = "fa-tooldetail", Title = "Bảng chi tiết phân bổ công cụ dụng cụ", Icon = "bi-tag", Controller = "AssetReports", Action = "ToolDetail", Visible = Fin, Active = m => m.Is("AssetReports", "ToolDetail") },
            new() { Key = "fa-movement", Title = "Báo cáo tăng giảm tài sản cố định", Icon = "bi-arrow-down-up", Controller = "AssetReports", Action = "Movement", Visible = Fin, Active = m => m.Is("AssetReports", "Movement") },
            new() { Key = "fa-overview", Title = "Báo cáo tổng hợp tài sản cố định", Icon = "bi-bar-chart", Controller = "AssetReports", Action = "Overview", Visible = Fin, Active = m => m.Is("AssetReports", "Overview") },
            new() { Key = "fa-permissions", Title = "Phân quyền chức năng", Icon = "bi-question-lg", Controller = "Org", Action = "Permissions", Visible = u => u.InAny(AppRoles.Admin + "," + AppRoles.Director), Active = m => m.Is("Org", "Permissions") && false },
        }},
        new() { Key = "money", Title = "Quản lý dòng tiền", Icon = "bi-bank", Tint = "#fefce8", Items = new MenuItem[]
        {
            new() { Key = "cash", Title = "Quỹ & ngân hàng", Icon = "bi-wallet2", Controller = "Cash", Visible = Fin, Active = m => m.Is("Cash", "Index") && m.Q("accountType") == "" || m.Is("Cash") && m.Action is "Create" or "Save" or "Details" or "Book" },
            new() { Key = "cash-receipt", Title = "Phiếu thu", Icon = "bi-receipt", Controller = "Cash", Route = new { type = "Receipt", accountType = "Cash" }, Visible = Fin, Active = m => m.Is("Cash", "Index") && m.QIs("type", "Receipt") && m.QIs("accountType", "Cash") },
            new() { Key = "cash-payment", Title = "Phiếu chi", Icon = "bi-cash", Controller = "Cash", Route = new { type = "Payment", accountType = "Cash" }, Visible = Fin, Active = m => m.Is("Cash", "Index") && m.QIs("type", "Payment") && m.QIs("accountType", "Cash") },
            new() { Key = "bank-debit", Title = "Giấy báo nợ", Icon = "bi-list-ul", Controller = "Cash", Route = new { type = "Payment", accountType = "Bank" }, Visible = Fin, Active = m => m.Is("Cash", "Index") && m.QIs("type", "Payment") && m.QIs("accountType", "Bank") },
            new() { Key = "bank-credit", Title = "Giấy báo có", Icon = "bi-list-ul", Controller = "Cash", Route = new { type = "Receipt", accountType = "Bank" }, Visible = Fin, Active = m => m.Is("Cash", "Index") && m.QIs("type", "Receipt") && m.QIs("accountType", "Bank") },
            new() { Key = "bank-recon", Title = "Sao kê ngân hàng", Icon = "bi-bank2", Controller = "Bank", Visible = Fin, Active = m => m.Is("Bank") },
            new() { Key = "bank-rules", Title = "Quy tắc tự hạch toán sao kê", Icon = "bi-funnel", Controller = "MidSetup", Action = "Crud", Route = new { key = "bank-rules" }, Visible = Fin, Active = m => m.Is("MidSetup", "Crud") && m.QIs("key", "bank-rules") },
            new() { Key = "credit-contracts", Title = "Hợp đồng tín dụng", Icon = "bi-file-earmark-text", Controller = "Treasury", Action = "Contracts", Visible = Fin, Active = m => m.Is("Treasury", "Contracts") },
            new() { Key = "fin-files", Title = "Hồ sơ vay/tiền gửi", Icon = "bi-safe", Controller = "Treasury", Action = "Files", Visible = Fin, Active = m => m.Is("Treasury") && m.Action is "Files" or "FileCreate" or "FileSave" or "FileDetails" },
            new() { Key = "fin-tx", Title = "Giao dịch vay/tiền gửi", Icon = "bi-safe", Controller = "Treasury", Action = "Transactions", Visible = Fin, Active = m => m.Is("Treasury", "Transactions") },
            new() { Key = "fin-pay", Title = "Thanh toán vay/tiền gửi", Icon = "bi-safe", Controller = "Treasury", Action = "Payments", Visible = Fin, Active = m => m.Is("Treasury", "Payments") },
            new() { Key = "forecast-items", Title = "Khai báo dự báo dòng tiền", Icon = "bi-currency-dollar", Controller = "Treasury", Action = "ForecastItems", Visible = Fin, Active = m => m.Is("Treasury", "ForecastItems") },
            new() { Key = "forecast", Title = "Báo cáo dự báo dòng tiền", Icon = "bi-graph-up", Controller = "Treasury", Action = "Forecast", Visible = Fin, Active = m => m.Is("Treasury", "Forecast") },
            new() { Key = "cash-book", Title = "Báo cáo sổ quỹ tiền mặt", Icon = "bi-journal-text", Controller = "Cash", Action = "CashBook", Visible = Fin, Active = m => m.Is("Cash", "CashBook") },
            new() { Key = "deposits", Title = "Sổ tiền gửi không kỳ hạn", Icon = "bi-bank", Controller = "Cash", Action = "Deposits", Visible = Fin, Active = m => m.Is("Cash", "Deposits") },
            new() { Key = "fin-summary", Title = "Báo cáo tổng hợp hồ sơ vay/tiền gửi", Icon = "bi-table", Controller = "Treasury", Action = "FileSummary", Visible = Fin, Active = m => m.Is("Treasury", "FileSummary") },
            new() { Key = "fin-txreport", Title = "Báo cáo giao dịch vay/tiền gửi", Icon = "bi-table", Controller = "Treasury", Action = "TxReport", Visible = Fin, Active = m => m.Is("Treasury", "TxReport") },
            new() { Key = "fin-paydetail", Title = "Báo cáo chi tiết thanh toán vay/tiền gửi", Icon = "bi-table", Controller = "Treasury", Action = "PaymentDetail", Visible = Fin, Active = m => m.Is("Treasury", "PaymentDetail") },
            new() { Key = "cash-control", Title = "Báo cáo kiểm soát dòng tiền", Icon = "bi-sliders", Controller = "Treasury", Action = "Control", Visible = Fin, Active = m => m.Is("Treasury", "Control") },
            new() { Key = "cashflow", Title = "Báo cáo dòng tiền", Icon = "bi-cash-stack", Controller = "Cash", Action = "Flow", Visible = Fin, Active = m => m.Is("Cash", "Flow") },
        }},
        new() { Key = "invoices", Title = "Quản lý hóa đơn", Icon = "bi-receipt", Tint = "#fdf2f8", Items = new MenuItem[]
        {
            new() { Key = "inv-cfg-out", Title = "Cấu hình tích hợp nhà cung cấp (đầu ra)", Icon = "bi-gear", Controller = "InvoiceCenter", Action = "Providers", Route = new { direction = "out" }, Visible = Fin, Active = m => m.Is("InvoiceCenter", "Providers") && !m.QIs("direction", "in") },
            new() { Key = "inv-cfg-in", Title = "Cấu hình tích hợp nhà cung cấp (đầu vào)", Icon = "bi-gear-wide-connected", Controller = "InvoiceCenter", Action = "Providers", Route = new { direction = "in" }, Visible = Fin, Active = m => m.Is("InvoiceCenter", "Providers") && m.QIs("direction", "in") },
            new() { Key = "inv-series", Title = "Khai báo ký hiệu, mẫu hóa đơn", Icon = "bi-card-list", Controller = "InvoiceCenter", Action = "Series", Visible = Fin, Active = m => m.Is("InvoiceCenter", "Series") },
            new() { Key = "inv-purchase", Title = "Hóa đơn mua hàng", Icon = "bi-file-earmark-text", Controller = "Invoices", Route = new { direction = "Purchase", trade = "Domestic" }, Visible = Fin, Active = m => m.Is("Invoices") && m.Action != "VatReport" && m.QIs("direction", "Purchase") && !m.QIs("trade", "Import") },
            new() { Key = "inv-sales", Title = "Hóa đơn bán hàng", Icon = "bi-receipt-cutoff", Controller = "Invoices", Route = new { direction = "Sales", trade = "Domestic" }, Visible = Fin,
                    Active = m => m.Is("Invoices") && m.Action != "VatReport" && !m.QIs("trade", "Export") && (m.QIs("direction", "Sales") || m.Q("direction") == "") && !m.QIs("direction", "Purchase") },
            new() { Key = "inv-import", Title = "Hóa đơn nhập khẩu", Icon = "bi-box-arrow-in-down", Controller = "Invoices", Route = new { direction = "Purchase", trade = "Import" }, Visible = Fin, Active = m => m.Is("Invoices") && m.QIs("trade", "Import") },
            new() { Key = "inv-export", Title = "Hóa đơn xuất khẩu", Icon = "bi-box-arrow-up", Controller = "Invoices", Route = new { direction = "Sales", trade = "Export" }, Visible = Fin, Active = m => m.Is("Invoices") && m.QIs("trade", "Export") },
            new() { Key = "inv-history", Title = "Quản lý lịch sử nhập hóa đơn", Icon = "bi-clock-history", Controller = "InvoiceCenter", Action = "Imports", Visible = Fin, Active = m => m.Is("InvoiceCenter", "Imports") || m.Is("InvoiceCenter", "ImportDetails") },
            new() { Key = "inv-outbox", Title = "Hóa đơn điện tử chưa gửi / lỗi", Icon = "bi-send-exclamation", Controller = "InvoiceCenter", Action = "Outbox", Visible = Fin, Active = m => m.Is("InvoiceCenter", "Outbox") },
            new() { Key = "credit-notes", Title = "Hàng bán trả lại / giảm giá", Icon = "bi-arrow-return-left", Controller = "SalesCreditNotes", Visible = Fin, Active = m => m.Is("SalesCreditNotes") },
            new() { Key = "vat", Title = "Bảng kê thuế GTGT", Icon = "bi-percent", Controller = "Invoices", Action = "VatReport", Visible = Fin, Active = m => m.Is("Invoices", "VatReport") },
            new() { Key = "vat-return", Title = "Tờ khai thuế GTGT", Icon = "bi-file-earmark-text", Controller = "Tax", Action = "Vat", Visible = Fin, Active = m => m.Is("Tax", "Vat") },
            new() { Key = "tax-match", Title = "Đối chiếu HĐ với cổng thuế", Icon = "bi-check2-all", Controller = "Tax", Action = "Match", Visible = Fin, Active = m => m.Is("Tax", "Match") },
            new() { Key = "cit", Title = "Thuế TNDN", Icon = "bi-building-check", Controller = "Tax", Action = "Cit", Visible = Fin, Active = m => m.Is("Tax", "Cit") },
        }},
        new() { Key = "stock", Title = "Quản lý kho", Icon = "bi-box-seam", Tint = "#f0f9ff", Items = new MenuItem[]
        {
            new() { Key = "wh-req-in", Title = "Yêu cầu nhập kho", Icon = "bi-box-arrow-in-down", Controller = "WarehouseRequests", Route = new { type = "Receipt" }, Visible = StockV, Active = m => m.Is("WarehouseRequests") && (m.QIs("type", "Receipt") || m.Q("type") == "") },
            new() { Key = "wh-req-out", Title = "Yêu cầu xuất kho", Icon = "bi-box-arrow-up", Controller = "WarehouseRequests", Route = new { type = "Issue" }, Visible = StockV, Active = m => m.Is("WarehouseRequests") && m.QIs("type", "Issue") },
            new() { Key = "wh-req-transfer", Title = "Yêu cầu điều chuyển", Icon = "bi-arrow-left-right", Controller = "WarehouseRequests", Route = new { type = "Transfer" }, Visible = StockV, Active = m => m.Is("WarehouseRequests") && m.QIs("type", "Transfer") },
            new() { Key = "wh-req-count", Title = "Yêu cầu kiểm kê", Icon = "bi-clipboard-check", Controller = "WarehouseRequests", Route = new { type = "Stocktake" }, Visible = StockV, Active = m => m.Is("WarehouseRequests") && m.QIs("type", "Stocktake") },
            new() { Key = "wh-putaway", Title = "Cất hàng", Icon = "bi-box-arrow-in-down-right", Controller = "WarehouseTasks", Action = "Putaway", Visible = FloorV, Active = m => m.Is("WarehouseTasks", "Putaway") },
            new() { Key = "wh-pick", Title = "Lấy hàng", Icon = "bi-basket", Controller = "WarehouseTasks", Action = "Pick", Visible = FloorV, Active = m => m.Is("WarehouseTasks", "Pick") },
            new() { Key = "wh-wave", Title = "Lấy hàng theo đợt", Icon = "bi-collection", Controller = "WarehousePlus", Action = "Waves", Visible = FloorV, Active = m => m.Is("WarehousePlus") && m.Action is "Waves" or "WaveDetails" },
            new() { Key = "wh-crossdock", Title = "Cross-dock", Icon = "bi-arrow-left-right", Controller = "WarehousePlus", Action = "CrossDock", Visible = FloorV, Active = m => m.Is("WarehousePlus", "CrossDock") },
            new() { Key = "wh-pack", Title = "Đóng gói và tem kiện", Icon = "bi-box2", Controller = "WarehousePlus", Action = "Pack", Visible = FloorV, Active = m => m.Is("WarehousePlus") && m.Action is "Pack" or "PackDetails" },
            new() { Key = "stock-docs", Title = "Phiếu nhập / xuất kho", Icon = "bi-arrow-left-right", Controller = "Inventory", Action = "Docs",
                    Active = m => m.Is("Inventory") && m.Action is not ("Index" or "StockCard" or "Warehouses") && !(m.Action == "Docs" && m.QIs("type", "Issue")) },
            new() { Key = "wh-issue-tx", Title = "Giao dịch xuất kho", Icon = "bi-box-arrow-up", Controller = "Inventory", Action = "Docs", Route = new { type = "Issue" }, Active = m => m.Is("Inventory", "Docs") && m.QIs("type", "Issue") },
            new() { Key = "stock-lots", Title = "Quản lý tồn kho theo lô", Icon = "bi-upc-scan", Controller = "Stock", Action = "Lots", Active = m => m.Is("Stock") && m.Action is "Lots" or "Trace" },
            new() { Key = "stock-levels", Title = "Quản lý tồn kho theo hàng hóa", Icon = "bi-boxes", Controller = "Inventory", Active = m => m.Is("Inventory", "Index") || m.Is("Inventory", "StockCard") },
            new() { Key = "wh-binhistory", Title = "Quản lý lịch sử vị trí hàng hóa", Icon = "bi-geo-alt", Controller = "StockCenter", Action = "BinHistory", Visible = StockV, Active = m => m.Is("StockCenter", "BinHistory") },
            new() { Key = "wh-serials", Title = "Quản lý hàng hóa theo serial", Icon = "bi-qr-code", Controller = "StockCenter", Action = "Serials", Visible = StockV, Active = m => m.Is("StockCenter", "Serials") },
            new() { Key = "rpt-monthly", Title = "Tổng hợp tồn kho theo tháng", Icon = "bi-calendar3", Controller = "StockCenter", Action = "Monthly", Visible = StockV, Active = m => m.Is("StockCenter", "Monthly") },
            new() { Key = "rpt-history", Title = "Báo cáo lịch sử giao dịch hàng hóa", Icon = "bi-clock-history", Controller = "StockCenter", Action = "History", Visible = StockV, Active = m => m.Is("StockCenter", "History") },
            new() { Key = "rpt-area", Title = "Báo cáo số lượng nhập xuất tồn theo khu vực kho", Icon = "bi-grid-3x2-gap", Controller = "StockCenter", Action = "Area", Visible = StockV, Active = m => m.Is("StockCenter", "Area") },
            new() { Key = "rpt-value", Title = "Báo cáo giá trị tồn kho theo kho chi tiết", Icon = "bi-cash-stack", Controller = "StockCenter", Action = "Value", Visible = StockV, Active = m => m.Is("StockCenter", "Value") },
            new() { Key = "rpt-slow", Title = "Báo cáo hàng hóa / vật tư chậm luân chuyển", Icon = "bi-hourglass-split", Controller = "StockCenter", Action = "Slow", Visible = StockV, Active = m => m.Is("StockCenter", "Slow") },
            new() { Key = "stock-alerts", Title = "Báo cáo cảnh báo định mức tồn kho", Icon = "bi-exclamation-triangle", Controller = "Stock", Action = "Alerts", Active = m => m.Is("Stock", "Alerts") },
            new() { Key = "rpt-receipts", Title = "Bảng kê phiếu nhập", Icon = "bi-table", Controller = "StockCenter", Action = "Receipts", Visible = StockV, Active = m => m.Is("StockCenter", "Receipts") },
            new() { Key = "rpt-issues", Title = "Bảng kê phiếu xuất", Icon = "bi-table", Controller = "StockCenter", Action = "Issues", Visible = StockV, Active = m => m.Is("StockCenter", "Issues") },
            new() { Key = "rpt-total", Title = "Báo cáo tổng hợp nhập xuất tồn theo tổng kho", Icon = "bi-table", Controller = "StockCenter", Action = "Total", Visible = StockV, Active = m => m.Is("StockCenter", "Total") },
            new() { Key = "rpt-matrix", Title = "Báo cáo tổng hợp xuất nhập tồn", Icon = "bi-table", Controller = "StockCenter", Action = "Matrix", Visible = StockV, Active = m => m.Is("StockCenter", "Matrix") },
            new() { Key = "rpt-card", Title = "Báo cáo thẻ kho / sổ chi tiết theo nhiều vật tư", Icon = "bi-journal-text", Controller = "StockCenter", Action = "MultiCard", Visible = StockV, Active = m => m.Is("StockCenter", "MultiCard") },
            new() { Key = "rpt-handover", Title = "Báo cáo bàn giao ca", Icon = "bi-people", Controller = "StockCenter", Action = "Handovers", Visible = StockV, Active = m => m.Is("StockCenter") && m.Action is "Handovers" or "HandoverDetails" },
            new() { Key = "wh-settings", Title = "Cài đặt tham số phân hệ kho", Icon = "bi-gear", Controller = "StockCenter", Action = "Settings", Visible = FloorV, Active = m => m.Is("StockCenter", "Settings") },
            new() { Key = "wh-avgjob", Title = "Job chạy giá trung bình tháng", Icon = "bi-play-circle", Controller = "StockCenter", Action = "AvgCostJob", Visible = StockV, Active = m => m.Is("StockCenter", "AvgCostJob") },
            new() { Key = "scale", Title = "Phiếu cân điện tử", Icon = "bi-speedometer", Controller = "Scale", Active = m => m.Is("Scale") },
            new() { Key = "stock-bins", Title = "Vị trí lưu kho", Icon = "bi-grid-3x2-gap", Controller = "Stock", Action = "Bins", Active = m => m.Is("Stock", "Bins") },
            new() { Key = "stock-pallets", Title = "Pallet", Icon = "bi-box-seam", Controller = "Stock", Action = "Pallets", Active = m => m.Is("Stock", "Pallets") },
            new() { Key = "stocktake", Title = "Kiểm kê kho", Icon = "bi-clipboard-check", Controller = "Stock", Action = "Stocktakes", Active = m => m.Is("Stock") && m.Action is "Stocktakes" or "Stocktake" },
            new() { Key = "stock-reorder", Title = "Tồn kho an toàn & đặt hàng", Icon = "bi-graph-down-arrow", Controller = "Planning", Action = "Reorder", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Production), Active = m => m.Is("Planning", "Reorder") },
            new() { Key = "stock-replenish", Title = "Đề xuất đặt hàng", Icon = "bi-cart-plus", Controller = "Replenish", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing), Active = m => m.Is("Replenish") },
            new() { Key = "dock", Title = "Lịch nhận / giao hàng tại cửa kho", Icon = "bi-truck-flatbed", Controller = "Dock", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Sales), Active = m => m.Is("Dock") },
            new() { Key = "stock-abc", Title = "Phân tích ABC/XYZ tồn kho", Icon = "bi-grid-3x3", Controller = "AbcXyz", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Production), Active = m => m.Is("AbcXyz") },
            new() { Key = "stock-aging", Title = "Tuổi hàng tồn", Icon = "bi-hourglass-split", Controller = "Stock", Action = "Aging", Active = m => m.Is("Stock", "Aging") },
            new() { Key = "stock-labels", Title = "In tem mã vạch", Icon = "bi-upc", Controller = "Stock", Action = "Labels", Active = m => m.Is("Stock") && m.Action is "Labels" or "PrintLabels" },
        }},
        new() { Key = "purchase", Title = "Mua hàng", Icon = "bi-cart3", Tint = "#fff1f2", Items = new MenuItem[]
        {
            new() { Key = "pur-pricehist", Title = "Lịch sử giá", Icon = "bi-graph-up", Controller = "PurchaseCenter", Action = "PriceHistory", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Purchasing + "," + AppRoles.Warehouse), Active = m => m.Is("PurchaseCenter", "PriceHistory") },
            new() { Key = "pur-pricelist", Title = "Bảng giá mua", Icon = "bi-tags", Controller = "PurchasePricing", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Purchasing), Active = m => m.Is("PurchasePricing") },
            new() { Key = "pr", Title = "Yêu cầu mua hàng", Icon = "bi-card-checklist", Controller = "Requisitions", Active = m => m.Is("Requisitions") },
            new() { Key = "rfq", Title = "Yêu cầu báo giá (RFQ)", Icon = "bi-envelope-paper", Controller = "Rfq", Visible = u => u.InAny(AppRoles.PurchaseTeam + "," + AppRoles.Accountant + "," + AppRoles.Director), Active = m => m.Is("Rfq") },
            new() { Key = "po", Title = "Đơn mua hàng", Icon = "bi-cart-plus", Controller = "PurchaseOrders", Active = m => m.Is("PurchaseOrders") },
            new() { Key = "pur-receipts", Title = "Nhập hàng về kho", Icon = "bi-box-arrow-in-down", Controller = "PurchaseCenter", Action = "GoodsReceipts", Visible = PurV, Active = m => m.Is("PurchaseCenter", "GoodsReceipts") },
            new() { Key = "pur-invoices", Title = "Hóa đơn mua hàng", Icon = "bi-receipt", Controller = "Invoices", Route = new { direction = "Purchase", trade = "Domestic" }, Visible = u => u.SeesFinance(), Active = m => false },
            new() { Key = "suppliers", Title = "Đánh giá nhà cung cấp", Icon = "bi-award", Controller = "Suppliers", Visible = u => u.InAny(AppRoles.PurchaseTeam + "," + AppRoles.Accountant + "," + AppRoles.Director + "," + AppRoles.Quality), Active = m => m.Is("Suppliers") },
            new() { Key = "match3", Title = "Đối chiếu 3 bên", Icon = "bi-check2-square", Controller = "Procurement", Action = "Match", Visible = u => u.InAny(AppRoles.PurchaseTeam + "," + AppRoles.Accountant + "," + AppRoles.Director + "," + AppRoles.Warehouse), Active = m => m.Is("Procurement", "Match") },
            new() { Key = "landed", Title = "Chi phí mua hàng", Icon = "bi-truck", Controller = "Procurement", Action = "LandedCosts", Visible = u => u.InAny(AppRoles.PurchaseTeam + "," + AppRoles.Accountant + "," + AppRoles.Director + "," + AppRoles.Warehouse), Active = m => m.Is("Procurement", "LandedCosts") },
            new() { Key = "pur-cfg-process", Title = "Cấu hình quy trình", Icon = "bi-signpost-split", Controller = "PurchaseCenter", Action = "Process", Visible = PurV, Active = m => m.Is("PurchaseCenter", "Process") },
            new() { Key = "pur-cfg-gr", Title = "Cấu hình luồng nhập kho tự động (GR)", Icon = "bi-lightning-charge", Controller = "PurchaseCenter", Action = "AutoReceive", Visible = PurV, Active = m => m.Is("PurchaseCenter", "AutoReceive") },
            new() { Key = "pur-cfg-variance", Title = "Cấu hình tham số chênh lệch giá PR/PO", Icon = "bi-sliders", Controller = "PurchaseCenter", Action = "PriceVariance", Visible = PurV, Active = m => m.Is("PurchaseCenter", "PriceVariance") },
            new() { Key = "pur-rpt-pr", Title = "Báo cáo yêu cầu mua hàng", Icon = "bi-bar-chart", Controller = "PurchaseCenter", Action = "Requisitions", Visible = PurV, Active = m => m.Is("PurchaseCenter", "Requisitions") },
            new() { Key = "pur-rpt-journal", Title = "Nhật ký mua hàng", Icon = "bi-journal-text", Controller = "PurchaseCenter", Action = "Journal", Visible = PurV, Active = m => m.Is("PurchaseCenter", "Journal") },
            new() { Key = "pur-rpt-receipts", Title = "Báo cáo nhập hàng về kho", Icon = "bi-bar-chart", Controller = "PurchaseCenter", Action = "ReceiptReport", Visible = PurV, Active = m => m.Is("PurchaseCenter", "ReceiptReport") },
            new() { Key = "pur-rpt-exec", Title = "Báo cáo thực hiện đơn mua hàng", Icon = "bi-bar-chart", Controller = "PurchaseCenter", Action = "Execution", Visible = PurV, Active = m => m.Is("PurchaseCenter", "Execution") },
            new() { Key = "pur-rpt-payable", Title = "Báo cáo chi tiết phải trả mua hàng", Icon = "bi-cash-coin", Controller = "PurchaseCenter", Action = "PayableDetail", Visible = PurV, Active = m => m.Is("PurchaseCenter", "PayableDetail") },
            new() { Key = "pur-rpt-ledger", Title = "Sổ chi tiết mua hàng", Icon = "bi-journal-bookmark", Controller = "PurchaseCenter", Action = "Ledger", Visible = PurV, Active = m => m.Is("PurchaseCenter", "Ledger") },
            new() { Key = "pur-rpt-byitem", Title = "Mua hàng theo mặt hàng và nhà cung cấp", Icon = "bi-table", Controller = "PurchaseCenter", Action = "ByItemVendor", Visible = PurV, Active = m => m.Is("PurchaseCenter", "ByItemVendor") },
            new() { Key = "pur-rpt-stats", Title = "Thống kê giao dịch mua hàng", Icon = "bi-heart-pulse", Controller = "PurchaseCenter", Action = "Statistics", Visible = PurV, Active = m => m.Is("PurchaseCenter", "Statistics") },
            new() { Key = "pur-rpt-variance", Title = "Báo cáo chênh lệch giá PR/PO", Icon = "bi-arrow-left-right", Controller = "PurchaseCenter", Action = "Variance", Visible = PurV, Active = m => m.Is("PurchaseCenter", "Variance") },
        }},
        new() { Key = "sales", Title = "Bán hàng", Icon = "bi-bag-check", Tint = "#fdf4ff", Items = new MenuItem[]
        {
            new() { Key = "crm", Title = "CRM – khách hàng & cơ hội", Icon = "bi-bullseye", Controller = "Crm", Visible = u => u.InAny(AppRoles.SalesTeam + "," + AppRoles.Accountant + "," + AppRoles.Director), Active = m => m.Is("Crm") },
            new() { Key = "crm-service", Title = "Hỗ trợ khách hàng & bảo hành", Icon = "bi-headset", Controller = "Service", Action = "Tickets", Visible = u => u.InAny(AppRoles.SalesTeam + "," + AppRoles.Accountant + "," + AppRoles.Director), Active = m => m.Is("Service", "Tickets") || m.Is("Service", "Ticket") },
            new() { Key = "crm-campaign", Title = "Chiến dịch marketing", Icon = "bi-megaphone", Controller = "Service", Action = "Campaigns", Visible = u => u.InAny(AppRoles.SalesTeam + "," + AppRoles.Accountant + "," + AppRoles.Director), Active = m => m.Is("Service", "Campaigns") },
            new() { Key = "quotes", Title = "Báo giá bán hàng", Icon = "bi-file-earmark-text", Controller = "Quotes", Visible = u => u.InAny(AppRoles.SalesTeam + "," + AppRoles.Accountant + "," + AppRoles.Director), Active = m => m.Is("Quotes") },
            new() { Key = "so", Title = "Quản lý bán hàng", Icon = "bi-bag-check", Controller = "SalesOrders", Active = m => m.Is("SalesOrders") },
            new() { Key = "sales-types", Title = "Loại bán hàng", Icon = "bi-table", Controller = "SalesSetup", Action = "Crud", Route = new { key = "types" }, Visible = SalesV, Active = m => m.Is("SalesSetup", "Crud") && m.QIs("key", "types") },
            new() { Key = "sales-org", Title = "Cơ cấu tổ chức bán hàng", Icon = "bi-diagram-3", Controller = "SalesSetup", Action = "Crud", Route = new { key = "org" }, Visible = SalesV, Active = m => m.Is("SalesSetup", "Crud") && m.QIs("key", "org") },
            new() { Key = "sales-groups", Title = "Nhóm bán hàng", Icon = "bi-people", Controller = "SalesSetup", Action = "Crud", Route = new { key = "groups" }, Visible = SalesV, Active = m => (m.Is("SalesSetup", "Crud") && m.QIs("key", "groups")) || m.Is("SalesSetup", "GroupMembers") },
            new() { Key = "sales-customers", Title = "Danh mục khách hàng", Icon = "bi-person-badge", Controller = "Partners", Route = new { type = "customer" }, Visible = SalesV, Active = m => false },
            new() { Key = "sales-deliveries", Title = "Lệnh giao hàng", Icon = "bi-truck", Controller = "SalesCenter", Action = "Deliveries", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Warehouse), Active = m => m.Is("SalesCenter", "Deliveries") },
            new() { Key = "cod", Title = "Đối soát thu hộ (COD)", Icon = "bi-cash-coin", Controller = "Cod", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.SalesTeam + "," + AppRoles.WarehouseTeam), Active = m => m.Is("Cod") },
            new() { Key = "trips", Title = "Chuyến giao hàng", Icon = "bi-truck-front", Controller = "Trips", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.SalesTeam + "," + AppRoles.WarehouseTeam), Active = m => m.Is("Trips") },
            new() { Key = "consignment", Title = "Hàng ký gửi", Icon = "bi-boxes", Controller = "Consignment", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.SalesTeam + "," + AppRoles.WarehouseTeam), Active = m => m.Is("Consignment") },
            new() { Key = "shipments", Title = "Giao hàng & vận chuyển", Icon = "bi-truck-flatbed", Controller = "Shipments", Visible = u => u.InAny(AppRoles.SalesTeam + "," + AppRoles.WarehouseTeam + "," + AppRoles.Accountant + "," + AppRoles.Director), Active = m => m.Is("Shipments") },
            new() { Key = "pricing", Title = "Bảng giá & khuyến mại", Icon = "bi-currency-dollar", Controller = "Pricing", Visible = u => u.InAny(AppRoles.SalesTeam + "," + AppRoles.Accountant + "," + AppRoles.Director), Active = m => m.Is("Pricing") },
            new() { Key = "commission", Title = "Hoa hồng & KPI bán hàng", Icon = "bi-graph-up", Controller = "Commission", Visible = u => u.InAny(AppRoles.SalesTeam + "," + AppRoles.Accountant + "," + AppRoles.Director), Active = m => m.Is("Commission") },
            new() { Key = "price-conditions", Title = "Loại điều kiện giá", Icon = "bi-currency-dollar", Controller = "SalesSetup", Action = "Crud", Route = new { key = "conditions" }, Visible = SalesV, Active = m => m.Is("SalesSetup", "Crud") && m.QIs("key", "conditions") },
            new() { Key = "price-sources", Title = "Nguồn dữ liệu giá", Icon = "bi-database", Controller = "SalesSetup", Action = "Crud", Route = new { key = "sources" }, Visible = SalesV, Active = m => m.Is("SalesSetup", "Crud") && m.QIs("key", "sources") },
            new() { Key = "price-formulas", Title = "Thư viện công thức", Icon = "bi-calculator", Controller = "SalesSetup", Action = "Crud", Route = new { key = "formulas" }, Visible = SalesV, Active = m => m.Is("SalesSetup", "Crud") && m.QIs("key", "formulas") },
            new() { Key = "price-policies", Title = "Chính sách giá", Icon = "bi-shield-check", Controller = "SalesSetup", Action = "Crud", Route = new { key = "policies" }, Visible = SalesV, Active = m => m.Is("SalesSetup", "Crud") && m.QIs("key", "policies") },
            new() { Key = "price-standard", Title = "Bảng giá chuẩn", Icon = "bi-card-list", Controller = "SalesSetup", Action = "StandardPrices", Visible = SalesV, Active = m => m.Is("SalesSetup", "StandardPrices") },
            new() { Key = "price-discounts", Title = "Chiết khấu", Icon = "bi-percent", Controller = "SalesSetup", Action = "Discounts", Visible = SalesV, Active = m => m.Is("SalesSetup", "Discounts") },
            new() { Key = "sales-rpt-ar-item", Title = "Báo cáo công nợ phải thu theo mặt hàng", Icon = "bi-bar-chart", Controller = "SalesCenter", Action = "ReceivableByItem", Visible = SalesV, Active = m => m.Is("SalesCenter", "ReceivableByItem") },
            new() { Key = "sales-rpt-salesperson", Title = "Báo cáo doanh số theo người bán hàng", Icon = "bi-bar-chart", Controller = "SalesCenter", Action = "BySalesperson", Visible = SalesV, Active = m => m.Is("SalesCenter", "BySalesperson") },
            new() { Key = "sales-rpt-customer", Title = "Báo cáo doanh số theo khách hàng", Icon = "bi-bar-chart", Controller = "SalesCenter", Action = "ByCustomer", Visible = SalesV, Active = m => m.Is("SalesCenter", "ByCustomer") },
            new() { Key = "sales-rpt-exec", Title = "Báo cáo thực hiện đơn bán hàng", Icon = "bi-bar-chart", Controller = "SalesCenter", Action = "Execution", Visible = SalesV, Active = m => m.Is("SalesCenter", "Execution") },
        }},
        new() { Key = "mfg", Title = "Sản xuất", Icon = "bi-gear-wide-connected", Tint = "#f8fafc", Items = new MenuItem[]
        {
            new() { Key = "mo", Title = "Lệnh sản xuất", Icon = "bi-tools", Controller = "Production", Active = m => m.Is("Production") && m.Action is not ("Mrp" or "Outputs" or "Variance") },
            new() { Key = "bom", Title = "Định mức (BOM)", Icon = "bi-diagram-3", Controller = "Boms", Active = m => m.Is("Boms") },
            new() { Key = "mps", Title = "Kế hoạch tổng thể (MPS)", Icon = "bi-calendar-range", Controller = "Mps", Active = m => m.Is("Mps") },
            new() { Key = "mfg-forecast", Title = "Dự báo nhu cầu", Icon = "bi-graph-up", Controller = "Forecast", Visible = MfgFlowV, Active = m => m.Is("Forecast") },
            new() { Key = "mfg-schedule", Title = "Lập lịch theo năng lực", Icon = "bi-calendar-range", Controller = "Planning", Action = "Schedule", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production), Active = m => m.Is("Planning", "Schedule") },
            new() { Key = "mrp", Title = "Hoạch định vật tư", Icon = "bi-clipboard-data", Controller = "Production", Action = "Mrp", Active = m => m.Is("Production", "Mrp") },
            new() { Key = "mfgout", Title = "Thống kê sản lượng", Icon = "bi-bar-chart-steps", Controller = "Production", Action = "Outputs", Active = m => m.Is("Production", "Outputs") },
            new() { Key = "mfgvar", Title = "Định mức vs thực tế", Icon = "bi-arrow-left-right", Controller = "Production", Action = "Variance", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production), Active = m => m.Is("Production", "Variance") },
            new() { Key = "outsource", Title = "Gia công ngoài", Icon = "bi-box-arrow-up-right", Controller = "Outsource", Active = m => m.Is("Outsource") },
            new() { Key = "costing", Title = "Giá thành sản phẩm", Icon = "bi-calculator", Controller = "Costing", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production), Active = m => m.Is("Costing") },
            new() { Key = "mfg-ordertypes", Title = "Loại lệnh sản xuất", Icon = "bi-tags", Controller = "MfgSetup", Action = "Crud", Route = new { key = "order-types" }, Visible = MfgV, Active = m => m.Is("MfgSetup", "Crud") && m.QIs("key", "order-types") },
            new() { Key = "mfg-stationtypes", Title = "Loại trạm sản xuất", Icon = "bi-hdd-rack", Controller = "MfgSetup", Action = "Crud", Route = new { key = "station-types" }, Visible = MfgV, Active = m => m.Is("MfgSetup", "Crud") && m.QIs("key", "station-types") },
            new() { Key = "mfg-stations", Title = "Trạm sản xuất", Icon = "bi-hdd-network", Controller = "WorkCenters", Active = m => m.Is("WorkCenters") },
            new() { Key = "mfg-specs", Title = "Sản phẩm & quy cách", Icon = "bi-rulers", Controller = "MfgSetup", Action = "Specs", Visible = MfgV, Active = m => m.Is("MfgSetup", "Specs") },
            new() { Key = "mfg-operations", Title = "Công đoạn", Icon = "bi-list-ol", Controller = "MfgSetup", Action = "Crud", Route = new { key = "operations" }, Visible = MfgV, Active = m => m.Is("MfgSetup", "Crud") && m.QIs("key", "operations") },
            new() { Key = "mfg-routings", Title = "Quy trình sản xuất", Icon = "bi-signpost-split", Controller = "MfgSetup", Action = "Routings", Visible = MfgV, Active = m => m.Is("MfgSetup", "Routings") },
            new() { Key = "mfg-calendar", Title = "Lịch làm việc nhà máy", Icon = "bi-calendar3", Controller = "MfgSetup", Action = "Calendar", Visible = MfgV, Active = m => m.Is("MfgSetup", "Calendar") },
            new() { Key = "mfg-requests", Title = "Yêu cầu sản xuất", Icon = "bi-journal-plus", Controller = "MfgWorkflow", Action = "Requests", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "Requests") },
            new() { Key = "mfg-matreq", Title = "Phiếu yêu cầu xuất kho NVL / nhập kho", Icon = "bi-box-seam", Controller = "Material", Action = "Index", Visible = MatV, Active = m => m.Is("Material") },
            new() { Key = "mfg-confirm", Title = "Xác nhận sản xuất", Icon = "bi-check2-square", Controller = "MfgWorkflow", Action = "Confirmations", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "Confirmations") },
            new() { Key = "mfg-plancost", Title = "Giá thành kế hoạch", Icon = "bi-calculator", Controller = "MfgWorkflow", Action = "PlannedCost", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "PlannedCost") },
            new() { Key = "mfg-costobj", Title = "Đối tượng nhận phân bổ chi phí", Icon = "bi-bullseye", Controller = "MfgSetup", Action = "Crud", Route = new { key = "cost-objects" }, Visible = MfgV, Active = m => m.Is("MfgSetup", "Crud") && m.QIs("key", "cost-objects") },
            new() { Key = "mfg-coef", Title = "Hệ số phân bổ", Icon = "bi-percent", Controller = "MfgSetup", Action = "Crud", Route = new { key = "coefficients" }, Visible = MfgV, Active = m => m.Is("MfgSetup", "Crud") && m.QIs("key", "coefficients") },
            new() { Key = "mfg-posting", Title = "Định khoản GL dùng chung", Icon = "bi-journal-text", Controller = "PostingRules", Action = "Index", Visible = Fin, Active = m => m.Is("PostingRules") },
            new() { Key = "mfg-planned", Title = "Lệnh kế hoạch", Icon = "bi-clipboard-check", Controller = "MfgWorkflow", Action = "PlannedOrders", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "PlannedOrders") },
            new() { Key = "mfg-planparams", Title = "Tham số hoạch định", Icon = "bi-sliders", Controller = "MfgSetup", Action = "Crud", Route = new { key = "planning-params" }, Visible = MfgV, Active = m => m.Is("MfgSetup", "Crud") && m.QIs("key", "planning-params") },
            new() { Key = "mfg-rpt", Title = "Báo cáo sản xuất (MP)", Icon = "bi-bar-chart", Controller = "MfgWorkflow", Action = "Production", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "Production") },
            new() { Key = "mfg-alerts", Title = "Cảnh báo sản xuất", Icon = "bi-exclamation-triangle", Controller = "MfgWorkflow", Action = "Alerts", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "Alerts") },
            new() { Key = "mfg-planvsactual", Title = "So sánh kế hoạch – thực tế", Icon = "bi-arrow-left-right", Controller = "MfgWorkflow", Action = "PlanVsActual", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "PlanVsActual") },
            new() { Key = "mfg-capcal", Title = "Lịch năng lực", Icon = "bi-calendar-week", Controller = "MfgWorkflow", Action = "CapacityCalendar", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "CapacityCalendar") },
            new() { Key = "mfg-crews", Title = "Tổ nhân công", Icon = "bi-people", Controller = "MfgSetup", Action = "Crud", Route = new { key = "crews" }, Visible = MfgV, Active = m => (m.Is("MfgSetup", "Crud") && m.QIs("key", "crews")) || m.Is("MfgSetup", "CrewMembers") },
            new() { Key = "mfg-combos", Title = "Tổ hợp sản xuất / định mức khuôn–máy", Icon = "bi-collection", Controller = "MfgSetup", Action = "Crud", Route = new { key = "combos" }, Visible = MfgV, Active = m => m.Is("MfgSetup", "Crud") && m.QIs("key", "combos") },
            new() { Key = "mfg-capload", Title = "Tải công suất", Icon = "bi-speedometer2", Controller = "MfgWorkflow", Action = "CapacityLoad", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "CapacityLoad") },
            new() { Key = "mfg-ordercheck", Title = "Cổng kiểm tra đơn hàng", Icon = "bi-shield-check", Controller = "MfgWorkflow", Action = "OrderCheck", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "OrderCheck") },
            new() { Key = "mfg-interplant", Title = "Liên nhà máy", Icon = "bi-building-gear", Controller = "MfgWorkflow", Action = "InterPlant", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "InterPlant") },
            new() { Key = "mfg-config", Title = "Cấu hình sản xuất", Icon = "bi-gear", Controller = "MfgSetup", Action = "Config", Visible = MfgV, Active = m => m.Is("MfgSetup", "Config") },
            new() { Key = "mfg-os-recon", Title = "Hao hụt vật tư gia công ngoài", Icon = "bi-clipboard-data", Controller = "MfgWorkflow", Action = "OutsourceRecon", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "OutsourceRecon") },
            new() { Key = "mfg-wip", Title = "WIP cuối tháng & kết chuyển GL", Icon = "bi-hourglass-split", Controller = "MfgWorkflow", Action = "Wip", Visible = MfgFlowV, Active = m => m.Is("MfgWorkflow", "Wip") },
        }},
        new() { Key = "mes", Title = "MES – điều hành sản xuất", Icon = "bi-cpu", Tint = "#f0f9ff", Items = new MenuItem[]
        {
            new() { Key = "mes-status", Title = "MES – trạng thái nguồn lực", Icon = "bi-activity", Controller = "Mes", Action = "Status", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance), Active = m => m.Is("Mes") || m.Is("WorkCenters") },
            new() { Key = "mes-dispatch", Title = "MES – điều độ sản xuất", Icon = "bi-send-check", Controller = "Dispatch", Action = "Index", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance), Active = m => m.Is("Dispatch") },
            new() { Key = "mes-shop", Title = "MES – màn hình xưởng", Icon = "bi-tablet-landscape", Controller = "Shop", Action = "Index", Visible = u => u.InAny(AppRoles.ProductionTeam + "," + AppRoles.Maintenance), Active = m => m.Is("Shop") },
            new() { Key = "mes-collect", Title = "MES – thu thập dữ liệu", Icon = "bi-cpu", Controller = "Collect", Action = "Devices", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Quality), Active = m => m.Is("Collect") },
            new() { Key = "mes-material", Title = "MES – vật tư tại xưởng", Icon = "bi-box-seam", Controller = "Material", Action = "Index", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance), Active = m => m.Is("Material") },
            new() { Key = "mes-trace", Title = "MES – truy xuất nguồn gốc", Icon = "bi-diagram-3", Controller = "Trace", Action = "Index", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance + "," + AppRoles.Sales), Active = m => m.Is("Trace") },
            new() { Key = "mes-quality", Title = "MES – chất lượng & SOP", Icon = "bi-patch-check", Controller = "QcMes", Action = "Ipqc", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Quality + "," + AppRoles.Maintenance + "," + AppRoles.Warehouse), Active = m => m.Is("QcMes") || m.Is("Sop") },
            new() { Key = "mes-labor", Title = "MES – nhân công", Icon = "bi-people", Controller = "Labor", Action = "Roster", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Quality + "," + AppRoles.Maintenance), Active = m => m.Is("Labor") },
            new() { Key = "mes-andon", Title = "MES – bảng Andon", Icon = "bi-display", Controller = "Andon", Action = "Index", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance), Active = m => m.Is("Andon") },
            new() { Key = "mes-analytics", Title = "MES – phân tích hiệu suất (OEE)", Icon = "bi-graph-up-arrow", Controller = "Analytics", Action = "Oee", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance), Active = m => m.Is("Analytics") },
            new() { Key = "mes-docs", Title = "MES – tài liệu & hồ sơ lô", Icon = "bi-file-earmark-check", Controller = "Docs", Action = "Index", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance), Active = m => m.Is("Docs") || m.Is("Ebr") },
            new() { Key = "mes-maint", Title = "MES – bảo trì theo giờ chạy", Icon = "bi-tools", Controller = "MesMaint", Action = "HourPlans", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance), Active = m => m.Is("MesMaint") },
            new() { Key = "mes-integration", Title = "MES – tích hợp ERP", Icon = "bi-diagram-2", Controller = "Integration", Action = "Index", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance), Active = m => m.Is("Integration") },
        }},
        new() { Key = "maint", Title = "Bảo dưỡng thiết bị", Icon = "bi-wrench-adjustable", Tint = "#fff7ed", Items = new MenuItem[]
        {
            new() { Key = "mt-dash", Title = "Tổng quan bảo dưỡng", Icon = "bi-speedometer2", Controller = "MaintenanceReports", Action = "Index", Active = m => m.Is("MaintenanceReports", "Index") },
            new() { Key = "mt-eq", Title = "Danh mục thiết bị", Icon = "bi-hdd-rack", Controller = "Equipment", Active = m => m.Is("Equipment") && m.Action is not "Types" },
            new() { Key = "mt-types", Title = "Loại bảo dưỡng", Icon = "bi-tags", Controller = "Equipment", Action = "Types", Active = m => m.Is("Equipment", "Types") },
            new() { Key = "mt-plans", Title = "Kế hoạch bảo dưỡng", Icon = "bi-calendar2-check", Controller = "MaintenancePlans", Active = m => m.Is("MaintenancePlans") && m.Action is not "Calendar" },
            new() { Key = "mt-cal", Title = "Lịch bảo dưỡng", Icon = "bi-calendar3", Controller = "MaintenancePlans", Action = "Calendar", Active = m => m.Is("MaintenancePlans", "Calendar") },
            new() { Key = "mt-orders", Title = "Phiếu bảo dưỡng & sửa chữa", Icon = "bi-tools", Controller = "MaintenanceOrders", Active = m => m.Is("MaintenanceOrders") },
            new() { Key = "mt-history", Title = "Lịch sử & chi phí", Icon = "bi-clock-history", Controller = "MaintenanceReports", Action = "History", Active = m => m.Is("MaintenanceReports") && m.Action is "History" or "Costs" },
            new() { Key = "mt-kpi", Title = "MTBF / MTTR", Icon = "bi-graph-up-arrow", Controller = "MaintenanceReports", Action = "Kpi", Active = m => m.Is("MaintenanceReports", "Kpi") },
        }},
        new() { Key = "packaging", Title = "Bao bì & carton", Icon = "bi-box2", Tint = "#fffbeb", Items = new MenuItem[]
        {
            new() { Key = "pack-quotes", Title = "Báo giá bao bì theo quy cách", Icon = "bi-box-seam", Controller = "PackQuotes", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production), Active = m => m.Is("PackQuotes") && m.Action != "PriceWatch" },
            new() { Key = "pack-escalation", Title = "Trượt giá hợp đồng theo giá giấy", Icon = "bi-arrow-repeat", Controller = "Contracts", Action = "Escalation", Visible = SalesV, Active = m => m.Is("Contracts", "Escalation") },
            new() { Key = "pack-pricewatch", Title = "Biến động giá giấy", Icon = "bi-graph-up-arrow", Controller = "PackQuotes", Action = "PriceWatch", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production), Active = m => m.Is("PackQuotes", "PriceWatch") },
            new() { Key = "pack-tools", Title = "Khuôn bế và bản in", Icon = "bi-scissors", Controller = "PackTools", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production), Active = m => m.Is("PackTools") },
            new() { Key = "pack-papers", Title = "Giấy và kiểu sóng carton", Icon = "bi-layers", Controller = "PackSetup", Action = "Crud", Route = new { key = "papers" }, Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production + "," + AppRoles.Purchasing), Active = m => m.Is("PackSetup") },
            new() { Key = "pack-actual", Title = "Giá thành thực tế so với báo giá", Icon = "bi-graph-down-arrow", Controller = "MfgWorkflow", Action = "QuoteActual", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production), Active = m => m.Is("MfgWorkflow", "QuoteActual") },
            new() { Key = "pack-actual-cust", Title = "Lãi lỗ bao bì theo khách hàng", Icon = "bi-people", Controller = "MfgWorkflow", Action = "QuoteActualByCustomer", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production), Active = m => m.Is("MfgWorkflow", "QuoteActualByCustomer") },
            new() { Key = "pack-samples", Title = "Mẫu và chạy thử", Icon = "bi-box-seam", Controller = "PackSamples", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production + "," + AppRoles.Quality), Active = m => m.Is("PackSamples") },
            new() { Key = "pack-rollplan", Title = "Ghép đơn theo khổ cuộn", Icon = "bi-layout-split", Controller = "MfgWorkflow", Action = "RollPlan", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production), Active = m => m.Is("MfgWorkflow", "RollPlan") },
        }},
        new() { Key = "logistics", Title = "Logistics & vận tải", Icon = "bi-truck-front", Tint = "#fff7ed", Items = new MenuItem[]
        {
            new() { Key = "logi-orders", Title = "Đơn vận chuyển", Icon = "bi-box-seam", Controller = "Logistics", Visible = LogiV, Active = m => m.Is("Logistics") && m.Action is "Index" or "EditOrder" or "OrderDetails" },
            new() { Key = "logi-dispatch", Title = "Điều phối xe", Icon = "bi-kanban", Controller = "Transport", Action = "Dispatch", Visible = LogiV, Active = m => m.Is("Transport", "Dispatch") },
            new() { Key = "logi-costs", Title = "Chi phí xe & tài xế", Icon = "bi-fuel-pump", Controller = "Transport", Action = "Costs", Visible = LogiV, Active = m => m.Is("Transport", "Costs") },
            new() { Key = "logi-carriers", Title = "Nhà xe thuê ngoài", Icon = "bi-truck-flatbed", Controller = "Transport", Action = "Carriers", Visible = LogiV, Active = m => m.Is("Transport", "Carriers") },
            new() { Key = "logi-containers", Title = "Container & hải quan", Icon = "bi-box2", Controller = "Transport", Action = "Containers", Visible = LogiV, Active = m => m.Is("Transport") && m.Action is "Containers" or "Job" or "DebitNote" },
            new() { Key = "logi-rates", Title = "Bảng cước vận chuyển", Icon = "bi-currency-exchange", Controller = "Logistics", Action = "Rates", Visible = LogiV, Active = m => m.Is("Logistics", "Rates") },
            new() { Key = "logi-fleet", Title = "Đội xe: tải trọng & hạn giấy tờ", Icon = "bi-truck", Controller = "Logistics", Action = "Fleet", Visible = LogiV, Active = m => m.Is("Logistics", "Fleet") },
            new() { Key = "logi-3pl", Title = "Kho 3PL: hàng của khách", Icon = "bi-building", Controller = "Logistics", Action = "Stock", Visible = LogiV, Active = m => m.Is("Logistics", "Stock") },
            new() { Key = "logi-fees", Title = "Phí kho & hóa đơn lưu kho", Icon = "bi-cash-stack", Controller = "Logistics", Action = "Storage", Visible = LogiV, Active = m => m.Is("Logistics", "Storage") },
            new() { Key = "logi-forwarding", Title = "Lô hàng giao nhận", Icon = "bi-globe-asia-australia", Controller = "Logistics", Action = "Forwarding", Visible = LogiV, Active = m => m.Is("Logistics") && m.Action is "Forwarding" or "EditJob" },
            new() { Key = "logi-pricing", Title = "Phụ phí & giá hợp đồng", Icon = "bi-tags", Controller = "Transport", Action = "Pricing", Visible = LogiV, Active = m => m.Is("Transport", "Pricing") },
            new() { Key = "logi-cod", Title = "Thu hộ COD", Icon = "bi-wallet2", Controller = "Transport", Action = "Cod", Visible = LogiV, Active = m => m.Is("Transport", "Cod") },
            new() { Key = "logi-tpl", Title = "Lệnh kho 3PL", Icon = "bi-upc-scan", Controller = "Transport", Action = "Tpl", Visible = LogiV, Active = m => m.Is("Transport") && m.Action is "Tpl" or "TplOrder" },
            new() { Key = "logi-notices", Title = "Báo khách tự động", Icon = "bi-bell", Controller = "Transport", Action = "Notices", Visible = LogiV, Active = m => m.Is("Transport", "Notices") },
            new() { Key = "logi-reports", Title = "Báo cáo logistics", Icon = "bi-bar-chart-line", Controller = "Logistics", Action = "Reports", Visible = LogiV, Active = m => m.Is("Logistics", "Reports") },
        }},
        new() { Key = "distribution", Title = "Phân phối & bán hàng tuyến", Icon = "bi-signpost-split", Tint = "#fdf2f8", Items = new MenuItem[]
        {
            new() { Key = "dist-routes", Title = "Tuyến bán hàng", Icon = "bi-signpost-2", Controller = "Distribution", Action = "Routes", Visible = DistV, Active = m => m.Is("Distribution") && m.Action is "Routes" or "RouteDetails" },
            new() { Key = "dist-visits", Title = "Lịch viếng thăm", Icon = "bi-calendar-check", Controller = "Distribution", Action = "Visits", Visible = DistV, Active = m => m.Is("Distribution", "Visits") },
            new() { Key = "dist-promos", Title = "Khuyến mại mua X tặng Y", Icon = "bi-gift", Controller = "Distribution", Action = "FreeGoods", Visible = DistV, Active = m => m.Is("Distribution", "FreeGoods") },
            new() { Key = "dist-reports", Title = "Độ phủ & công nợ theo tuyến", Icon = "bi-bar-chart-line", Controller = "Distribution", Action = "Reports", Visible = DistV, Active = m => m.Is("Distribution", "Reports") },
        }},
        new() { Key = "construction", Title = "Xây dựng & công trình", Icon = "bi-bricks", Tint = "#fefce8", Items = new MenuItem[]
        {
            new() { Key = "con-progress", Title = "Công trình: tiến độ & lãi lỗ", Icon = "bi-speedometer2", Controller = "Construction", Visible = ConV, Active = m => m.Is("Construction", "Index") },
            new() { Key = "con-boq", Title = "Dự toán / BoQ", Icon = "bi-list-ol", Controller = "Construction", Action = "Boq", Visible = ConV, Active = m => m.Is("Construction", "Boq") },
            new() { Key = "con-accept", Title = "Nghiệm thu & thanh toán", Icon = "bi-clipboard2-check", Controller = "Construction", Action = "Acceptances", Visible = ConV, Active = m => m.Is("Construction") && m.Action is "Acceptances" or "EditAcceptance" },
            new() { Key = "con-sub", Title = "Thầu phụ", Icon = "bi-people", Controller = "Construction", Action = "Subcontracts", Visible = ConV, Active = m => m.Is("Construction", "Subcontracts") },
            new() { Key = "con-costs", Title = "Chi phí công trình", Icon = "bi-cash-coin", Controller = "Construction", Action = "Costs", Visible = ConV, Active = m => m.Is("Construction", "Costs") },
        }},
        new() { Key = "retail", Title = "Bán lẻ & chuỗi cửa hàng", Icon = "bi-shop", Tint = "#ecfeff", Items = new MenuItem[]
        {
            new() { Key = "retail-pos", Title = "Bán tại quầy", Icon = "bi-upc-scan", Controller = "Retail", Action = "Pos", Visible = RetailV, Active = m => m.Is("Retail") && m.Action is "Pos" or "Receipt" },
            new() { Key = "retail-shifts", Title = "Ca thu ngân", Icon = "bi-cash-stack", Controller = "Retail", Action = "Shifts", Visible = RetailV, Active = m => m.Is("Retail") && m.Action is "Shifts" or "ShiftDetails" },
            new() { Key = "retail-members", Title = "Thành viên & tích điểm", Icon = "bi-person-badge", Controller = "Retail", Action = "Members", Visible = RetailV, Active = m => m.Is("Retail", "Members") },
            new() { Key = "retail-stock", Title = "Tồn & điều chuyển cửa hàng", Icon = "bi-arrow-left-right", Controller = "Retail", Action = "Stock", Visible = RetailV, Active = m => m.Is("Retail", "Stock") },
            new() { Key = "retail-stores", Title = "Cửa hàng", Icon = "bi-shop-window", Controller = "Retail", Action = "Stores", Visible = RetailV, Active = m => m.Is("Retail", "Stores") },
            new() { Key = "retail-reports", Title = "Doanh số cửa hàng", Icon = "bi-graph-up", Controller = "Retail", Action = "Reports", Visible = RetailV, Active = m => m.Is("Retail", "Reports") },
        }},
        new() { Key = "food", Title = "Thực phẩm & đồ uống", Icon = "bi-egg-fried", Tint = "#fff7ed", Items = new MenuItem[]
        {
            new() { Key = "food-recall", Title = "Thu hồi sản phẩm", Icon = "bi-arrow-return-left", Controller = "Food", Action = "Recalls", Visible = FoodV, Active = m => m.Is("Food") && m.Action is "Recalls" or "RecallDetails" },
            new() { Key = "food-cold", Title = "Kho lạnh & nhiệt độ", Icon = "bi-thermometer-snow", Controller = "Food", Action = "ColdChain", Visible = FoodV, Active = m => m.Is("Food") && m.Action is "ColdChain" or "Excursion" },
            new() { Key = "food-spec", Title = "Điều kiện bảo quản", Icon = "bi-thermometer-half", Controller = "Food", Action = "StorageSpecs", Visible = FoodV, Active = m => m.Is("Food", "StorageSpecs") },
            new() { Key = "food-yield", Title = "Tỷ lệ thu hồi & phụ phẩm", Icon = "bi-percent", Controller = "Food", Action = "Yield", Visible = FoodV, Active = m => m.Is("Food", "Yield") },
        }},
        new() { Key = "services", Title = "Dịch vụ & dự án", Icon = "bi-kanban", Tint = "#f0fdf4", Items = new MenuItem[]
        {
            new() { Key = "projects", Title = "Dự án dịch vụ", Icon = "bi-kanban", Controller = "Projects", Visible = SvcV, Active = m => m.Is("Projects") && m.Action is "Index" or "Edit" or "Details" },
            new() { Key = "timesheets", Title = "Chấm giờ & duyệt giờ", Icon = "bi-stopwatch", Controller = "Projects", Action = "Timesheets", Visible = SvcV, Active = m => m.Is("Projects", "Timesheets") },
            new() { Key = "subscriptions", Title = "Hợp đồng thuê bao", Icon = "bi-arrow-repeat", Controller = "Projects", Action = "Subscriptions", Visible = SvcV, Active = m => m.Is("Projects") && m.Action is "Subscriptions" or "EditSubscription" },
            new() { Key = "project-reports", Title = "Lãi lỗ dự án & công suất", Icon = "bi-bar-chart-line", Controller = "Projects", Action = "Reports", Visible = SvcV, Active = m => m.Is("Projects", "Reports") },
        }},
        new() { Key = "hr", Title = "Nhân sự · Tiền lương", Icon = "bi-people", Tint = "#fef3c7", Items = new MenuItem[]
        {
            new() { Key = "employees", Title = "Nhân viên", Icon = "bi-person-vcard", Controller = "Payroll", Action = "Employees", Visible = HrV, Active = m => m.Is("Payroll", "Employees") || m.Is("Payroll", "EditEmployee") },
            new() { Key = "attendance", Title = "Chấm công", Icon = "bi-calendar-check", Controller = "Payroll", Action = "Attendance", Visible = HrV, Active = m => m.Is("Payroll", "Attendance") },
            new() { Key = "payroll", Title = "Bảng lương", Icon = "bi-cash-coin", Controller = "Payroll", Visible = HrV, Active = m => m.Is("Payroll") && m.Action is "Index" or "Details" or "Payslip" },
            new() { Key = "hr-contracts", Title = "Hợp đồng lao động", Icon = "bi-file-earmark-person", Controller = "Hr", Action = "Contracts", Visible = HrV, Active = m => m.Is("Hr", "Contracts") || m.Is("Hr", "Profile") },
            new() { Key = "hr-timeclock", Title = "Ca & chấm công ngày", Icon = "bi-fingerprint", Controller = "Hr", Action = "TimeClock", Visible = HrV, Active = m => m.Is("Hr", "TimeClock") || m.Is("Hr", "Shifts") },
            new() { Key = "hr-leave", Title = "Nghỉ phép", Icon = "bi-calendar-x", Controller = "Hr", Action = "Leave", Visible = HrV, Active = m => m.Is("Hr", "Leave") },
            new() { Key = "hr-comp", Title = "Thành phần lương & thưởng", Icon = "bi-sliders", Controller = "Hr", Action = "Components", Visible = HrV, Active = m => m.Is("Hr") && m.Action is "Components" or "Bonuses" },
            new() { Key = "hr-ins", Title = "Bảo hiểm & quyết toán TNCN", Icon = "bi-shield-check", Controller = "Hr", Action = "Insurance", Visible = HrV, Active = m => m.Is("Hr") && m.Action is "Insurance" or "PitFinalization" },
            new() { Key = "hr-compliance", Title = "BHXH, thuế TNCN & tạm ứng", Icon = "bi-bank", Controller = "Compliance", Action = "Pit05", Visible = HrV, Active = m => m.Is("Compliance") },
            new() { Key = "hr-talent", Title = "Tuyển dụng, KPI, đào tạo, tài sản", Icon = "bi-person-up", Controller = "Talent", Action = "Jobs", Visible = HrV, Active = m => m.Is("Talent") },
            new() { Key = "safety", Title = "An toàn lao động & PCCC", Icon = "bi-shield-exclamation", Controller = "Safety", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Hr), Active = m => m.Is("Safety") },
            new() { Key = "expenses", Title = "Chi phí & hoàn ứng nhân viên", Icon = "bi-receipt", Controller = "Expenses", Active = m => m.Is("Expenses") },
        }},
        new() { Key = "quality", Title = "Quản lý chất lượng", Icon = "bi-patch-check", Tint = "#ecfeff", Items = new MenuItem[]
        {
            new() { Key = "qc-inspections", Title = "Phiếu kiểm tra (KCS)", Icon = "bi-clipboard-check", Controller = "QcInspections", Active = m => m.Is("QcInspections") },
            new() { Key = "qc-ncrs", Title = "Xử lý hàng không đạt (NCR)", Icon = "bi-exclamation-octagon", Controller = "QcNcrs", Active = m => m.Is("QcNcrs") },
            new() { Key = "qc-plans", Title = "Kế hoạch & tiêu chí kiểm tra", Icon = "bi-list-check", Controller = "QcPlans", Active = m => m.Is("QcPlans") },
            new() { Key = "qc-reports", Title = "Báo cáo chất lượng", Icon = "bi-bar-chart-line", Controller = "QcReports", Active = m => m.Is("QcReports") },
            new() { Key = "pack-complaints", Title = "Khiếu nại chất lượng", Icon = "bi-exclamation-octagon", Controller = "Complaints", Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production + "," + AppRoles.Quality), Active = m => m.Is("Complaints") },
        }},
        new() { Key = "reportcenter", Title = "Báo cáo", Icon = "bi-bar-chart-line", Tint = "#eff6ff", Items = new MenuItem[]
        {
            new() { Key = "report-dashboard", Title = "Dashboard widget", Icon = "bi-columns-gap", Controller = "Dashboard", Active = m => m.Is("Dashboard") },
            new() { Key = "report-center", Title = "Trung tâm báo cáo", Icon = "bi-grid-1x2", Controller = "ReportCenter", Active = m => m.Is("ReportCenter") },
            new() { Key = "report-dynamic", Title = "Báo cáo động", Icon = "bi-magic", Controller = "DynamicReports", Active = m => m.Is("DynamicReports") },
            new() { Key = "report-exec", Title = "Dashboard điều hành", Icon = "bi-speedometer2", Controller = "Executive", Visible = Fin, Active = m => m.Is("Executive") },
            new() { Key = "report-sched", Title = "Lịch gửi báo cáo email", Icon = "bi-envelope-paper", Controller = "ReportSchedules", Visible = Fin, Active = m => m.Is("ReportSchedules") },
            new() { Key = "report-alerts", Title = "Cảnh báo tự động", Icon = "bi-bell", Controller = "Alerts", Active = m => m.Is("Alerts") },
            new() { Key = "report-gj", Title = "Sổ nhật ký chung", Icon = "bi-journal-text", Controller = "StandardReports", Action = "GeneralJournal", Visible = Fin, Active = m => m.Is("StandardReports", "GeneralJournal") },
            new() { Key = "report-cf", Title = "Lưu chuyển tiền tệ", Icon = "bi-cash-stack", Controller = "StandardReports", Action = "CashFlowStatement", Visible = Fin, Active = m => m.Is("StandardReports", "CashFlowStatement") },
            new() { Key = "report-nxt", Title = "Nhập – xuất – tồn kho", Icon = "bi-arrow-left-right", Controller = "StandardReports", Action = "StockSummary",
                    Visible = u => u.InAny(AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Production), Active = m => m.Is("StandardReports", "StockSummary") },
        }},
        new() { Key = "catalogs", Title = "Danh mục", Icon = "bi-collection", Tint = "#f5f3ff", Items = new MenuItem[]
        {
            new() { Key = "items", Title = "Hàng hóa, vật tư", Icon = "bi-tags", Controller = "Items", Active = m => m.Is("Items") && m.Action != "Groups" },
            new() { Key = "item-groups", Title = "Nhóm hàng", Icon = "bi-collection", Controller = "Items", Action = "Groups", Active = m => m.Is("Items", "Groups") },
            new() { Key = "customers", Title = "Khách hàng", Icon = "bi-person-badge", Controller = "Partners", Route = new { type = "customer" },
                    Active = m => m.Is("Partners") && (m.QIs("type", "customer") || m.Q("type") == "") },
            new() { Key = "vendors", Title = "Nhà cung cấp", Icon = "bi-truck", Controller = "Partners", Route = new { type = "vendor" }, Active = m => m.Is("Partners") && m.QIs("type", "vendor") },
            new() { Key = "warehouses", Title = "Kho hàng", Icon = "bi-houses", Controller = "Inventory", Action = "Warehouses", Active = m => m.Is("Inventory", "Warehouses") },
            new() { Key = "accounts", Title = "Hệ thống tài khoản", Icon = "bi-list-columns-reverse", Controller = "Accounts", Visible = Fin, Active = m => m.Is("Accounts") },
            new() { Key = "asset-cats", Title = "Nhóm tài sản cố định", Icon = "bi-buildings", Controller = "AssetCategories", Visible = Fin, Active = m => m.Is("AssetCategories") },
            new() { Key = "units", Title = "Đơn vị tính", Icon = "bi-rulers", Controller = "Catalogs", Route = new { type = "Unit" }, Active = m => m.Is("Catalogs") && (m.QIs("type", "Unit") || m.Q("type") == "") },
            new() { Key = "depts", Title = "Phòng ban / bộ phận", Icon = "bi-diagram-2", Controller = "Catalogs", Route = new { type = "Department" }, Active = m => m.Is("Catalogs") && m.QIs("type", "Department") },
            new() { Key = "import", Title = "Nhập danh mục từ Excel", Icon = "bi-file-earmark-arrow-up", Controller = "Import", Active = m => m.Is("Import") },
            new() { Key = "opening-balance", Title = "Nạp số dư đầu kỳ", Icon = "bi-box-arrow-in-down", Controller = "OpeningBalance", Visible = u => u.InAny(AppRoles.Accounting), Active = m => m.Is("OpeningBalance") },
        }},
        new() { Key = "system", Title = "Hệ thống", Icon = "bi-shield-lock", Tint = "#f1f5f9", Items = new MenuItem[]
        {
            new() { Key = "doc-templates", Title = "Mẫu Word & Merge Field", Icon = "bi-file-earmark-word", Controller = "DocTemplates", Visible = u => u.Identity?.IsAuthenticated == true, Active = m => m.Is("DocTemplates") },
            new() { Key = "licenses", Title = "Hồ sơ pháp lý & giấy phép", Icon = "bi-file-earmark-text", Controller = "Licenses", Visible = u => u.InAny(AppRoles.FinanceView), Active = m => m.Is("Licenses") },
            new() { Key = "help", Title = "Hướng dẫn sử dụng", Icon = "bi-question-circle", Controller = "Help", Active = m => m.Is("Help") },
            new() { Key = "approvals", Title = "Duyệt chứng từ", Icon = "bi-check2-circle", Controller = "Approvals", Active = m => m.Is("Approvals") },
            new() { Key = "approval-extras", Title = "Ủy quyền & hạn duyệt", Icon = "bi-person-check", Controller = "ApprovalExtras", Active = m => m.Is("ApprovalExtras") },
            new() { Key = "users", Title = "Người dùng & phân quyền", Icon = "bi-person-gear", Controller = "Users", Visible = Admin, Active = m => m.Is("Users") },
            new() { Key = "security", Title = "Chính sách bảo mật", Icon = "bi-shield-lock", Controller = "Security", Visible = Admin, Active = m => m.Is("Security") },
            new() { Key = "permissions", Title = "Ma trận phân quyền", Icon = "bi-grid-3x3-gap", Controller = "Org", Action = "Permissions", Visible = u => u.InAny(AppRoles.Admin + "," + AppRoles.Director), Active = m => m.Is("Org", "Permissions") },
            new() { Key = "org", Title = "Công ty & chi nhánh", Icon = "bi-buildings", Controller = "Org", Visible = Fin, Active = m => m.Is("Org", "Index") },
            new() { Key = "audit", Title = "Nhật ký thao tác", Icon = "bi-clock-history", Controller = "Audit", Visible = u => u.InAny(AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant), Active = m => m.Is("Audit") },
            new() { Key = "backup", Title = "Sao lưu dữ liệu", Icon = "bi-database-down", Controller = "Backup", Visible = u => u.IsAdmin(), Active = m => m.Is("Backup") },
            new() { Key = "channels", Title = "Kênh thông báo (Teams, Zalo)", Icon = "bi-send", Controller = "Notifications", Action = "Channels", Visible = u => u.IsAdmin(), Active = m => m.Is("Notifications", "Channels") },
            new() { Key = "schema", Title = "Phiên bản cơ sở dữ liệu", Icon = "bi-layers", Controller = "Schema", Visible = u => u.IsAdmin(), Active = m => m.Is("Schema") },
            new() { Key = "settings", Title = "Tham số hệ thống", Icon = "bi-gear", Controller = "Settings", Visible = Fin, Active = m => m.Is("Settings", "Index") },
            new() { Key = "api", Title = "Kết nối API & thiết bị", Icon = "bi-plug", Controller = "Settings", Action = "Api", Visible = Admin, Active = m => m.Is("Settings", "Api") },
            new() { Key = "scenarios", Title = "Kịch bản nghiệp vụ", Icon = "bi-signpost-split", Controller = "Scenarios", Active = m => m.Is("Scenarios") },
            new() { Key = "ui", Title = "Cấu hình giao diện", Icon = "bi-palette", Controller = "Preferences", Active = m => m.Is("Preferences") },
        }},
    };

    /// <param name="hidden">Mục bị cấm theo ghi đè quyền (PermissionService.DeniedKeysAsync)</param>
    public static IEnumerable<MenuItem> VisibleItems(MenuGroup g, ClaimsPrincipal u, ISet<string>? hidden = null) => g.Items.Where(i => (i.Visible == null || i.Visible(u)) && (hidden == null || !hidden.Contains(i.Key)));

    public static IEnumerable<(MenuGroup Group, MenuItem[] Items)> VisibleGroups(ClaimsPrincipal u, ISet<string>? hidden = null) =>
        Groups.Select(g => (g, VisibleItems(g, u, hidden).ToArray())).Where(x => x.Item2.Length > 0);

    /// <summary>Các phân hệ nhìn thấy được, gom theo khối nghiệp vụ; khối không còn phân hệ nào thì bỏ qua</summary>
    public static IEnumerable<(MenuArea Area, (MenuGroup Group, MenuItem[] Items)[] Groups)> VisibleAreas(ClaimsPrincipal u, ISet<string>? hidden = null)
    {
        var groups = VisibleGroups(u, hidden).ToDictionary(x => x.Group.Key);
        return Areas.Select(a => (a, a.Groups.Where(groups.ContainsKey).Select(k => groups[k]).ToArray())).Where(x => x.Item2.Length > 0);
    }

    public static MenuItem? FindActive(MenuContext ctx) =>
        Home.Active(ctx) ? Home : Groups.SelectMany(g => g.Items).FirstOrDefault(i => i.Active(ctx));

    public static MenuContext Context(Microsoft.AspNetCore.Mvc.Rendering.ViewContext vc) => new()
    {
        Controller = vc.RouteData.Values["controller"]?.ToString() ?? "",
        Action = vc.RouteData.Values["action"]?.ToString() ?? "",
        Query = vc.HttpContext.Request.Query
    };
}
