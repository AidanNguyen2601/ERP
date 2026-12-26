namespace ERP.Web.Services;

/// <summary>Mức độ ưu tiên của một nghiệp vụ trong hướng dẫn: Quan trọng (cốt lõi), Thường dùng, Nâng cao / tùy chọn</summary>
public enum GuideLevel { Critical = 1, Common = 2, Advanced = 3 }

/// <summary>Một nghiệp vụ: tóm tắt, các bước làm và chức năng (mục menu) để mở. MenuKey trùng Key trong Menu.cs; Path ghi đè đường dẫn khi cần mở đúng màn hình con.</summary>
public sealed record GuideTopic(string Id, string Title, GuideLevel Level, string Summary, string? MenuKey, string[] Steps, string? Tip = null, string? Path = null, string[]? Also = null);

public sealed record GuideModule(string Key, string Title, string Icon, string Summary, GuideTopic[] Topics)
{
    public int Count(GuideLevel l) => Topics.Count(t => t.Level == l);
}

public sealed record GuideScenarioRef(string Key, string Title, string Icon);

/// <summary>Nội dung hướng dẫn theo phân hệ (tab “Theo phân hệ”) và danh sách kịch bản nghiệp vụ (tab “Kịch bản nghiệp vụ”)</summary>
public static partial class GuideCatalog
{
    private const GuideLevel Q = GuideLevel.Critical, C = GuideLevel.Common, A = GuideLevel.Advanced;
    private static GuideTopic T(string id, string title, GuideLevel level, string summary, string? menuKey, string[] steps, string? tip = null, string? path = null) => new(id, title, level, summary, menuKey, steps, tip, path);

    private static GuideModule[]? _all;
    /// <summary>Nội dung đầy đủ = chủ đề gốc + chủ đề bổ sung (GuideCatalog.More.cs) theo từng phân hệ</summary>
    public static GuideModule[] Modules => _all ??= BaseModules.Select(m => More().TryGetValue(m.Key, out var extra) ? m with { Topics = m.Topics.Concat(extra).ToArray() } : m).ToArray();

    /// <summary>Phân hệ hướng dẫn gom theo khối nghiệp vụ, cùng cách gom với menu (Menu.Areas)</summary>
    public static readonly (string Title, string Icon, string[] Keys)[] ModuleAreas =
    {
        ("Bắt đầu", "bi-flag", new[] { "tong-quan" }),
        ("Mua – bán – kho", "bi-shop-window", new[] { "ban-hang", "mua-hang", "kho" }),
        ("Sản xuất & chất lượng", "bi-building-gear", new[] { "san-xuat", "mes", "chat-luong", "bao-tri" }),
        ("Theo ngành", "bi-grid-3x3-gap", new[] { "bao-bi", "logistics", "distribution", "retail", "construction", "food", "dich-vu" }),
        ("Tài chính – kế toán", "bi-bank", new[] { "ke-toan", "tai-chinh" }),
        ("Nhân sự & hành chính", "bi-people", new[] { "nhan-su" }),
        ("Báo cáo & quản trị", "bi-sliders", new[] { "danh-muc", "mau-word", "he-thong" }),
    };

    private static readonly GuideModule[] BaseModules =
    {
        new("tong-quan", "Tổng quan & báo cáo", "bi-grid-1x2", "Nơi bắt đầu mỗi ngày: xem tình hình, việc cần làm, cảnh báo và báo cáo.", new[]
        {
            T("home", "Trang chủ và tìm chức năng", Q, "Vào đúng phân hệ nhanh, ghim chức năng hay dùng.", "home", new[]
            {
                "Khối “Việc cần làm hôm nay” ở đầu trang chủ gom việc thuộc vai trò của bạn: chứng từ chờ duyệt, khách lỡ hẹn thanh toán, đơn đến hạn giao, đơn mua quá hạn, lệnh sản xuất trễ, hàng sắp hết hạn, bản kê chi phí chờ duyệt hoặc thanh toán, biên bản đối chiếu công nợ chưa phản hồi, việc an toàn PCCC, giấy phép sắp hết hạn, xe chưa đến cửa kho... Bấm vào dòng để mở đúng màn hình xử lý; không có việc thì khối không hiện.",
                "Menu và trang chủ gom phân hệ theo khối: Mua – bán – kho, Sản xuất & chất lượng, Theo ngành, Tài chính – kế toán, Nhân sự & hành chính, Báo cáo & quản trị. Bấm tên khối để mở hoặc thu gọn; hệ thống nhớ khối bạn đã mở.",
                "Chức năng riêng của ngành (bao bì, logistics, phân phối, bán lẻ, xây dựng, thực phẩm, dịch vụ) nằm ở khối Theo ngành; chỉ hiện phân hệ bạn được phép dùng.",
                "Gõ vào ô “Tìm chức năng” ở đầu menu trái để tìm theo tên; bấm dấu sao cạnh tên để thêm vào mục Yêu thích.",
                "Nếu công ty có nhiều chi nhánh, chọn chi nhánh ở thanh trên trước khi tạo chứng từ — danh sách và số liệu chỉ thuộc chi nhánh đang chọn."
            }, "Chuông thông báo ở góc phải cho biết việc chờ duyệt và cảnh báo mới."),
            T("dashboard", "Dashboard widget tự chỉnh", C, "Màn hình tổng hợp gồm các ô (widget) bạn tự thêm, bớt và sắp xếp.", "report-dashboard", new[]
            {
                "Bấm “Tùy chỉnh”, rồi “Thêm widget” để chọn từ danh mục theo quyền của bạn; kéo thả để đổi thứ tự.",
                "Bấm ⚙ trên một widget để đổi tiêu đề, độ rộng, khoảng thời gian, số dòng, kiểu hiển thị, lọc theo xưởng và đặt ngưỡng màu (đỏ/vàng).",
                "Bấm ⤢ để xem chi tiết; bấm “In / PDF” để in hoặc lưu thành PDF; “Về mặc định theo vai trò” để quay lại bố cục chuẩn.",
                "Admin / Giám đốc có thể đặt bố cục hiện tại làm mặc định cho một vai trò (tùy chọn áp ngay cho mọi người)."
            }, "Bố cục được lưu riêng cho từng người dùng."),
            T("exec", "Dashboard điều hành", C, "Doanh thu, tiền, công nợ, tồn kho, sản xuất và cảnh báo trên một trang.", "report-exec", new[]
            {
                "Chỉ người có quyền xem tài chính mới mở được; số liệu tự làm mới mỗi 60 giây.",
                "Đối chiếu doanh thu tháng với tháng trước, tuổi nợ phải thu và khách hàng lớn nhất để phát hiện bất thường.",
                "Bấm vào cảnh báo hoặc chỉ số để lần xuống chứng từ chi tiết."
            }),
            T("alerts", "Cảnh báo tự động", C, "Hệ thống tự nhắc nợ quá hạn, tồn thấp, hợp đồng sắp hết hạn, việc chờ duyệt…", "report-alerts", new[]
            {
                "Mở Báo cáo → Cảnh báo tự động để xem danh sách đang hiệu lực, mức Khẩn / Lưu ý / Tin.",
                "Mỗi người chỉ thấy nhóm cảnh báo liên quan đến quyền của mình; con số trên biểu tượng chuông cập nhật theo danh sách này.",
                "Admin bật/tắt từng quy tắc và chỉnh ngưỡng ở cùng màn hình."
            }),
            T("report-center", "Trung tâm báo cáo và báo cáo động", C, "Chọn báo cáo có sẵn hoặc tự dựng báo cáo theo trường, điều kiện, nhóm.", "report-center", new[]
            {
                "Mở Trung tâm báo cáo để chọn báo cáo theo phân hệ; chọn đúng kỳ, chi nhánh và bộ lọc trước khi xem.",
                "Dùng Báo cáo động để chọn bộ dữ liệu, trường, điều kiện lọc, nhóm và sắp xếp; lưu lại với tên dễ nhận biết.",
                "Xuất Excel/CSV khi cần; chia sẻ báo cáo chỉ khi dữ liệu và quyền cho phép."
            }, "Không so sánh hai báo cáo khác kỳ hoặc khác phạm vi."),
            T("report-sched", "Lịch gửi báo cáo qua email", A, "Tự gửi báo cáo đã lưu cho người nhận theo ngày/tuần/tháng.", "report-sched", new[]
            {
                "Lưu báo cáo trước, sau đó tạo lịch: chọn báo cáo, tần suất, định dạng (Excel/CSV) và danh sách email nhận.",
                "Kiểm tra máy chủ SMTP đã cấu hình ở Tham số hệ thống; nếu chưa, email nằm trong hộp thư đi.",
                "Dùng “Chạy ngay” để thử trước khi bật lịch."
            }),
            T("report-stock", "Sổ nhật ký, lưu chuyển tiền, nhập – xuất – tồn", A, "Các báo cáo chuẩn thường dùng cuối kỳ.", "report-nxt", new[]
            {
                "Chọn khoảng ngày đúng với kỳ cần báo cáo; báo cáo phát sinh dùng khoảng ngày, báo cáo số dư dùng ngày chốt.",
                "Từ dòng tổng hợp bấm xuống để lần tới chứng từ gốc.",
                "Xuất file để lưu trữ hoặc gửi cho kế toán trưởng."
            })
        }),

        new("mua-hang", "Mua hàng", "bi-cart3", "Từ nhu cầu mua, hỏi giá, đặt hàng, nhận hàng đến đối chiếu hóa đơn.", new[]
        {
            T("pr", "Đề nghị mua hàng", C, "Người cần hàng lập nhu cầu để duyệt và chuyển thành đơn mua.", "pr", new[]
            {
                "Mua hàng → Đề nghị mua hàng → Thêm: nhập ngày cần hàng, bộ phận, mục đích và từng dòng vật tư với số lượng, đơn giá dự kiến.",
                "Lưu nháp hoặc gửi duyệt; trạng thái đi từ Nháp → Chờ duyệt → Đã duyệt → Đã lập đơn mua / báo giá.",
                "Khi đã duyệt, chọn các dòng cần mua để tạo đơn mua, hoặc tạo RFQ nếu cần so sánh báo giá."
            }, "Có thể tạo đề nghị từ cảnh báo tồn thấp hoặc kết quả MRP để khỏi nhập lại."),
            T("rfq", "Yêu cầu báo giá (RFQ)", A, "Hỏi giá nhiều nhà cung cấp rồi chọn nhà trúng thầu.", "rfq", new[]
            {
                "Tạo RFQ: hạn nhận báo giá, điều kiện, mặt hàng, số lượng và các nhà cung cấp được mời.",
                "Khi nhận báo giá, nhập đơn giá từng mặt hàng cho từng nhà cung cấp.",
                "So sánh giá, thời gian giao, điều kiện; chọn nhà trúng rồi tạo đơn mua từ RFQ."
            }),
            T("po", "Đơn mua hàng và nhận hàng", Q, "Lập đơn, duyệt theo ngưỡng, nhận hàng nhiều lần, theo dõi còn lại.", "po", new[]
            {
                "Lập đơn: chọn nhà cung cấp, kho nhận, ngày đặt/giao, thêm dòng hàng (số lượng, đơn giá, thuế). Lưu nháp hoặc Lưu & gửi duyệt.",
                "Đơn dưới ngưỡng cấu hình tự duyệt; từ ngưỡng trở lên chuyển Ban Giám đốc.",
                "Khi hàng về, mở đơn → Nhận hàng, nhập số lượng thực nhận (không nhập số đặt nếu thực tế khác) và lô/hạn dùng nếu có.",
                "Nhận nhiều đợt: trạng thái chuyển Nhận một phần → Đã nhận đủ."
            }, "Hàng tồn kho phải đi qua đơn mua + nhận hàng, không nhập bằng hóa đơn mua trực tiếp."),
            T("match3", "Đối chiếu 3 bên", C, "So đơn mua ↔ số đã nhận ↔ hóa đơn nhà cung cấp.", "match3", new[]
            {
                "Mở Đối chiếu 3 bên, chọn nhà cung cấp hoặc đơn mua cần kiểm tra.",
                "Xem chênh lệch số lượng và đơn giá giữa ba chứng từ; làm rõ trước khi ghi nhận thanh toán.",
                "Thay đổi đơn giá vượt ngưỡng có thể cần cấp duyệt."
            }),
            T("landed", "Chi phí mua hàng (vận chuyển, bảo hiểm, thuế nhập khẩu)", A, "Phân bổ chi phí phát sinh vào giá trị hàng nhập.", "landed", new[]
            {
                "Tạo chi phí, liên kết đơn mua, chọn loại chi phí, nhà cung cấp dịch vụ, số tiền trước thuế, VAT và tài khoản đối ứng.",
                "Chọn cách phân bổ theo số lượng hoặc giá trị.",
                "Phần phân bổ được cộng vào giá trị hàng còn trong kho; phần đã xuất đi vào giá vốn."
            }),
            T("suppliers", "Đánh giá nhà cung cấp", A, "Chấm điểm chất lượng, giao hàng, giá, dịch vụ theo kỳ.", "suppliers", new[]
            {
                "Chọn nhà cung cấp và kỳ đánh giá; nhập điểm 0–10 cho từng tiêu chí.",
                "Ghi nhận xét và bằng chứng (ví dụ số phiếu kiểm tra, số lần giao trễ).",
                "Điểm chất lượng, giao hàng và giá được điền sẵn từ dữ liệu thật: tỷ lệ phiếu kiểm tra đầu vào đạt và số lượng lỗi, giao đúng hạn theo đơn mua và xe đến đúng giờ theo lịch cửa kho, giá so với bình quân của mọi nhà cung cấp cùng mặt hàng.",
                "Bấm Chấm điểm tự động ở danh sách để chấm cả loạt nhà cung cấp có đơn mua trong 12 tháng (điểm dịch vụ lấy mặc định ở Cài đặt Supplier.DefaultServiceScore); xếp hạng cập nhật và được dùng khi Đề xuất đặt hàng chọn nhà cung cấp.",
                "Dùng điểm để chọn nhà cung cấp khi làm RFQ — chỉ hữu ích khi tiêu chí áp dụng nhất quán."
            }),
            T("pur-price", "Bảng giá mua và lịch sử giá", C, "Lưu giá đã thỏa thuận với từng nhà cung cấp và theo dõi biến động giá.", "pur-pricelist", new[]
            {
                "Mua hàng → Bảng giá mua → Thêm: chọn nhà cung cấp, mặt hàng, đơn giá, hiệu lực từ ngày – đến ngày, số lượng tối thiểu nếu có.",
                "Khi lập đơn mua, hệ thống gợi ý giá còn hiệu lực; mọi lần thay đổi giá được ghi lại trong Lịch sử giá.",
                "Mở Lịch sử giá để so sánh giá theo thời gian hoặc giữa các nhà cung cấp trước khi đàm phán."
            }, "Đóng hiệu lực dòng giá cũ thay vì sửa đè để giữ được lịch sử."),
            T("pur-receipts", "Nhập hàng về kho từ đơn mua", C, "Theo dõi các phiếu nhập kho phát sinh từ đơn mua và hàng còn chờ về.", "pur-receipts", new[]
            {
                "Mua hàng → Nhập hàng về kho: lọc theo nhà cung cấp, kho, kỳ; xem phiếu đã nhập và phần còn thiếu so với đơn mua.",
                "Bật “Luồng nhập kho tự động (GR)” ở Cấu hình để hệ thống tự tạo phiếu nhập khi đơn mua đạt điều kiện đã chọn.",
                "Đối chiếu số lượng nhập với hóa đơn mua ở bước đối chiếu 3 bên."
            }),
            T("pur-config", "Cấu hình quy trình mua và chênh lệch giá PR/PO", A, "Chọn các bước bắt buộc trong quy trình mua và ngưỡng cảnh báo khi giá đặt cao hơn giá đề nghị.", "pur-cfg-process", new[]
            {
                "Mua hàng → Cấu hình quy trình: bật/tắt các bước (duyệt, hỏi giá, kiểm tra đầu vào) theo chính sách công ty.",
                "Cấu hình tham số chênh lệch giá PR/PO: đặt tỷ lệ cho phép; vượt ngưỡng thì đơn mua bị cảnh báo hoặc phải duyệt thêm.",
                "Xem Báo cáo chênh lệch giá PR/PO để biết các đơn vượt ngưỡng."
            }),
            T("pur-reports", "Báo cáo mua hàng", C, "Nhóm báo cáo: yêu cầu mua, nhật ký mua hàng, thực hiện đơn, phải trả, sổ chi tiết, theo mặt hàng/nhà cung cấp, thống kê.", "pur-rpt-exec", new[]
            {
                "Mua hàng → nhóm Báo cáo: chọn báo cáo, đặt kỳ, nhà cung cấp, mặt hàng, kho rồi bấm Xem.",
                "Bấm tiêu đề hoặc số chứng từ để mở chứng từ gốc; bấm Xuất Excel để lưu bảng đang xem.",
                "Báo cáo chi tiết phải trả giúp đối chiếu công nợ nhà cung cấp trước khi thanh toán."
            })
        }),

        new("bao-bi", "Bao bì & carton", "bi-box2", "Báo giá theo quy cách, mẫu, khuôn, ghép khổ cuộn, giá giấy và lãi lỗ theo đơn, theo khách.", new[]
        {
            T("pack-quotes", "Báo giá bao bì theo quy cách", Q, "Tính tấm, trọng lượng giấy, giá thành và giá chào thùng carton; chuyển thành đơn bán và định mức.", "pack-quotes", new[]
            {
                "Khai báo giấy (định lượng, giá mua theo kg) và kiểu sóng ở Giấy và kiểu sóng carton; chỉnh đơn giá gia công ở Đơn giá gia công.",
                "Lập báo giá: khách hàng, kích thước dài × rộng × cao, kiểu sóng, giấy mặt, giấy sóng, số màu in, bế, dán, số lượng, hao hụt, lợi nhuận, khuôn. Kết quả hiện ngay khi nhập.",
                "Đánh dấu Đã gửi khách, Khách chấp nhận hoặc Không thành; có thể Sao chép để lập báo giá tương tự.",
                "Biến động giá giấy: mỗi lần sửa đơn giá giấy được ghi lại; màn Biến động giá giấy tính lại các báo giá chưa chuyển đơn theo giá hiện hành, cho thấy lợi nhuận còn lại nếu giữ giá chào cũ và cho phép tính lại từng báo giá hoặc hàng loạt theo ngưỡng lệch.",
                "Khách chấp nhận: bấm Tạo đơn bán để sinh thành phẩm, định mức (kg giấy trên một thùng, gắn mặt hàng kho cho từng loại giấy) và đơn bán nháp. Báo giá đã chuyển bị khóa."
            }),
            T("pack-tools", "Khuôn bế và bản in", Q, "Theo dõi khuôn của từng khách: tuổi thọ, số tấm đã chạy, cảnh báo, tiền khuôn chưa thu.", "pack-tools", new[]
            {
                "Báo giá có chi phí khuôn khi Tạo đơn bán sẽ tự sinh khuôn ở trạng thái Chờ làm, gắn khách hàng và sản phẩm; hoặc tạo tay bằng Khuôn mới.",
                "Khi khuôn làm xong, chuyển sang Đang dùng, nhập tuổi thọ (số tấm) và vị trí lưu.",
                "Hoàn thành lệnh sản xuất của sản phẩm sẽ tự cộng số tấm đã chạy vào khuôn đang dùng; có thể ghi tay ở chi tiết khuôn.",
                "Màn danh sách cảnh báo khuôn dùng quá 80% tuổi thọ, khuôn nằm không hơn 180 ngày và tiền khuôn khách chưa trả.",
                "Báo giá lần sau chọn khuôn có sẵn thì tiền khuôn không cộng vào giá thùng."
            }),
            T("pack-escalation", "Trượt giá hợp đồng theo giá giấy", Q, "Đề xuất điều chỉnh giá khung hợp đồng bán khi giá giấy đổi.", "pack-escalation", new[]
            {
                "Ở hợp đồng bán, mục Trượt giá theo giá giấy: gắn từng dòng giá khung với báo giá bao bì đã chuyển đơn của cùng khách và cùng mặt hàng. Giá chào của báo giá làm mốc.",
                "Khi giá giấy đổi, màn Trượt giá hợp đồng tính lại báo giá theo giá giấy hiện hành, giữ nguyên tỷ lệ lợi nhuận, và đề xuất giá khung mới = giá khung hiện tại + chênh lệch giá chào so với mốc. Chỉ hiện dòng lệch từ ngưỡng (Pack.EscalationThresholdPct, mặc định 3%).",
                "Ban Giám đốc hoặc Quản trị bấm Áp dụng: giá khung đổi, mốc dịch sang giá chào mới, lịch sử được ghi. Đơn đã đặt giữ giá cũ; đơn mới lấy giá khung mới."
            }, "Báo giá căn cứ phải đã chuyển thành đơn bán để có mặt hàng; chỉ áp dụng cho hợp đồng bán đang hiệu lực."),
            T("pack-actual", "Giá thành thực tế so với báo giá", Q, "So giá thành thực tế của lệnh sản xuất đã xong với giá thành báo giá để biết lãi lỗ thật.", "pack-actual", new[]
            {
                "Mở báo cáo, chọn kỳ theo ngày hoàn thành lệnh. Chỉ lệnh có đơn bán sinh từ báo giá bao bì mới được so.",
                "Giá thành thực tế = nguyên vật liệu, nhân công và chi phí chung của lệnh chia số lượng hoàn thành; khuôn, bản in tính như trong báo giá.",
                "Cột chênh lệch cho biết thực tế đắt hơn hay rẻ hơn dự toán; dòng đỏ là lệnh bán dưới giá vốn thực tế.",
                "Bấm vào lệnh để xem chi tiết. Mục Lãi lỗ bao bì theo khách hàng sắp khách lỗ nhiều nhất lên đầu để rà lại bảng giá."
            }, "Muốn số liệu đúng, lệnh sản xuất cần xuất đủ vật tư và hoàn thành với nhân công, chi phí chung đã nhập."),
            T("pack-samples", "Mẫu và chạy thử", Q, "Quản lý mẫu gửi khách duyệt trước khi sản xuất hàng loạt.", "pack-samples", new[]
            {
                "Yêu cầu làm mẫu: chọn khách hàng, báo giá bao bì (nếu có quy cách), số lượng mẫu và hạn gửi.",
                "Làm xong thì ghi ngày và chi phí làm mẫu; gửi khách thì ghi ngày gửi. Phiếu quá hạn gửi được tô đỏ.",
                "Khách duyệt: bắt buộc ghi thông số chuẩn đã duyệt (kích thước, màu, vật liệu) để sản xuất đối chiếu; có thể ghi phí mẫu thu khách.",
                "Khách không duyệt: ghi lý do, hệ thống lập luôn lần làm mẫu kế tiếp (lần 2, 3...) kèm góp ý của khách.",
                "Bật Pack.RequireApprovedSample ở Cài đặt để chỉ cho chuyển báo giá thành đơn khi đã có mẫu được duyệt; đơn bán ghi sẵn số phiếu mẫu đã duyệt. Đầu danh sách có tỷ lệ duyệt ngay lần đầu, thời gian đến khi duyệt và số mẫu đã thành đơn."
            }, "Một báo giá có thể có nhiều lần làm mẫu; chỉ cần một lần được duyệt là đủ điều kiện chuyển đơn."),
            T("pack-rollplan", "Ghép đơn theo khổ cuộn", Q, "Gợi ý ghép các đơn cùng loại giấy lên một lượt chạy máy sóng để giảm phần xén bỏ.", "pack-rollplan", new[]
            {
                "Khai báo khổ cuộn giấy máy sóng, biên xén, số tấm song song tối đa và mức dư cho phép ở Cài đặt (nhóm Bao bì: Pack.RollWidths, Pack.EdgeTrimMm, Pack.MaxUps, Pack.OverrunTolPct).",
                "Báo cáo lấy nhu cầu từ đơn bán đang mở của báo giá bao bì, đã trừ tồn thành phẩm và lệnh sản xuất đang mở, cộng hao hụt của báo giá.",
                "Mỗi lượt gợi ý cho biết khổ cuộn, chiều dài chạy, các đơn ghép cạnh nhau (số tấm song song), tỷ lệ xén và hạn giao sớm nhất. Đơn có hạn giao sớm nhất được xếp trước.",
                "Dòng tổng kết so phần xén của gợi ý với phần xén nếu mỗi đơn chạy riêng. Đây chỉ là gợi ý: không tự đổi lệnh sản xuất, người lập kế hoạch quyết định và tạo lệnh như thường lệ."
            }, "Chỉ ghép các đơn cùng sóng, giấy mặt, giấy sóng; đơn có khổ tấm lớn hơn khổ cuộn lớn nhất được liệt kê riêng.")
        }),
        new("logistics", "Logistics & vận tải", "bi-truck-front", "Nhận đơn vận chuyển, xếp xe, theo dõi giao hàng, kho 3PL tính phí lưu kho, lô giao nhận và lãi lỗ từng chuyến.", new[]
        {
            T("logi-orders", "Đơn vận chuyển, xếp xe và giao hàng (POD)", Q, "Nhận đơn của khách, xếp lên chuyến theo tải trọng, theo dõi hành trình và xác nhận giao.", "logi-orders", new[]
            {
                "Bấm Nhận đơn vận chuyển: chọn khách, điểm lấy / giao, trọng lượng, thể tích, số pallet và hạn giao. Chọn bảng cước để hệ thống tự tính cước, hoặc nhập cước tay.",
                "Mở đơn, xếp lên một chuyến chưa chạy (lập chuyến và khai báo xe ở mục Chuyến giao hàng). Hệ thống chặn khi tổng tải vượt tải trọng, vượt thể tích thùng hoặc xe hết hạn đăng kiểm.",
                "Khi hàng đi, ghi mốc Đã lấy hàng, Đang vận chuyển (kèm vị trí) hoặc Giao thất bại (bắt buộc lý do). Tài xế cũng làm được trên ứng dụng di động.",
                "Giao xong bấm Đã giao và nhập tên người nhận (POD), kèm ảnh giao hàng và số tiền thu hộ đã thu. Trên ứng dụng, tài xế chụp ảnh, lấy chữ ký người nhận và hệ thống ghi tọa độ lúc giao. Đơn đã giao được lập hóa đơn cước (kèm phụ phí): chọn khách ở danh sách rồi bấm Lập hóa đơn các đơn đã giao; xóa hoặc hủy hóa đơn thì đơn được lập lại.",
            }, "Đơn đã xếp xe chỉ gỡ được khi chưa lấy hàng."),
            M("logi-rates", "Bảng cước vận chuyển", C, "Khai báo giá cước theo tuyến để báo giá và tính cước nhanh.", "logi-rates", null, new[]
            {
                "Tạo bảng cước cho từng tuyến: điểm đi, điểm đến, giá mỗi kg, giá mỗi m³, cước tối thiểu và phụ phí nhiên liệu.",
                "Cước tính theo giá trị cao hơn giữa trọng lượng và thể tích, không thấp hơn cước tối thiểu, rồi cộng phụ phí nhiên liệu.",
                "Khi nhận đơn, chọn bảng cước và để trống ô cước để hệ thống tự điền; muốn giá riêng cho khách thì nhập cước tay.",
            }),
            M("logi-fleet", "Đội xe: tải trọng và hạn giấy tờ", C, "Bổ sung thể tích thùng, hạn đăng kiểm và bảo hiểm cho xe giao hàng.", "logi-fleet", null, new[]
            {
                "Xe được khai báo ở mục Chuyến giao hàng (biển số, tài xế, tải trọng). Ở đây nhập thêm thể tích thùng, hạn đăng kiểm và hạn bảo hiểm.",
                "Giấy tờ sắp hết hạn trong 30 ngày hiện thành cảnh báo ở đầu trang và trong Báo cáo logistics.",
                "Xe hết hạn đăng kiểm không được xếp đơn vào chuyến chạy sau ngày hết hạn.",
            }),
            T("logi-3pl", "Kho 3PL: hàng của khách", C, "Quản lý hàng của khách gửi kho, tách khỏi tồn kho và sổ kế toán của công ty.", "logi-3pl", new[]
            {
                "Thêm mã hàng của từng chủ hàng (mã, tên, đơn vị, vị trí kệ).",
                "Ghi nhập kho và xuất kho: số lượng và số pallet chiếm chỗ. Hệ thống chặn xuất quá tồn của hàng và quá số pallet chủ hàng đang chiếm.",
                "Đã tính phí kho đến ngày nào thì không ghi thêm giao dịch trong kỳ đó, để hóa đơn không bị lệch.",
            }, "Hàng 3PL không phải tài sản của công ty nên không vào tồn kho và không hạch toán."),
            T("logi-fees", "Phí kho và hóa đơn lưu kho", Q, "Tính phí lưu kho theo pallet-ngày và phí nhập / xuất, lập hóa đơn cho chủ hàng.", "logi-fees", new[]
            {
                "Lập hợp đồng lưu kho cho chủ hàng: phí lưu mỗi pallet mỗi ngày, phí nhập và phí xuất mỗi pallet, thuế GTGT, thời hạn.",
                "Trang này tự tính phí kỳ chưa lập hóa đơn (đến hết hôm qua): pallet-ngày lấy tồn cuối mỗi ngày nhân đơn giá, cộng phí nhập / xuất.",
                "Bấm Lập hóa đơn để tạo hóa đơn bán nháp (ba dòng: lưu kho, nhập, xuất). Kỳ sau tự bắt đầu ngay sau kỳ trước.",
                "Xóa hoặc hủy hóa đơn thì kỳ đó được tính lại. Hợp đồng đã tính phí không đổi được ngày bắt đầu và đơn giá.",
            }),
            T("logi-forwarding", "Lô hàng giao nhận", C, "Theo dõi lô hàng xuất nhập khẩu: vận đơn, container, thông quan, doanh thu và chi phí.", "logi-forwarding", new[]
            {
                "Nhận lô giao nhận: khách, phương thức (biển, không, bộ, sắt), Incoterms, cảng đi / đến, ETD, ETA.",
                "Cập nhật số vận đơn (B/L, AWB), số container, tàu hoặc chuyến, số tờ khai hải quan và trạng thái theo từng chặng.",
                "Nhập doanh thu và chi phí của lô, hoặc từng khoản thu / chi theo đối tác ở chi tiết lô (trang Container & hải quan): ngoại tệ quy đổi theo tỷ giá, lập hóa đơn mua theo từng nhà cung cấp, in giấy báo nợ cho khách. Bấm Lập hóa đơn để tạo hóa đơn bán nháp cho khách.",
            }),
            T("logi-dispatch", "Điều phối xe theo ngày", Q, "Kéo thả đơn vào chuyến, gợi ý gom đơn theo vùng giao, xuất phát / hoàn thành chuyến, xem vị trí xe.", "logi-dispatch", new[]
            {
                "Chọn ngày. Cột trái là đơn chờ xếp xe (đơn quá hạn giao màu đỏ), bên phải là các chuyến trong ngày với thanh tải trọng.",
                "Kéo một đơn thả vào chuyến để xếp xe (hệ thống chặn khi vượt tải trọng, thể tích hoặc xe hết hạn đăng kiểm); kéo về cột trái để gỡ.",
                "Bảng Gợi ý gom đơn nhóm đơn theo vùng giao (tỉnh / thành ở cuối địa chỉ) và xếp vào xe công ty còn rảnh vừa tải nhất; nhập km rồi bấm Lập chuyến.",
                "Khi xe chạy bấm Xuất phát; giao xong mọi đơn thì nhập km thực tế (và cước thực tế nếu xe thuê) rồi bấm Hoàn thành. Chuyến hoàn thành mới vào báo cáo lãi lỗ xe và lương chuyến.",
                "Tài xế bật Chia sẻ vị trí chuyến trên ứng dụng di động: vị trí mới nhất hiện trên thẻ chuyến (mở bản đồ), và trên trang tra cứu của khách.",
            }, "Khách tra cứu hành trình tại trang /Track bằng mã tra cứu in ở chi tiết đơn; trang này không hiện giá cước."),
            T("logi-costs", "Chi phí xe và tài xế", Q, "Nhiên liệu, cầu đường, sửa chữa theo xe; tạm ứng và quyết toán chuyến; lương chuyến; lãi lỗ và mức tiêu hao nhiên liệu theo xe.", "logi-costs", new[]
            {
                "Ở Đội xe, gắn tài xế là nhân viên cho từng xe và khai báo lương mỗi chuyến, lương mỗi km.",
                "Ghi chi phí: xe, chuyến (nếu có), loại, số tiền, số lít (với nhiên liệu). Công ty chi thì hệ thống lập phiếu chi ngay; công nợ nhà cung cấp chỉ ghi để theo dõi (hạch toán khi nhập hóa đơn mua).",
                "Trước chuyến, bấm Tạm ứng để chi tiền đi đường cho tài xế (Nợ 141). Trên đường tài xế tự chi thì ghi với Ai chi = Tài xế ứng trước.",
                "Về bãi bấm Quyết toán ở chuyến: hệ thống lập bản kê chi phí của tài xế và gửi duyệt; kế toán duyệt và thanh toán ở mục Chi phí & hoàn ứng nhân viên, tạm ứng được cấn trừ tự động.",
                "Bảng Lãi lỗ theo xe: cước thu của các đơn đã giao trên chuyến hoàn thành trừ chi phí xe, lương chuyến và cước xe thuê; kèm mức tiêu hao lít / 100 km.",
            }),
            T("logi-carriers", "Nhà xe thuê ngoài", C, "Giá cước mua theo tuyến, giao đơn cho nhà xe, bảng kê cước phải trả và hóa đơn mua, so lãi xe nhà / xe thuê.", "logi-carriers", new[]
            {
                "Khai báo giá cước của từng nhà xe theo tuyến: giá mỗi chuyến, giá mỗi kg, cước tối thiểu, thuế GTGT.",
                "Ở chi tiết đơn vận chuyển mới nhận, chọn Giao nhà xe: hệ thống liệt kê nhà xe có giá cho tuyến, rẻ nhất lên đầu; để trống ô cước thì lấy theo bảng giá. Đơn giao nhà xe theo dõi hành trình như đơn thường.",
                "Cuối kỳ, bảng Cước phải trả liệt kê các đơn giao nhà xe đã giao và các chuyến xe thuê đã hoàn thành chưa lập bảng kê. Bấm Lập bảng kê & hóa đơn mua: hệ thống tạo hóa đơn mua nháp; kế toán nhập số hóa đơn của nhà xe rồi phát hành (Nợ 6277 / Có 331).",
                "Xóa hoặc hủy hóa đơn mua thì các đơn / chuyến được lập bảng kê lại. Bảng So lãi theo cách chạy cho thấy lãi của xe công ty, xe thuê theo chuyến và giao nhà xe.",
            }),
            T("logi-containers", "Container và hải quan", C, "Mốc container, phí lưu container (DEM) và lưu vỏ (DET), tờ khai hải quan, chứng từ của lô hàng.", "logi-containers", new[]
            {
                "Mở lô giao nhận, thêm container: số container (kiểm tra số kiểm tra theo ISO 6346), loại, seal, hãng tàu, hàng nhập hay xuất, số ngày miễn phí và phí mỗi ngày.",
                "Ghi các mốc: lấy rỗng, hạ bãi, lên tàu, dỡ tại cảng đến, lấy hàng khỏi cảng, trả rỗng. Hệ thống không cho lùi bước hay ghi mốc sớm hơn mốc trước.",
                "Hàng nhập tính lưu container tại cảng từ ngày dỡ đến ngày lấy hàng, lưu vỏ từ ngày lấy hàng đến ngày trả rỗng; hàng xuất tính từ lấy rỗng / hạ bãi. Trang Container cảnh báo container sắp hết ngày miễn phí.",
                "Khai tờ khai hải quan (số tờ khai, loại hình, luồng xanh / vàng / đỏ, thuế, ngày thông quan): lô tự chuyển sang Đã thông quan khi có ngày thông quan. Đánh dấu các chứng từ đã nhận của lô.",
            }),
            T("logi-pricing", "Phụ phí và giá hợp đồng", C, "Phụ phí theo đơn, nấc trọng lượng của bảng cước, phụ phí nhiên liệu theo giá dầu, giá riêng từng khách.", "logi-pricing", new[]
            {
                "Khai báo danh mục phụ phí: cố định mỗi đơn, theo số lượng (giờ chờ, pallet bốc xếp…) hoặc theo % cước chính.",
                "Ở chi tiết đơn, thêm phụ phí phát sinh (chọn từ danh mục hoặc nhập tay). Phụ phí được lập hóa đơn cùng cước và tính vào lãi lỗ.",
                "Bảng cước có thể có nấc trọng lượng (từ X kg trở lên áp giá kg riêng) và chọn phụ phí nhiên liệu theo bảng giá dầu: khai báo mức % áp dụng từ ngày nào khi giá dầu thay đổi.",
                "Ở Bảng cước vận chuyển, chọn khách để biến bảng cước thành giá hợp đồng riêng; đơn của khách khác không dùng được bảng đó.",
            }),
            T("logi-cod", "Thu hộ COD", Q, "Tài xế thu tiền hàng khi giao, nộp về quỹ, trả lại chủ hàng có cấn trừ cước.", "logi-cod", new[]
            {
                "Nhập Tiền thu hộ (COD) khi nhận đơn vận chuyển.",
                "Khi giao, tài xế nhập số tiền đã thu (bắt buộc; thu lệch phải ghi lý do) trên ứng dụng hoặc ở chi tiết đơn.",
                "Trang Thu hộ COD liệt kê tiền tài xế / nhà xe đang giữ: chọn đơn và bấm Thu tiền nộp về (phiếu thu, Có TK 3388).",
                "Bảng Chờ trả chủ hàng: bấm Trả chủ hàng (phiếu chi, Nợ 3388). Chọn Cấn trừ cước để trừ cước chủ hàng còn nợ trước (Nợ 3388 / Có 131, cấn vào hóa đơn cũ nhất).",
            }),
            T("logi-tpl", "Lệnh kho 3PL", C, "Lệnh nhập / xuất theo chủ hàng, quét mã, lô và hạn dùng, kiểm kê, dịch vụ cộng thêm, phí theo m³.", "logi-tpl", new[]
            {
                "Ở Kho 3PL khai báo mã hàng kèm mã vạch và thể tích mỗi đơn vị. Chọn chủ hàng rồi lập lệnh nhập / xuất: mã hàng, số lượng, pallet, lô, hạn dùng, vị trí.",
                "Thủ kho mở lệnh (trên trang hoặc tab Kho 3PL của ứng dụng) và quét mã vạch từng kiện; hệ thống chặn mã không có trong lệnh và quét vượt số lượng.",
                "Bấm Hoàn thành theo số đã quét (hoặc theo số trên lệnh) để ghi nhập / xuất. Lệnh xuất không ghi lô thì lấy lô hết hạn trước.",
                "Bảng tồn theo lô cho kiểm kê từng lô (ghi điều chỉnh phần chênh lệch). Dịch vụ cộng thêm (dán nhãn, đóng gói…) và phí theo m³-ngày được tính vào hóa đơn phí kho.",
            }),
            T("logi-notices", "Báo khách tự động", C, "Gửi email / Zalo cho khách khi đơn được lấy hàng, đang giao, đã giao hoặc giao thất bại.", "logi-notices", new[]
            {
                "Cấu hình máy chủ gửi thư (Smtp.Host ở Tham số hệ thống) và / hoặc Zalo Official Account ở Kênh thông báo; khai báo App.BaseUrl để thư có đường dẫn tra cứu.",
                "Chọn khách, nhập email (nhiều email cách nhau dấu ;) và / hoặc Zalo user id, chọn các sự kiện cần báo.",
                "Mỗi lần đơn đổi trạng thái, hệ thống gửi thông báo kèm đường dẫn tra cứu hành trình. Kết quả gửi xem ở trang này và ở chi tiết đơn.",
            }),
            T("logi-reports", "Báo cáo logistics", C, "Lãi lỗ từng chuyến, tỷ lệ giao đúng hạn, giấy tờ xe sắp hết hạn, lãi lỗ lô giao nhận.", "logi-reports", new[]
            {
                "Chọn kỳ cần xem.",
                "Lãi lỗ chuyến: doanh thu cước của các đơn trên chuyến trừ cước xe (cước thực tế nếu đã nhập, nếu chưa thì cước dự kiến).",
                "Giao đúng hạn: đơn đã giao có hạn giao, so ngày giao thực tế với hạn. Xem thêm cảnh báo giấy tờ xe và lãi lỗ các lô giao nhận trong kỳ.",
            }),
        }),
        new("construction", "Xây dựng & công trình", "bi-bricks", "Dự toán BoQ, nghiệm thu từng đợt, giữ lại bảo hành, thầu phụ, chi phí công trình và dự báo lãi lỗ.", new[]
        {
            T("con-progress", "Tiến độ và lãi lỗ công trình", Q, "Xem % hoàn thành, chi phí thực tế và dự báo lãi lỗ khi xong của từng công trình.", "con-progress", new[]
            {
                "Chọn công trình (dự án đã lập ở Dịch vụ & dự án). Trang hiện giá trị hợp đồng, giá trị đã nghiệm thu, % hoàn thành và tiền giữ lại bảo hành.",
                "Chi phí thực tế gồm các khoản ghi ở Chi phí công trình và khối lượng thầu phụ đã xác nhận.",
                "Dự báo chi phí khi xong = chi phí thực tế chia % hoàn thành; so với giá trị hợp đồng ra dự báo lãi lỗ. Công trình mới nghiệm thu rất ít thì dự báo chưa đáng tin.",
            }, "Dự báo chỉ là ngoại suy theo tiến độ, không thay thế dự toán chi phí của bạn."),
            T("con-boq", "Dự toán / BoQ", Q, "Khai báo các hạng mục công việc của hợp đồng: khối lượng, đơn giá và giá vốn dự toán.", "con-boq", new[]
            {
                "Chọn công trình rồi thêm hạng mục: mã, tên, đơn vị, khối lượng, đơn giá bán và giá vốn dự toán.",
                "Hạng mục phát sinh (ngoài hợp đồng gốc) đánh dấu Phát sinh để tách riêng trong báo cáo.",
                "Cột Đã nghiệm thu và Còn lại cho thấy khối lượng đã thanh toán. Hạng mục đã có nghiệm thu thì không xóa được.",
            }),
            T("con-accept", "Nghiệm thu và thanh toán theo đợt", Q, "Lập biên bản nghiệm thu khối lượng, giữ lại bảo hành và lập hóa đơn cho khách.", "con-accept", new[]
            {
                "Bấm Tạo nghiệm thu, chọn công trình, kỳ thanh toán và % giữ lại bảo hành; nhập khối lượng nghiệm thu từng hạng mục. Hệ thống chặn khi lũy kế vượt khối lượng hợp đồng.",
                "Duyệt biên bản để chốt khối lượng. Biên bản đã duyệt mới lập được hóa đơn.",
                "Bấm Lập hóa đơn để tạo hóa đơn bán nháp theo toàn bộ giá trị nghiệm thu; tiền giữ lại chỉ được theo dõi, không trừ khỏi hóa đơn. Xóa hoặc hủy hóa đơn thì biên bản được lập lại.",
                "Hết thời hạn bảo hành, bấm Hoàn trả tiền giữ lại để ghi nhận số đã trả.",
            }),
            T("con-sub", "Thầu phụ", C, "Hợp đồng thầu phụ, nghiệm thu thanh toán và giữ lại bảo hành cho nhà thầu phụ.", "con-sub", new[]
            {
                "Lập hợp đồng thầu phụ: công trình, nhà cung cấp, phạm vi công việc, giá trị và % giữ lại.",
                "Ghi từng đợt xác nhận khối lượng của thầu phụ; hệ thống tự tính tiền giữ lại theo % của hợp đồng. Phải trả của đợt = xác nhận trừ giữ lại trừ đã thanh toán.",
                "Bấm Thanh toán ở từng đợt để ghi số đã trả. Hệ thống chặn thanh toán vượt số phải trả và xác nhận vượt giá trị hợp đồng.",
            }),
            T("con-costs", "Chi phí công trình", C, "Ghi các chi phí vật tư, nhân công, máy thi công và chi phí khác theo công trình.", "con-costs", new[]
            {
                "Chọn công trình rồi thêm chi phí: ngày, loại (vật tư, nhân công, máy, khác), diễn giải và số tiền.",
                "Chi phí ở đây là số ghi tay, không tự lấy từ phiếu xuất kho; thầu phụ không ghi ở đây vì đã có ở mục Thầu phụ.",
                "Tổng chi phí được dùng trong trang Tiến độ & lãi lỗ để dự báo kết quả khi xong.",
            }),
        }),
        new("distribution", "Phân phối & bán hàng tuyến", "bi-signpost-split", "Tuyến bán hàng, lịch viếng thăm, đặt đơn tại điểm bán trên điện thoại, khuyến mại mua X tặng Y, độ phủ và công nợ theo tuyến.", new[]
        {
            T("dist-routes", "Tuyến bán hàng", Q, "Gán khách vào tuyến và sắp lịch ghé theo thứ trong tuần.", "dist-routes", new[]
            {
                "Tạo tuyến: mã, tên và nhân viên phụ trách.",
                "Mở tuyến, thêm khách vào thứ ghé và thứ tự ghé trong ngày. Một khách có thể ghé nhiều thứ trong tuần.",
                "Có thể bỏ khách khỏi tuyến; các lượt viếng đã sinh trước đó vẫn giữ nguyên.",
            }),
            T("dist-visits", "Lịch viếng thăm và đặt đơn tại điểm bán", Q, "Sinh lịch ghé trong ngày, check-in, đặt đơn và ghi kết quả; làm được trên ứng dụng di động.", "dist-visits", new[]
            {
                "Chọn ngày rồi bấm Lập lịch: hệ thống sinh lượt viếng theo tuyến và thứ. Bấm lại không sinh trùng.",
                "Nhân viên mở tab Tuyến trên điện thoại, check-in tại điểm bán (có thể kèm tọa độ), chọn hàng và số lượng, xem báo giá rồi gửi đơn.",
                "Đơn tạo ra là đơn bán nháp, đã áp bảng giá của khách và các hàng tặng ở giá 0; nếu vượt hạn mức công nợ sẽ có cảnh báo để người duyệt xử lý.",
                "Không bán được thì ghi kết quả Không đặt hàng kèm lý do (bắt buộc). Lượt đã đóng không sửa được.",
            }, "Ứng dụng chỉ ghi tọa độ lúc check-in, không theo dõi hành trình liên tục."),
            T("dist-promos", "Khuyến mại mua X tặng Y", C, "Tặng hàng khi khách mua đủ số lượng trong thời gian khuyến mại.", "dist-promos", new[]
            {
                "Tạo chương trình: hàng phải mua, số lượng tối thiểu, hàng tặng, số lượng tặng, thời gian áp dụng.",
                "Khi báo giá và đặt đơn, hệ thống tự thêm dòng hàng tặng giá 0 theo từng bội số của mức tối thiểu.",
                "Khuyến mại giảm phần trăm vẫn khai báo ở mục Bảng giá và khuyến mại như trước.",
            }),
            T("dist-reports", "Độ phủ và công nợ theo tuyến", C, "Tỷ lệ viếng thăm, tỷ lệ có đơn, doanh số và công nợ của từng tuyến.", "dist-reports", new[]
            {
                "Chọn kỳ cần xem.",
                "Độ phủ: số lượt đã ghé trên số lượt kế hoạch và tỷ lệ lượt có đơn của từng tuyến.",
                "Doanh số theo tuyến lấy từ các đơn đặt tại điểm bán; công nợ theo tuyến cộng dư nợ của khách thuộc tuyến.",
            }),
        }),
        new("retail", "Bán lẻ & chuỗi cửa hàng", "bi-shop", "Bán tại quầy theo ca, thành viên tích điểm, tồn và điều chuyển giữa cửa hàng, doanh số và lãi gộp từng cửa hàng.", new[]
        {
            T("retail-pos", "Bán tại quầy (POS)", Q, "Quét mã vạch, tính tiền theo bảng giá, dùng điểm thành viên, thu tiền mặt / thẻ / chuyển khoản, in hóa đơn; mất mạng vẫn bán được.", "retail-pos", new[]
            {
                "Chọn cửa hàng. Nếu chưa có ca, nhập tiền mặt đầu ca trong két và bấm Mở ca (mỗi cửa hàng chỉ một ca mở).",
                "Quét mã vạch hoặc gõ mã / tên hàng rồi Enter để thêm vào giỏ; sửa số lượng ngay trong giỏ. Giá lấy theo bảng giá của khách lẻ, đã gồm thuế nếu cửa hàng niêm yết giá gồm thuế.",
                "Khách là thành viên thì nhập số điện thoại; muốn dùng điểm thì nhập số điểm (mỗi điểm giảm theo giá trị điểm của cửa hàng, không vượt tiền hàng).",
                "Nhập số tiền khách đưa, tiền quẹt thẻ, chuyển khoản; hệ thống báo tiền thiếu hoặc tiền trả lại. Bấm Thanh toán: hàng được xuất kho ngay (hàng theo lô tự xuất lô hết hạn trước).",
                "In hóa đơn: nút In khổ 80 mm (in qua trình duyệt), hoặc In ra máy in nhiệt (USB / COM) gửi thẳng ra máy in và mở ngăn kéo tiền. Kiểu In ảnh in được tiếng Việt có dấu trên mọi máy in nhiệt; kiểu In chữ in không dấu, nhanh hơn. Chọn khổ 80 hoặc 58 mm. Cách này cần Chrome / Edge trên máy tính, trang mở qua https hoặc localhost.",
                "Mất mạng: màn hình báo Mất mạng, vẫn tính tiền theo giá khách lẻ đã tải (gồm bảng giá, khuyến mại), không dùng điểm; lưu hóa đơn tạm trên máy và in hóa đơn tạm. Trang quầy đã mở trước đó mở lại được cả khi mất mạng. Có mạng lại hệ thống tự gửi, không ghi trùng; hóa đơn bị từ chối (ví dụ hết tồn) hiện lỗi, xử lý xong bấm Đồng bộ ngay.",
            }, "Ứng dụng di động có tab Bán lẻ làm được các việc trên, kể cả quét mã bằng camera và bán khi mất mạng."),
            T("retail-refunds", "Trả hàng bán lẻ", Q, "Trả từng dòng hoặc cả hóa đơn, trong ca hoặc sau khi đã kết ca.", "retail-pos", new[]
            {
                "Mở hóa đơn bán lẻ, nhập số lượng trả cho từng mặt hàng (hoặc chọn Trả hết phần còn lại), cách trả tiền và lý do, rồi bấm Trả hàng.",
                "Ca còn mở: hàng nhập lại kho đúng lô đã bán theo giá vốn lúc bán, doanh số ca giảm; tiền mặt trả từ két (không quá tiền mặt đã thu trong ca).",
                "Ca đã kết: hệ thống lập hóa đơn điều chỉnh giảm cho hóa đơn tổng hợp, nhập lại kho và phiếu chi trả khách (tiền mặt cần ca đang mở của cửa hàng, hoặc chuyển khoản).",
                "Điểm thành viên được hoàn và thu hồi theo tỷ lệ số tiền trả lại.",
                "Lập nhầm thì bấm Hủy phiếu ở bảng phiếu trả hàng: hàng rút lại khỏi kho, hóa đơn điều chỉnh và phiếu chi bị hủy, hóa đơn bán lẻ trở lại như trước (tiền mặt chỉ hủy được khi ca đã chi còn mở).",
            }),
            T("retail-shifts", "Ca thu ngân và kết ca", Q, "Đếm tiền cuối ca, so với sổ; hệ thống lập hóa đơn tổng hợp, phiếu thu và ghi tiền thừa / thiếu.", "retail-shifts", new[]
            {
                "Mở ca ở màn hình quầy. Tiền mặt trên sổ = tiền đầu ca + tiền mặt thu − tiền mặt trả lại khách khi trả hàng.",
                "Cuối ca mở chi tiết ca, đếm tiền trong két, nhập số đếm được và bấm Kết ca.",
                "Khi kết ca, hệ thống lập một hóa đơn bán tổng hợp cho Khách lẻ (mỗi hóa đơn bán lẻ một dòng theo thuế suất) và phiếu thu tiền mặt, phiếu thu ngân hàng cho phần thẻ / chuyển khoản.",
                "Tiền thiếu được ghi phiếu chi vào TK 1381 (tài sản thiếu chờ xử lý), tiền thừa ghi phiếu thu vào TK 3381 (tài sản thừa chờ giải quyết).",
                "Kế toán xử lý chênh lệch ở chi tiết ca: tiền thiếu ghi vào chi phí khác (TK 811) hoặc bắt thu ngân bồi thường (TK 1388); tiền thừa ghi vào thu nhập khác (TK 711).",
            }, "Hóa đơn bán lúc mất mạng gửi về sau khi ca đã kết được ghi vào ca đang mở của cửa hàng."),
            T("retail-members", "Thành viên và tích điểm", C, "Đăng ký khách bằng số điện thoại, tích điểm theo chi tiêu, dùng điểm khi mua.", "retail-members", new[]
            {
                "Đăng ký thành viên: số điện thoại (9–12 chữ số, không trùng) và họ tên.",
                "Mỗi hóa đơn tích điểm theo tổng tiền và quy tắc của cửa hàng (ví dụ 10.000 đ được 1 điểm). Hạng Bạc từ 5 triệu, Vàng từ 20 triệu tổng chi tiêu.",
                "Xem lịch sử điểm của từng thành viên: tích, dùng và hoàn điểm khi trả hàng.",
            }),
            T("retail-stock", "Tồn và điều chuyển giữa cửa hàng", C, "Xem tồn từng cửa hàng trên một bảng và chuyển hàng giữa cửa hàng.", "retail-stock", new[]
            {
                "Bảng tồn hiện mỗi mặt hàng theo từng cửa hàng; ô đỏ là cửa hàng hết hàng.",
                "Chọn cửa hàng chuyển, cửa hàng nhận, mặt hàng và số lượng rồi bấm Chuyển: hệ thống ghi phiếu chuyển kho và cập nhật tồn ngay; chặn khi không đủ tồn.",
                "Kiểm kê từng cửa hàng làm ở mục Kiểm kê kho như các kho khác (chọn kho của cửa hàng).",
            }),
            T("retail-stores", "Khai báo cửa hàng", C, "Mỗi cửa hàng gắn một kho, quỹ tiền mặt, tài khoản ngân hàng và quy tắc tích điểm.", "retail-stores", new[]
            {
                "Tạo kho cho cửa hàng ở danh mục kho, rồi khai báo cửa hàng: mã, tên, kho. Một kho chỉ gắn một cửa hàng.",
                "Chọn quỹ tiền mặt của két và tài khoản ngân hàng nhận thẻ / chuyển khoản; để trống thì dùng quỹ / tài khoản đầu tiên.",
                "Khai báo số tiền chi tiêu để được 1 điểm, giá trị 1 điểm khi dùng, giá tại quầy đã gồm thuế hay chưa và dòng chân hóa đơn.",
            }),
            T("retail-reports", "Doanh số cửa hàng", C, "Doanh thu, giá vốn, lãi gộp, số hóa đơn và giá trị bình quân mỗi hóa đơn theo cửa hàng.", "retail-reports", new[]
            {
                "Chọn kỳ và cửa hàng (hoặc tất cả).",
                "Bảng theo cửa hàng: số hóa đơn, số hóa đơn trả hàng, doanh thu chưa thuế (đã trừ giảm bằng điểm), giá vốn, lãi gộp, bình quân mỗi hóa đơn.",
                "Xem thêm 10 mặt hàng bán chạy và doanh thu theo ngày.",
            }),
        }),
        new("food", "Thực phẩm & đồ uống", "bi-egg-fried", "Thu hồi sản phẩm theo lô, kho lạnh và nhiệt độ bảo quản, yêu cầu bảo quản của hàng, hiệu suất sản xuất và sản phẩm phụ.", new[]
        {
            T("food-recall", "Thu hồi sản phẩm theo lô", Q, "Khi lô có vấn đề: giữ lô, tìm khách đã nhận và các lô liên quan, theo dõi thông báo và thu hồi.", "food-recall", new[]
            {
                "Bấm Mở vụ thu hồi: chọn hàng, số lô, lý do và mức độ. Hệ thống giữ lô (không xuất được nữa).",
                "Trang chi tiết liệt kê hàng còn trong kho, khách đã nhận theo phiếu xuất bán và các lô thành phẩm làm từ lô nguyên liệu đó; các lô liên quan cũng bị giữ.",
                "Với mỗi khách đã nhận, ghi đã thông báo, số lượng trả về và ghi chú.",
                "Đóng vụ kèm kết luận xử lý. Chỉ đóng được khi mọi khách đã được thông báo; chọn Giải phóng lô nếu kết luận không có vấn đề, còn không lô vẫn bị giữ để tiêu hủy.",
            }, "Truy xuất hai chiều của một lô xem được ở mục Truy xuất nguồn gốc."),
            T("food-cold", "Kho lạnh và nhiệt độ", Q, "Khai báo khu bảo quản, ghi số đo nhiệt độ và xử lý sai lệch.", "food-cold", new[]
            {
                "Khai báo khu bảo quản: kho, khoảng nhiệt độ cho phép và chu kỳ đo (giờ).",
                "Ghi số đo ở từng khu. Số ngoài khoảng cho phép tạo sai lệch; khu quá chu kỳ đo được đánh dấu Quá hạn đo.",
                "Mở sai lệch để xem các lô bị ảnh hưởng (hàng có yêu cầu nhiệt độ không chứa số đo) và bấm Giữ lô.",
                "Ghi hành động khắc phục; chọn giải phóng lô nếu kiểm tra xong không có vấn đề.",
            }),
            T("food-spec", "Điều kiện bảo quản của hàng", C, "Khoảng nhiệt độ cho phép và hạn dùng chuẩn của từng mặt hàng.", "food-spec", new[]
            {
                "Chọn mặt hàng, nhập nhiệt độ thấp nhất, cao nhất (có thể để trống một đầu), hạn dùng và ghi chú.",
                "Dữ liệu này dùng để tìm lô bị ảnh hưởng khi kho vượt nhiệt độ.",
                "Trang Kho lạnh cảnh báo hàng đang nằm ở khu có nhiệt độ không phù hợp.",
            }),
            T("food-yield", "Hiệu suất sản xuất và sản phẩm phụ", C, "So tỷ lệ thu hồi thực tế với định mức, ghi hao hụt và sản phẩm phụ.", "food-yield", new[]
            {
                "Khai báo định mức của thành phẩm: tỷ lệ thu hồi chuẩn, dung sai và sản phẩm phụ (nếu có).",
                "Với lệnh sản xuất đang chạy hoặc đã xong, ghi nguyên liệu vào, thành phẩm đạt và sản phẩm phụ. Hao hụt là phần còn lại.",
                "Lệnh có hiệu suất thấp hơn chuẩn trừ dung sai được đánh dấu bất thường. Sản phẩm phụ tạo phiếu nhập kho nháp, giá 0, thủ kho định giá rồi ghi sổ.",
            }),
        }),
        new("dich-vu", "Dịch vụ & dự án", "bi-kanban", "Dự án dịch vụ: chấm giờ, thu tiền theo giờ công hoặc mốc nghiệm thu, hợp đồng thuê bao tự lập hóa đơn, lãi lỗ dự án.", new[]
        {
            T("projects", "Dự án dịch vụ, giờ công và mốc nghiệm thu", Q, "Lập dự án cho khách, chấm giờ, duyệt giờ và lập hóa đơn theo giờ công hoặc theo mốc.", "projects", new[]
            {
                "Lập dự án: chọn khách hàng, cách thu tiền (theo giờ công hoặc theo mốc nghiệm thu), đơn giá giờ mặc định, thuế GTGT; thêm nhân sự tham gia (đơn giá thu và giá vốn mỗi giờ, để 0 thì lấy giá mặc định / lương chia 176 giờ) và các mốc nghiệm thu kèm số tiền.",
                "Mở dự án, ghi giờ công cho từng nhân viên (không quá 24 giờ mỗi ngày, chỉ nhân viên đã được phân công). Đơn giá được chốt tại lúc ghi giờ; bỏ chọn Tính tiền cho giờ nội bộ không thu của khách.",
                "Người có quyền vào Chấm giờ & duyệt giờ, chọn các dòng và bấm Duyệt hoặc Từ chối. Chỉ giờ đã duyệt mới được lập hóa đơn.",
                "Khi khách nghiệm thu một mốc, bấm Nghiệm thu ở trang dự án.",
                "Bấm Lập hóa đơn: hệ thống gom giờ đã duyệt (theo từng nhân viên) và các mốc đã nghiệm thu thành một hóa đơn bán nháp. Kiểm tra rồi phát hành ở mục Hóa đơn; xóa hoặc hủy hóa đơn thì giờ công và mốc được trả về để lập lại.",
            }, "Giờ công và mốc chỉ được lập hóa đơn một lần; không cần đối chiếu tay để tránh thu tiền trùng."),
            M("timesheets", "Chấm giờ và duyệt giờ", C, "Duyệt hàng loạt giờ công chờ duyệt của mọi dự án.", "timesheets", null, new[]
            {
                "Mở Chấm giờ & duyệt giờ, lọc theo dự án hoặc nhân viên (mặc định hiện các dòng chờ duyệt).",
                "Chọn các dòng cần duyệt rồi bấm Duyệt; dòng sai thì Từ chối và nhân viên ghi lại.",
                "Giờ đã duyệt được tính vào lãi lỗ dự án và công suất nhân sự.",
            }),
            T("subscriptions", "Hợp đồng thuê bao tự lập hóa đơn", C, "Thu phí định kỳ (tháng, quý, năm) mà không phải lập hóa đơn tay.", "subscriptions", new[]
            {
                "Lập hợp đồng thuê bao: khách hàng, phí mỗi kỳ (chưa VAT), chu kỳ theo tháng, ngày bắt đầu, ngày kết thúc nếu có.",
                "Mỗi sáng hệ thống tự lập hóa đơn bán nháp cho các kỳ đã đến hạn (thu trước, kỳ đầu lập ngay ngày bắt đầu); bấm Lập hóa đơn các kỳ đến hạn để chạy ngay.",
                "Mỗi kỳ chỉ lập một lần, chạy lại không bị trùng. Hóa đơn luôn ở trạng thái nháp để kế toán kiểm tra rồi phát hành.",
                "Muốn ngừng thu, bỏ chọn Đang hiệu lực hoặc đặt ngày kết thúc. Hóa đơn nháp bị xóa hoặc hủy thì kỳ đó được lập lại ở lần chạy sau.",
            }),
            T("project-reports", "Lãi lỗ dự án và công suất nhân sự", C, "Biết dự án nào có lãi và nhân viên nào đang chạy đủ giờ tính tiền.", "project-reports", new[]
            {
                "Lãi lỗ dự án: doanh thu đã lập hóa đơn, doanh thu chưa lập hóa đơn (giờ đã duyệt, mốc đã nghiệm thu), giá vốn giờ công và lãi gộp.",
                "Công suất nhân sự: giờ tính tiền chia cho giờ chuẩn (8 giờ mỗi ngày làm việc T2–T6) trong kỳ chọn.",
                "Chỉ giờ công đã duyệt mới được tính; nếu số liệu thấp bất thường, vào Chấm giờ & duyệt giờ xem còn dòng nào chờ duyệt.",
            }, "Giá vốn giờ công lấy theo giá vốn chốt lúc ghi giờ, không phải lương thực chi trong bảng lương."),
        }),
        new("ban-hang", "Bán hàng", "bi-bag-check", "Từ khách tiềm năng, báo giá, đơn bán, giao hàng đến thu tiền.", new[]
        {
            T("crm", "CRM: khách tiềm năng và cơ hội", C, "Theo dõi khách tiềm năng, hoạt động chăm sóc và pipeline cơ hội.", "crm", new[]
            {
                "Tạo khách tiềm năng với nguồn, người phụ trách, liên hệ, nhu cầu; ghi cuộc gọi/lịch hẹn ở mục hoạt động.",
                "Đủ điều kiện thì chuyển thành cơ hội (liên kết khách hàng có sẵn hoặc tạo mới).",
                "Cập nhật giá trị dự kiến, ngày chốt, xác suất; kéo cơ hội qua các giai đoạn và ghi lý do thắng/thua."
            }),
            T("quotes", "Báo giá bán hàng", Q, "Lập báo giá cho khách, gửi duyệt nếu biên lợi nhuận thấp, chuyển thành đơn bán.", "quotes", new[]
            {
                "Tạo báo giá: chọn khách, thêm mặt hàng, số lượng, giá, chiết khấu, điều kiện hiệu lực và giao hàng.",
                "Bấm In báo giá để xem bản gửi khách; hoặc dùng nút In / Xuất Word nếu công ty có mẫu Word riêng.",
                "Báo giá có biên lợi nhuận dưới mức cho phép phải gửi duyệt; khách đồng ý thì chuyển thành đơn bán."
            }),
            T("so", "Đơn bán hàng", Q, "Xác nhận đơn, kiểm tra hạn mức công nợ và tồn khả dụng.", "so", new[]
            {
                "Bán hàng → Đơn bán hàng → Lập đơn: chọn khách, kho xuất, nhân viên bán, ngày giao; thêm dòng hàng và kiểm tra giá, chiết khấu, VAT.",
                "Lưu nháp khi còn thương lượng; chọn Lưu & xác nhận khi đã chốt. Hệ thống kiểm tra hạn mức công nợ và tồn — đơn vượt điều kiện cần cấp quản lý duyệt.",
                "Kiểm soát lãi gộp: khi xác nhận, dòng bán dưới giá vốn bình quân (hoặc dưới ngưỡng lãi gộp tối thiểu) bị cảnh báo; chế độ block chỉ cho Ban Giám đốc xác nhận. Cấu hình ở Cài đặt (Sales.MarginGuard, Sales.MinMarginPct); xem báo cáo Lãi gộp theo khách hàng, mặt hàng, nhân viên và Đơn bán lỗ.",
                "Trạng thái: Nháp → Đã xác nhận → Giao một phần → Đã giao đủ → Hoàn tất. Giao thiếu thì tiếp tục giao trên đơn cũ, không lập đơn mới."
            }, "Không tách đơn để né hạn mức công nợ."),
            T("cod", "Đối soát thu hộ (COD)", Q, "Đối soát tiền khách trả qua đơn vị vận chuyển: phí, tiền thực nhận, phần còn thiếu phải đòi.", "cod", new[]
            {
                "Ở Giao hàng và vận chuyển, vận đơn có thu hộ: chọn đơn vị vận chuyển (đối tác), nhập tiền COD phải thu và phí đơn vị vận chuyển trừ vào tiền COD. Khi chuyển Đã giao, tiền COD đã thu mặc định bằng số phải thu; khách trả thiếu thì sửa lại.",
                "Đối soát thu hộ (COD): hệ thống gom vận đơn đã giao, đã thu, chưa đối soát theo từng đơn vị vận chuyển. Chọn các vận đơn trong bảng kê của họ, nhập số tiền thực nhận theo bảng kê và quỹ nhận tiền.",
                "Ghi sổ: phiếu thu từ từng khách cấn trừ hóa đơn của đơn bán, phiếu chi phí vận chuyển (TK 6417) và, nếu thực nhận ít hơn dự kiến, phần thiếu chuyển sang TK 1388 để đòi lại. Tiền trên tài khoản đúng bằng số thực nhận.",
                "Khi đơn vị vận chuyển chuyển bù phần thiếu, mở đợt đối soát và bấm Ghi nhận nhận bù. Tiền thực nhận lớn hơn dự kiến bị chặn, hãy kiểm tra lại số thu và phí.",
                "Mục Đã giao nhưng thu chưa đủ COD liệt kê vận đơn khách trả thiếu hoặc chưa trả."
            }, "Đối soát theo bảng kê của đơn vị vận chuyển, không ghi tiền trước khi họ chuyển."),
            T("ar-collect", "Thu nợ & hẹn thanh toán", Q, "Theo dõi khách nợ quá hạn, ghi nhắc nợ và hẹn thanh toán, đo tỷ lệ giữ hẹn.", "ar-collect", new[]
            {
                "Mở Thu nợ & hẹn thanh toán: khách có hóa đơn quá hạn được sắp theo ưu tiên (lỡ hẹn, hẹn hôm nay, chưa từng liên hệ, lâu chưa liên hệ). Kế toán hoặc Ban Giám đốc gán người phụ trách thu nợ cho từng khách ngay trên danh sách.",
                "Bấm Ghi nhắc nợ để vào khách: xem hóa đơn còn nợ, lịch sử liên hệ, và ghi lần liên hệ mới (gọi, gặp, email, Zalo) với kết quả.",
                "Khách hứa trả thì chọn kết quả Hẹn thanh toán, nhập ngày và số tiền. Hẹn mới thay hẹn cũ đang chờ.",
                "Hệ thống tự đối chiếu phiếu thu khách từ ngày liên hệ: đủ tiền thì Đúng hẹn, quá ngày hẹn (cộng ngày châm chước) mà chưa đủ thì Lỡ hẹn và được nhắc ở Cảnh báo.",
                "Nút Gửi email nhắc nợ gửi bảng hóa đơn quá hạn tới email khách và tự ghi một lần liên hệ. Thống kê giữ hẹn cho biết mỗi người đã liên hệ bao nhiêu lần, giữ hẹn bao nhiêu phần trăm và thu được bao nhiêu."
            }, "Khách chưa có email thì chưa gửi được thư nhắc; bổ sung email ở danh mục khách hàng."),
            T("trips", "Chuyến giao hàng", Q, "Gom vận đơn lên xe theo tuyến và tải trọng, đối chiếu cước với nhà vận chuyển.", "trips", new[]
            {
                "Khai báo khối lượng một đơn vị (kg) ở danh mục hàng hóa và danh sách xe (biển số, tải trọng, cước cố định mỗi chuyến, cước mỗi km; xe thuê ngoài gắn nhà vận chuyển).",
                "Mở Chuyến giao hàng: hệ thống gợi ý gom các vận đơn đang chuẩn bị theo tuyến (phần cuối địa chỉ giao) và chọn xe nhỏ nhất đủ tải. Bấm Lập chuyến, nhập quãng đường để có cước dự kiến.",
                "Trong chuyến có thể thêm hoặc bỏ vận đơn; vượt tải trọng bị chặn. Bấm Xuất phát để chuyển các vận đơn sang đang vận chuyển, tự điền biển số và tài xế.",
                "Sau khi giao xong từng vận đơn (ở Giao hàng và vận chuyển), hoàn thành chuyến: nhập cước nhà vận chuyển tính và số bảng kê. Cước được chia vào từng vận đơn theo khối lượng.",
                "Đối chiếu cước cho biết theo từng xe hoặc nhà vận chuyển: cước dự kiến, cước thực tế, chênh lệch và cước trên mỗi kg; chuyến lệch trên 10% được tô đỏ."
            }, "Vận đơn chưa có khối lượng (hàng chưa khai khối lượng) vẫn gom được nhưng không tính vào tải trọng."),
            T("ar-rebate", "Chiết khấu doanh số cuối kỳ", Q, "Tính chiết khấu theo bậc doanh số quý hoặc năm, trích trước vào chi phí và chi trả bằng hóa đơn điều chỉnh giảm.", "ar-rebate", new[]
            {
                "Thêm chương trình chiết khấu: chọn kỳ tính (quý hoặc năm), khách hàng áp dụng (hoặc mọi khách hàng) và các bậc doanh số với tỷ lệ chiết khấu.",
                "Mở Tính chiết khấu của chương trình: hệ thống lấy doanh số thuần chưa thuế của từng khách trong kỳ (đã trừ hàng trả lại, giảm giá) và tính chiết khấu theo bậc đạt được; cột ghi chú cho biết cần thêm bao nhiêu để lên bậc kế tiếp.",
                "Bấm Trích trước chiết khấu của kỳ: ghi Nợ 521 / Có 3388 để chi phí được ghi nhận đúng kỳ; mỗi khách chỉ trích một lần cho một kỳ.",
                "Khi thỏa thuận chi trả bấm Chi trả: hệ thống đảo khoản trích trước và lập hóa đơn điều chỉnh giảm (giảm giá hàng bán) trên các hóa đơn của kỳ, trừ vào công nợ khách hàng.",
                "Khoản chưa chi trả có thể Hủy, hệ thống đảo bút toán trích trước."
            }, "Chiết khấu đã chi trả không làm giảm doanh số dùng để tính chiết khấu của kỳ."),
            T("ar-confirm", "Đối chiếu công nợ khách hàng", Q, "Lập biên bản đối chiếu cuối kỳ cho từng khách, gửi email, ghi nhận khách xác nhận hoặc báo chênh lệch.", "ar-confirm", new[]
            {
                "Mở Đối chiếu công nợ khách hàng, chọn ngày chốt (thường là cuối tháng, quý) và bấm Lập biên bản cho khách còn nợ: mỗi khách còn số dư phải thu có một biên bản.",
                "Bấm Gửi email hàng loạt hoặc gửi từng khách: thư nêu số dư và các hóa đơn còn nợ. Khai địa chỉ truy cập hệ thống ở Cài đặt (Confirm.PublicBaseUrl) để thư kèm liên kết cho khách bấm xác nhận.",
                "Khách xác nhận hoặc báo số dư khác kèm lý do qua liên kết; nếu khách trả lời bằng thư hoặc điện thoại, mở biên bản và dùng Ghi nhận phản hồi.",
                "Biên bản khách báo chênh lệch được tô đỏ; kế toán đối chiếu, điều chỉnh rồi ghi Đã xử lý xong kèm cách xử lý.",
                "Khách chưa có email thì In biên bản để gửi trực tiếp và ký xác nhận."
            }, "Số dư lấy từ sổ cái tài khoản 131 theo từng khách đến hết ngày chốt, gồm cả khoản trả trước và điều chỉnh."),
            T("consignment", "Hàng ký gửi", Q, "Theo dõi hàng của mình đang nằm ở khách hàng hoặc đại lý, chỉ ghi doanh thu khi khách bán ra.", "consignment", new[]
            {
                "Gửi hàng ký gửi: chọn khách, kho xuất và các mặt hàng. Hệ thống tự tạo kho ký gửi riêng của khách (mã KG-…) và lập phiếu chuyển kho; giá trị vẫn là tồn kho của mình, chưa có doanh thu.",
                "Khách báo đã bán: nhập hàng và số lượng khách bán được (giá để 0 thì lấy giá bán của mặt hàng). Hệ thống lập đơn bán xuất từ kho ký gửi và hóa đơn nháp; kế toán phát hành hóa đơn thì mới ghi doanh thu và giá vốn.",
                "Nhận lại hàng: chuyển hàng còn lại từ kho ký gửi về kho của mình.",
                "Bảng tồn cho biết với mỗi khách: đã gửi, khách đã bán, đã nhận lại, còn tại khách và giá trị. Dòng vàng là hàng không bán được quá số ngày khai ở Cài đặt (Consign.IdleDays).",
                "Kiểm kê hàng tại khách bằng Yêu cầu kiểm kê trên kho ký gửi tương ứng, chênh lệch được điều chỉnh như kiểm kê thường."
            }, "Khách báo bán quá số hàng đang ký gửi bị chặn. Hàng theo lô được xuất theo lô hết hạn trước; hàng theo serial nhập đúng các số serial (mỗi dòng một số) khi gửi, báo bán và nhận lại."),
            T("stock-replenish", "Đề xuất đặt hàng", Q, "Từ điểm đặt hàng, tính số lượng theo MOQ và bội số, gợi ý nhà cung cấp rồi lập đơn mua nháp theo từng nhà cung cấp.", "stock-replenish", new[]
            {
                "Khai báo số lượng đặt tối thiểu (MOQ) và bội số đặt hàng ở danh mục hàng hóa; khai bảng giá mua có nhà cung cấp ở Mua hàng → Bảng giá mua.",
                "Mở Đề xuất đặt hàng: mặt hàng dưới điểm đặt hàng (tính như Tồn kho an toàn & đặt hàng) được làm tròn lên theo MOQ và bội số.",
                "Nhà cung cấp gợi ý là bên có giá thấp nhất trong bảng giá mua đang hiệu lực; chênh dưới 2% thì ưu tiên xếp hạng tốt hơn rồi giao nhanh hơn, xếp hạng D bị loại nếu còn bên khác. Thời gian giao lấy từ lịch sử đơn mua của nhà cung cấp.",
                "Chọn các dòng, chọn kho nhận và bấm Lập đơn mua nháp: mỗi nhà cung cấp một đơn. Mặt hàng chưa có bảng giá mua được báo lại để đặt riêng.",
                "Đơn tạo ở trạng thái nháp, vẫn qua duyệt và xác nhận như đơn mua thường."
            }, "Bảng này chỉ gợi ý; không tự gửi đơn cho nhà cung cấp."),
            T("shipments", "Giao hàng và vận chuyển", Q, "Xuất kho theo đơn bán, theo dõi giao từng đợt.", "shipments", new[]
            {
                "Ở đơn đã xác nhận chọn Giao hàng, nhập ngày và số lượng giao từng dòng; chọn đúng kho.",
                "Giao hàng làm giảm tồn và ghi nhận giá vốn; không giao quá số còn phải giao.",
                "Sau khi giao, lập hóa đơn từ đơn để lấy đúng số lượng đã giao."
            }),
            T("pricing", "Bảng giá và khuyến mại", C, "Giá theo nhóm khách, số lượng, thời gian hiệu lực.", "pricing", new[]
            {
                "Tạo bảng giá: chọn nhóm hoặc khách hàng, ngày hiệu lực, tiền tệ.",
                "Nhập sản phẩm, số lượng tối thiểu, đơn giá và chiết khấu.",
                "Giá được gợi ý lên đơn bán/báo giá nhưng người lập vẫn phải rà soát trước khi xác nhận."
            }),
            T("credit-notes", "Hàng bán trả lại / giảm giá", C, "Điều chỉnh khi khách trả hàng hoặc được giảm giá sau khi đã xuất hóa đơn.", "credit-notes", new[]
            {
                "Tạo phiếu và liên kết với chứng từ bán gốc.",
                "Nhập đúng số lượng, giá và thuế điều chỉnh.",
                "Không sửa trực tiếp hóa đơn đã phát hành — luôn dùng phiếu điều chỉnh."
            }),
            T("service", "Hỗ trợ khách hàng và bảo hành", A, "Ticket hỗ trợ, theo dõi SLA, kết quả xử lý.", "crm-service", new[]
            {
                "Tạo ticket gắn khách hàng/sản phẩm, ghi mô tả và mức ưu tiên.",
                "Giao người xử lý, cập nhật trao đổi và thời gian phản hồi.",
                "Đóng ticket khi đã ghi giải pháp và kết quả."
            }),
            T("campaign", "Chiến dịch marketing", A, "Lập chiến dịch, theo dõi khách tiềm năng sinh ra.", "crm-campaign", new[]
            {
                "Tạo chiến dịch với thời gian, ngân sách và mục tiêu.",
                "Gắn khách tiềm năng vào chiến dịch để đo hiệu quả.",
                "Xem kết quả và chuyển khách tiềm năng đủ điều kiện sang CRM."
            }),
            T("commission", "Hoa hồng và KPI bán hàng", A, "Tính hoa hồng theo doanh số và mục tiêu của nhân viên bán hàng.", "commission", new[]
            {
                "Khai báo quy tắc hoa hồng và mục tiêu KPI.",
                "Chọn kỳ và xem doanh số, hoa hồng của từng nhân viên.",
                "Đối chiếu trước khi chuyển sang tính lương."
            }),
            T("sales-setup", "Thiết lập bán hàng: loại bán, tổ chức, nhóm bán", A, "Khai báo các danh mục nền cho bán hàng trước khi lập đơn.", "sales-types", new[]
            {
                "Bán hàng → Loại bán hàng: khai báo các loại (bán buôn, bán lẻ, dự án…) kèm kho, tài khoản mặc định nếu cần.",
                "Cơ cấu tổ chức bán hàng: dựng cây công ty/khu vực/chi nhánh bán; Nhóm bán hàng: gom người bán thành nhóm (bấm Thành viên để chọn).",
                "Chọn loại bán và nhóm khi lập đơn bán để báo cáo doanh số tách đúng chiều."
            }),
            T("sales-pricing", "Chính sách giá, công thức giá và chiết khấu", C, "Hệ thống tự tính giá bán theo điều kiện giá, công thức và chiết khấu đã khai báo.", "price-policies", new[]
            {
                "Khai báo Loại điều kiện giá (ví dụ PR00 giá chuẩn) và Nguồn dữ liệu giá; tạo Công thức trong Thư viện công thức, ví dụ BASE * (1 - DISC / 100).",
                "Tạo Chính sách giá: chọn đối tượng áp dụng, thứ tự điều kiện và công thức; nhập Bảng giá chuẩn theo mặt hàng.",
                "Khai báo Chiết khấu theo khách/nhóm/số lượng; mở màn hình Tra cứu giá để kiểm tra giá ra cho một khách và mặt hàng cụ thể."
            }, "Công thức sai cú pháp bị từ chối khi lưu; dùng nút kiểm tra để thử với giá trị mẫu."),
            T("sales-deliveries", "Lệnh giao hàng", C, "Theo dõi và xử lý các lệnh giao phát sinh từ đơn bán.", "sales-deliveries", new[]
            {
                "Bán hàng → Lệnh giao hàng: lọc theo trạng thái, khách, kỳ; mở lệnh để xem dòng hàng và phần còn phải giao.",
                "Thủ kho xác nhận xuất giao; hệ thống trừ tồn và cập nhật số lượng đã giao trên đơn bán.",
                "Dùng báo cáo Thực hiện đơn bán hàng để xem đơn nào còn thiếu giao."
            }),
            T("sales-reports", "Báo cáo bán hàng", C, "Công nợ phải thu theo mặt hàng, doanh số theo người bán và khách hàng, thực hiện đơn bán.", "sales-rpt-salesperson", new[]
            {
                "Bán hàng → nhóm Báo cáo: chọn báo cáo, đặt kỳ, khách hàng, mặt hàng, người bán.",
                "Báo cáo doanh số theo người bán dùng để tính hoa hồng và đánh giá kết quả; báo cáo theo khách hàng cho biết khách lớn và khách giảm doanh số.",
                "Xuất Excel để gửi cho bộ phận liên quan."
            })
        }),

        new("kho", "Kho", "bi-box-seam", "Tồn kho, phiếu nhập/xuất/chuyển, kiểm kê, lô, vị trí và cảnh báo.", new[]
        {
            T("stock-levels", "Tra cứu tồn kho", Q, "Xem tồn theo kho, loại hàng; mở thẻ kho của từng mặt hàng.", "stock-levels", new[]
            {
                "Lọc theo kho và loại hàng; so sánh tồn với mức tối thiểu.",
                "Mở thẻ kho: chọn mặt hàng, kho, khoảng ngày để xem phát sinh nhập/xuất theo thứ tự.",
                "Tồn trên màn hình chưa trừ phiếu đang ở trạng thái nháp."
            }),
            T("stock-docs", "Phiếu nhập / xuất / chuyển kho", Q, "Ghi nhận mọi biến động kho thủ công.", "stock-docs", new[]
            {
                "Kho → Phiếu nhập / xuất kho → Lập phiếu: chọn loại (Nhập, Xuất, Chuyển kho, Kiểm kê điều chỉnh), ngày, kho và lý do. Chuyển kho cần cả kho xuất và kho nhận.",
                "Thêm hàng, số lượng, lô/serial/hạn dùng nếu được bật; có thể quét mã hàng hoặc mã hàng|số lô.",
                "Lưu nháp chưa làm đổi tồn; Lưu & ghi sổ mới ghi nhận. Phiếu xuất tính giá theo bình quân gia quyền tại thời điểm ghi sổ."
            }, "Di chuyển nội bộ dùng phiếu chuyển kho, không dùng phiếu nhập + xuất rời."),
            T("stock-abc", "Phân tích ABC/XYZ tồn kho", C, "Phân loại hàng theo giá trị xuất dùng và độ biến động nhu cầu để chọn chiến lược tồn kho.", "stock-abc", new[]
            {
                "Mở Phân tích ABC/XYZ tồn kho, chọn số tháng xuất kho cần phân tích (mặc định 12 tháng).",
                "Hạng A là nhóm hàng chiếm khoảng 80% giá trị xuất dùng, B tiếp theo đến 95%, C còn lại. Ngưỡng chỉnh ở Cài đặt (Abc.CutA, Abc.CutB).",
                "X là nhu cầu đều, Y biến động vừa, Z thất thường theo hệ số biến thiên của số lượng xuất từng tháng (chỉnh ở Abc.CvX, Abc.CvY).",
                "Bấm vào một ô trong ma trận (ví dụ AX, CZ) để lọc danh sách; cột bên phải gợi ý chiến lược tồn kho cho từng ô.",
                "Từ mỗi mặt hàng mở thẻ kho hoặc sang Đề xuất đặt hàng để lập đơn mua."
            }, "Hàng không phát sinh xuất trong kỳ xếp CZ: nên xem lại xem có còn cần giữ trong danh mục hay không."),
            T("dock", "Lịch nhận / giao hàng tại cửa kho", C, "Đặt lịch xe nhận và giao hàng theo cửa kho, theo dõi xe đến muộn và thời gian bốc dỡ.", "dock", new[]
            {
                "Khai báo cửa kho ở Cửa kho (mã cửa, dùng cho nhận hàng, giao hàng hay cả hai). Giờ mở cửa và thời lượng khung giờ chỉnh ở Cài đặt (Dock.*).",
                "Ở lịch ngày chọn chiều nhận hoặc giao, chọn khung giờ còn trống, cửa, nhà cung cấp hoặc khách hàng, đơn mua liên quan, biển số và tài xế rồi bấm Đặt lịch. Hệ thống chặn trùng giờ trên cùng một cửa và lịch ngoài giờ làm việc.",
                "Khi xe tới bấm Xe đến (so với giờ hẹn để biết muộn bao nhiêu phút), rồi Vào cửa khi bắt đầu bốc dỡ và Xong khi hoàn thành.",
                "Xe quá giờ hẹn mà chưa đến được tô vàng và vào cảnh báo hệ thống; quá nhiều giờ (Dock.NoShowMinutes) thì tự chuyển thành xe không đến.",
                "Báo cáo Đúng giờ theo đối tác cho biết tỷ lệ đúng giờ, số phút muộn và thời gian bốc dỡ bình quân của từng nhà cung cấp."
            }, "Lịch chỉ giữ chỗ cho xe; phiếu nhập kho vẫn lập ở đơn mua như thường."),
            T("stocktake", "Kiểm kê kho", Q, "Đếm thực tế, so chênh lệch và điều chỉnh có duyệt.", "stocktake", new[]
            {
                "Chọn kho và phạm vi, in hoặc ghi nhận danh sách cần đếm.",
                "Nhập số đếm thực tế (không nhập chênh lệch); kiểm tra đơn vị, lô và phiếu chưa ghi sổ.",
                "Chỉ điều chỉnh sau khi người phụ trách duyệt: hàng thừa/thiếu được hạch toán theo cấu hình và giá vốn bình quân."
            }),
            T("stock-lots", "Lô, serial và hạn dùng", C, "Truy xuất lô, hạn dùng và trạng thái giữ hàng.", "stock-lots", new[]
            {
                "Tra lô theo mặt hàng, hạn dùng và trạng thái.",
                "Lô đang bị giữ (do kiểm tra chất lượng) không xuất được cho đến khi giải phóng.",
                "Chọn đúng lô khi xuất theo quy tắc FIFO / hạn dùng của công ty."
            }),
            T("stock-alerts", "Cảnh báo tồn kho và đặt hàng", C, "Phát hiện hàng dưới mức tối thiểu và đề xuất mua.", "stock-alerts", new[]
            {
                "Xem danh sách hàng dưới tồn tối thiểu; đặt mức tối thiểu ở danh mục hàng hóa.",
                "Dùng Tồn kho an toàn & đặt hàng để xem số lượng đề xuất.",
                "Tạo đề nghị mua trực tiếp từ danh sách để khỏi nhập lại."
            }),
            T("stock-bins", "Vị trí lưu kho và pallet", A, "Quản lý vị trí kệ, pallet.", "stock-bins", new[]
            {
                "Khai báo vị trí lưu kho và gán hàng vào vị trí khi nhập.",
                "Quản lý pallet để theo dõi hàng gộp.",
                "Kiểm tra mã vị trí trước khi quét hàng loạt."
            }),
            T("stock-labels", "In tem mã vạch", A, "In tem hàng, lô, pallet.", "stock-labels", new[]
            {
                "Chọn mặt hàng/lô cần in và số lượng tem.",
                "Xem trước khổ giấy rồi in.",
                "Kiểm tra mã trên tem khớp với hàng thực tế trước khi dán."
            }),
            T("scale", "Phiếu cân điện tử", A, "Ghi khối lượng cân xe/hàng, liên kết phiếu kho.", "scale", new[]
            {
                "Tạo phiếu cân: chọn đối tượng, biển số xe, ghi trọng lượng lần cân vào/ra.",
                "Hệ thống tính khối lượng hàng thực.",
                "Liên kết phiếu cân với phiếu nhập/xuất để đối chiếu."
            }),
            T("stock-aging", "Tuổi hàng tồn", A, "Phát hiện hàng nằm kho lâu.", "stock-aging", new[]
            {
                "Chọn kho và ngày chốt.",
                "Xem tồn chia theo nhóm tuổi.",
                "Dùng kết quả để đề xuất xử lý; báo cáo này không thay thế kiểm kê."
            }),
            T("wh-requests", "Yêu cầu kho: nhập, xuất, điều chuyển, kiểm kê", C, "Người cần hàng gửi yêu cầu; thủ kho xử lý và lập phiếu tương ứng.", "wh-req-in", new[]
            {
                "Kho → Yêu cầu nhập kho / xuất kho / điều chuyển / kiểm kê → Thêm: chọn kho, mặt hàng, số lượng, ngày cần.",
                "Người có thẩm quyền duyệt hoặc từ chối; yêu cầu đã duyệt được thủ kho chuyển thành phiếu kho hoặc tác vụ cất/lấy hàng.",
                "Trạng thái yêu cầu cập nhật theo tiến độ xử lý; có thể hủy khi chưa xử lý."
            }),
            T("wh-putaway-pick", "Cất hàng và lấy hàng theo vị trí", C, "Hướng dẫn thủ kho đặt hàng vào đúng vị trí và lấy hàng theo thứ tự hợp lý.", "wh-putaway", new[]
            {
                "Kho → Cất hàng: chọn phiếu nhập cần cất, gán vị trí lưu kho và số lượng từng vị trí rồi xác nhận.",
                "Kho → Lấy hàng: chọn phiếu xuất, hệ thống gợi ý vị trí cần lấy; xác nhận số lượng đã lấy.",
                "Xem Quản lý lịch sử vị trí hàng hóa để biết hàng đã chuyển đến đâu và khi nào."
            }, "Đặt vị trí ở Kho → Vị trí lưu kho trước khi dùng cất hàng."),
            T("wh-wave", "Lấy hàng theo đợt", C, "Gom nhiều phiếu xuất thành một danh sách soạn hàng đi một lượt theo vị trí.", "wh-wave", new[]
            {
                "Kho → Lấy hàng theo đợt: chọn kho, tick các phiếu xuất nháp cần soạn cùng lúc rồi bấm Tạo đợt lấy hàng.",
                "Mở đợt để xem danh sách soạn hàng: cùng vị trí, mặt hàng và lô của nhiều phiếu được cộng thành một dòng, sắp theo mã vị trí. Bấm In danh sách để đưa cho người soạn.",
                "Soạn xong bấm Hoàn thành đợt: vị trí và lô đã lấy được ghi vào từng phiếu xuất, sau đó ghi sổ các phiếu như bình thường. Muốn bỏ thì bấm Hủy đợt.",
            }, "Mỗi phiếu chỉ nằm trong một đợt đang soạn; hàng đã dành cho cross-dock không xuất hiện trong danh sách."),
            T("wh-crossdock", "Cross-dock: hàng nhập chuyển thẳng ra xuất", C, "Dành hàng vừa nhập cho phiếu xuất của khách, không cất vào kho.", "wh-crossdock", new[]
            {
                "Kho → Cross-dock: hệ thống gợi ý các cặp phiếu nhập đã ghi sổ (30 ngày) và phiếu xuất nháp cùng kho, cùng mặt hàng. Nhập số lượng rồi bấm Chuyển thẳng.",
                "Phần đã dành sẽ không còn tạo công việc cất hàng cho phiếu nhập và công việc lấy hàng cho phiếu xuất.",
                "Giao hàng và ghi sổ phiếu xuất, sau đó bấm Hoàn tất lệnh cross-dock. Chưa ghi sổ phiếu xuất thì chưa hoàn tất được.",
            }),
            T("wh-pack", "Đóng gói kiện và in tem SSCC", C, "Chia hàng của phiếu xuất vào thùng hoặc pallet, mỗi kiện có mã vạch riêng.", "wh-pack", new[]
            {
                "Kho → Đóng gói và tem kiện: chọn phiếu xuất, loại kiện (thùng hoặc pallet), trọng lượng rồi bấm Tạo kiện. Mã SSCC 18 số được cấp tự động.",
                "Mở kiện, chọn mặt hàng và số lượng cần đóng; bảng bên phải cho biết phiếu còn bao nhiêu chưa đóng. Hệ thống không cho đóng quá số lượng trên phiếu.",
                "Bấm Niêm phong khi đóng xong, rồi In tem: tem có mã vạch Code 128 và QR của mã kiện để quét khi xếp xe và giao hàng.",
            }),
            T("wh-reports", "Báo cáo nhập xuất tồn và bàn giao ca", C, "Báo cáo nhập – xuất – tồn theo kho, mặt hàng và biên bản bàn giao ca.", "stock-levels", new[]
            {
                "Kho → Báo cáo nhập xuất tồn: chọn kỳ, kho, nhóm hàng; xem tồn đầu, nhập, xuất, tồn cuối cả số lượng lẫn giá trị.",
                "Cuối ca, thủ kho lập bàn giao ca ghi số liệu tồn và ghi chú cho người nhận ca.",
                "Xuất Excel để đối chiếu với sổ kế toán."
            }),
            T("wh-settings", "Tham số kho và job giá trung bình tháng", A, "Thiết lập hành vi phân hệ kho và tính giá vốn trung bình theo tháng.", "wh-settings", new[]
            {
                "Kho → Cài đặt tham số phân hệ kho: bật/tắt các tùy chọn (kiểm soát tồn âm, theo lô, theo vị trí…).",
                "Cuối tháng, chạy Job giá trung bình tháng để tính lại giá vốn bình quân cho kỳ rồi kiểm tra báo cáo giá trị tồn.",
                "Chỉ chạy lại job khi chưa khóa sổ kỳ đó."
            })
        }),

        new("san-xuat", "Sản xuất", "bi-gear-wide-connected", "Định mức, kế hoạch, lệnh sản xuất, gia công ngoài và giá thành.", new[]
        {
            T("bom", "Định mức nguyên vật liệu (BOM)", Q, "Công thức: thành phẩm cần những nguyên liệu nào, bao nhiêu.", "bom", new[]
            {
                "Sản xuất → Định mức (BOM) → tạo BOM cho thành phẩm: phiên bản, ngày hiệu lực, sản lượng cơ sở.",
                "Thêm từng nguyên liệu với lượng định mức và tỷ lệ hao hụt; thêm công đoạn, trung tâm làm việc, thời gian chuẩn nếu có.",
                "Kích hoạt BOM; khi đổi công thức hãy tạo phiên bản mới, không sửa lịch sử."
            }),
            T("mo", "Lệnh sản xuất", Q, "Lập, phát hành, cấp vật tư, ghi sản lượng, hoàn thành.", "mo", new[]
            {
                "Lập lệnh: chọn BOM/thành phẩm, số lượng, kho vật tư và kho thành phẩm, ngày dự kiến; MTS (nhập kho) hoặc MTO (theo đơn bán).",
                "Phát hành lệnh, sau đó Xuất vật tư cho lệnh; vật tư thừa có thể trả kho.",
                "Ghi sản lượng theo ngày/ca/công đoạn: số tốt, phế phẩm, phút thực tế, số công nhân.",
                "Hoàn thành: nhập số lượng, nhân công và chi phí chung thực tế; hệ thống nhập thành phẩm và tính giá thành."
            }, "Đóng lệnh sau khi đã đối chiếu vật tư, sản lượng và chi phí."),
            T("mrp", "Hoạch định vật tư (MRP)", C, "So nhu cầu với tồn, hàng đang mua để biết thiếu gì.", "mrp", new[]
            {
                "Chọn các lệnh/kế hoạch cần tính và ngày cần vật tư.",
                "Xem thiếu hụt theo từng vật tư.",
                "Tạo đề nghị mua hoặc đơn mua nháp từ kết quả."
            }),
            T("mps", "Kế hoạch tổng thể (MPS)", A, "Dự báo và kế hoạch sản xuất theo tháng.", "mps", new[]
            {
                "Chọn tháng bắt đầu và số tháng; nhập dự báo và số lượng kế hoạch theo mặt hàng/kỳ.",
                "Kế hoạch chưa phát sinh xuất nhập thực tế.",
                "Chạy MRP để chuyển kế hoạch thành nhu cầu vật tư."
            }),
            T("schedule", "Lập lịch theo năng lực", A, "Kiểm tra tải trung tâm làm việc theo ngày, ca.", "mfg-schedule", new[]
            {
                "Chọn khoảng ngày để xem tải từng trung tâm làm việc.",
                "Nếu quá tải, điều chỉnh ngày, ca hoặc ưu tiên lệnh.",
                "Phát hành lệnh sau khi lịch đã hợp lý."
            }),
            T("outputs", "Thống kê sản lượng và chênh lệch định mức", C, "Sản lượng theo ngày/lệnh; so lượng dùng thực tế với định mức.", "mfgout", new[]
            {
                "Chọn khoảng ngày và lọc theo thành phẩm/lệnh.",
                "Mở Định mức vs thực tế để xem vật tư dùng vượt định mức.",
                "Tìm nguyên nhân (hao hụt, phế phẩm, nhập sai) rồi điều chỉnh BOM nếu cần."
            }),
            T("outsource", "Gia công ngoài", A, "Giao nguyên vật liệu cho nhà gia công và nhận lại thành phẩm.", "outsource", new[]
            {
                "Tạo phiếu gia công: nhà gia công, BOM, công đoạn thuê ngoài (in, cán màng, bế, dán), hao hụt cho phép (%), số lượng, phí gia công, kho xuất NVL, kho nhận, hạn nhận.",
                "Giao nguyên vật liệu — trạng thái chuyển sang Đã giao NVL.",
                "Ghi nhận số lượng nhận theo từng đợt; xác nhận hoàn tất khi nhận đủ, theo dõi phần thiếu/hỏng.",
                "Nhận lại NVL dư từ nhà gia công (chỉ phần vượt nhu cầu còn lại). Khi nhận đủ hàng, phiếu hiện bảng đối chiếu hao hụt; báo cáo Hao hụt vật tư gia công ngoài (Sản xuất) tổng hợp theo nhà gia công, dòng đỏ là hao vượt mức cho phép kèm giá trị có thể khấu trừ vào phí."
            }),
            T("costing", "Giá thành sản phẩm", C, "Xem giá thành thực tế theo lệnh và thành phẩm.", "costing", new[]
            {
                "Chọn kỳ và thành phẩm/lệnh cần xem.",
                "Đối chiếu nguyên vật liệu, nhân công và chi phí chung.",
                "Khi có dữ liệu MES, giá thành dùng chi phí thực tế từ giờ chạy máy và nhân công."
            }),
            T("mfg-forecast", "Dự báo nhu cầu từ lịch sử bán", C, "Tự dự báo số lượng bán từng mặt hàng để làm đầu vào kế hoạch tổng thể.", "mfg-forecast", new[]
            {
                "Sản xuất → Dự báo nhu cầu: chọn số tháng lịch sử và số tháng dự báo; hệ thống tự chọn phương pháp (trung bình trượt, san bằng mũ, theo mùa) có sai số thấp nhất cho từng mặt hàng.",
                "Cột Sai số càng thấp càng tin cậy; mặt hàng chưa đủ lịch sử hiển thị “Chưa đủ dữ liệu”.",
                "Chọn kế hoạch tổng thể rồi bấm “Áp dự báo vào MPS”: cột Dự báo của kế hoạch được ghi đè bằng dự báo trừ đơn đang mở; sau đó bấm Đề xuất trong kế hoạch để tính số lượng sản xuất."
            }),
            T("mfg-catalog", "Danh mục sản xuất: loại lệnh, công đoạn, quy trình, quy cách", C, "Khai báo dữ liệu nền để lập lệnh và định mức nhanh, nhất quán.", "mfg-operations", new[]
            {
                "Sản xuất → Loại lệnh sản xuất, Loại trạm sản xuất, Công đoạn: khai báo mã, tên và thời gian chuẩn (chuẩn bị, chạy mỗi sản phẩm, số công nhân).",
                "Quy trình sản xuất: dựng chuỗi công đoạn mẫu; mở một quy trình rồi “Áp vào BOM” để tạo công đoạn cho BOM chưa có.",
                "Sản phẩm & quy cách: chọn sản phẩm, nhập các thông số kỹ thuật (kích thước, vật liệu, dung sai…).",
                "Lịch làm việc nhà máy: đặt ngày làm trong tuần, số giờ mỗi ngày và các ngày ngoại lệ (nghỉ lễ, làm bù); lịch này được dùng để tính năng lực."
            }),
            T("mfg-request", "Yêu cầu sản xuất và xác nhận sản lượng", Q, "Từ nhu cầu đến lệnh sản xuất có kiểm soát, và xác nhận sản lượng trước khi hoàn thành.", "mfg-requests", new[]
            {
                "Sản xuất → Yêu cầu sản xuất → Thêm: chọn thành phẩm có BOM đang áp dụng, số lượng, ngày cần, mức ưu tiên và (nếu có) đơn bán liên quan.",
                "Quản lý duyệt hoặc từ chối; yêu cầu đã duyệt bấm “Lập lệnh” để tạo lệnh sản xuất nháp theo BOM.",
                "Sản xuất → Xác nhận sản xuất: chọn các dòng sản lượng đã ghi nhận và xác nhận.",
                "Bật “Bắt buộc xác nhận sản lượng” ở Cấu hình sản xuất để chặn hoàn thành lệnh khi còn sản lượng chưa xác nhận."
            }),
            T("mfg-planned", "Lệnh kế hoạch và tham số hoạch định", C, "Hệ thống đề xuất lệnh sản xuất hoặc mua dựa trên nhu cầu, tồn và tham số.", "mfg-planned", new[]
            {
                "Khai báo Tham số hoạch định theo mặt hàng: thời gian chờ, tồn an toàn, quy tắc cỡ lô, bội số, phần trăm phế.",
                "Sản xuất → Lệnh kế hoạch → “Sinh lệnh kế hoạch” để hệ thống đề xuất; xem lại, chốt (Firm) những dòng đồng ý.",
                "Phát hành: hàng tự làm thành lệnh sản xuất nháp, hàng mua thành đề nghị mua nháp; dòng không cần thì hủy."
            }, "Sinh lại lệnh kế hoạch sẽ giữ nguyên các dòng đã chốt."),
            T("mfg-allocation", "Giá thành kế hoạch và hệ số phân bổ chi phí", A, "Xem giá thành định mức và khai báo cách chia chi phí chung cho đối tượng nhận.", "mfg-plancost", new[]
            {
                "Sản xuất → Giá thành kế hoạch: xem giá thành theo định mức của từng thành phẩm (NVL, nhân công, sản xuất chung).",
                "Khai báo Đối tượng nhận phân bổ chi phí (sản phẩm, nhóm, xưởng) và Hệ số phân bổ theo tháng.",
                "Khi chạy phân bổ chi phí sản xuất chung ở Giá thành, chọn tiêu thức “Số lượng × hệ số phân bổ” để dùng các hệ số này. Định khoản GL dùng chung được khai báo ở Kế toán → Quy tắc định khoản."
            }),
            T("mfg-capacity", "Năng lực, điều độ và liên nhà máy", C, "Biết xưởng đang quá tải hay còn chỗ, và chuyển lệnh sang nhà máy khác khi cần.", "mfg-capload", new[]
            {
                "Lịch năng lực và Tải công suất: xem giờ khả dụng so với giờ cần theo trạm và theo ngày để phát hiện quá tải.",
                "Tổ nhân công (bấm Thành viên để chọn người) và Tổ hợp sản xuất (máy – khuôn – tổ) làm căn cứ lập định mức khuôn–máy.",
                "Cổng kiểm tra đơn hàng: xem lệnh/đơn thiếu vật tư hoặc trễ hạn trước khi phát hành.",
                "Liên nhà máy: chọn lệnh và chi nhánh nhận, ghi lý do; lịch sử chuyển được lưu lại."
            }),
            T("mfg-reports", "Báo cáo, cảnh báo sản xuất và WIP cuối tháng", C, "Theo dõi kết quả, so sánh với kế hoạch và chốt dở dang cuối tháng.", "mfg-rpt", new[]
            {
                "Báo cáo sản xuất (MP), So sánh kế hoạch – thực tế và Cảnh báo: lọc theo kỳ, loại lệnh, mặt hàng; xuất Excel.",
                "WIP cuối tháng: chọn tháng đã kết thúc, bấm chạy để chốt dở dang các lệnh đang thực hiện; so sánh với số dư TK 154.",
                "Chạy lại cùng tháng sẽ thay thế kết quả cũ, không nhân đôi."
            })
        }),

        new("mes", "MES – điều hành sản xuất", "bi-cpu", "Điều độ, màn hình xưởng, thu thập dữ liệu, truy xuất, OEE và Andon.", new[]
        {
            T("mes-dispatch", "Điều độ sản xuất", Q, "Chia lệnh thành các việc theo công đoạn và chuyền, theo dõi tiến độ.", "mes-dispatch", new[]
            {
                "Mở lệnh sản xuất đã phát hành, chọn Điều độ để sinh các việc theo công đoạn.",
                "Gán chuyền/máy, ngày và số lượng; xem hàng đợi của từng chuyền.",
                "Theo dõi tiến độ: lệnh được đánh dấu Chậm hoặc Trễ so với kế hoạch kèm lý do."
            }),
            T("mes-shop", "Màn hình xưởng", Q, "Công nhân bắt đầu, báo sản lượng, báo dừng máy trên một màn hình đơn giản.", "mes-shop", new[]
            {
                "Chọn chuyền; chọn việc đang chạy rồi Bắt đầu.",
                "Báo số tốt, số lỗi (kèm lý do) và dừng máy (kèm nguyên nhân); mở SOP của công đoạn nếu có.",
                "Mất mạng vẫn thao tác được: dữ liệu được lưu tạm trên máy và gửi lại khi có mạng."
            }, "Cài như ứng dụng trên điện thoại/máy tính bảng để dùng tại xưởng."),
            T("mes-status", "Trạng thái nguồn lực", C, "Xem chuyền/máy nào đang chạy, dừng, chờ hay bảo trì.", "mes-status", new[]
            {
                "Mở trang để xem tình trạng từng chuyền và máy theo thời gian thực (làm mới định kỳ).",
                "Bấm vào chuyền để xem việc đang chạy và lịch sử trạng thái.",
                "Người được gán xưởng chỉ thấy các chuyền thuộc xưởng của mình."
            }),
            T("mes-andon", "Bảng Andon", C, "Gọi hỗ trợ và theo dõi cảnh báo tại xưởng.", "mes-andon", new[]
            {
                "Công nhân gọi hỗ trợ (bảo trì, vật tư, chất lượng…) từ màn hình xưởng.",
                "Bảng Andon hiện các cuộc gọi chưa xử lý và thời gian chờ.",
                "Người xử lý bấm nhận và đóng cuộc gọi sau khi giải quyết."
            }),
            T("mes-analytics", "Phân tích hiệu suất (OEE)", C, "OEE, sản lượng, Pareto nguyên nhân dừng máy, tỷ lệ đạt lần đầu.", "mes-analytics", new[]
            {
                "Chọn khoảng ngày; xem OEE chia theo Sẵn sàng × Hiệu suất × Chất lượng của từng chuyền.",
                "Dùng Pareto để tìm nguyên nhân dừng máy hoặc lỗi lớn nhất.",
                "Có thể thêm các biểu đồ này vào Dashboard widget với ngưỡng màu mục tiêu."
            }),
            T("mes-material", "Vật tư tại xưởng", C, "Yêu cầu, cấp phát và xuất bù trừ theo sản lượng.", "mes-material", new[]
            {
                "Từ lệnh sản xuất tạo Yêu cầu NVL; thủ kho duyệt rồi cấp phát.",
                "Hệ thống có thể tự trừ vật tư theo sản lượng đã báo (backflush).",
                "Theo dõi hao hụt và vật tư dư để trả kho."
            }),
            T("mes-trace", "Truy xuất nguồn gốc", C, "Từ một lô thành phẩm lần ngược về nguyên liệu và xuôi tới khách hàng.", "mes-trace", new[]
            {
                "Nhập số lô hoặc mã pallet cần truy xuất.",
                "Xem cây liên kết: lô nguyên liệu → công đoạn → thành phẩm → giao hàng.",
                "Khi có lô lỗi, giữ lô để chặn xuất và thông báo phạm vi ảnh hưởng."
            }),
            T("mes-quality", "Chất lượng tại xưởng và SOP", C, "Kiểm tra trong quá trình (IPQC), điểm kiểm soát (CCP), SPC và SOP.", "mes-quality", new[]
            {
                "IPQC: kiểm tra định kỳ theo kế hoạch; quá hạn sẽ được cảnh báo.",
                "CCP: ghi giá trị tại điểm kiểm soát; sai lệch tạo bản ghi và có thể giữ lô.",
                "SOP: tài liệu thao tác chuẩn hiển thị trên màn hình xưởng; công nhân xác nhận đã đọc."
            }),
            T("mes-collect", "Thu thập dữ liệu thiết bị", A, "Nhận số liệu từ máy qua API.", "mes-collect", new[]
            {
                "Khai báo thiết bị và gắn với chuyền/máy.",
                "Thiết bị gửi số liệu về API với khóa truy cập có phạm vi mes.write.",
                "Theo dõi thiết bị mất kết nối ở danh sách thiết bị."
            }, "Hệ thống nhận dữ liệu qua API; kết nối trực tiếp Modbus/OPC UA cần dịch vụ cầu nối riêng."),
            T("mes-labor", "Nhân công", A, "Phân ca, kỹ năng, chấm công theo việc và lương sản phẩm.", "mes-labor", new[]
            {
                "Lập phân công ca cho chuyền.",
                "Quản lý kỹ năng và chứng chỉ (cảnh báo sắp hết hạn).",
                "Cấu hình đơn giá khoán nếu tính lương theo sản phẩm."
            }),
            T("mes-docs", "Tài liệu và hồ sơ lô điện tử", A, "Kiểm soát tài liệu, phiên bản, hồ sơ lô (eBR).", "mes-docs", new[]
            {
                "Tạo tài liệu kiểm soát với phiên bản và người duyệt.",
                "Hồ sơ lô tập hợp dữ liệu sản xuất, kiểm tra, vật tư của một lô.",
                "Duyệt hồ sơ lô trước khi xuất hàng."
            }),
            T("mes-maint", "Bảo trì theo giờ chạy", A, "Tự nhắc bảo dưỡng khi máy chạy đủ số giờ.", "mes-maint", new[]
            {
                "Đặt kế hoạch theo giờ chạy cho từng máy.",
                "Giờ chạy tích lũy từ dữ liệu sản xuất; sắp đến hạn hoặc quá hạn sẽ được cảnh báo.",
                "Tạo phiếu bảo dưỡng từ kế hoạch."
            }),
            T("mes-integration", "Tích hợp với ERP", A, "Đồng bộ chi phí thực tế, nhập kho thành phẩm và phân quyền theo xưởng.", "mes-integration", new[]
            {
                "Xem trạng thái tích hợp giữa MES và các phân hệ ERP.",
                "Phân quyền theo xưởng ở mục Quyền theo xưởng: người dùng chỉ thấy chuyền thuộc xưởng được gán.",
                "Người dùng không được gán xưởng nào (và quản trị) thấy tất cả."
            })
        }),

        new("chat-luong", "Chất lượng", "bi-patch-check", "Kế hoạch kiểm tra, phiếu KCS, xử lý hàng không đạt (NCR) và báo cáo.", new[]
        {
            T("pack-complaints", "Khiếu nại chất lượng", Q, "Tiếp nhận khiếu nại của khách, truy vết lô về lệnh sản xuất và lô giấy, xử lý và đóng.", "pack-complaints", new[]
            {
                "Khiếu nại mới: chọn khách hàng, sản phẩm, nhập số lô trên thùng hoặc phiếu giao, số lượng giao và lỗi, loại lỗi, mô tả. Khi lưu, hệ thống truy vết lô về lệnh sản xuất và các lô giấy đã dùng.",
                "Nếu lô cũng bị khách khác phản ánh, trang chi tiết cảnh báo: thường là lỗi sản xuất hoặc nguyên liệu.",
                "Điều tra: chọn nhóm nguyên nhân, ghi nguyên nhân gốc và hành động khắc phục; chọn cách xử lý (giao bù, trả hàng, giảm giá, không bồi thường) và ghi giá trị thiệt hại.",
                "Trả hàng hoặc giảm giá: lập hóa đơn điều chỉnh giảm ở Bán hàng rồi gắn vào khiếu nại; chứng từ phải của cùng khách hàng.",
                "Bấm Đã xử lý rồi Đóng. Thống kê lỗi theo loại và lô giấy bị khiếu nại nhiều lần nằm ở hai báo cáo cùng nhóm, dùng để đòi nhà cung cấp."
            }),
            T("qc-plans", "Kế hoạch và tiêu chí kiểm tra", Q, "Khai báo đặc tính cần kiểm, giới hạn và tần suất.", "qc-plans", new[]
            {
                "Chọn mặt hàng/công đoạn cần kiểm.",
                "Khai báo từng tiêu chí với giới hạn dưới/trên, phương pháp và tần suất.",
                "Kích hoạt kế hoạch để phiếu kiểm tra tự lấy tiêu chí."
            }),
            T("qc-inspections", "Phiếu kiểm tra (KCS)", Q, "Kiểm tra đầu vào, trong quá trình và thành phẩm.", "qc-inspections", new[]
            {
                "Tạo phiếu theo giai đoạn; có thể tạo liên kết từ đơn mua, lệnh sản xuất hoặc đơn bán.",
                "Chọn lô, số lượng mẫu, người kiểm; nhập kết quả từng tiêu chí.",
                "Không đánh dấu Đạt khi còn kết quả ngoài giới hạn chưa có quyết định xử lý.",
                "Hoàn tất phiếu để cập nhật trạng thái lô và (nếu cần) phát hành chứng nhận chất lượng."
            }),
            T("qc-ncrs", "Xử lý hàng không đạt (NCR)", Q, "Ghi nhận, cách ly và xử lý hàng lỗi.", "qc-ncrs", new[]
            {
                "Tạo NCR liên kết sản phẩm/lô/phiếu; mô tả vấn đề, số lượng ảnh hưởng và nguyên nhân.",
                "Chọn hành động: cách ly, sửa, loại bỏ hoặc chấp nhận có phê duyệt.",
                "Lô đang giữ không được xuất/dùng; chỉ giải phóng khi có kết luận và hành động khắc phục."
            }),
            T("qc-reports", "Báo cáo chất lượng", C, "Xu hướng lỗi, tỷ lệ đạt, nhà cung cấp.", "qc-reports", new[]
            {
                "Chọn khoảng ngày và nhóm theo mặt hàng/nhà cung cấp/công đoạn.",
                "Xem tỷ lệ đạt và lỗi thường gặp.",
                "Báo cáo dùng để xem xu hướng, không thay cho xử lý từng phiếu."
            })
        }),

        new("bao-tri", "Bảo dưỡng thiết bị", "bi-tools", "Danh mục thiết bị, kế hoạch định kỳ, phiếu sửa chữa và chỉ số MTBF/MTTR.", new[]
        {
            T("mt-eq", "Danh mục thiết bị", Q, "Hồ sơ từng máy: mã, vị trí, loại, giấy tờ.", "mt-eq", new[]
            {
                "Khai báo mã, tên, vị trí/bộ phận, loại và thông tin nhận diện; giữ mã thống nhất với nhãn máy tại xưởng.",
                "Đính kèm giấy tờ, hạn đăng kiểm/kiểm định nếu có.",
                "Cập nhật trạng thái khi máy dừng hoặc sửa chữa."
            }),
            T("mt-plans", "Kế hoạch bảo dưỡng định kỳ", C, "Lập chu kỳ, danh sách công việc, người phụ trách.", "mt-plans", new[]
            {
                "Tạo loại bảo dưỡng, rồi kế hoạch: chọn thiết bị, chu kỳ, ngày đến hạn.",
                "Nhập danh sách công việc kiểm tra và người phụ trách.",
                "Kế hoạch đến hạn sẽ nhắc và có thể tạo phiếu bảo dưỡng."
            }),
            T("mt-orders", "Phiếu bảo dưỡng và sửa chữa", Q, "Xử lý sự cố và bảo dưỡng: phụ tùng, giờ công, downtime.", "mt-orders", new[]
            {
                "Lập phiếu: chọn thiết bị, loại (sự cố/định kỳ), mô tả hiện tượng, ưu tiên và thời gian dừng máy.",
                "Nhân viên được giao bắt đầu xử lý, ghi nguyên nhân, kết quả; thêm phụ tùng và xuất kho khi thật sự dùng.",
                "Hoàn tất: nhập giờ công, chi phí thuê ngoài, thời gian downtime; người phụ trách nghiệm thu rồi đóng phiếu."
            }),
            T("mt-cal", "Lịch bảo dưỡng", A, "Nhìn lịch để tránh trùng kế hoạch sản xuất.", "mt-cal", new[]
            {
                "Chọn tháng để xem các kế hoạch đến hạn.",
                "Điều chỉnh ngày nếu trùng với lệnh sản xuất quan trọng.",
                "Mở kế hoạch từ lịch để xem chi tiết."
            }),
            T("mt-history", "Lịch sử và chi phí bảo dưỡng", A, "Tra lịch sử sửa chữa, chi phí theo thiết bị.", "mt-history", new[]
            {
                "Chọn thiết bị và khoảng ngày.",
                "Xem phiếu đã làm, phụ tùng, giờ công, chi phí.",
                "Dùng để quyết định sửa hay thay thế."
            }),
            T("mt-kpi", "Chỉ số MTBF / MTTR", A, "Thời gian trung bình giữa các lần hỏng và thời gian sửa.", "mt-kpi", new[]
            {
                "Chọn thiết bị và kỳ.",
                "Đọc MTBF (càng cao càng tốt) và MTTR (càng thấp càng tốt).",
                "Kiểm tra thiết bị, khoảng ngày và bộ lọc trước khi kết luận từ dữ liệu thiếu."
            })
        }),

        new("ke-toan", "Kế toán & hóa đơn", "bi-journal-bookmark", "Chứng từ, hóa đơn, thuế, báo cáo tài chính và khóa sổ.", new[]
        {
            T("journals", "Chứng từ kế toán", Q, "Lập bút toán thủ công khi nghiệp vụ không tự sinh.", "journals", new[]
            {
                "Kế toán tổng hợp → Chứng từ kế toán → Lập chứng từ: chọn ngày và diễn giải đủ để người khác hiểu.",
                "Thêm tối thiểu hai dòng với tài khoản chi tiết; chọn đối tượng khi dùng tài khoản công nợ. Tổng Nợ phải bằng tổng Có.",
                "Ghi sổ chỉ khi đủ chứng từ gốc. Sửa chứng từ đã ghi sổ bằng bút toán đảo, ghi rõ lý do."
            }, "Nghiệp vụ đã tự sinh từ hóa đơn/kho/tiền thì không lập thủ công lần nữa."),
            T("inv-sales", "Hóa đơn bán ra", Q, "Lập và phát hành hóa đơn bán hàng và dịch vụ.", "inv-sales", new[]
            {
                "Hàng có tồn kho: lập hóa đơn từ đơn bán/giao hàng để lấy đúng số lượng đã giao. Dịch vụ: lập hóa đơn trực tiếp.",
                "Rà soát khách hàng, MST, ký hiệu, ngày, hạn thanh toán, thuế, tiền tệ.",
                "Lưu nháp hoặc phát hành; số hóa đơn được cấp khi phát hành. Hóa đơn sai dùng quy trình thay thế/hủy, không phát hành lại tùy tiện."
            }),
            T("inv-purchase", "Hóa đơn mua vào", Q, "Ghi nhận hóa đơn nhà cung cấp.", "inv-purchase", new[]
            {
                "Hàng tồn kho: tạo từ đơn mua đã nhận hàng. Hóa đơn mua trực tiếp chỉ dành cho dịch vụ và chi phí.",
                "Nhập đúng số hóa đơn, ký hiệu, ngày, hạn thanh toán, thuế suất và đơn giá theo hóa đơn gốc.",
                "Ghi sổ sau khi đối chiếu 3 bên."
            }),
            T("reports", "Báo cáo tài chính", Q, "Cân đối phát sinh, sổ cái, kết quả kinh doanh, bảng cân đối.", "reports", new[]
            {
                "Chọn đúng khoảng ngày và chi nhánh.",
                "Mở tài khoản hoặc dòng báo cáo để lần tới chứng từ chi tiết.",
                "Chỉ lập báo cáo chính thức sau khi số liệu kỳ đã được chốt."
            }),
            T("month-end", "Danh sách chốt kỳ cuối tháng", Q, "Một màn hình cho biết tháng đã làm đủ các bước chốt sổ hay chưa, trước khi khóa kỳ.", "month-end", new[]
            {
                "Kế toán → Danh sách chốt kỳ cuối tháng: chọn tháng; hệ thống kiểm tra chứng từ nháp, job giá trung bình kho, phân bổ chi phí sản xuất chung, chốt và kết chuyển WIP, khấu hao, đối chiếu công nợ, kết chuyển kết quả, khóa kỳ.",
                "Việc nào “Chưa xong” bấm Mở để xử lý ngay ở phân hệ tương ứng; việc đánh dấu “bắt buộc” phải xong mới khóa kỳ được.",
                "Quản trị / kế toán có thể bật “Chặn khóa kỳ khi còn việc bắt buộc chưa xong” — khi bật, nút khóa sổ ở Khóa sổ & kết chuyển sẽ từ chối nếu còn việc dở."
            }),
            T("inv-outbox", "Hóa đơn điện tử chưa gửi hoặc lỗi", C, "Gom các hóa đơn bán đã ghi sổ nhưng chưa phát hành hóa đơn điện tử thành công để gửi lại.", "inv-outbox", new[]
            {
                "Kế toán → Hóa đơn điện tử chưa gửi / lỗi: lọc theo kỳ, xem trạng thái (Chưa gửi / Lỗi gửi) và thông báo lỗi từng hóa đơn.",
                "Kiểm tra cấu hình tích hợp nhà cung cấp (đầu ra) đã bật; chọn các dòng cần gửi rồi bấm “Gửi lại các hóa đơn đã chọn”.",
                "Hóa đơn gửi thành công được cấp mã tra cứu và biến mất khỏi danh sách; hóa đơn lỗi giữ lại kèm lý do."
            }),
            T("fx-position", "Báo cáo vị thế ngoại tệ", A, "Tổng tiền, phải thu và phải trả bằng ngoại tệ theo loại tiền để biết rủi ro tỷ giá.", "fx-position", new[]
            {
                "Kế toán → Báo cáo vị thế ngoại tệ: chọn ngày; bảng liệt kê từng loại tiền với số ngoại tệ, tỷ giá, giá trị quy đổi và chênh lệch so với sổ sách.",
                "Dòng vị thế ròng = tiền + phải thu − phải trả; dương nghĩa là tỷ giá giảm sẽ gây lỗ.",
                "Sau khi xem, dùng Đánh giá tỷ giá cuối kỳ để ghi nhận chênh lệch vào kết quả kinh doanh."
            }),
            T("periods", "Khóa sổ và kết chuyển", Q, "Chốt kỳ kế toán, chặn sửa chứng từ.", "periods", new[]
            {
                "Trước khi khóa: hoàn tất nhập liệu, chạy đối chiếu phân hệ – kế toán, kiểm tra tài khoản treo, công nợ, tồn kho, tiền, khấu hao.",
                "Xem bút toán kết chuyển dự kiến, xác nhận rồi khóa kỳ.",
                "Mở khóa cần quyền quản lý và ghi lý do."
            }),
            T("reconcile", "Đối chiếu phân hệ – kế toán", C, "Kiểm tra số liệu kho, công nợ, tiền khớp với sổ kế toán.", "reconcile", new[]
            {
                "Chọn kỳ và phân hệ cần đối chiếu.",
                "Xem các dòng lệch và mở chứng từ nguồn.",
                "Xử lý hết chênh lệch trước khi khóa sổ."
            }),
            T("vat", "Bảng kê và tờ khai thuế GTGT", C, "Tổng hợp thuế đầu vào, đầu ra theo kỳ.", "vat", new[]
            {
                "Chọn kỳ thuế; xem bảng kê hóa đơn bán ra và mua vào.",
                "Mở Tờ khai thuế GTGT để xem số liệu tổng hợp.",
                "Kế toán rà soát với chứng từ và quy định áp dụng trước khi nộp."
            }),
            T("tax-match", "Đối chiếu hóa đơn với cổng thuế", A, "So hóa đơn trong ERP với dữ liệu cổng thuế.", "tax-match", new[]
            {
                "Nhập hoặc tải dữ liệu hóa đơn từ cổng thuế.",
                "Hệ thống ghép theo số, ký hiệu và số tiền; xem dòng khớp và chưa khớp.",
                "Xử lý hóa đơn thiếu hoặc sai theo quy trình kế toán."
            }),
            T("cit", "Thuế thu nhập doanh nghiệp", A, "Tạm tính và theo dõi thuế TNDN.", "cit", new[]
            {
                "Chọn kỳ và xem lợi nhuận tính thuế.",
                "Kiểm tra các khoản điều chỉnh tăng/giảm.",
                "Kế toán rà soát trước khi dùng kết quả."
            }),
            T("recurring", "Bút toán định kỳ và phân bổ", A, "Tự sinh các bút toán lặp lại hằng kỳ.", "recurring", new[]
            {
                "Tạo mẫu bút toán: tài khoản, số tiền, chu kỳ.",
                "Chạy sinh bút toán cho kỳ cần ghi nhận.",
                "Kiểm tra bút toán sinh ra trước khi ghi sổ."
            }),
            T("budgets", "Ngân sách", A, "Lập ngân sách và so sánh thực tế.", "budgets", new[]
            {
                "Chọn năm và phòng ban/tài khoản.",
                "Nhập số ngân sách theo tháng.",
                "Xem chênh lệch thực tế so với ngân sách; chứng từ vượt ngân sách có thể bị cảnh báo."
            }),
            T("posting-rules", "Cấu hình bút toán", A, "Tài khoản hạch toán tự động cho từng nghiệp vụ.", "posting-rules", new[]
            {
                "Chọn nghiệp vụ (bán hàng, mua hàng, giá vốn…).",
                "Gán tài khoản Nợ/Có tương ứng.",
                "Chỉ người quản lý kế toán được sửa; thay đổi chỉ ảnh hưởng chứng từ phát sinh sau đó."
            }),
            T("fx", "Tiền tệ và tỷ giá", A, "Khai báo ngoại tệ và tỷ giá theo ngày.", "fx", new[]
            {
                "Thêm loại tiền tệ cần dùng.",
                "Cập nhật tỷ giá theo ngày.",
                "Chứng từ ngoại tệ tự quy đổi; chênh lệch tỷ giá được ghi nhận khi thanh toán."
            })
        }),

        new("tai-chinh", "Công nợ, tiền & tài sản", "bi-wallet2", "Phải thu, phải trả, quỹ và ngân hàng, tài sản cố định, công cụ dụng cụ.", new[]
        {
            T("ar", "Công nợ phải thu", Q, "Theo dõi khách nợ, tuổi nợ và hóa đơn chưa thu.", "ar", new[]
            {
                "Chọn Phải thu, lọc đối tượng và khoảng ngày; xem số dư, hóa đơn chưa thanh toán, tuổi nợ.",
                "Mở sổ chi tiết đối tượng để so từng phát sinh với hóa đơn và phiếu thu.",
                "Tuổi nợ chỉ để theo dõi, không tự đổi hạn thanh toán."
            }),
            T("ap", "Công nợ phải trả", Q, "Theo dõi nợ nhà cung cấp và lịch trả.", "ap", new[]
            {
                "Chọn Phải trả, lọc nhà cung cấp và khoảng ngày.",
                "Đối chiếu hóa đơn mua với phiếu chi.",
                "Dùng Lịch thanh toán để sắp xếp trả theo hạn."
            }),
            T("cash", "Quỹ và ngân hàng (phiếu thu, chi)", Q, "Ghi nhận thu tiền, chi tiền, chuyển tiền nội bộ.", "cash", new[]
            {
                "Chọn Phiếu thu, Phiếu chi hoặc Chuyển tiền nội bộ và tài khoản tiền nguồn.",
                "Chọn mục đích, đối tượng, số tiền; phân bổ vào hóa đơn liên quan — không vượt số còn phải thu/trả.",
                "Ghi sổ sau khi đối chiếu chứng từ; hủy phiếu đã ghi sổ phải ghi lý do và có thể tạo bút toán đảo."
            }),
            T("bank-rules", "Quy tắc tự hạch toán dòng sao kê", C, "Phí ngân hàng, lãi tiền gửi… được tự lập phiếu theo từ khóa, không phải làm tay từng dòng.", "bank-rules", new[]
            {
                "Quỹ & ngân hàng → Quy tắc tự hạch toán sao kê → Thêm: nhập từ khóa trong nội dung (ví dụ PHI QUAN LY TK), chiều tiền, tài khoản đối ứng (ví dụ 6427) và thứ tự ưu tiên.",
                "Khi nhập sao kê hoặc bấm Tự khớp: trước hết khớp với phiếu có sẵn; dòng nào còn lại mà nội dung có từ khóa sẽ được tự lập phiếu thu / chi và đánh dấu là “rule”.",
                "Dòng không khớp quy tắc nào vẫn xử lý tay như trước (khớp phiếu hoặc lập phiếu từ dòng sao kê)."
            }),
            T("bank-recon", "Đối chiếu sao kê ngân hàng", C, "Ghép giao dịch ngân hàng với phiếu thu/chi.", "bank-recon", new[]
            {
                "Nhập hoặc tải giao dịch sao kê.",
                "Hệ thống ghép theo ngày, số tiền, nội dung; xem dòng đã khớp và chưa khớp.",
                "Xử lý phí/lãi hoặc giao dịch thiếu chứng từ theo quy trình kế toán."
            }),
            T("contract-terms", "Giá khung và hạn mức theo hợp đồng", C, "Hợp đồng nguyên tắc: cố định giá và giới hạn số lượng được đặt trong thời hạn hợp đồng.", "contracts", new[]
            {
                "Mở hợp đồng → mục Giá khung và hạn mức → chọn mặt hàng, đơn giá khung và hạn mức số lượng (0 = không giới hạn).",
                "Khi lập đơn mua / bán gắn hợp đồng này: dòng chưa có giá tự lấy giá khung; nhập giá khác giá khung hoặc đặt vượt hạn mức thì hệ thống chặn và báo rõ mặt hàng.",
                "Bảng giá khung hiển thị số đã đặt và số còn lại để theo dõi mức tiêu thụ hợp đồng."
            }),
            T("contracts", "Hợp đồng", C, "Ghi đối tác, thời hạn, giá trị và các mốc giao hàng/thanh toán.", "contracts", new[]
            {
                "Tạo hợp đồng bán hoặc mua với đối tác, thời hạn, giá trị, điều khoản.",
                "Khai báo các mốc giao hàng/thanh toán; cập nhật hoàn thành cùng ngày thực tế.",
                "Đơn hàng có thể liên kết hợp đồng; sắp hết hạn sẽ có cảnh báo."
            }),
            T("cashflow", "Báo cáo dòng tiền", C, "Dự báo thu chi theo hạn thanh toán.", "cashflow", new[]
            {
                "Chọn khoảng thời gian dự báo.",
                "Xem các khoản thu và chi theo hạn đến.",
                "Dùng để chủ động chuẩn bị tiền hoặc nhắc thu nợ."
            }),
            T("assets", "Tài sản cố định", C, "Khai báo, khấu hao, điều chuyển và thanh lý tài sản.", "assets", new[]
            {
                "Khai báo nhóm, mã/tên, nguyên giá, ngày sử dụng, thời gian khấu hao, tài khoản và bộ phận.",
                "Chạy khấu hao theo tháng đúng một lần sau khi kiểm tra danh sách tài sản.",
                "Thanh lý: nhập ngày, tiền thu và tài khoản nhận; soát giá trị còn lại trước khi xác nhận."
            }),
            T("offsets", "Bù trừ công nợ và lịch thanh toán", A, "Cấn trừ phải thu với phải trả cùng đối tác.", "offsets", new[]
            {
                "Chọn đối tượng vừa là khách vừa là nhà cung cấp.",
                "Chọn các khoản phải thu và phải trả cần cấn trừ.",
                "Xác nhận đúng chứng từ và đối tượng trước khi thực hiện."
            }),
            T("tools", "Công cụ dụng cụ", A, "Theo dõi và phân bổ chi phí công cụ dụng cụ.", "tools", new[]
            {
                "Khai báo công cụ, giá trị và thời gian phân bổ.",
                "Chạy phân bổ hằng tháng.",
                "Điều chuyển giữa bộ phận khi cần."
            })
        }),

        new("nhan-su", "Nhân sự & tiền lương", "bi-people", "Hồ sơ, hợp đồng, chấm công, nghỉ phép, bảo hiểm và bảng lương.", new[]
        {
            T("employees", "Hồ sơ nhân viên", Q, "Mã, họ tên, phòng ban, chức danh, thông tin tính lương.", "employees", new[]
            {
                "Tạo hồ sơ với mã, họ tên, phòng ban, chức danh, ngày làm việc và thông tin lương; kiểm tra trùng mã trước khi lưu.",
                "Cập nhật khi điều chuyển, thay đổi chức danh hoặc nghỉ việc.",
                "Thông tin lương và hồ sơ cá nhân là dữ liệu hạn chế truy cập."
            }),
            T("attendance", "Chấm công tháng", Q, "Ngày công, tăng ca, nghỉ.", "attendance", new[]
            {
                "Chọn tháng; nhập ngày công, tăng ca và nghỉ cho từng nhân viên.",
                "Soát người nghỉ dài hạn, chuyển phòng và tổng công trước khi lưu.",
                "Chốt công trước khi tính lương."
            }),
            T("payroll", "Bảng lương", Q, "Tạo, tính, duyệt bảng lương tháng.", "payroll", new[]
            {
                "Chọn năm/tháng/chi nhánh để tạo bảng; rà soát nhân viên được tính và thành phần đầu vào.",
                "Bấm Tính lại sau khi sửa công hoặc thành phần lương — bảng lương không tự đổi.",
                "Kiểm tra tổng thu nhập, khấu trừ, thực lĩnh rồi gửi duyệt."
            }, "Không tải hoặc chia sẻ bảng lương ngoài người có trách nhiệm."),
            T("hr-contracts", "Hợp đồng lao động", C, "Loại hợp đồng, ngày hiệu lực, phụ lục.", "hr-contracts", new[]
            {
                "Khai báo hợp đồng theo hồ sơ đã ký: loại, ngày hiệu lực, lương.",
                "Thêm phụ lục khi điều chỉnh.",
                "Theo dõi hợp đồng sắp hết hạn qua cảnh báo."
            }),
            T("hr-timeclock", "Ca làm và chấm công ngày", C, "Thiết lập ca và ghi giờ vào/ra.", "hr-timeclock", new[]
            {
                "Thiết lập ca làm và lịch làm việc trước khi nhập công.",
                "Ghi giờ vào/ra theo ngày.",
                "Tổng hợp vào chấm công tháng."
            }),
            T("hr-leave", "Nghỉ phép", C, "Đơn nghỉ, người duyệt, số dư phép.", "hr-leave", new[]
            {
                "Ghi nhận đơn nghỉ: loại phép, thời gian, người duyệt.",
                "Kiểm tra số dư theo chính sách.",
                "Chỉ tính lương sau khi nghỉ phép và chấm công đã chốt."
            }),
            T("hr-ins", "Bảo hiểm và quyết toán thuế TNCN", C, "Hồ sơ bảo hiểm, quyết toán thuế thu nhập cá nhân.", "hr-ins", new[]
            {
                "Cập nhật mức đóng và hồ sơ bảo hiểm.",
                "Chạy quyết toán thuế TNCN theo năm.",
                "Đối chiếu với hồ sơ và kỳ khai báo thực tế trước khi xuất/chốt."
            }),
            T("hr-comp", "Thành phần lương và thưởng", A, "Cấu hình khoản thu nhập và khấu trừ.", "hr-comp", new[]
            {
                "Khai báo thành phần lương (phụ cấp, khấu trừ, thưởng).",
                "Gán cho nhân viên hoặc nhóm.",
                "Chỉ người phụ trách được phân quyền sửa cấu hình."
            }),
            T("expenses", "Chi phí và hoàn ứng nhân viên", Q, "Nhân viên lập bản kê chi phí kèm chứng từ, quản lý duyệt, kế toán thanh toán và cấn trừ tạm ứng.", "expenses", new[]
            {
                "Kế toán chi tạm ứng cho nhân viên ở Tạm ứng (Nợ 141 / Có tiền); danh sách các nhân viên còn giữ tạm ứng hiển thị ngay trang đó.",
                "Nhân viên mở Lập bản kê chi phí, nhập từng khoản (diễn giải, tài khoản chi phí, bộ phận chịu chi phí, số hóa đơn, số tiền) và bấm Lưu và gửi duyệt.",
                "Người có quyền duyệt (Ban Giám đốc) bấm Duyệt hoặc Từ chối kèm lý do; bản kê bị từ chối được sửa và gửi lại.",
                "Kế toán bấm Thanh toán: hệ thống cấn trừ tạm ứng cũ nhất trước và chi thêm phần còn lại từ quỹ; ghi Nợ chi phí theo bộ phận / Có 141.",
                "Báo cáo Chi phí theo bộ phận tổng hợp các bản kê đã duyệt theo bộ phận và tài khoản."
            }, "Bật Expense.SeparateApprover trong Cài đặt nếu người lập bản kê không được tự duyệt."),
            T("safety", "An toàn lao động và PCCC", C, "Sổ sự cố, lịch kiểm tra thiết bị chữa cháy, cấp trang bị bảo hộ và nhắc huấn luyện lại.", "safety", new[]
            {
                "Sổ sự cố: ghi tai nạn, suýt xảy ra, cháy nổ kèm mức độ và số ngày nghỉ việc. Chỉ đóng sự cố khi đã ghi nguyên nhân và biện pháp khắc phục.",
                "Thiết bị PCCC: khai báo bình chữa cháy, họng nước, báo cháy… với chu kỳ kiểm tra và hạn nạp / thay; mỗi lần kiểm tra ghi Đạt hoặc Không đạt kèm lỗi.",
                "Trang bị bảo hộ: ghi cấp cho từng nhân viên kèm hạn thay, thu hồi khi nhân viên trả lại.",
                "Huấn luyện: ghi khóa huấn luyện an toàn, PCCC và hạn huấn luyện lại; lần huấn luyện mới nhất thay thế lần cũ.",
                "Trang Việc đến hạn gom các thiết bị quá hạn kiểm tra, trang bị và huấn luyện sắp hết hạn, sự cố chưa đóng; số ngày nhắc trước chỉnh ở Safety.WarnDays và cũng vào cảnh báo hệ thống."
            }, "Số ngày an toàn tính từ tai nạn nghỉ việc hoặc sự cố nghiêm trọng gần nhất."),
            T("hr-talent", "Tuyển dụng, KPI, đào tạo, tài sản giao nhân viên", A, "Quản lý nhân tài.", "hr-talent", new[]
            {
                "Tạo vị trí tuyển dụng và theo dõi ứng viên.",
                "Đánh giá KPI và khóa đào tạo.",
                "Ghi tài sản đã giao cho nhân viên."
            })
        }),

        new("mau-word", "Mẫu Word & tài liệu", "bi-file-earmark-word", "Xuất chứng từ ra Word/PDF theo biểu mẫu của công ty, gửi email, lưu bản đã phát hành.", new[]
        {
            T("word-generate", "Tạo Word / PDF từ mẫu", Q, "Chọn mẫu, chọn chứng từ, tải Word hoặc PDF.", "doc-templates", new[]
            {
                "Trên trang chi tiết đơn bán, đơn mua, lệnh sản xuất, báo giá, hóa đơn, hợp đồng bấm “In / Xuất Word” rồi chọn Word hoặc PDF.",
                "Hoặc vào Mẫu Word & Merge Field → Tạo Word, chọn bản ghi bất kỳ của loại chứng từ.",
                "Mỗi lần tạo, bản phát hành được lưu trong “Tài liệu đã phát hành”."
            }),
            T("word-start", "Tạo mẫu từ tệp khởi tạo hoặc tải mẫu của bạn", C, "Bắt đầu nhanh với mẫu có sẵn các trường, hoặc dùng tệp Word của công ty.", "doc-templates", new[]
            {
                "Chọn loại chứng từ rồi bấm “Tạo mẫu khởi tạo trong hệ thống” hoặc “Tải tệp Word khởi tạo”.",
                "Tải mẫu về, mở trong Word, chỉnh bố cục (logo, font, bảng, chữ ký); giữ nguyên các mã {{…}}.",
                "Vào “Thay mẫu đã sửa” để tải bản đã chỉnh lên; mỗi lần thay tăng một phiên bản và có thể khôi phục bản cũ."
            }),
            T("word-email", "Gửi tài liệu qua email", C, "Gửi Word/PDF kèm email, gợi ý người nhận từ hồ sơ.", "doc-templates", new[]
            {
                "Ở trang Tạo Word, mở mục “Gửi tài liệu qua email”; địa chỉ người nhận tự gợi ý từ hồ sơ đối tác.",
                "Chọn đính kèm PDF hoặc Word, nhập tiêu đề và nội dung (để trống sẽ dùng mặc định).",
                "Nếu chưa cấu hình SMTP, email nằm trong hộp thư đi và tài liệu vẫn được lưu."
            }, null, "/DocTemplates/Issued"),
            T("word-fields", "Trường merge tùy chỉnh", A, "Tự tạo thêm mã trường: ghép chữ, công thức, tổng cột.", "doc-templates", new[]
            {
                "Mở Trường merge tùy chỉnh; chọn loại chứng từ, đặt tên mã, chọn kiểu (văn bản, công thức, tổng cột, đếm dòng).",
                "Nhập biểu thức, ví dụ {{Quantity}} * {{UnitPrice}}; bấm Thử trên một bản ghi để xem kết quả.",
                "Lưu xong dùng ngay {{Tên}} trong mọi mẫu Word, không cần sửa code."
            }, null, "/DocTemplates/Fields"),
            T("word-images", "Ảnh, chữ ký, con dấu và mã QR", A, "Chèn logo, chữ ký, con dấu và mã QR vào mẫu.", "doc-templates", new[]
            {
                "Vào Thư viện ảnh, tải PNG/JPEG và đặt tên (ví dụ Logo, ChuKyGiamDoc).",
                "Trong Word gõ {{Image:Logo}} (thêm |w=120 để chỉnh chiều rộng).",
                "Mã QR dùng {{QR:Number}} hoặc {{QR:https://…}} — không cần tải ảnh."
            }, null, "/DocTemplates/Images"),
            T("word-default", "Mẫu mặc định và lịch sử phiên bản", C, "Chọn mẫu dùng trước cho nút In / Xuất Word.", "doc-templates", new[]
            {
                "Bấm ngôi sao cạnh mẫu để đặt làm mặc định của loại chứng từ.",
                "Trang Thay mẫu hiển thị lịch sử phiên bản: tải về xem hoặc khôi phục.",
                "Mã chưa nhận diện trong mẫu được đánh dấu vàng để bạn tạo trường tương ứng."
            })
        }),

        new("danh-muc", "Danh mục", "bi-collection", "Dữ liệu nền dùng chung: hàng hóa, đối tác, kho, tài khoản, đơn vị.", new[]
        {
            T("items", "Hàng hóa, vật tư", Q, "Khai báo mặt hàng: loại, đơn vị, giá, tồn tối thiểu.", "items", new[]
            {
                "Chọn đúng loại: nguyên vật liệu, bán thành phẩm, thành phẩm, hàng hóa hay dịch vụ — loại hàng quyết định nhiều quy trình kho và sản xuất.",
                "Nhập mã không trùng, đơn vị, nhóm, giá, thuế và mức tồn tối thiểu; bật theo dõi lô/serial nếu cần.",
                "Ngừng sử dụng thay vì xóa khi mặt hàng đã có giao dịch."
            }),
            T("customers", "Khách hàng và nhà cung cấp", Q, "Hồ sơ đối tác: MST, liên hệ, hạn mức, điều khoản.", "customers", new[]
            {
                "Tìm theo mã, tên, mã số thuế trước khi tạo mới để không bị trùng.",
                "Nhập liên hệ, địa chỉ, hạn mức công nợ và điều khoản thanh toán.",
                "Không dùng chung một hồ sơ cho hai pháp nhân khác nhau."
            }),
            T("warehouses", "Kho hàng", C, "Khai báo kho dùng trong giao dịch.", "warehouses", new[]
            {
                "Tạo kho với mã, tên, chi nhánh.",
                "Chọn kho mặc định cho đơn mua, đơn bán, sản xuất.",
                "Khai báo trước khi dùng trong chứng từ."
            }),
            T("accounts", "Hệ thống tài khoản", C, "Danh mục tài khoản kế toán theo Thông tư 99.", "accounts", new[]
            {
                "Xem hoặc thêm tài khoản chi tiết đúng cấp.",
                "Tài khoản công nợ phải bật theo dõi đối tượng.",
                "Chỉ kế toán quản lý sửa danh mục này."
            }),
            T("units", "Đơn vị tính, phòng ban, nhóm", A, "Các danh mục nhỏ dùng chung.", "units", new[]
            {
                "Thêm đơn vị tính và phòng ban cần dùng.",
                "Giữ tên thống nhất để báo cáo gộp đúng.",
                "Ngừng sử dụng thay vì xóa."
            }),
            T("import", "Nhập danh mục từ Excel", C, "Nạp hàng loạt hàng hóa, khách hàng, số dư.", "import", new[]
            {
                "Tải mẫu cột trong màn hình nhập; chuẩn hóa mã và đơn vị.",
                "Xem trước và danh sách lỗi trước khi xác nhận.",
                "Sửa dòng lỗi rồi nhập lại; không tải cùng một tệp nhiều lần."
            }),
            T("opening-balance", "Nạp số dư đầu kỳ", C, "Nạp tồn kho và số dư tài khoản, công nợ khi bắt đầu dùng hệ thống.", "opening-balance", new[]
            {
                "Làm sau khi đã nhập danh mục. Thứ tự: tồn kho đầu kỳ trước, rồi số dư tài khoản (không gồm hàng tồn kho đã nạp).",
                "Chọn ngày đầu kỳ, tải file mẫu, điền và tải lên: hệ thống kiểm tra từng dòng và chưa ghi gì.",
                "Số dư tài khoản phải cân Nợ = Có; tài khoản công nợ (131, 331…) phải có Mã đối tượng. Chênh lệch chỉ được đưa vào tài khoản cân đối nếu bạn chọn.",
                "Xem bảng đối chiếu giá trị tồn với sổ cái, tích xác nhận rồi ghi. Mỗi loại chỉ nạp được một lần; muốn nạp lại phải hủy chứng từ cũ.",
                "Xong, đối chiếu bảng cân đối số phát sinh với sổ sách cũ trước khi nhập chứng từ mới."
            })
        }),

        new("he-thong", "Hệ thống", "bi-shield-lock", "Phê duyệt, người dùng và phân quyền, cấu hình, sao lưu, nhật ký.", new[]
        {
            T("licenses", "Hồ sơ pháp lý và giấy phép", C, "Quản lý giấy phép đăng ký kinh doanh, PCCC, môi trường, ISO… với hạn, người phụ trách và cảnh báo trước khi hết hạn.", "licenses", new[]
            {
                "Mở Hồ sơ pháp lý & giấy phép, bấm Thêm giấy phép: nhập tên, loại, số, cơ quan cấp, ngày cấp, ngày hết hạn (để trống nếu không thời hạn), người phụ trách và liên kết bản scan.",
                "Mỗi giấy phép có số ngày cảnh báo trước hạn riêng (mặc định 60 ngày); giấy sắp hết hạn được tô vàng, quá hạn tô đỏ và vào cảnh báo hệ thống.",
                "Khi gia hạn chọn ngày hết hạn mới và bấm Gia hạn; lịch sử gia hạn được ghi vào ghi chú.",
                "Giấy phép không còn hiệu lực hoặc bị thu hồi chuyển trạng thái Hết hiệu lực để không còn cảnh báo."
            }, "Cảnh báo gửi tới người dùng có quyền xem cảnh báo; người phụ trách được hiển thị trong nội dung cảnh báo."),
            T("approvals", "Duyệt chứng từ", Q, "Hàng đợi chứng từ chờ bạn phê duyệt.", "approvals", new[]
            {
                "Hệ thống → Duyệt chứng từ: xem các chứng từ chờ duyệt theo quyền của bạn.",
                "Mở chứng từ, đọc nội dung và bình luận; chọn Duyệt hoặc Từ chối kèm lý do.",
                "Chuông thông báo nhắc khi có chứng từ mới cần duyệt."
            }),
            T("users", "Người dùng và vai trò", Q, "Tạo tài khoản, gán vai trò, chi nhánh.", "users", new[]
            {
                "Tạo tài khoản cá nhân, gán vai trò, phòng ban và phạm vi chi nhánh.",
                "Đặt lại mật khẩu khi cần; đặt trạng thái ngừng hoạt động khi nhân viên nghỉ.",
                "Thu hồi quyền ngay khi người dùng chuyển nhiệm vụ."
            }),
            T("permissions", "Ma trận phân quyền", C, "Chọn chức năng nào hiển thị cho vai trò nào.", "permissions", new[]
            {
                "Chọn vai trò và bật/tắt từng chức năng.",
                "Thử bằng tài khoản vai trò đó để chắc chắn.",
                "Ẩn menu chưa đồng nghĩa giới hạn dữ liệu theo chi nhánh."
            }),
            T("org", "Công ty và chi nhánh", C, "Thông tin pháp nhân, ký hiệu hóa đơn, chi nhánh.", "org", new[]
            {
                "Kiểm tra tên, MST, địa chỉ, ký hiệu hóa đơn.",
                "Thêm chi nhánh và gán người dùng.",
                "Làm đúng trước khi vận hành thật."
            }),
            T("settings", "Tham số hệ thống", C, "Ngưỡng duyệt, SMTP, tiền tệ và các tham số chung.", "settings", new[]
            {
                "Đặt ngưỡng duyệt đơn mua/bán.",
                "Cấu hình máy chủ SMTP (Smtp.Host, Port, User, Password, From) để gửi email.",
                "Mỗi thay đổi được ghi vào nhật ký thao tác."
            }),
            T("backup", "Sao lưu dữ liệu", C, "Tạo và kiểm tra bản sao lưu.", "backup", new[]
            {
                "Tạo bản sao lưu theo chính sách của tổ chức.",
                "Tải bản sao lưu về nơi an toàn.",
                "Thông báo hoàn tất không có nghĩa bản sao lưu đã được thử phục hồi — bấm “Diễn tập phục hồi” cạnh bản sao lưu: hệ thống khôi phục vào cơ sở dữ liệu tạm, kiểm tra toàn vẹn rồi xóa.",
                "Làm diễn tập ít nhất mỗi tháng; trang Sao lưu cảnh báo khi quá 30 ngày chưa diễn tập và hiển thị sẵn kịch bản phục hồi thật."
            }),
            T("security", "Chính sách bảo mật, khóa tài khoản và xác thực hai lớp", Q, "Đặt độ mạnh mật khẩu, khóa tạm khi nhập sai, phân tách nhiệm vụ và bật mã xác thực hai lớp.", "security", new[]
            {
                "Quản trị mở Hệ thống → Chính sách bảo mật: đặt số ký tự tối thiểu, yêu cầu chữ hoa/thường/số, số lần nhập sai được phép và thời gian khóa tạm.",
                "Bật “Phân tách nhiệm vụ” để người lập chứng từ không tự duyệt chứng từ của mình; xem danh sách tài khoản đang bị khóa và bấm Mở khóa khi cần.",
                "Mỗi người dùng tự bật xác thực hai lớp ở menu tài khoản → Xác thực hai lớp: thêm khóa vào ứng dụng xác thực (Google/Microsoft Authenticator), nhập mã 6 số để xác nhận; từ lần sau đăng nhập cần thêm mã.",
                "Mất điện thoại: quản trị bấm Đặt lại 2FA cho tài khoản đó. Màn hình lương, hồ sơ nhân sự và giá thành được ghi nhật ký truy cập, xem ở cuối trang Chính sách bảo mật."
            }, "Nên bật 2FA cho Admin, Giám đốc và Kế toán trưởng trước tiên."),
            T("approval-delegation", "Ủy quyền duyệt và hạn xử lý", C, "Người vắng mặt ủy quyền cho người khác duyệt thay; yêu cầu để quá lâu được nhắc và leo thang.", "approval-extras", new[]
            {
                "Hệ thống → Ủy quyền & hạn duyệt → Thêm ủy quyền: chọn người nhận, khoảng ngày và lý do. Trong thời gian đó người nhận thấy và duyệt được các yêu cầu của người ủy quyền.",
                "Quản trị đặt “Nhắc sau (giờ)” và vai trò leo thang: yêu cầu chờ quá số giờ này được nhắc người duyệt, rồi báo vai trò leo thang và cho vai trò đó duyệt thay.",
                "Có thể bấm “Chạy nhắc / leo thang ngay”; hệ thống cũng tự kiểm tra mỗi giờ. Hủy ủy quyền khi đã quay lại làm việc."
            }),
            T("audit", "Nhật ký thao tác", A, "Tra ai làm gì, lúc nào.", "audit", new[]
            {
                "Lọc theo thời gian, người dùng, loại thao tác.",
                "Mở chứng từ liên quan từ dòng nhật ký.",
                "Dùng khi kiểm tra sai sót hoặc kiểm toán nội bộ."
            }),
            T("channels", "Kênh thông báo (Teams, Zalo)", A, "Gửi thông báo ra các kênh làm việc.", "channels", new[]
            {
                "Khai báo kênh nhận (webhook).",
                "Chọn loại thông báo gửi qua kênh.",
                "Kiểm tra bằng thông báo thử."
            }),
            T("api", "Kết nối API và thiết bị", A, "Khóa truy cập cho hệ thống bên ngoài.", "api", new[]
            {
                "Tạo khóa API với phạm vi quyền cần thiết (ví dụ mes.write cho thiết bị xưởng).",
                "Gửi khóa cho hệ thống bên ngoài qua kênh an toàn.",
                "Thu hồi khóa khi không còn dùng."
            }),
            T("ui", "Cấu hình giao diện", A, "Ngôn ngữ, màu, vị trí menu, font.", "ui", new[]
            {
                "Chọn ngôn ngữ Tiếng Việt / English ở thanh trên.",
                "Chọn màu chủ đạo, vị trí menu và font ở Cấu hình giao diện.",
                "Cấu hình lưu riêng cho từng người dùng."
            }),
            T("troubleshoot", "Xử lý lỗi thường gặp", C, "Không đăng nhập được, không thấy menu, kỳ đã khóa, không đủ tồn…", null, new[]
            {
                "Không đăng nhập được: kiểm tra tên tài khoản, mật khẩu, Caps Lock; nhờ quản trị viên kiểm tra tài khoản có hoạt động không.",
                "Không thấy menu hoặc bị từ chối: gửi tên chức năng và tài khoản cho quản trị viên kiểm tra ma trận phân quyền và chi nhánh đang chọn.",
                "Kỳ đã khóa: không đổi ngày tùy tiện; hỏi kế toán/quản lý để mở kỳ hoặc điều chỉnh đúng cách.",
                "Không đủ tồn / vượt số nhận: đối chiếu thẻ kho và đơn nguồn, kiểm tra đơn vị, lô và phiếu chưa ghi sổ.",
                "Bấm lưu nhưng không rõ kết quả: tìm lại chứng từ theo mã/trạng thái trước khi bấm lần nữa để tránh trùng."
            })
        })
    };

    /// <summary>Các kịch bản nghiệp vụ từng bước (trang /Scenarios); Key trùng id “flow-{Key}” trên trang đó.</summary>
    public static readonly GuideScenarioRef[] Scenarios =
    {
        new("purchase", "Mua hàng → nhập kho → hóa đơn → thanh toán", "bi-cart-plus"),
        new("sales", "Bán hàng → giao hàng → hóa đơn → thu tiền", "bi-bag-check"),
        new("production", "Định mức → lệnh sản xuất → giá thành", "bi-gear-wide-connected"),
        new("quality", "Kiểm tra chất lượng → NCR → xử lý hàng lỗi", "bi-patch-check"),
        new("inventory", "Quản lý kho → kiểm kê → giá vốn", "bi-box-seam"),
        new("assets", "Tài sản cố định → khấu hao → thanh lý", "bi-building"),
        new("accounting", "Kế toán tổng hợp → báo cáo → khóa sổ", "bi-journal-bookmark"),
        new("cash", "Dòng tiền và công nợ", "bi-wallet2"),
        new("customize", "Cá nhân hóa giao diện", "bi-palette"),
        new("crm", "CRM: khách hàng tiềm năng → cơ hội → báo giá", "bi-funnel"),
        new("hr-payroll", "Nhân sự → chấm công → tính lương", "bi-people"),
        new("mes", "MES: điều độ → giao việc → ghi nhận sản xuất", "bi-cpu"),
        new("maintenance", "Bảo trì thiết bị", "bi-tools"),
        new("tax", "Hóa đơn điện tử → đối chiếu → kê khai thuế", "bi-receipt-cutoff"),
        new("reports", "Báo cáo quản trị và lịch gửi", "bi-bar-chart-line"),
        new("talent", "Tuyển dụng → hội nhập → đào tạo và đánh giá", "bi-person-workspace"),
        new("admin", "Khởi tạo và quản trị hệ thống", "bi-shield-check"),
        new("services", "Dịch vụ & dự án → chấm giờ → hóa đơn → lãi lỗ", "bi-briefcase"),
        new("logistics", "Logistics: đơn vận chuyển → giao hàng → kho 3PL → hóa đơn", "bi-truck"),
        new("construction", "Xây dựng: BoQ → nghiệm thu → hóa đơn → thầu phụ → lãi lỗ", "bi-bricks"),
        new("distribution", "Phân phối: tuyến → viếng thăm → đặt đơn tại điểm bán → độ phủ", "bi-signpost-split"),
        new("food", "Thực phẩm & đồ uống: bảo quản lạnh → hiệu suất → thu hồi theo lô", "bi-egg-fried"),
        new("retail", "Bán lẻ: mở ca → bán tại quầy → kết ca → hóa đơn tổng hợp", "bi-shop"),
        new("packaging", "Bao bì & carton: báo giá theo quy cách → mẫu → khuôn bế → trượt giá giấy", "bi-box-seam")
    };

    public static string LevelLabel(GuideLevel l) => l switch { GuideLevel.Critical => "Quan trọng", GuideLevel.Common => "Thường dùng", _ => "Nâng cao / tùy chọn" };
    public static string LevelShort(GuideLevel l) => l switch { GuideLevel.Critical => "quan trọng", GuideLevel.Common => "thường dùng", _ => "nâng cao" };
}
