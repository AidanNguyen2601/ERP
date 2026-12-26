using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Một liên kết trong bước kịch bản: chứng từ mẫu (đậm) hoặc lối tắt thao tác (nét đứt)</summary>
public record ScChip(string Text, string? Sub, string Url, bool IsAction = false);
/// <summary>Một bước: ai làm (vai trò → tài khoản nên đăng nhập), làm gì, mở chứng từ nào</summary>
public record ScStep(string Title, string Desc, AppRoleRef[] Roles, List<ScChip> Chips);
public record AppRoleRef(string Role, string? Username, string Label);
public record ScFlow(string Key, string Title, string Icon, string Intro, List<ScStep> Steps);
public record DemoAccount(string Username, string FullName, string Role, string Department);

/// <summary>Kịch bản nghiệp vụ: các luồng chính từng bước, gắn với chứng từ mẫu đang có trong hệ thống</summary>
public class ScenariosController : ErpControllerBase
{
    public const string SamplePassword = "Abc@123";
    private readonly IPasswordHasher<AppUser> _hasher;
    private readonly ErpSettings _cfg;
    private Dictionary<string, string> _userByRole = new();

    public ScenariosController(ErpDbContext db, IPasswordHasher<AppUser> hasher, IOptions<ErpSettings> cfg) : base(db)
    { _hasher = hasher; _cfg = cfg.Value; }

    public async Task<IActionResult> Index()
    {
        var users = await Db.Users.Where(u => u.IsActive).OrderBy(u => u.Id).ToListAsync();
        _userByRole = users.GroupBy(u => u.Role).ToDictionary(g => g.Key, g => g.First().Username);
        var flows = new List<ScFlow>
        {
            await PurchaseAsync(), await SalesAsync(), await ProductionAsync(), await QualityAsync(),
            await InventoryAsync(), await AssetsAsync(), await AccountingAsync(), await CashAsync(), CustomizeFlow(),
            CrmFlow(), HrPayrollFlow(), MesFlow(), MaintenanceFlow(), TaxFlow(), ReportsFlow(), TalentFlow(), AdminFlow(), ServiceFlow(), LogisticsFlow(), ConstructionFlow(), DistributionFlow(), FoodFlow(), RetailFlow(), PackagingFlow()
        };
        ViewBag.Flows = flows;
        // Chỉ liệt kê tài khoản còn dùng mật khẩu mẫu (đã đổi mật khẩu thì không hiển thị)
        ViewBag.Demo = users.Where(u => _hasher.VerifyHashedPassword(u, u.PasswordHash, SamplePassword) != PasswordVerificationResult.Failed)
            .Select(u => new DemoAccount(u.Username, u.FullName, u.Role, u.Department)).ToList();
        ViewBag.SamplePassword = SamplePassword;
        return View();
    }

    // ------------------------------------------------------------------ Tiện ích dựng bước
    private AppRoleRef[] R(params string[] roles) => roles.Select(r => new AppRoleRef(r, _userByRole.GetValueOrDefault(r), AppRoles.DisplayName(r))).ToArray();
    private static ScChip A(string text, string? url) => new(text, null, url ?? "#", true);
    private string U(string action, string controller, object? route = null) => Url.Action(action, controller, route) ?? "#";
    private static List<ScChip> Chips(params IEnumerable<ScChip>[] groups) => groups.SelectMany(g => g).ToList();
    private ScChip Doc(string action, string controller, int id, string number, string? sub) => new(number, sub, U(action, controller, new { id }));

    private async Task<List<ScChip>> PosAsync(params PoStatus[] st) =>
        (await Db.PurchaseOrders.Include(p => p.Vendor).Where(p => st.Contains(p.Status)).OrderByDescending(p => p.Date).ThenByDescending(p => p.Id).Take(3).ToListAsync())
        .Select(p => Doc("Details", "PurchaseOrders", p.Id, p.Number, p.Vendor?.Name)).ToList();
    private async Task<List<ScChip>> SosAsync(params SoStatus[] st) =>
        (await Db.SalesOrders.Include(p => p.Customer).Where(p => st.Contains(p.Status)).OrderByDescending(p => p.Date).ThenByDescending(p => p.Id).Take(3).ToListAsync())
        .Select(p => Doc("Details", "SalesOrders", p.Id, p.Number, p.Customer?.Name)).ToList();
    private async Task<List<ScChip>> MosAsync(params ProductionStatus[] st) =>
        (await Db.ProductionOrders.Include(p => p.Item).Where(p => st.Contains(p.Status)).OrderByDescending(p => p.Id).Take(3).ToListAsync())
        .Select(p => Doc("Details", "Production", p.Id, p.Number, p.Item?.Name)).ToList();
    private async Task<List<ScChip>> InvoicesAsync(InvoiceDirection dir, params InvoiceStatus[] st) =>
        (await Db.Invoices.Include(p => p.Partner).Where(p => p.Direction == dir && st.Contains(p.Status)).OrderByDescending(p => p.Date).ThenByDescending(p => p.Id).Take(3).ToListAsync())
        .Select(p => Doc("Details", "Invoices", p.Id, p.InvoiceNo ?? p.Number, p.Partner?.Name)).ToList();
    private async Task<List<ScChip>> OpenInvoicesAsync(InvoiceDirection dir) =>
        (await Db.Invoices.Include(p => p.Partner).Where(p => p.Direction == dir && p.Status == InvoiceStatus.Issued && p.Total > p.PaidAmount)
            .OrderBy(p => p.DueDate).Take(3).ToListAsync())
        .Select(p => Doc("Details", "Invoices", p.Id, p.InvoiceNo ?? p.Number, $"{p.Partner?.Name} · còn nợ {p.Outstanding.ToShortMoney()}")).ToList();
    private async Task<List<ScChip>> InvDocsAsync(InvDocType type, params DocOrigin[] origins) =>
        (await Db.InventoryDocs.Include(p => p.Warehouse).Where(p => p.Type == type && (origins.Length == 0 || origins.Contains(p.Origin)))
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.Id).Take(3).ToListAsync())
        .Select(p => Doc("Details", "Inventory", p.Id, p.Number, p.Warehouse?.Name)).ToList();
    private async Task<List<ScChip>> InspectionsAsync(QcStage? stage, QcStatus status, params QcResult[] results) =>
        (await Db.QcInspections.Include(p => p.Item).Where(p => p.Status == status && (stage == null || p.Stage == stage) && (results.Length == 0 || results.Contains(p.Result)))
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.Id).Take(3).ToListAsync())
        .Select(p => Doc("Details", "QcInspections", p.Id, p.Number, p.Item?.Name)).ToList();
    private async Task<List<ScChip>> NcrsAsync(NcrStatus status, params NcrDisposition[] disp) =>
        (await Db.QcNonconformances.Include(p => p.Item).Where(p => p.Status == status && (disp.Length == 0 || disp.Contains(p.Disposition)))
            .OrderBy(p => p.DueDate).Take(3).ToListAsync())
        .Select(p => Doc("Details", "QcNcrs", p.Id, p.Number, $"{p.Item?.Name} × {p.Quantity.ToQty()}")).ToList();
    private async Task<List<ScChip>> VouchersAsync(CashVoucherType type, CashPurpose? purpose = null) =>
        (await Db.CashVouchers.Include(p => p.Partner).Where(p => p.Type == type && p.Status == DocStatus.Posted && (purpose == null || p.Purpose == purpose)).OrderByDescending(p => p.Date).ThenByDescending(p => p.Id).Take(3).ToListAsync())
        .Select(p => Doc("Details", "Cash", p.Id, p.Number, p.Partner?.Name ?? p.Description)).ToList();

    // ------------------------------------------------------------------ 1. Mua hàng
    private async Task<ScFlow> PurchaseAsync() => new("purchase", "1. Mua hàng → nhập kho → hóa đơn → thanh toán", "bi-cart-plus",
        $"Đơn mua từ {_cfg.PoApprovalThreshold.ToMoney()} đ trở lên phải Ban Giám đốc duyệt, dưới ngưỡng tự duyệt. Hàng về kho được kiểm tra chất lượng đầu vào, sau đó lập hóa đơn mua theo số lượng đã nhận và thanh toán nhà cung cấp.",
        new List<ScStep>
        {
            new("Lập đơn mua", "Chọn nhà cung cấp, kho nhận, dòng hàng, đơn giá, VAT; gửi duyệt. Có thể tạo nhanh từ Hoạch định vật tư (MRP) khi thiếu NVL.", R(AppRoles.Purchasing),
                Chips(await PosAsync(PoStatus.Draft), new[] { A("Tạo đơn mua mới", U("Create", "PurchaseOrders")), A("Nhà cung cấp", U("Index", "Partners", new { type = "vendor" })), A("Hoạch định vật tư", U("Mrp", "Production")) })),
            new("Duyệt đơn vượt ngưỡng", "Ban Giám đốc xem đơn chờ duyệt và duyệt hoặc trả lại; người duyệt được ghi nhận trên đơn.", R(AppRoles.Director),
                Chips(await PosAsync(PoStatus.PendingApproval), new[] { A("Đơn chờ duyệt", U("Index", "PurchaseOrders", new { status = "PendingApproval" })) })),
            new("Nhận hàng & kiểm tra đầu vào", "Thủ kho nhận hàng nhiều đợt → tự lập phiếu nhập kho, hạch toán Nợ 15x / Có 331, cập nhật giá vốn bình quân. QC lập phiếu kiểm tra đầu vào theo kế hoạch của mặt hàng.", R(AppRoles.Warehouse, AppRoles.Quality),
                Chips(await PosAsync(PoStatus.Approved, PoStatus.PartiallyReceived), await InspectionsAsync(QcStage.Incoming, QcStatus.Draft), new[] { A("Phiếu kiểm tra đầu vào", U("Index", "QcInspections", new { stage = "Incoming" })) })),
            new("Hóa đơn mua", "Kế toán lập hóa đơn mua từ phần đã nhận; hệ thống chặn trùng số hóa đơn của cùng nhà cung cấp. Hạch toán Nợ 1331 / Có 331.", R(AppRoles.Accountant),
                Chips(await PosAsync(PoStatus.Received), await InvoicesAsync(InvoiceDirection.Purchase, InvoiceStatus.Draft), new[] { A("Hóa đơn mua vào", U("Index", "Invoices", new { direction = "Purchase" })) })),
            new("Thanh toán nhà cung cấp", "Lập phiếu chi: hệ thống tự cấn trừ công nợ theo hóa đơn (FIFO theo hạn), chặn chi vượt số dư quỹ.", R(AppRoles.Accountant),
                Chips(await OpenInvoicesAsync(InvoiceDirection.Purchase), await VouchersAsync(CashVoucherType.Payment, CashPurpose.VendorPayment), new[] { A("Công nợ phải trả", U("Index", "Debts", new { kind = "ap" })), A("Lập phiếu chi", U("Create", "Cash", new { type = "Payment" })) })),
            new("Bảng giá mua & lịch sử giá", "Khai báo bảng giá mua theo nhà cung cấp; mọi lần đổi giá được lưu lịch sử để so sánh khi đàm phán.", R(AppRoles.Purchasing),
                Chips(new[] { A("Bảng giá mua", U("Index", "PurchasePricing")), A("Lịch sử giá", U("PriceHistory", "PurchaseCenter")) })),
            new("Nhập hàng về kho & cấu hình quy trình", "Theo dõi các phiếu nhập từ đơn mua; cấu hình quy trình, luồng nhập kho tự động (GR) và ngưỡng chênh lệch giá giữa đề nghị mua và đơn mua.", R(AppRoles.Purchasing, AppRoles.Warehouse),
                Chips(new[] { A("Nhập hàng về kho", U("GoodsReceipts", "PurchaseCenter")), A("Cấu hình quy trình", U("Process", "PurchaseCenter")), A("Luồng nhập kho tự động", U("AutoReceive", "PurchaseCenter")), A("Chênh lệch giá PR/PO", U("PriceVariance", "PurchaseCenter")) })),
            new("Báo cáo mua hàng", "Báo cáo yêu cầu mua, thực hiện đơn mua, phải trả, sổ chi tiết, mua theo mặt hàng / nhà cung cấp và chênh lệch giá PR/PO; xuất Excel.", R(AppRoles.Purchasing, AppRoles.Accountant),
                Chips(new[] { A("Báo cáo yêu cầu mua hàng", U("Requisitions", "PurchaseCenter")), A("Chênh lệch giá PR/PO", U("Variance", "PurchaseCenter")) })),
            new("Giá khung và hạn mức theo hợp đồng", "Khai báo giá khung và hạn mức số lượng trong hợp đồng; đơn gắn hợp đồng tự lấy giá khung và bị chặn khi sai giá hoặc vượt hạn mức.", R(AppRoles.Purchasing),
                Chips(new[] { A("Danh sách hợp đồng", U("Index", "Contracts")) })),
            new("Đề xuất đặt hàng", "Từ điểm đặt hàng làm tròn theo MOQ và bội số, gợi ý nhà cung cấp theo bảng giá, xếp hạng và thời gian giao, rồi lập đơn mua nháp theo từng nhà cung cấp.", R(AppRoles.Purchasing),
                Chips(new[] { A("Đề xuất đặt hàng", U("Index", "Replenish")), A("Tồn kho an toàn", U("Reorder", "Planning")) })),
            new("Đánh giá nhà cung cấp", "Điểm chất lượng, giao hàng (kèm xe đến đúng giờ) và giá điền sẵn từ dữ liệu thật; chấm điểm tự động cả loạt và cập nhật xếp hạng dùng khi gợi ý nhà cung cấp.", R(AppRoles.Purchasing, AppRoles.Director),
                Chips(new[] { A("Đánh giá nhà cung cấp", U("Index", "Suppliers")) })),
        });

    // ------------------------------------------------------------------ 2. Bán hàng
    private async Task<ScFlow> SalesAsync() => new("sales", "2. Bán hàng → giao hàng → hóa đơn → thu tiền", "bi-bag-check",
        "Đơn bán kiểm tra hạn mức công nợ khi xác nhận (vượt hạn mức cần Ban Giám đốc duyệt), giao hàng nhiều đợt, hạch toán giá vốn khi xuất kho và doanh thu khi phát hành hóa đơn.",
        new List<ScStep>
        {
            new("Lập đơn bán", "Chọn khách hàng, kho xuất, mặt hàng, chiết khấu, VAT từng dòng.", R(AppRoles.Sales),
                Chips(await SosAsync(SoStatus.Draft), new[] { A("Tạo đơn bán mới", U("Create", "SalesOrders")), A("Khách hàng", U("Index", "Partners", new { type = "customer" })) })),
            new("Xác nhận & kiểm tra hạn mức công nợ", "Dư nợ + đơn đang mở + đơn này vượt hạn mức thì chỉ Ban Giám đốc xác nhận được; người duyệt vượt hạn mức được ghi trên đơn.", R(AppRoles.Sales, AppRoles.Director),
                Chips(await SosAsync(SoStatus.Draft), new[] { A("Danh sách đơn bán", U("Index", "SalesOrders")) })),
            new("Kiểm tra trước giao & xuất kho", "Thủ kho giao hàng theo từng đợt → phiếu xuất kho, hạch toán Nợ 632 / Có 15x theo giá bình quân; QC kiểm tra lô trước khi giao.", R(AppRoles.Warehouse, AppRoles.Quality),
                Chips(await SosAsync(SoStatus.Confirmed, SoStatus.PartiallyDelivered), await InvDocsAsync(InvDocType.Issue, DocOrigin.Sales), new[] { A("Kiểm tra trước giao", U("Index", "QcInspections", new { stage = "Outgoing" })) })),
            new("Hóa đơn bán", "Kế toán lập hóa đơn cho phần đã giao, phát hành tự cấp số theo ký hiệu. Hạch toán Nợ 131 / Có 511, 33311.", R(AppRoles.Accountant),
                Chips(await SosAsync(SoStatus.Delivered), await InvoicesAsync(InvoiceDirection.Sales, InvoiceStatus.Draft), new[] { A("Hóa đơn bán ra", U("Index", "Invoices", new { direction = "Sales" })) })),
            new("Thu tiền & theo dõi công nợ", "Lập phiếu thu, tự cấn trừ hóa đơn; theo dõi tuổi nợ phải thu.", R(AppRoles.Accountant),
                Chips(await OpenInvoicesAsync(InvoiceDirection.Sales), await VouchersAsync(CashVoucherType.Receipt, CashPurpose.CustomerReceipt), new[] { A("Công nợ phải thu", U("Index", "Debts", new { kind = "ar" })), A("Tuổi nợ", U("Aging", "Debts", new { kind = "ar" })) })),
            new("Thiết lập bán hàng & chính sách giá", "Khai báo loại bán hàng, cơ cấu tổ chức và nhóm bán hàng; loại điều kiện giá, nguồn giá, công thức giá, chính sách giá, bảng giá chuẩn và chiết khấu để đơn bán tự lấy giá.", R(AppRoles.Sales),
                Chips(new[] { A("Loại bán hàng", U("Crud", "SalesSetup", new { key = "types" })), A("Nhóm bán hàng", U("Crud", "SalesSetup", new { key = "groups" })), A("Công thức giá", U("Crud", "SalesSetup", new { key = "formulas" })), A("Chính sách giá", U("Crud", "SalesSetup", new { key = "policies" })), A("Bảng giá chuẩn", U("StandardPrices", "SalesSetup")), A("Chiết khấu", U("Discounts", "SalesSetup")) })),
            new("Lệnh giao hàng & báo cáo bán hàng", "Theo dõi lệnh giao hàng từ đơn bán; báo cáo công nợ phải thu theo mặt hàng, doanh số theo người bán / khách hàng và thực hiện đơn bán.", R(AppRoles.Sales, AppRoles.Accountant),
                Chips(new[] { A("Lệnh giao hàng", U("Deliveries", "SalesCenter")), A("Doanh số theo người bán", U("BySalesperson", "SalesCenter")), A("Doanh số theo khách hàng", U("ByCustomer", "SalesCenter")), A("Thực hiện đơn bán", U("Execution", "SalesCenter")) })),
            new("Giá khung và hạn mức theo hợp đồng", "Khai báo giá khung và hạn mức số lượng trong hợp đồng; đơn gắn hợp đồng tự lấy giá khung và bị chặn khi sai giá hoặc vượt hạn mức.", R(AppRoles.Sales),
                Chips(new[] { A("Danh sách hợp đồng", U("Index", "Contracts")) })),
            new("Chuyến giao hàng", "Gom vận đơn lên xe theo tuyến, chọn xe đủ tải, tính cước dự kiến; hoàn thành chuyến để chia cước thực tế vào từng vận đơn và đối chiếu cước.", R(AppRoles.Warehouse, AppRoles.Sales),
                Chips(new[] { A("Chuyến giao hàng", U("Index", "Trips")), A("Xe giao hàng", U("Vehicles", "Trips")) })),
            new("Hàng ký gửi", "Gửi hàng ký gửi cho khách hoặc đại lý (chuyển kho, chưa ghi doanh thu); khách báo bán thì lập đơn bán và hóa đơn nháp; nhận lại hàng còn dư; theo dõi hàng nằm lâu.", R(AppRoles.Sales, AppRoles.Warehouse),
                Chips(new[] { A("Hàng ký gửi", U("Index", "Consignment")) })),
            new("Thu nợ & hẹn thanh toán", "Danh sách khách quá hạn theo ưu tiên, ghi lần nhắc nợ và hẹn thanh toán, gửi email nhắc nợ, thống kê tỷ lệ giữ hẹn.", R(AppRoles.Sales, AppRoles.Accountant),
                Chips(new[] { A("Thu nợ", U("Index", "Collections")), A("Thống kê giữ hẹn", U("Report", "Collections")) })),
            new("Chiết khấu doanh số cuối kỳ", "Khai chương trình chiết khấu theo bậc quý hoặc năm, tính chiết khấu, trích trước (Nợ 521 / Có 3388), khi chi trả đảo khoản trích trước và lập hóa đơn điều chỉnh giảm.", R(AppRoles.Accountant),
                Chips(new[] { A("Chiết khấu doanh số", U("Index", "Rebates")), A("Thêm chương trình", U("Program", "Rebates")) })),
            new("Đối chiếu công nợ khách hàng", "Lập biên bản cuối kỳ cho từng khách còn số dư, gửi email kèm liên kết xác nhận, ghi nhận khách đồng ý hoặc báo chênh lệch, xử lý chênh lệch, in biên bản.", R(AppRoles.Accountant),
                Chips(new[] { A("Đối chiếu công nợ", U("Index", "DebtConfirm")) })),
        });

    // ------------------------------------------------------------------ 3. Sản xuất
    private async Task<ScFlow> ProductionAsync() => new("production", "3. Định mức → lệnh sản xuất → giá thành", "bi-gear-wide-connected",
        "Từ định mức NVL (BOM) lập lệnh sản xuất, xuất nguyên vật liệu, hoàn thành nhập kho thành phẩm theo giá thành thực tế (NVL + nhân công + sản xuất chung).",
        new List<ScStep>
        {
            new("Định mức nguyên vật liệu (BOM)", "Khai báo NVL, % hao hụt, nhân công và chi phí SXC định mức; hệ thống tính giá thành định mức và biên lãi gộp.", R(AppRoles.Production),
                Chips((await Db.Boms.Include(b => b.FinishedItem).Where(b => b.IsActive).OrderBy(b => b.Code).Take(3).ToListAsync()).Select(b => Doc("Details", "Boms", b.Id, b.Code, b.FinishedItem?.Name)), new[] { A("Danh sách định mức", U("Index", "Boms")) })),
            new("Hoạch định vật tư (MRP)", "Nhu cầu NVL − tồn kho − hàng đang mua = số cần mua; tạo đơn mua nháp một chạm.", R(AppRoles.Production, AppRoles.Purchasing),
                Chips(new[] { A("Hoạch định vật tư", U("Mrp", "Production")) })),
            new("Lập & phát lệnh sản xuất", "Chọn định mức, số lượng, kho NVL / kho thành phẩm; phát lệnh để cho phép xuất vật tư.", R(AppRoles.Production),
                Chips(await MosAsync(ProductionStatus.Draft, ProductionStatus.Released), new[] { A("Lập lệnh sản xuất", U("Create", "Production")) })),
            new("Xuất nguyên vật liệu & kiểm tra công đoạn", "Thủ kho xuất đủ NVL theo định mức (Nợ 154 / Có 152). QC kiểm tra giữa quy trình, ví dụ sau công đoạn sơn.", R(AppRoles.Warehouse, AppRoles.Quality),
                Chips(await MosAsync(ProductionStatus.InProgress), await InspectionsAsync(QcStage.InProcess, QcStatus.Completed))),
            new("Hoàn thành & kiểm tra thành phẩm", "Nhập số lượng hoàn thành, nhân công, SXC thực tế → kết chuyển vào 154, nhập kho thành phẩm Nợ 155 / Có 154, tính giá thành đơn vị.", R(AppRoles.Production, AppRoles.Quality),
                Chips(await MosAsync(ProductionStatus.Completed), await InspectionsAsync(QcStage.Final, QcStatus.Completed))),
            new("Danh mục sản xuất", "Khai báo loại lệnh, loại trạm, công đoạn chuẩn, quy trình mẫu (áp vào BOM), quy cách sản phẩm và lịch làm việc nhà máy.", R(AppRoles.Production),
                Chips(new[] { A("Loại lệnh sản xuất", U("Crud", "MfgSetup", new { key = "order-types" })), A("Công đoạn", U("Crud", "MfgSetup", new { key = "operations" })), A("Quy trình sản xuất", U("Routings", "MfgSetup")), A("Sản phẩm & quy cách", U("Specs", "MfgSetup")), A("Lịch làm việc nhà máy", U("Calendar", "MfgSetup")) })),
            new("Yêu cầu sản xuất & xác nhận sản lượng", "Bộ phận bán hàng / kế hoạch lập yêu cầu, quản lý duyệt rồi lập lệnh; sản lượng ghi nhận được xác nhận trước khi hoàn thành lệnh nếu bật cấu hình bắt buộc.", R(AppRoles.Production),
                Chips(new[] { A("Yêu cầu sản xuất", U("Requests", "MfgWorkflow")), A("Xác nhận sản xuất", U("Confirmations", "MfgWorkflow")), A("Cấu hình sản xuất", U("Config", "MfgSetup")) })),
            new("Lệnh kế hoạch, giá thành kế hoạch & phân bổ", "Sinh lệnh kế hoạch theo nhu cầu và tham số hoạch định, chốt rồi phát hành thành lệnh sản xuất hoặc đề nghị mua; xem giá thành kế hoạch; khai báo đối tượng và hệ số phân bổ chi phí.", R(AppRoles.Production, AppRoles.Accountant),
                Chips(new[] { A("Lệnh kế hoạch", U("PlannedOrders", "MfgWorkflow")), A("Tham số hoạch định", U("Crud", "MfgSetup", new { key = "planning-params" })), A("Giá thành kế hoạch", U("PlannedCost", "MfgWorkflow")), A("Hệ số phân bổ", U("Crud", "MfgSetup", new { key = "coefficients" })) })),
            new("Điều độ, năng lực & liên nhà máy", "Báo cáo sản xuất, cảnh báo, so sánh kế hoạch – thực tế, lịch năng lực, tải công suất, tổ nhân công / tổ hợp, cổng kiểm tra đơn hàng và chuyển lệnh giữa các nhà máy.", R(AppRoles.Production),
                Chips(new[] { A("Báo cáo sản xuất", U("Production", "MfgWorkflow")), A("Cảnh báo", U("Alerts", "MfgWorkflow")), A("Tải công suất", U("CapacityLoad", "MfgWorkflow")), A("Cổng kiểm tra đơn hàng", U("OrderCheck", "MfgWorkflow")), A("Liên nhà máy", U("InterPlant", "MfgWorkflow")) })),
            new("WIP cuối tháng", "Chốt dở dang các lệnh đang chạy cuối tháng và đối chiếu với số dư TK 154.", R(AppRoles.Accountant, AppRoles.Production),
                Chips(new[] { A("WIP cuối tháng", U("Wip", "MfgWorkflow")) })),
            new("Dự báo nhu cầu và kế hoạch tổng thể", "Dự báo số lượng bán từ lịch sử theo từng mặt hàng (tự chọn phương pháp), đổ vào kế hoạch tổng thể (MPS) đã trừ đơn đang mở, rồi đề xuất số lượng sản xuất.", R(AppRoles.Production),
                Chips(new[] { A("Dự báo nhu cầu", U("Index", "Forecast")), A("Kế hoạch tổng thể (MPS)", U("Index", "Mps")) })),
            new("Mẫu và chạy thử", "Lập yêu cầu làm mẫu cho khách duyệt trước khi sản xuất hàng loạt; có thể bắt buộc mẫu được duyệt mới chuyển báo giá bao bì thành đơn (Pack.RequireApprovedSample).", R(AppRoles.Sales, AppRoles.Quality),
                Chips(new[] { A("Mẫu và chạy thử", U("Index", "PackSamples")) })),
            new("Giá thành thực tế so với báo giá", "Sau khi sản xuất, so giá thành thực tế với giá đã báo cho từng đơn và từng khách để thấy đơn lãi hay lỗ.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Giá thành thực tế so với báo giá", U("QuoteActual", "MfgWorkflow")), A("Lãi lỗ theo khách hàng", U("QuoteActualByCustomer", "MfgWorkflow")) })),
        });

    // ------------------------------------------------------------------ 4. Chất lượng
    private async Task<ScFlow> QualityAsync() => new("quality", "4. Kiểm tra chất lượng → NCR → xử lý hàng lỗi", "bi-patch-check",
        "Mỗi công đoạn (đầu vào, trong sản xuất, thành phẩm, trước giao) có bộ tiêu chí riêng. Số lượng không đạt tự sinh báo cáo không phù hợp (NCR); hủy bỏ hoặc trả nhà cung cấp tự lập phiếu xuất kho và bút toán theo cấu hình.",
        new List<ScStep>
        {
            new("Khai báo kế hoạch & tiêu chí", "Tiêu chí đạt / không đạt hoặc đo lường min – max, đánh dấu trọng yếu; áp dụng theo mặt hàng, loại hàng hoặc chung.", R(AppRoles.Quality),
                Chips((await Db.QcPlans.Where(p => p.IsActive).OrderBy(p => p.Stage).ThenBy(p => p.Code).Take(3).ToListAsync()).Select(p => Doc("Details", "QcPlans", p.Id, p.Code, p.Name)), new[] { A("Kế hoạch kiểm tra", U("Index", "QcPlans")) })),
            new("Lập phiếu kiểm tra (KCS)", "Lập từ đơn mua, lệnh sản xuất, đơn bán hoặc thủ công; hệ thống chọn kế hoạch phù hợp, tự đánh giá giá trị đo và gợi ý kết luận.", R(AppRoles.Quality, AppRoles.Warehouse, AppRoles.Production),
                Chips(await InspectionsAsync(null, QcStatus.Draft), new[] { A("Phiếu kiểm tra", U("Index", "QcInspections")) })),
            new("Kết luận & tự sinh NCR", "Đạt / đạt có điều kiện / không đạt; số lượng lỗi tự lập NCR kèm mô tả tiêu chí không đạt.", R(AppRoles.Quality),
                Chips(await InspectionsAsync(null, QcStatus.Completed, QcResult.Fail, QcResult.Conditional))),
            new("Xử lý NCR", "Chọn hướng: trả nhà cung cấp, sửa chữa, hủy bỏ, chấp nhận nhân nhượng. Hủy / trả NCC lập phiếu xuất kho và bút toán; đóng NCR khi đã có hành động khắc phục.", R(AppRoles.Quality, AppRoles.Warehouse),
                Chips(await NcrsAsync(NcrStatus.Open), await NcrsAsync(NcrStatus.Closed), new[] { A("Danh sách NCR", U("Index", "QcNcrs")) })),
            new("Báo cáo chất lượng & đánh giá nhà cung cấp", "Tỷ lệ lô đạt, tỷ lệ lỗi theo tháng / công đoạn / mặt hàng; xếp loại nhà cung cấp A / B / C; tiêu chí hay lỗi nhất.", R(AppRoles.Quality, AppRoles.Director),
                Chips(new[] { A("Báo cáo chất lượng", U("Index", "QcReports")) })),
        });

    // ------------------------------------------------------------------ 5. Kho
    private async Task<ScFlow> InventoryAsync() => new("inventory", "5. Quản lý kho → kiểm kê → giá vốn", "bi-box-seam",
        "Tồn kho theo từng kho, giá vốn bình quân gia quyền di động, thẻ kho cho từng mặt hàng; kiểm kê điều chỉnh chênh lệch về tài khoản chờ xử lý.",
        new List<ScStep>
        {
            new("Theo dõi tồn kho & cảnh báo tồn tối thiểu", "Tồn theo kho, hàng đang về, đã cam kết giao, khả dụng; lọc mặt hàng dưới mức tối thiểu.", R(AppRoles.Warehouse),
                Chips(new[] { A("Tồn kho", U("Index", "Inventory")), A("Dưới tồn tối thiểu", U("Index", "Inventory", new { low = true })), A("Hàng hóa, vật tư", U("Index", "Items")) })),
            new("Nhập / xuất kho thủ công", "Chọn tài khoản đối ứng khi nhập / xuất ngoài nghiệp vụ mua bán, sản xuất.", R(AppRoles.Warehouse),
                Chips(await InvDocsAsync(InvDocType.Receipt, DocOrigin.Manual), await InvDocsAsync(InvDocType.Issue, DocOrigin.Manual), new[] { A("Lập phiếu nhập", U("Create", "Inventory", new { type = "Receipt" })) })),
            new("Chuyển kho", "Chuyển giữa các kho, không phát sinh bút toán, giữ nguyên giá vốn.", R(AppRoles.Warehouse),
                Chips(await InvDocsAsync(InvDocType.Transfer), new[] { A("Lập phiếu chuyển kho", U("Create", "Inventory", new { type = "Transfer" })) })),
            new("Kiểm kê kho", "Nhập số lượng thực tế; thừa Nợ 15x / Có 3381, thiếu Nợ 1381 / Có 15x theo giá vốn bình quân.", R(AppRoles.Warehouse, AppRoles.Accountant),
                Chips(await InvDocsAsync(InvDocType.Adjustment), new[] { A("Lập phiếu kiểm kê", U("Create", "Inventory", new { type = "Adjustment" })) })),
            new("Thẻ kho", "Xem nhập – xuất – tồn và giá vốn từng lần của mặt hàng.", R(AppRoles.Warehouse, AppRoles.Accountant),
                Chips((await Db.Items.Where(i => i.Type != ItemType.Service && i.IsActive).OrderBy(i => i.Code).Take(3).ToListAsync()).Select(i => new ScChip(i.Code, i.Name, U("StockCard", "Inventory", new { itemId = i.Id }))))),
            new("Yêu cầu kho, cất hàng & lấy hàng", "Người cần hàng lập yêu cầu nhập / xuất / điều chuyển / kiểm kê; thủ kho xử lý bằng tác vụ cất hàng và lấy hàng theo vị trí.", R(AppRoles.Warehouse),
                Chips(new[] { A("Yêu cầu nhập kho", U("Index", "WarehouseRequests", new { type = "Receipt" })), A("Cất hàng", U("Putaway", "WarehouseTasks")), A("Lấy hàng", U("Pick", "WarehouseTasks")) })),
            new("Tham số kho & giá trung bình tháng", "Cài đặt tham số phân hệ kho; chạy job giá trung bình tháng trước khi khóa sổ.", R(AppRoles.Warehouse, AppRoles.Accountant),
                Chips(new[] { A("Tham số kho", U("Settings", "StockCenter")), A("Job giá trung bình tháng", U("AvgCostJob", "StockCenter")) })),
            new("Phân tích ABC/XYZ tồn kho", "Phân hạng hàng theo giá trị xuất dùng và độ biến động nhu cầu, xem chiến lược tồn kho gợi ý cho từng ô (AX…CZ).", R(AppRoles.Warehouse, AppRoles.Purchasing),
                Chips(new[] { A("Phân tích ABC/XYZ", U("Index", "AbcXyz")) })),
            new("Lịch nhận / giao hàng tại cửa kho", "Khai báo cửa kho, đặt khung giờ cho xe, ghi xe đến, vào cửa, bốc dỡ; xe quá giờ vào cảnh báo, báo cáo đúng giờ theo nhà cung cấp.", R(AppRoles.Warehouse),
                Chips(new[] { A("Lịch cửa kho", U("Index", "Dock")), A("Cửa kho", U("Doors", "Dock")), A("Đúng giờ theo đối tác", U("Report", "Dock")) })),
            new("Vị trí, pallet và serial", "Khai báo vị trí lưu kho và pallet (nhập tay hoặc Excel), xếp hàng, chuyển vị trí, in tem; hàng theo serial và lịch sử vị trí để truy vết.", R(AppRoles.Warehouse),
                Chips(new[] { A("Vị trí lưu kho", U("Bins", "Stock")), A("Pallet", U("Pallets", "Stock")), A("Hàng theo serial", U("Serials", "StockCenter")), A("Lịch sử vị trí", U("BinHistory", "StockCenter")) })),
            new("Điểm đặt hàng và hàng chậm luân chuyển", "Tính tồn an toàn, điểm đặt hàng từ phiếu xuất và thời gian giao; lập đề nghị mua; rà hàng chậm luân chuyển.", R(AppRoles.Warehouse, AppRoles.Purchasing),
                Chips(new[] { A("Tồn kho an toàn & đặt hàng", U("Reorder", "Planning")), A("Hàng chậm luân chuyển", U("Slow", "StockCenter")) })),
        });

    // ------------------------------------------------------------------ 6. Tài sản cố định
    private async Task<ScFlow> AssetsAsync() => new("assets", "6. Tài sản cố định → khấu hao → thanh lý", "bi-building",
        "Ghi tăng tài sản theo nhóm (tài khoản nguyên giá, hao mòn, chi phí lấy từ nhóm), khấu hao đường thẳng chạy một lần mỗi tháng, thanh lý ghi nhận lãi lỗ.",
        new List<ScStep>
        {
            new("Khai báo nhóm tài sản", "Tài khoản nguyên giá, hao mòn, chi phí khấu hao và thời gian khấu hao mặc định cho từng nhóm.", R(AppRoles.Accountant),
                Chips(new[] { A("Nhóm tài sản cố định", U("Index", "AssetCategories")) })),
            new("Ghi tăng tài sản", "Ghi tăng có hạch toán (Nợ 211 / Có 331 hoặc tiền) hoặc nhập tài sản đầu kỳ không hạch toán.", R(AppRoles.Accountant),
                Chips((await Db.FixedAssets.Where(a => a.Status == AssetStatus.InUse).OrderByDescending(a => a.Id).Take(3).ToListAsync()).Select(a => Doc("Details", "Assets", a.Id, a.Code, a.Name)), new[] { A("Ghi tăng tài sản", U("Create", "Assets")) })),
            new("Khấu hao hằng tháng", "Chạy khấu hao một lần mỗi tháng: Nợ 642 / 641 / Có 2141; xem lịch sử các kỳ đã chạy.", R(AppRoles.Accountant),
                Chips(new[] { A("Sổ tài sản & khấu hao", U("Index", "Assets")) })),
            new("Thanh lý / nhượng bán", "Nợ 2141 hao mòn, Nợ 811 giá trị còn lại / Có 211; tiền thu thanh lý Nợ tiền / Có 711.", R(AppRoles.Accountant),
                Chips((await Db.FixedAssets.Where(a => a.Status == AssetStatus.Disposed).OrderByDescending(a => a.Id).Take(3).ToListAsync()).Select(a => Doc("Details", "Assets", a.Id, a.Code, a.Name)), new[] { A("Cấu hình bút toán thanh lý", U("Index", "PostingRules", new { module = "Tài sản" })) })),
            new("Đưa tài sản hiện có vào bằng Excel", "Tải mẫu, nhập tài sản kèm hao mòn lũy kế; không tạo bút toán nên số dư TK 211, 214 phải có trong số dư đầu kỳ, kiểm tra ở màn đối chiếu phân hệ.", R(AppRoles.Accountant),
                Chips(new[] { A("Nhập Excel", U("Index", "Import")), A("Đối chiếu phân hệ – kế toán", U("Index", "Reconciliation")) })),
            new("Kiểm kê, điều chuyển và báo cáo tài sản", "Lập biên bản kiểm kê từ sổ tài sản, điều chuyển giữa bộ phận / chi nhánh, in thẻ và xem báo cáo tăng giảm.", R(AppRoles.Accountant),
                Chips(new[] { A("Kiểm kê tài sản", U("Index", "AssetCounts")), A("Điều chuyển", U("Transfers", "Tools")), A("Báo cáo tăng giảm", U("Movement", "AssetReports")) })),
        });

    // ------------------------------------------------------------------ 7. Kế toán tổng hợp
    private async Task<ScFlow> AccountingAsync() => new("accounting", "7. Kế toán tổng hợp → báo cáo → khóa sổ", "bi-journal-bookmark",
        "Mọi nghiệp vụ tự sinh bút toán vào sổ cái nên kho, công nợ và báo cáo luôn khớp. Tài khoản của từng giao dịch tự động có thể cấu hình; cuối kỳ kết chuyển và khóa sổ.",
        new List<ScStep>
        {
            new("Cấu hình bút toán theo giao dịch", "Chọn tài khoản hạch toán cho từng dòng định khoản của hóa đơn, nhập / xuất kho, sản xuất, xử lý hàng lỗi...; chỉ áp dụng cho chứng từ ghi sổ sau khi lưu.", R(AppRoles.Accountant),
                Chips(new[] { A("Cấu hình bút toán", U("Index", "PostingRules")), A("Hệ thống tài khoản", U("Index", "Accounts")) })),
            new("Chứng từ kế toán thủ công", "Lập bút toán nháp, kiểm tra cân Nợ / Có, ghi sổ; bút toán đảo khi cần hủy.", R(AppRoles.Accountant),
                Chips((await Db.JournalEntries.Where(j => j.Source == JournalSource.Manual).OrderByDescending(j => j.Date).ThenByDescending(j => j.Id).Take(3).ToListAsync()).Select(j => Doc("Details", "Journals", j.Id, j.Number, j.Description)),
                    new[] { A("Lập bút toán", U("Create", "Journals")), A("Mọi bút toán", U("Index", "Journals")) })),
            new("Báo cáo tài chính", "Bảng cân đối số phát sinh, sổ cái chi tiết, báo cáo kết quả kinh doanh và bảng cân đối kế toán.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Bảng cân đối phát sinh", U("TrialBalance", "Reports")), A("Kết quả kinh doanh", U("IncomeStatement", "Reports")), A("Cân đối kế toán", U("BalanceSheet", "Reports")), A("Sổ cái", U("Ledger", "Reports")) })),
            new("Kết chuyển & khóa sổ", "Kết chuyển 5xx–8xx sang 911 rồi 4212 và khóa kỳ; kỳ đã khóa chặn mọi chứng từ trong kỳ, chỉ Ban Giám đốc mở khóa.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Khóa sổ & kết chuyển", U("Periods", "Reports")) })),
            new("Danh sách chốt kỳ cuối tháng", "Trước khi khóa kỳ, mở danh sách chốt kỳ: chứng từ nháp, job giá trung bình kho, phân bổ chi phí chung, chốt và kết chuyển WIP, khấu hao, đối chiếu công nợ. Bật chế độ chặn để không khóa kỳ khi còn việc bắt buộc.", R(AppRoles.Accountant),
                Chips(new[] { A("Danh sách chốt kỳ", U("Index", "MonthEnd")), A("Khóa sổ & kết chuyển", U("Periods", "Reports")), A("WIP cuối tháng", U("Wip", "MfgWorkflow")) })),
            new("Vị thế ngoại tệ", "Xem tiền, phải thu, phải trả bằng ngoại tệ theo từng loại tiền và vị thế ròng; sau đó đánh giá lại tỷ giá cuối kỳ để ghi nhận chênh lệch.", R(AppRoles.Accountant),
                Chips(new[] { A("Báo cáo vị thế ngoại tệ", U("Index", "FxPosition")), A("Đánh giá tỷ giá cuối kỳ", U("Index", "FxRevaluation")) })),
            new("Kiểm tra sổ và tờ khai trước khi chốt", "Đối chiếu nhật ký chung, cân đối phát sinh, phân bổ trả trước, lập tờ khai thuế GTGT và xuất XML.", R(AppRoles.Accountant),
                Chips(new[] { A("Nhật ký chung", U("GeneralJournal", "StandardReports")), A("Cân đối phát sinh", U("TrialBalance", "Reports")), A("Phân bổ trả trước", U("Deferrals", "StandardReports")), A("Tờ khai GTGT", U("Vat", "Tax")) })),
        });

    // ------------------------------------------------------------------ 8. Dòng tiền
    private async Task<ScFlow> CashAsync() => new("cash", "8. Dòng tiền & công nợ", "bi-wallet2",
        "Quỹ tiền mặt và tài khoản ngân hàng, phiếu thu / chi / chuyển nội bộ, sổ quỹ, báo cáo dòng tiền và dự báo 8 tuần từ công nợ đến hạn.",
        new List<ScStep>
        {
            new("Phiếu thu / chi / chuyển nội bộ", "Thu khách hàng, trả nhà cung cấp (tự cấn trừ hóa đơn), thu chi khác chọn TK đối ứng, chuyển giữa các quỹ.", R(AppRoles.Accountant),
                Chips(await VouchersAsync(CashVoucherType.Receipt), await VouchersAsync(CashVoucherType.Transfer), new[] { A("Quỹ & ngân hàng", U("Index", "Cash")) })),
            new("Sổ quỹ & sổ tiền gửi", "Đối chiếu số dư đầu kỳ, phát sinh, cuối kỳ của từng quỹ / tài khoản.", R(AppRoles.Accountant),
                Chips((await Db.CashAccounts.Where(c => c.IsActive).OrderBy(c => c.Code).Take(3).ToListAsync()).Select(c => new ScChip(c.Code, c.Name, U("Book", "Cash", new { id = c.Id }))))),
            new("Công nợ & tuổi nợ", "Số dư theo khách hàng / nhà cung cấp, phân tích tuổi nợ, sổ chi tiết công nợ.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Công nợ phải thu", U("Index", "Debts", new { kind = "ar" })), A("Công nợ phải trả", U("Index", "Debts", new { kind = "ap" })), A("Tuổi nợ phải thu", U("Aging", "Debts", new { kind = "ar" })) })),
            new("Báo cáo & dự báo dòng tiền", "Thu chi theo tháng và dự báo 8 tuần từ hóa đơn đến hạn.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Báo cáo dòng tiền", U("Flow", "Cash")) })),
            new("Quy tắc tự hạch toán sao kê ngân hàng", "Khai báo từ khóa (phí ngân hàng, lãi tiền gửi…) và tài khoản đối ứng; khi nhập sao kê hoặc Tự khớp, dòng chưa có phiếu mà trùng từ khóa được tự lập phiếu thu / chi.", R(AppRoles.Accountant),
                Chips(new[] { A("Quy tắc tự hạch toán", U("Crud", "MidSetup", new { key = "bank-rules" })), A("Sao kê ngân hàng", U("Index", "Bank")) })),
            new("Giao dịch phải thu, trả trước và cấn trừ", "Tăng / giảm công nợ không qua hóa đơn, ghi tiền khách trả trước rồi cấn trừ vào hóa đơn; đối chiếu bằng sổ chi tiết và tuổi nợ.", R(AppRoles.Accountant),
                Chips(new[] { A("Giao dịch phải thu", U("Transactions", "Receivables")), A("Khách trả trước", U("Advances", "Receivables")), A("Tuổi nợ chi tiết", U("AgingDetail", "Receivables")) })),
            new("Vay, tiền gửi và dự báo dòng tiền", "Hợp đồng tín dụng, hồ sơ vay / tiền gửi, trả gốc lãi; khai khoản dự kiến và xem dự báo, kiểm soát kế hoạch so thực tế.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Hồ sơ vay / tiền gửi", U("Files", "Treasury")), A("Dự báo dòng tiền", U("Forecast", "Treasury")), A("Kiểm soát dòng tiền", U("Control", "Treasury")), A("Lịch thanh toán", U("Schedule", "Offsets")) })),
        });

    // ------------------------------------------------------------------ 10. CRM
    private ScFlow CrmFlow() => new("crm", "10. CRM: khách hàng tiềm năng → cơ hội → báo giá", "bi-funnel",
        "Dùng luồng này để ghi nhận đầu mối, theo dõi các lần chăm sóc, đánh giá cơ hội và chuyển cơ hội đủ điều kiện sang báo giá/đơn bán. Cập nhật trạng thái sau mỗi lần liên hệ để đội ngũ không bỏ sót việc.",
        new List<ScStep>
        {
            new("Ghi nhận khách hàng tiềm năng", "Tạo lead với tên liên hệ, doanh nghiệp, nguồn biết đến và người phụ trách. Kiểm tra trùng trước khi lưu; bổ sung số điện thoại/email để có thể liên hệ.", R(AppRoles.Sales),
                Chips(new[] { A("Danh sách lead", U("Leads", "Crm")), A("Tạo lead", U("LeadForm", "Crm")) })),
            new("Lên lịch và ghi nhận hoạt động", "Ghi cuộc gọi, email, cuộc hẹn hoặc việc cần làm; đặt hạn xử lý và người phụ trách. Sau khi hoàn tất, ghi kết quả và bước tiếp theo vào lịch sử khách hàng.", R(AppRoles.Sales),
                Chips(new[] { A("Hoạt động & việc cần làm", U("Activities", "Crm", new { openTasks = true })) })),
            new("Chuyển lead thành cơ hội", "Khi xác nhận được nhu cầu, chuyển lead thành cơ hội và liên kết khách hàng hiện có hoặc tạo khách hàng mới. Nhập tên cơ hội, giá trị dự kiến và người phụ trách.", R(AppRoles.Sales),
                Chips(new[] { A("Chi tiết lead", U("Leads", "Crm")), A("Pipeline cơ hội", U("Pipeline", "Crm")) })),
            new("Theo dõi pipeline và liên kết báo giá", "Di chuyển cơ hội qua các giai đoạn theo tình hình thực tế, ghi lý do khi thắng/thua. Khi lập báo giá, liên kết báo giá vào cơ hội để truy vết từ nhu cầu đến đơn hàng.", R(AppRoles.Sales),
                Chips(new[] { A("Pipeline", U("Pipeline", "Crm")), A("Báo giá", U("Index", "Quotes")), A("Đơn bán", U("Index", "SalesOrders")) }))
        });

    // ------------------------------------------------------------------ 11. Nhân sự & tiền lương
    private ScFlow HrPayrollFlow() => new("hr-payroll", "11. Nhân sự → chấm công → tính lương", "bi-people",
        "Quản lý vòng đời nhân viên từ hồ sơ và hợp đồng đến chấm công, phép, tính lương, duyệt bảng lương và phiếu lương. Chốt dữ liệu đầu vào trước khi tạo bảng lương tháng.",
        new List<ScStep>
        {
            new("Tạo hồ sơ nhân viên và hợp đồng", "Khai báo mã nhân viên, phòng ban, chức danh, ngày vào làm và thông tin trả lương. Lập hợp đồng với ngày hiệu lực, mức lương và điều khoản; theo dõi danh sách sắp hết hạn.", R(AppRoles.Hr, AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Hồ sơ nhân viên", U("Employees", "Payroll")), A("Hợp đồng lao động", U("Contracts", "Hr")) })),
            new("Khai báo ca làm và thành phần thu nhập", "Thiết lập ca/kíp áp dụng, khoản phụ cấp, thưởng hoặc khấu trừ theo chính sách công ty. Kiểm tra ngày hiệu lực trước khi dùng cho kỳ tính lương.", R(AppRoles.Hr, AppRoles.Accountant),
                Chips(new[] { A("Ca làm việc", U("Shifts", "Hr")), A("Thành phần lương", U("Components", "Hr")), A("Thưởng", U("Bonuses", "Hr")) })),
            new("Chốt công, tăng ca và nghỉ phép", "Chọn đúng tháng/năm, rà số ngày công, giờ tăng ca và ngày nghỉ cho từng nhân viên. Đối chiếu đơn nghỉ đã duyệt và sửa dữ liệu sai trước khi lưu bảng công.", R(AppRoles.Hr, AppRoles.Accountant),
                Chips(new[] { A("Chấm công", U("Attendance", "Payroll")), A("Máy chấm công", U("TimeClock", "Hr")), A("Nghỉ phép", U("Leave", "Hr")) })),
            new("Tạo, tính lại và gửi duyệt bảng lương", "Tạo bảng lương theo tháng và chi nhánh sau khi chốt công. Kiểm tra lương cơ bản, phụ cấp, tăng ca, khấu trừ và thực lĩnh; tính lại nếu có thay đổi rồi gửi duyệt theo quy trình.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Danh sách bảng lương", U("Index", "Payroll")), A("Hộp duyệt", U("Index", "Approvals")), A("Thuế TNCN & BHXH", U("Pit05", "Compliance")) })),
            new("Chi phí & hoàn ứng nhân viên", "Kế toán chi tạm ứng; nhân viên lập bản kê chi phí kèm chứng từ; Ban Giám đốc duyệt; kế toán thanh toán, hệ thống cấn trừ tạm ứng cũ nhất trước và ghi chi phí theo bộ phận.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Bản kê chi phí", U("Index", "Expenses")), A("Tạm ứng", U("Advances", "Expenses")), A("Chi phí theo bộ phận", U("Report", "Expenses")) })),
            new("An toàn lao động & PCCC", "Ghi sổ sự cố, kiểm tra định kỳ thiết bị chữa cháy, cấp trang bị bảo hộ, ghi huấn luyện; trang Việc đến hạn nhắc trước hạn và vào cảnh báo hệ thống.", R(AppRoles.Production, AppRoles.Maintenance),
                Chips(new[] { A("Việc đến hạn", U("Index", "Safety")), A("Sổ sự cố", U("Incidents", "Safety")), A("Thiết bị PCCC", U("Equipment", "Safety")), A("Trang bị bảo hộ", U("Ppe", "Safety")), A("Huấn luyện", U("Training", "Safety")) })),
        });

    // ------------------------------------------------------------------ 12. MES
    private ScFlow MesFlow() => new("mes", "12. MES: điều độ → giao việc → ghi nhận sản xuất", "bi-cpu",
        "Theo dõi lệnh đã phát hành tại xưởng, phân bổ công đoạn và ghi nhận sản lượng tốt, phế phẩm, thời gian làm việc. Chỉ đóng lệnh khi đã đối chiếu sản lượng và chất lượng.",
        new List<ScStep>
        {
            new("Kiểm tra nguồn lực và lịch sản xuất", "Xem trạng thái máy/trạm, năng lực trung tâm làm việc, định mức năng suất và lịch công đoạn. Ghi nhận thời gian dừng máy kèm nguyên nhân để lập lịch sát thực tế.", R(AppRoles.Production, AppRoles.Maintenance),
                Chips(new[] { A("Trạng thái thiết bị", U("Status", "Mes")), A("Năng suất", U("Productivity", "Mes")), A("Thời gian dừng", U("Downtime", "Mes")), A("Lịch điều độ", U("Reschedule", "Mes")) })),
            new("Phân bổ công đoạn và phát lệnh xuống chuyền", "Chọn lệnh sản xuất đã phát hành, trung tâm làm việc, dụng cụ và nhân sự phù hợp. Kiểm tra vật tư sẵn sàng trước khi đưa việc vào hàng đợi của chuyền.", R(AppRoles.Production),
                Chips(new[] { A("Phân bổ nguồn lực", U("Allocation", "Mes")), A("Hàng đợi công việc", U("Queue", "Dispatch")), A("Lệnh sản xuất", U("Index", "Production")) })),
            new("Bắt đầu việc và báo cáo kết quả ca", "Tại hàng đợi, bắt đầu công việc rồi nhập sản lượng đạt, phế phẩm, số phút, số người và ghi chú. Tách rõ phế phẩm khỏi sản lượng đạt; chỉ đánh dấu hoàn tất khi công đoạn đã kết thúc.", R(AppRoles.Production),
                Chips(new[] { A("Hàng đợi xưởng", U("Queue", "Dispatch")), A("Tiến độ lệnh", U("Progress", "Dispatch")), A("Ghi nhận tại xưởng", U("Index", "Shop")) })),
            new("Kiểm tra chất lượng và truy xuất lô", "Tạo kiểm tra IPQC theo kế hoạch tại công đoạn, ghi kết quả thông số; nếu không đạt thì giữ lô và chỉ giải phóng sau quyết định xử lý. Tra cứu ngược từ số lô khi cần điều tra.", R(AppRoles.Quality, AppRoles.Production),
                Chips(new[] { A("Kiểm tra IPQC", U("Ipqc", "QcMes")), A("Lô đang giữ", U("Holds", "QcMes")), A("Truy xuất lô", U("Index", "Trace")) }))
        });

    // ------------------------------------------------------------------ 13. Bảo trì
    private ScFlow MaintenanceFlow() => new("maintenance", "13. Bảo trì thiết bị", "bi-tools",
        "Thiết lập lịch bảo trì phòng ngừa, phát sinh lệnh sửa chữa khi có sự cố, ghi vật tư và giờ công, nghiệm thu rồi xem lịch sử và chi phí thiết bị.",
        new List<ScStep>
        {
            new("Đăng ký thiết bị và hồ sơ máy", "Tạo thiết bị, gắn mã tài sản nếu có, khai báo khu vực/bộ phận và trạng thái vận hành. Lưu hồ sơ, tài liệu kỹ thuật, ngày kiểm định hoặc hạn chứng nhận để tra cứu.", R(AppRoles.Maintenance, AppRoles.Admin),
                Chips(new[] { A("Danh mục thiết bị", U("Index", "Equipment")), A("Loại bảo trì", U("Types", "Equipment")) })),
            new("Lập kế hoạch bảo trì định kỳ", "Chọn thiết bị, chu kỳ, ngày dự kiến và danh sách công việc cần kiểm tra. Gửi duyệt kế hoạch rồi tạo lệnh theo lịch; điều chỉnh lịch nếu thiết bị đang dừng hoặc xưởng đổi kế hoạch.", R(AppRoles.Maintenance, AppRoles.Director),
                Chips(new[] { A("Kế hoạch bảo trì", U("Index", "MaintenancePlans")), A("Lịch bảo trì", U("Calendar", "MaintenancePlans")) })),
            new("Báo sự cố và xử lý lệnh sửa chữa", "Tạo lệnh sự cố gắn với thiết bị, mô tả hiện tượng và mức ưu tiên. Khi thực hiện, thêm vật tư/phụ tùng, ghi công việc kiểm tra, kết quả và nguyên nhân hỏng.", R(AppRoles.Maintenance),
                Chips(new[] { A("Tạo lệnh sự cố", U("Create", "MaintenanceOrders", new { kind = "Breakdown" })), A("Danh sách lệnh", U("Index", "MaintenanceOrders", new { open = true })) })),
            new("Hoàn tất, nghiệm thu và xem chi phí", "Ghi phương án khắc phục, giờ công, chi phí ngoài và thời gian dừng máy. Chuyển hoàn tất để người phụ trách nghiệm thu; xem lịch sử và chi phí để đánh giá thiết bị.", R(AppRoles.Maintenance, AppRoles.Director),
                Chips(new[] { A("Lệnh chờ nghiệm thu", U("Index", "MaintenanceOrders")), A("Lịch sử bảo trì", U("History", "MaintenanceReports")), A("Chi phí bảo trì", U("Costs", "MaintenanceReports")), A("KPI bảo trì", U("Kpi", "MaintenanceReports")) }))
        });

    // ------------------------------------------------------------------ 14. Thuế & hóa đơn
    private ScFlow TaxFlow() => new("tax", "14. Hóa đơn điện tử → đối chiếu → kê khai thuế", "bi-receipt-cutoff",
        "Rà soát hóa đơn mua vào/bán ra, phát hành hoặc xử lý hóa đơn sai, đối chiếu dữ liệu với cổng thuế và lập tờ khai theo kỳ. Kiểm tra chứng từ trước khi ghi sổ tờ khai.",
        new List<ScStep>
        {
            new("Rà soát danh sách hóa đơn", "Lọc hóa đơn theo chiều mua/bán, trạng thái, kỳ và hóa đơn chưa thanh toán. Mở chi tiết để kiểm tra đối tác, mã số thuế, mặt hàng, thuế suất và số tiền.", R(AppRoles.Accountant),
                Chips(new[] { A("Hóa đơn bán ra", U("Index", "Invoices", new { direction = "Sales" })), A("Hóa đơn mua vào", U("Index", "Invoices", new { direction = "Purchase" })) })),
            new("Phát hành và xử lý hóa đơn sai", "Chỉ phát hành sau khi kiểm tra thông tin pháp lý và số liệu. Nếu hóa đơn sai, dùng chức năng thay thế hoặc hủy theo tình huống, nhập lý do và lưu vết xử lý; tải XML khi cần gửi/đối chiếu.", R(AppRoles.Accountant),
                Chips(new[] { A("Danh sách hóa đơn", U("Index", "Invoices")), A("Báo cáo VAT hóa đơn", U("VatReport", "Invoices")) })),
            new("Đối chiếu dữ liệu hóa đơn với cổng thuế", "Chọn khoảng ngày và chiều hóa đơn, nhập dữ liệu đối chiếu từ cổng thuế theo hướng dẫn trên màn hình. Xử lý các dòng thiếu hoặc khác thông tin trước khi lập tờ khai.", R(AppRoles.Accountant),
                Chips(new[] { A("Đối chiếu hóa đơn", U("Match", "Tax")) })),
            new("Lập tờ khai VAT/CIT theo kỳ", "Chọn năm và kỳ kê khai, rà số liệu hệ thống và các chỉ tiêu cần nhập bổ sung. Xem lại số thuế phải nộp/khấu trừ trước khi ghi sổ; xuất XML VAT nếu cần nộp trên cổng thuế.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Tờ khai VAT", U("Vat", "Tax")), A("Tạm tính CIT", U("Cit", "Tax")) })),
            new("Gửi lại hóa đơn điện tử chưa thành công", "Hóa đơn bán đã ghi sổ nhưng chưa phát hành điện tử (chưa gửi hoặc lỗi) được gom ở một màn hình; kiểm tra cấu hình nhà cung cấp rồi chọn và gửi lại hàng loạt trước khi kê khai.", R(AppRoles.Accountant),
                Chips(new[] { A("Hóa đơn điện tử chưa gửi / lỗi", U("Outbox", "InvoiceCenter")), A("Cấu hình tích hợp (đầu ra)", U("Providers", "InvoiceCenter", new { direction = "out" })) })),
        });

    // ------------------------------------------------------------------ 15. Báo cáo
    private ScFlow ReportsFlow() => new("reports", "15. Báo cáo quản trị và lịch gửi", "bi-bar-chart-line",
        "Chọn báo cáo theo câu hỏi quản trị, lọc đúng kỳ/chi nhánh, đối chiếu với sổ nguồn và lưu cấu hình báo cáo cần dùng định kỳ.",
        new List<ScStep>
        {
            new("Xem dashboard vận hành", "Theo dõi các chỉ số tổng quan, lọc theo kỳ hoặc phạm vi dữ liệu được cấp quyền. Mở báo cáo chi tiết để tìm chứng từ tạo nên số liệu.", R(AppRoles.Director, AppRoles.Accountant, AppRoles.Sales, AppRoles.Production),
                Chips(new[] { A("Dashboard", U("Index", "Dashboard")), A("Dashboard điều hành", U("Index", "Executive")), A("Trung tâm báo cáo", U("Index", "ReportCenter")) })),
            new("Lọc và xuất báo cáo chuẩn", "Chọn báo cáo tồn kho, công nợ, doanh thu, dòng tiền hoặc tài chính; đặt ngày bắt đầu/kết thúc và các bộ lọc. Đối chiếu tổng với sổ cái trước khi dùng số liệu bên ngoài.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Báo cáo tài chính", U("TrialBalance", "Reports")), A("Báo cáo tồn kho", U("StockSummary", "StandardReports")), A("Báo cáo chất lượng", U("Index", "QcReports")) })),
            new("Tạo báo cáo động", "Chọn bộ dữ liệu, trường cần xem và điều kiện lọc; chạy thử, kiểm tra kết quả rồi lưu để dùng lại hoặc chia sẻ theo quyền. Chỉ chia sẻ báo cáo chứa dữ liệu mà người nhận được phép xem.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Danh sách báo cáo động", U("Index", "DynamicReports")), A("Thiết kế báo cáo", U("Designer", "DynamicReports")) })),
            new("Lên lịch gửi và theo dõi cảnh báo", "Chọn báo cáo, người nhận, tần suất và thời gian gửi; chạy thử trước khi kích hoạt. Thiết lập cảnh báo tồn kho/công nợ phù hợp và kiểm tra lịch sử gửi khi người nhận báo chưa nhận được.", R(AppRoles.Admin, AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Lịch gửi báo cáo", U("Index", "ReportSchedules")), A("Cảnh báo", U("Index", "Alerts")) }))
        });

    // ------------------------------------------------------------------ 16. Tuyển dụng, đào tạo & đánh giá
    private ScFlow TalentFlow() => new("talent", "16. Tuyển dụng → hội nhập → đào tạo và đánh giá", "bi-person-workspace",
        "Theo dõi ứng viên từ vị trí tuyển dụng đến nhận việc, sau đó quản lý đào tạo, đánh giá và tài sản bàn giao cho nhân viên.",
        new List<ScStep>
        {
            new("Mở vị trí và tiếp nhận ứng viên", "Khai báo chức danh, bộ phận, số lượng và yêu cầu tuyển. Ghi nhận ứng viên, nguồn hồ sơ, kết quả từng vòng và lịch phỏng vấn.", R(AppRoles.Hr, AppRoles.Director),
                Chips(new[] { A("Vị trí tuyển dụng", U("Jobs", "Talent")) })),
            new("Chuyển ứng viên thành nhân viên", "Sau khi thống nhất điều kiện nhận việc, chuyển ứng viên đạt yêu cầu sang hồ sơ nhân viên và nhập lương cơ bản, ngày bắt đầu. Hoàn thiện hợp đồng và thông tin tổ chức trước ngày đi làm.", R(AppRoles.Hr, AppRoles.Accountant),
                Chips(new[] { A("Ứng viên & tuyển dụng", U("Jobs", "Talent")), A("Hồ sơ nhân viên", U("Employees", "Payroll")), A("Hợp đồng", U("Contracts", "Hr")) })),
            new("Giao tài sản và đăng ký đào tạo", "Lập phiếu bàn giao thiết bị/thẻ cho đúng nhân viên, ghi điều kiện và theo dõi hoàn trả. Tạo khóa học, chọn học viên, nhập kết quả và chứng nhận sau khóa học.", R(AppRoles.Hr),
                Chips(new[] { A("Tài sản nhân viên", U("Assets", "Talent")), A("Đào tạo", U("Training", "Talent")) })),
            new("Đánh giá hiệu suất và ghi nhận thưởng", "Tạo chu kỳ, thời gian và tiêu chí đánh giá; nhân viên và quản lý hoàn thành phần nhận xét/điểm theo quy định. Rà soát kết quả trước khi chuyển khoản thưởng vào kỳ lương.", R(AppRoles.Hr, AppRoles.Director),
                Chips(new[] { A("Chu kỳ đánh giá", U("Appraisals", "Talent")), A("Bảng lương", U("Index", "Payroll")) }))
        });

    // ------------------------------------------------------------------ 19. Logistics
    private ScFlow LogisticsFlow() => new("logistics", "19. Logistics: đơn vận chuyển → giao hàng → kho 3PL → hóa đơn", "bi-truck-front",
        "Công ty vận tải và kho: nhận đơn của khách, tính cước, xếp xe theo tải trọng, theo dõi giao hàng đến POD, giữ hàng cho khách (3PL) và tính phí lưu kho, xử lý lô giao nhận xuất nhập khẩu, xem lãi lỗ từng chuyến.",
        new List<ScStep>
        {
            new("Khai báo bảng cước và giấy tờ xe", "Tạo bảng cước theo tuyến (giá kg, giá m³, cước tối thiểu, phụ phí nhiên liệu). Nhập thể tích thùng, hạn đăng kiểm và bảo hiểm cho xe.", R(AppRoles.Admin, AppRoles.Logistics),
                Chips(new[] { A("Bảng cước", U("Rates", "Logistics")), A("Đội xe", U("Fleet", "Logistics")), A("Chuyến giao hàng", U("Index", "Trips")) })),
            new("Nhận đơn vận chuyển và xếp xe", "Nhập đơn của khách, tự tính cước theo bảng cước, rồi xếp lên chuyến chưa chạy. Hệ thống chặn khi vượt tải trọng, thể tích thùng hoặc xe hết hạn đăng kiểm.", R(AppRoles.Sales, AppRoles.Logistics),
                Chips(new[] { A("Đơn vận chuyển", U("Index", "Logistics")), A("Nhận đơn mới", U("EditOrder", "Logistics")) })),
            new("Theo dõi hành trình và xác nhận giao (POD)", "Ghi các mốc lấy hàng, đang vận chuyển, giao thất bại; giao xong nhập tên người nhận. Tài xế làm được trên ứng dụng di động ở tab Giao hàng.", R(AppRoles.Logistics, AppRoles.Sales),
                Chips(new[] { A("Đơn đang vận chuyển", U("Index", "Logistics")) })),
            new("Giữ hàng cho khách (3PL)", "Thêm mã hàng của chủ hàng, ghi nhập và xuất kho kèm số pallet chiếm chỗ. Hàng này không vào tồn kho và sổ kế toán của công ty.", R(AppRoles.Logistics),
                Chips(new[] { A("Kho 3PL", U("Stock", "Logistics")) })),
            new("Điều phối xe, giao nhà xe và theo dõi vị trí", "Kéo thả đơn vào chuyến hoặc dùng gợi ý gom đơn theo vùng; đơn không đủ xe thì giao nhà xe thuê ngoài theo bảng giá. Tài xế chia sẻ vị trí trên ứng dụng; khách tra cứu hành trình bằng mã tra cứu.", R(AppRoles.Logistics, AppRoles.Sales),
                Chips(new[] { A("Điều phối xe", U("Dispatch", "Transport")), A("Nhà xe thuê ngoài", U("Carriers", "Transport")) })),
            new("Chi phí xe, tạm ứng và quyết toán chuyến", "Ghi nhiên liệu, cầu đường, sửa chữa theo xe; tạm ứng tiền đi đường cho tài xế và quyết toán chuyến qua bản kê chi phí; xem lương chuyến và lãi lỗ từng xe.", R(AppRoles.Logistics, AppRoles.Accountant),
                Chips(new[] { A("Chi phí xe & tài xế", U("Costs", "Transport")), A("Chi phí & hoàn ứng", U("Index", "Expenses")) })),
            new("Giao hàng có ảnh, chữ ký và thu hộ", "Tài xế chụp ảnh, lấy chữ ký người nhận, nhập tiền thu hộ trên ứng dụng; khách được báo qua email / Zalo. Cuối ngày tài xế nộp tiền thu hộ, định kỳ trả chủ hàng có cấn trừ cước.", R(AppRoles.Logistics, AppRoles.Accountant),
                Chips(new[] { A("Thu hộ COD", U("Cod", "Transport")), A("Báo khách tự động", U("Notices", "Transport")), A("Phụ phí & giá hợp đồng", U("Pricing", "Transport")) })),
            new("Lệnh kho 3PL và quét mã", "Lập lệnh nhập / xuất theo chủ hàng, thủ kho quét mã vạch khi thực hiện, xuất lô hết hạn trước, kiểm kê theo lô; dịch vụ cộng thêm và phí theo m³ vào hóa đơn phí kho.", R(AppRoles.Logistics),
                Chips(new[] { A("Lệnh kho 3PL", U("Tpl", "Transport")) })),
            new("Container và hải quan", "Ghi mốc container, theo dõi phí lưu container / lưu vỏ, khai tờ khai hải quan và chứng từ của lô giao nhận.", R(AppRoles.Logistics, AppRoles.Sales),
                Chips(new[] { A("Container & hải quan", U("Containers", "Transport")) })),
            new("Soạn hàng theo đợt, cross-dock và đóng gói kiện", "Gom nhiều phiếu xuất thành một đợt lấy hàng đi một lượt theo vị trí; hàng vừa nhập dành thẳng cho phiếu xuất (cross-dock); chia hàng vào thùng / pallet có mã SSCC và in tem.", R(AppRoles.Logistics),
                Chips(new[] { A("Lấy hàng theo đợt", U("Waves", "WarehousePlus")), A("Cross-dock", U("CrossDock", "WarehousePlus")), A("Đóng gói và tem", U("Pack", "WarehousePlus")) })),
            new("Tính phí kho và lập hóa đơn", "Khai báo hợp đồng lưu kho (phí lưu pallet-ngày, phí nhập, phí xuất). Hệ thống tính phí kỳ chưa lập hóa đơn; kế toán lập hóa đơn nháp rồi phát hành.", R(AppRoles.Accountant),
                Chips(new[] { A("Phí kho & hóa đơn", U("Storage", "Logistics")), A("Hóa đơn", U("Index", "Invoices")) })),
            new("Lập hóa đơn cước vận chuyển và lô giao nhận", "Chọn khách ở danh sách đơn, lập hóa đơn cho các đơn đã giao; lô giao nhận nhập doanh thu, chi phí rồi lập hóa đơn.", R(AppRoles.Accountant),
                Chips(new[] { A("Đơn vận chuyển", U("Index", "Logistics")), A("Lô giao nhận", U("Forwarding", "Logistics")) })),
            new("Xem lãi lỗ chuyến và giao đúng hạn", "Đối chiếu doanh thu cước với cước xe từng chuyến, tỷ lệ giao đúng hạn và giấy tờ xe sắp hết hạn.", R(AppRoles.Director, AppRoles.Accountant),
                Chips(new[] { A("Báo cáo logistics", U("Reports", "Logistics")) })),
        });

    // ------------------------------------------------------------------ 20. Xây dựng
    private ScFlow ConstructionFlow() => new("construction", "20. Xây dựng: BoQ → nghiệm thu → hóa đơn → thầu phụ → lãi lỗ", "bi-bricks",
        "Nhà thầu xây dựng: lập dự toán BoQ cho công trình, nghiệm thu khối lượng từng đợt kèm giữ lại bảo hành, lập hóa đơn, trả thầu phụ và theo dõi lãi lỗ dự báo.",
        new List<ScStep>
        {
            new("Lập dự toán BoQ", "Chọn công trình (dự án dịch vụ), nhập các hạng mục: khối lượng, đơn giá và giá vốn dự toán. Hạng mục phát sinh đánh dấu riêng.", R(AppRoles.Construction, AppRoles.Accountant),
                Chips(new[] { A("Dự toán / BoQ", U("Boq", "Construction")) })),
            new("Nghiệm thu khối lượng và duyệt", "Tạo biên bản nghiệm thu theo đợt, nhập khối lượng từng hạng mục (không vượt hợp đồng), % giữ lại bảo hành, rồi duyệt.", R(AppRoles.Construction, AppRoles.Accountant),
                Chips(new[] { A("Nghiệm thu & thanh toán", U("Acceptances", "Construction")) })),
            new("Lập hóa đơn thanh toán đợt", "Từ biên bản đã duyệt lập hóa đơn bán nháp, kế toán kiểm tra rồi phát hành. Tiền giữ lại bảo hành được theo dõi riêng.", R(AppRoles.Accountant),
                Chips(new[] { A("Nghiệm thu & thanh toán", U("Acceptances", "Construction")), A("Hóa đơn", U("Index", "Invoices")) })),
            new("Quản lý thầu phụ và chi phí", "Lập hợp đồng thầu phụ, xác nhận khối lượng từng đợt, thanh toán sau khi trừ tiền giữ lại; ghi các chi phí công trình khác.", R(AppRoles.Purchasing, AppRoles.Accountant),
                Chips(new[] { A("Thầu phụ", U("Subcontracts", "Construction")), A("Chi phí công trình", U("Costs", "Construction")) })),
            new("Xem tiến độ và lãi lỗ dự báo", "So giá trị nghiệm thu với hợp đồng, chi phí thực tế với dự toán và dự báo lãi lỗ khi xong công trình.", R(AppRoles.Director, AppRoles.Accountant),
                Chips(new[] { A("Tiến độ & lãi lỗ", U("Index", "Construction")) })),
        });

    // ------------------------------------------------------------------ 21. Phân phối
    private ScFlow DistributionFlow() => new("distribution", "21. Phân phối: tuyến → viếng thăm → đặt đơn tại điểm bán → độ phủ", "bi-signpost-split",
        "Nhà phân phối bán buôn: chia khách theo tuyến và thứ ghé, nhân viên check-in và lên đơn ngay tại điểm bán trên điện thoại, khuyến mại mua X tặng Y, theo dõi độ phủ và công nợ từng tuyến.",
        new List<ScStep>
        {
            new("Lập tuyến và gán khách", "Tạo tuyến, chọn nhân viên phụ trách, thêm khách vào thứ ghé và thứ tự ghé.", R(AppRoles.Distribution),
                Chips(new[] { A("Tuyến bán hàng", U("Routes", "Distribution")) })),
            new("Khai báo khuyến mại mua X tặng Y", "Chọn hàng mua, số lượng tối thiểu, hàng tặng và thời gian áp dụng.", R(AppRoles.Distribution),
                Chips(new[] { A("Khuyến mại mua X tặng Y", U("FreeGoods", "Distribution")) })),
            new("Lập lịch viếng thăm trong ngày", "Chọn ngày và bấm Lập lịch để sinh lượt viếng theo tuyến; không sinh trùng.", R(AppRoles.Distribution),
                Chips(new[] { A("Lịch viếng thăm", U("Visits", "Distribution")) })),
            new("Check-in và đặt đơn tại điểm bán", "Trên điện thoại, nhân viên mở tab Tuyến, check-in, chọn hàng, xem báo giá có hàng tặng rồi gửi đơn bán nháp; không bán được thì ghi lý do.", R(AppRoles.Distribution),
                Chips(new[] { A("Lịch viếng thăm", U("Visits", "Distribution")), A("Đơn bán", U("Index", "SalesOrders")) })),
            new("Xem độ phủ và công nợ theo tuyến", "Tỷ lệ viếng thăm, tỷ lệ có đơn, doanh số và công nợ của từng tuyến.", R(AppRoles.Director, AppRoles.Distribution),
                Chips(new[] { A("Độ phủ & công nợ", U("Reports", "Distribution")) })),
        });

    // ------------------------------------------------------------------ 22. Thực phẩm & đồ uống
    private ScFlow FoodFlow() => new("food", "22. Thực phẩm & đồ uống: bảo quản lạnh → hiệu suất → thu hồi theo lô", "bi-egg-fried",
        "Nhà sản xuất thực phẩm: khai báo yêu cầu bảo quản, theo dõi nhiệt độ kho lạnh và xử lý sai lệch, ghi hiệu suất và sản phẩm phụ, thu hồi sản phẩm theo lô khi có sự cố.",
        new List<ScStep>
        {
            new("Khai báo yêu cầu bảo quản và khu lạnh", "Nhập khoảng nhiệt độ cho phép của hàng; khai báo khu bảo quản với giới hạn và chu kỳ đo.", R(AppRoles.Food, AppRoles.Warehouse),
                Chips(new[] { A("Yêu cầu bảo quản", U("StorageSpecs", "Food")), A("Kho lạnh", U("ColdChain", "Food")) })),
            new("Ghi nhiệt độ và xử lý sai lệch", "Ghi số đo từng khu; số ngoài giới hạn tạo sai lệch, giữ các lô bị ảnh hưởng và ghi hành động khắc phục.", R(AppRoles.Food, AppRoles.Quality),
                Chips(new[] { A("Kho lạnh", U("ColdChain", "Food")) })),
            new("Ghi hiệu suất và sản phẩm phụ", "Khai báo định mức thu hồi; ghi nguyên liệu vào, thành phẩm và sản phẩm phụ của lệnh sản xuất. Phụ phẩm tạo phiếu nhập nháp.", R(AppRoles.Food, AppRoles.Production),
                Chips(new[] { A("Hiệu suất & phụ phẩm", U("Yield", "Food")) })),
            new("Thu hồi sản phẩm theo lô", "Mở vụ thu hồi: giữ lô, xem khách đã nhận và lô liên quan, ghi thông báo, trả về và đóng vụ.", R(AppRoles.Food, AppRoles.Quality),
                Chips(new[] { A("Thu hồi sản phẩm", U("Recalls", "Food")), A("Truy xuất nguồn gốc", U("Index", "Trace")) })),
        });

    // ------------------------------------------------------------------ 24. Bao bì & carton
    private ScFlow PackagingFlow() => new("packaging", "24. Bao bì & carton: báo giá theo quy cách → mẫu → khuôn bế → trượt giá giấy", "bi-box-seam",
        "Nhà sản xuất thùng carton, hộp in: khai báo giấy và kiểu sóng, tính giá thành theo kích thước, làm mẫu cho khách duyệt, quản lý khuôn bế / bản in và điều chỉnh giá hợp đồng khi giá giấy thay đổi.",
        new List<ScStep>
        {
            new("Khai báo giấy, kiểu sóng và đơn giá", "Nhập định lượng, giá giấy mặt / giấy sóng và hệ số kiểu sóng – căn cứ để tính khổ tấm, trọng lượng và giá thành.", R(AppRoles.Production, AppRoles.Purchasing),
                Chips(new[] { A("Giấy và kiểu sóng carton", U("Crud", "PackSetup", new { key = "papers" })) })),
            new("Báo giá theo quy cách", "Nhập kích thước, kiểu sóng, số màu, bế / dán, số lượng: hệ thống tính khổ tấm, hao hụt từng công đoạn, giá thành và giá chào; báo giá thắng chuyển thành đơn bán.", R(AppRoles.Sales),
                Chips(new[] { A("Báo giá bao bì", U("Index", "PackQuotes")) })),
            new("Làm mẫu và chạy thử", "Lập yêu cầu làm mẫu từ báo giá, ghi ngày làm, ngày gửi, phản hồi và kết quả duyệt của khách; mẫu bị từ chối tạo phiên bản sửa tiếp theo.", R(AppRoles.Sales, AppRoles.Production),
                Chips(new[] { A("Mẫu và chạy thử", U("Index", "PackSamples")) })),
            new("Quản lý khuôn bế và bản in", "Theo dõi khuôn bế, bản in theo khách hàng: chi phí, phần tính cho khách, tuổi thọ, số lượt đã chạy và vị trí lưu.", R(AppRoles.Production),
                Chips(new[] { A("Khuôn bế và bản in", U("Index", "PackTools")) })),
            new("Trượt giá hợp đồng theo giá giấy", "Khi giá giấy đổi, xem đề xuất điều chỉnh giá khung các hợp đồng có gắn báo giá căn cứ và áp dụng giá mới.", R(AppRoles.Sales, AppRoles.Director),
                Chips(new[] { A("Biến động giá giấy", U("PriceWatch", "PackQuotes")), A("Trượt giá hợp đồng", U("Escalation", "Contracts")) })),
        });

    // ------------------------------------------------------------------ 23. Bán lẻ
    private ScFlow RetailFlow() => new("retail", "23. Bán lẻ: mở ca → bán tại quầy → kết ca → hóa đơn tổng hợp", "bi-shop",
        "Chuỗi cửa hàng bán lẻ: mỗi cửa hàng có kho riêng, thu ngân bán theo ca, khách thành viên tích và dùng điểm, cuối ca đếm tiền và hệ thống ghi sổ doanh thu, điều chuyển hàng giữa cửa hàng.",
        new List<ScStep>
        {
            new("Khai báo cửa hàng", "Tạo kho cho mỗi cửa hàng, khai báo cửa hàng với kho, quỹ tiền mặt, tài khoản ngân hàng và quy tắc tích điểm.", R(AppRoles.Admin, AppRoles.Accountant),
                Chips(new[] { A("Cửa hàng", U("Stores", "Retail")) })),
            new("Mở ca và bán tại quầy", "Nhập tiền đầu ca, quét mã vạch, nhận thành viên bằng số điện thoại, dùng điểm, thu tiền mặt / thẻ / chuyển khoản và in hóa đơn bán lẻ. Hàng xuất kho ngay.", R(AppRoles.Retail),
                Chips(new[] { A("Bán tại quầy", U("Pos", "Retail")), A("Thành viên", U("Members", "Retail")) })),
            new("Kết ca", "Đếm tiền trong két và kết ca: hệ thống ghi chênh lệch, lập hóa đơn bán tổng hợp cho khách lẻ và phiếu thu theo hình thức thanh toán.", R(AppRoles.Retail, AppRoles.Accountant),
                Chips(new[] { A("Ca thu ngân", U("Shifts", "Retail")), A("Hóa đơn", U("Index", "Invoices")) })),
            new("Điều chuyển hàng giữa cửa hàng", "Xem tồn từng cửa hàng và chuyển hàng từ cửa hàng còn nhiều sang cửa hàng thiếu.", R(AppRoles.Retail, AppRoles.Warehouse),
                Chips(new[] { A("Tồn & điều chuyển", U("Stock", "Retail")) })),
            new("Xem doanh số và lãi gộp", "So doanh thu, lãi gộp, bình quân mỗi hóa đơn giữa các cửa hàng; mặt hàng bán chạy.", R(AppRoles.Director, AppRoles.Accountant),
                Chips(new[] { A("Doanh số cửa hàng", U("Reports", "Retail")) })),
        });

    // ------------------------------------------------------------------ 18. Dịch vụ & dự án
    private ScFlow ServiceFlow() => new("services", "18. Dịch vụ & dự án → chấm giờ → hóa đơn → lãi lỗ", "bi-kanban",
        "Dịch vụ theo dự án: ghi giờ công, duyệt giờ, thu tiền theo giờ hoặc theo mốc nghiệm thu, thu phí thuê bao định kỳ và theo dõi lãi lỗ từng dự án.",
        new List<ScStep>
        {
            new("Lập dự án và phân công nhân sự", "Chọn khách hàng, cách thu tiền (theo giờ công hoặc mốc nghiệm thu), đơn giá giờ mặc định và VAT. Thêm nhân sự tham gia kèm đơn giá thu / giá vốn mỗi giờ và các mốc nghiệm thu có số tiền.", R(AppRoles.Services, AppRoles.Accountant),
                Chips(new[] { A("Danh sách dự án", U("Index", "Projects")), A("Lập dự án", U("Edit", "Projects")) })),
            new("Ghi giờ công", "Mở dự án, ghi giờ cho nhân viên đã được phân công (không quá 24 giờ mỗi ngày); bỏ chọn Tính tiền với giờ nội bộ. Đơn giá được chốt tại lúc ghi.", R(AppRoles.Services, AppRoles.Accountant),
                Chips(new[] { A("Dự án đang thực hiện", U("Index", "Projects")) })),
            new("Duyệt giờ công", "Người có quyền chọn các dòng chờ duyệt rồi Duyệt hoặc Từ chối. Chỉ giờ đã duyệt mới được lập hóa đơn và tính vào lãi lỗ.", R(AppRoles.Accountant, AppRoles.Director),
                Chips(new[] { A("Chấm giờ & duyệt giờ", U("Timesheets", "Projects")) })),
            new("Nghiệm thu mốc và lập hóa đơn", "Khi khách nghiệm thu một mốc, bấm Nghiệm thu. Bấm Lập hóa đơn để gom giờ đã duyệt và mốc đã nghiệm thu thành hóa đơn bán nháp; kiểm tra rồi phát hành ở mục Hóa đơn. Xóa hoặc hủy hóa đơn thì giờ và mốc được trả về để lập lại.", R(AppRoles.Accountant),
                Chips(new[] { A("Dự án", U("Index", "Projects")), A("Hóa đơn", U("Index", "Invoices")) })),
            new("Thu phí thuê bao định kỳ", "Khai báo hợp đồng thuê bao (phí, chu kỳ tháng, ngày bắt đầu / kết thúc). Mỗi sáng hệ thống tự lập hóa đơn nháp cho kỳ đến hạn, mỗi kỳ một lần; có thể bấm chạy ngay. Kế toán kiểm tra rồi phát hành.", R(AppRoles.Accountant),
                Chips(new[] { A("Hợp đồng thuê bao", U("Subscriptions", "Projects")), A("Lập hợp đồng", U("EditSubscription", "Projects")) })),
            new("Xem lãi lỗ dự án và công suất nhân sự", "Đối chiếu doanh thu đã / chưa lập hóa đơn với giá vốn giờ công để biết lãi gộp từng dự án; xem tỷ lệ giờ tính tiền trên giờ chuẩn của từng nhân viên để cân đối nhân lực.", R(AppRoles.Director, AppRoles.Accountant),
                Chips(new[] { A("Lãi lỗ & công suất", U("Reports", "Projects")) })),
        });

    // ------------------------------------------------------------------ 17. Quản trị và vận hành hệ thống
    private ScFlow AdminFlow() => new("admin", "17. Khởi tạo và quản trị hệ thống", "bi-shield-check",
        "Dành cho quản trị viên và người phụ trách triển khai: thiết lập công ty/chi nhánh, người dùng, quyền, danh mục ban đầu và sao lưu dữ liệu.",
        new List<ScStep>
        {
            new("Khai báo công ty, chi nhánh và tham số", "Thiết lập thông tin pháp nhân, chi nhánh, kỳ kế toán và tham số nghiệp vụ trước khi nhập chứng từ. Kiểm tra đúng chi nhánh đang làm việc khi nhập dữ liệu.", R(AppRoles.Admin, AppRoles.Director),
                Chips(new[] { A("Công ty & chi nhánh", U("Index", "Org")), A("Tham số hệ thống", U("Index", "Settings")) })),
            new("Tạo tài khoản và phân quyền", "Tạo người dùng, gán vai trò đúng nhiệm vụ và kiểm tra các mục menu được phép truy cập. Dùng ma trận phân quyền/ghi đè quyền để thu hẹp quyền theo nhu cầu; thử đăng nhập bằng tài khoản vai trò sau khi cấu hình.", R(AppRoles.Admin),
                Chips(new[] { A("Người dùng", U("Index", "Users")), A("Ma trận phân quyền", U("Permissions", "Org")), A("Quy trình duyệt", U("Rules", "Approvals")) })),
            new("Nạp danh mục ban đầu", "Chuẩn hóa mã hàng, khách hàng, nhà cung cấp, đơn vị tính, phòng ban và số dư/định mức trước khi nhập file. Tải mẫu Excel, kiểm tra dữ liệu hợp lệ rồi nhập; xử lý các dòng lỗi và đối chiếu tổng sau nhập.", R(AppRoles.Admin, AppRoles.Accountant),
                Chips(new[] { A("Nhập dữ liệu Excel", U("Index", "Import")), A("Hàng hóa", U("Index", "Items")), A("Khách hàng", U("Index", "Partners", new { type = "customer" })), A("Nhà cung cấp", U("Index", "Partners", new { type = "vendor" })) })),
            new("Sao lưu và kiểm tra nhật ký", "Chạy sao lưu theo lịch triển khai, kiểm tra thời điểm và trạng thái bản sao lưu. Theo dõi nhật ký thao tác khi cần truy vết ai thay đổi dữ liệu hoặc cấu hình.", R(AppRoles.Admin, AppRoles.Director),
                Chips(new[] { A("Sao lưu dữ liệu", U("Index", "Backup")), A("Nhật ký thao tác", U("Index", "Audit")) })),
            new("Chính sách bảo mật và xác thực hai lớp", "Đặt độ mạnh mật khẩu, số lần nhập sai và thời gian khóa tạm, phân tách nhiệm vụ; mở khóa tài khoản, đặt lại 2FA; xem nhật ký truy cập dữ liệu nhạy cảm. Mỗi người tự bật xác thực hai lớp ở menu tài khoản.", R(AppRoles.Admin),
                Chips(new[] { A("Chính sách bảo mật", U("Index", "Security")), A("Xác thực hai lớp", U("TwoFactor", "Account")) })),
            new("Ủy quyền duyệt và leo thang", "Người vắng mặt ủy quyền duyệt cho người khác; đặt số giờ nhắc và vai trò leo thang cho yêu cầu chờ quá lâu.", R(AppRoles.Admin, AppRoles.Director),
                Chips(new[] { A("Ủy quyền & hạn duyệt", U("Index", "ApprovalExtras")), A("Quy tắc duyệt", U("Rules", "Approvals")) })),
            new("Diễn tập phục hồi sao lưu", "Bấm Diễn tập phục hồi ở bản sao lưu: hệ thống khôi phục vào cơ sở dữ liệu tạm, kiểm tra toàn vẹn rồi xóa; làm ít nhất mỗi tháng.", R(AppRoles.Admin),
                Chips(new[] { A("Sao lưu dữ liệu", U("Index", "Backup")) })),
            new("Hồ sơ pháp lý & giấy phép", "Lưu giấy phép kinh doanh, PCCC, môi trường, ISO… kèm hạn và người phụ trách; giấy sắp hết hạn vào cảnh báo hệ thống, gia hạn tại chỗ và lưu lịch sử.", R(AppRoles.Accountant),
                Chips(new[] { A("Giấy phép", U("Index", "Licenses")), A("Thêm giấy phép", U("Edit", "Licenses")) })),
            new("Việc cần làm hôm nay", "Trang chủ gom việc theo vai trò: chứng từ chờ duyệt, thu nợ, đơn đến hạn, bản kê chi phí, đối chiếu công nợ, an toàn PCCC, giấy phép, xe chưa đến cửa kho; bấm vào dòng để mở đúng màn hình xử lý.", R(AppRoles.Admin),
                Chips(new[] { A("Trang chủ", U("Index", "Home")) })),
            new("Nhập và xuất danh sách bằng Excel", "Mọi bảng danh sách có nút Xuất Excel (đúng cột và dòng đang xem). Nhập hàng loạt bằng file mẫu: danh mục, bảng giá, định mức, tài sản, kho, hợp đồng, thiết bị PCCC, giấy phép; có bước xem trước báo lỗi từng dòng.", R(AppRoles.Admin, AppRoles.Accountant),
                Chips(new[] { A("Nhập Excel", U("Index", "Import")), A("Số dư đầu kỳ", U("Index", "OpeningBalance")) })),
        });

    // ------------------------------------------------------------------ 9. Tùy biến
    private ScFlow CustomizeFlow() => new("customize", "9. Cá nhân hóa giao diện", "bi-palette",
        "Mỗi người dùng tự chỉnh giao diện làm việc; mọi thiết lập lưu theo tài khoản.",
        new List<ScStep>
        {
            new("Cấu hình giao diện", "Vị trí menu (trái / phải / trên / dưới), kiểu menu, màu chủ đạo, phông chữ, cỡ chữ, bảng gọn.", R(AppRoles.Accountant, AppRoles.Sales),
                Chips(new[] { A("Cấu hình giao diện", U("Index", "Preferences")) })),
            new("Trang yêu thích", "Bấm ★ cạnh tiêu đề trang hoặc chức năng trong menu để ghim; sắp xếp trên trang chủ.", R(AppRoles.Accountant, AppRoles.Sales),
                Chips(new[] { A("Trang chủ", U("Index", "Home")) })),
            new("Bố cục bảng dữ liệu", "Ẩn / hiện cột, kéo đổi thứ tự cột, kéo mép để chỉnh độ rộng trên mọi bảng danh sách.", R(AppRoles.Accountant, AppRoles.Warehouse),
                Chips(new[] { A("Hàng hóa, vật tư", U("Index", "Items")), A("Phiếu kiểm tra", U("Index", "QcInspections")) })),
        });
}
