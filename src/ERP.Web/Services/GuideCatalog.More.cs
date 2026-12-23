namespace ERP.Web.Services;

/// <summary>Chủ đề bổ sung để mọi mục menu đều có hướng dẫn. Một chủ đề có thể phủ nhiều mục menu liên quan (tham số Also).</summary>
public static partial class GuideCatalog
{
    private static GuideTopic M(string id, string title, GuideLevel level, string summary, string menuKey, string[]? also, string[] steps, string? tip = null) =>
        new(id, title, level, summary, menuKey, steps, tip, null, also);

    private static Dictionary<string, GuideTopic[]>? _more;

    private static Dictionary<string, GuideTopic[]> More() => _more ??= new()
    {
        // ============================================================ TỔNG QUAN
        ["tong-quan"] = new[]
        {
            M("excel", "Xuất và nhập danh sách bằng Excel", C, "Lấy dữ liệu đang xem ra Excel, hoặc nạp hàng loạt danh mục từ file mẫu.", "home", null, new[]
            {
                "Xuất: trên thanh công cụ của mọi bảng danh sách bấm “Xuất Excel”. File chứa đúng các cột đang hiện (theo thứ tự đang xếp) và các dòng đang hiện sau khi lọc.",
                "Trang có phân trang chỉ xuất trang đang xem: nới bộ lọc hoặc dùng báo cáo có nút Excel riêng khi cần toàn bộ.",
                "Nhập: mở màn Nhập Excel (nút “Nhập Excel” ở các danh sách khách hàng, nhà cung cấp, hàng hóa, nhân viên, chấm công, định mức, bảng giá mua / bán, tài sản, kho, vị trí, pallet, hợp đồng, thiết bị PCCC, giấy phép).",
                "Tải file mẫu của đúng loại danh sách, giữ nguyên dòng tiêu đề cột, điền dữ liệu từ dòng ngay dưới.",
                "Tải file lên, xem trước: dòng lỗi được chỉ rõ và phải sửa hết mới ghi được; dòng trùng dữ liệu chỉ Kế toán, Ban Giám đốc hoặc Quản trị được xác nhận nhập.",
                "Bấm xác nhận để ghi; kết quả báo số dòng thêm mới và cập nhật, đồng thời lưu vào nhật ký hệ thống.",
            }, "Với file CSV, ghi số không có dấu phân cách hàng nghìn (14800 thay vì 14.800)."),
            M("bao-cao-dong", "Báo cáo động và báo cáo chuẩn", A, "Tự dựng báo cáo từ nguồn dữ liệu có sẵn, và các sổ / báo cáo theo mẫu.", "report-dynamic", new[] { "report-gj", "report-cf" }, new[]
            {
                "Mở Báo cáo động, chạy một mẫu có sẵn hoặc tạo mới: chọn nguồn dữ liệu, trường, điều kiện lọc, nhóm và tổng.",
                "Lưu báo cáo để chạy lại; xuất Excel / CSV từ kết quả.",
                "Sổ nhật ký chung: chọn khoảng ngày, có hoặc không gồm bút toán kết chuyển, rồi xem, in hoặc xuất Excel.",
                "Lưu chuyển tiền tệ: chọn kỳ, bảng hiện chỉ tiêu theo tài khoản đối ứng của các giao dịch tiền.",
            }),
        },

        // ============================================================ KẾ TOÁN
        ["ke-toan"] = new[]
        {
            M("fx-reval", "Đánh giá lại ngoại tệ cuối kỳ", C, "Quy đổi số dư ngoại tệ theo tỷ giá cuối kỳ và ghi chênh lệch.", "fx-reval", null, new[]
            {
                "Kiểm tra tỷ giá ngày cuối kỳ đã có ở danh mục tiền tệ và tỷ giá.",
                "Chọn ngày đánh giá, bấm “Xem khoản mục cần đánh giá” để thấy số dư ngoại tệ, giá trị sổ, tỷ giá và chênh lệch.",
                "Bấm “Xem trước bút toán”, đối chiếu số lãi / lỗ tỷ giá.",
                "Bấm “Ghi sổ đánh giá lại”. Lịch sử các lần đánh giá nằm ngay bên dưới.",
            }),
            M("so-sach", "Nhật ký chung, số dư và cân đối số phát sinh", C, "Ba sổ / báo cáo kiểm tra số liệu trước khi lập báo cáo tài chính.", "trial-balance", new[] { "gl-journal", "account-balances" }, new[]
            {
                "Cân đối số phát sinh: chọn từ ngày – đến ngày, kiểm tra tổng Nợ bằng tổng Có ở cả số dư đầu kỳ, phát sinh và cuối kỳ.",
                "Báo cáo số dư tài khoản: chọn ngày, cấp tài khoản, đầu số; bật “Chi tiết theo đối tượng” để xem công nợ từng khách / nhà cung cấp.",
                "Sổ nhật ký chung: xem toàn bộ bút toán trong kỳ theo ngày ghi sổ.",
                "Các báo cáo đều xem, in và xuất Excel.",
            }),
            M("tach-doi-ung", "Tách đối ứng bút toán", A, "Ghép mỗi dòng Nợ với dòng Có để lập sổ chi tiết theo tài khoản đối ứng.", "counter-split", null, new[]
            {
                "Lọc theo khoảng ngày, trạng thái hoặc số chứng từ.",
                "Bấm tách cho các bút toán chưa tách; hệ thống ghép theo số tiền giảm dần để tổng đối ứng mỗi dòng đúng bằng số tiền của dòng.",
                "Dùng “Tách lại tất cả” khi muốn dựng lại toàn bộ.",
            }),
            M("phan-bo", "Phân bổ trả trước và doanh thu chưa thực hiện", C, "Theo dõi số đã phân bổ và còn lại của chi phí trả trước, doanh thu nhận trước.", "deferrals", null, new[]
            {
                "Khai báo khoản phân bổ ở Bút toán định kỳ & phân bổ (hoặc Công cụ dụng cụ).",
                "Chạy phân bổ đúng kỳ trước khi khóa sổ.",
                "Mở báo cáo phân bổ, chọn khoảng ngày để đối chiếu số dư đầu kỳ, tăng, đã phân bổ và cuối kỳ của từng tài khoản.",
            }),
            M("hop-nhat", "Hợp nhất và báo cáo theo chuẩn mực khác", A, "Báo cáo hợp nhất công ty con và chuyển đổi sang hệ thống tài khoản khác.", "consolidation", new[] { "standards" }, new[]
            {
                "Khai báo công ty con và tỷ lệ sở hữu ở Công ty & chi nhánh.",
                "Mở Hợp nhất báo cáo, chọn kỳ, bấm “Hợp nhất”; xem lợi thế thương mại và lợi ích cổ đông không kiểm soát, xuất Excel.",
                "Báo cáo theo chuẩn mực khác: chọn chuẩn mực và kỳ, ánh xạ tài khoản gốc sang tài khoản / mã khoản mục đích rồi lưu.",
                "Tài khoản chưa ánh xạ được liệt kê để bổ sung; kiểm tra cân đối theo hệ thống tài khoản gốc.",
            }),
            M("hoa-don-cau-hinh", "Cấu hình hóa đơn điện tử và ký hiệu hóa đơn", C, "Kết nối nhà cung cấp hóa đơn điện tử và khai báo dải số phát hành.", "inv-series", new[] { "inv-cfg-out", "inv-cfg-in" }, new[]
            {
                "Mở Cấu hình tích hợp nhà cung cấp (đầu ra / đầu vào), nhập thông tin kết nối rồi lưu.",
                "Khai báo ký hiệu, mẫu số, từ số – đến số, ngày hiệu lực và đánh dấu ký hiệu mặc định.",
                "Hóa đơn bán mới dùng ký hiệu mặc định và được cấp số trong dải; hết dải thì hệ thống chặn phát hành.",
                "Theo dõi cột “Đã dùng / Còn lại” để đăng ký dải mới kịp thời.",
            }),
            M("hoa-don-nhap-xuat", "Hóa đơn nhập khẩu, xuất khẩu và lịch sử nhập hóa đơn", A, "Theo dõi hóa đơn ngoại thương và các lần nạp hóa đơn từ file / cổng.", "inv-history", new[] { "inv-import", "inv-export" }, new[]
            {
                "Hóa đơn nhập khẩu / xuất khẩu: lọc theo ngày, trạng thái, còn nợ; bấm “+” để lập hóa đơn mới.",
                "Nhập hóa đơn hàng loạt bằng file hoặc lấy từ cổng tích hợp.",
                "Mở Lịch sử nhập hóa đơn để xem mỗi lần nạp: nguồn, tổng dòng, mới, cập nhật, bỏ qua; xem chi tiết hoặc xóa lần nhập sai.",
            }),
            M("to-khai-gtgt", "Lập tờ khai thuế GTGT", C, "Tính chỉ tiêu tờ khai từ hóa đơn, điều chỉnh, hạch toán khấu trừ và xuất XML.", "vat-return", null, new[]
            {
                "Đối chiếu hóa đơn với cổng thuế trước khi lập tờ khai.",
                "Chọn kỳ, bấm “Lập tờ khai”; kiểm tra các chỉ tiêu và nhập điều chỉnh tăng / giảm [37], [38] nếu có.",
                "Chọn hạch toán khấu trừ thuế đầu vào, bấm “Tính lại” rồi “Lưu tờ khai”.",
                "Bấm “Xuất XML” để nộp.",
            }),
        },

        // ============================================================ CÔNG NỢ, TIỀN, TÀI SẢN
        ["tai-chinh"] = new[]
        {
            M("ar-giao-dich", "Giao dịch phải thu, tăng giảm công nợ và khách trả trước", C, "Các nghiệp vụ làm thay đổi công nợ khách hàng ngoài hóa đơn bán thông thường.", "ar-transactions", new[] { "ar-adjust", "ar-advances", "ar-customers" }, new[]
            {
                "Quản lý giao dịch phải thu: lọc theo khách, loại giao dịch, ngày để thấy mọi phát sinh tăng và giảm.",
                "Tăng / giảm công nợ không qua hóa đơn: chọn “+ Tăng công nợ” hoặc “+ Giảm công nợ”, nhập tài khoản đối ứng và lý do.",
                "Khách trả trước: ghi nhận tiền nhận trước (số dư Có TK 131); khi có hóa đơn, bấm “Cấn trừ” để đối trừ.",
                "Danh sách khách hàng: tra cứu hạn mức, số ngày nợ và mở sổ công nợ từng khách.",
            }, "Hủy chứng từ điều chỉnh bằng nút Hủy để hệ thống đảo bút toán, không sửa tay."),
            M("ar-bao-cao", "Báo cáo công nợ phải thu", C, "Tổng hợp, sổ chi tiết, theo tài khoản, theo tuổi nợ và bảng kê hóa đơn bán ra.", "ar-summary", new[] { "ar-ledger", "ar-byaccount", "ar-aging", "ar-salesinv" }, new[]
            {
                "Tổng hợp công nợ: chọn kỳ, xem dư đầu, phát sinh Nợ / Có và dư cuối từng khách.",
                "Sổ chi tiết: chọn khách và kỳ để đối chiếu từng chứng từ.",
                "Theo tài khoản: xem công nợ nhóm theo tài khoản kế toán.",
                "Theo tuổi nợ: chọn ngày, xem chưa đến hạn, 1–30, 31–60, 61–90 và trên 90 ngày theo từng hóa đơn.",
                "Bảng kê hóa đơn bán ra: dùng đối chiếu với bảng kê thuế GTGT; mọi báo cáo xem, in, xuất Excel được.",
            }),
            M("ap-lich", "Lịch thanh toán nhà cung cấp", C, "Xếp lịch trả tiền theo tuần dựa trên hạn hóa đơn và dự kiến thu.", "ap-schedule", null, new[]
            {
                "Chọn số tuần cần xem; bảng hiện phải trả đến hạn, dự kiến thu và số dư dự kiến cuối mỗi tuần.",
                "Ghi ngày dự kiến trả cho từng hóa đơn rồi bấm “Lưu ngày dự kiến trả”; báo cáo dự báo dòng tiền dùng ngày này.",
                "Đối tác vừa mua vừa bán: dùng Bù trừ công nợ trước khi chi tiền.",
            }),
            M("tscd-nghiep-vu", "Khấu hao, điều chuyển, kiểm kê và phân quyền tài sản", C, "Công việc định kỳ của kế toán tài sản.", "fa-depreciation", new[] { "fa-count", "asset-transfer", "fa-transactions", "fa-permissions" }, new[]
            {
                "Khấu hao hàng tháng: chọn tháng / năm, xem bảng tính dự kiến rồi bấm “Trích khấu hao”; chỉ hủy được kỳ gần nhất.",
                "Điều chuyển: chọn tài sản, ngày, bộ phận / chi nhánh nhận rồi bấm “Điều chuyển”; lịch sử được giữ lại.",
                "Kiểm kê: “Lập biên bản từ sổ tài sản” (toàn công ty hoặc một bộ phận), ghi kết quả từng tài sản rồi hoàn tất.",
                "Danh sách giao dịch tài sản: tra mọi ghi tăng, khấu hao, điều chuyển, thanh lý.",
                "Phân quyền chức năng: quản trị cấp mức quyền theo nhóm chức năng cho từng người.",
            }, "Tài sản đưa vào bằng Nhập Excel không tạo bút toán: nguyên giá và hao mòn phải có trong số dư đầu kỳ kế toán."),
            M("tscd-bao-cao", "Sổ, thẻ và báo cáo tài sản, công cụ dụng cụ", C, "Bộ báo cáo tài sản cố định và phân bổ CCDC.", "fa-card", new[] { "fa-ledger", "fa-info", "fa-depcalc", "fa-depgroup", "fa-toolcalc", "fa-tooldetail", "fa-movement", "fa-disposal", "fa-overview" }, new[]
            {
                "Thẻ tài sản: chọn một tài sản, xem thông tin và lịch sử, bấm “In thẻ”.",
                "Sổ tài sản và bảng tổng hợp thông tin: danh mục đầy đủ để đối chiếu với TK 211, 214.",
                "Bảng tính khấu hao (chi tiết hoặc theo bộ phận / nhóm) và bảng tính, bảng chi tiết phân bổ CCDC: kiểm tra số trước khi hạch toán.",
                "Báo cáo tăng giảm, tổng hợp và bảng kê đề nghị thanh lý: dùng cho báo cáo định kỳ.",
            }),
            M("thu-chi-phieu", "Phiếu thu, phiếu chi, giấy báo và sổ quỹ", Q, "Ghi mọi dòng tiền vào ra và đối chiếu số dư quỹ, ngân hàng.", "cash-receipt", new[] { "cash-payment", "bank-credit", "bank-debit", "cash-book", "deposits" }, new[]
            {
                "Chọn đúng loại: phiếu thu / chi cho tiền mặt, giấy báo có / báo nợ cho ngân hàng, chuyển tiền nội bộ giữa các quỹ.",
                "Chọn quỹ / tài khoản, mục đích (thu khách hàng, trả nhà cung cấp, khác), đối tượng, số tiền và diễn giải.",
                "Lọc danh sách theo ngày, loại, quỹ để rà soát.",
                "Sổ quỹ tiền mặt: chọn quỹ để in sổ. Sổ tiền gửi không kỳ hạn: chọn kỳ, đối chiếu số dư đầu, gửi vào, rút ra, cuối kỳ với sao kê.",
            }, "Chứng từ thuộc tháng đã khóa sổ không ghi được."),
            M("vay-gui", "Hợp đồng tín dụng, hồ sơ vay và tiền gửi", C, "Quản lý hạn mức, khế ước vay, sổ tiền gửi và các lần trả gốc / lãi.", "fin-files", new[] { "credit-contracts", "fin-tx", "fin-pay" }, new[]
            {
                "Khai báo hợp đồng tín dụng: ngân hàng, hạn mức, lãi suất, hạn, tài sản bảo đảm.",
                "Lập hồ sơ vay (khế ước) hoặc hồ sơ tiền gửi có kỳ hạn.",
                "Ghi giao dịch giải ngân, gửi tiền, tất toán; thanh toán ghi gốc và lãi, hệ thống tạo bút toán.",
                "Theo dõi dư nợ, còn được vay và ngày đáo hạn trên danh sách.",
            }),
            M("du-bao-dong-tien", "Dự báo và kiểm soát dòng tiền", C, "Ước tính tiền trong các kỳ tới và so kế hoạch với thực tế.", "forecast", new[] { "forecast-items", "cash-control" }, new[]
            {
                "Khai báo khoản thu / chi không có chứng từ (lương, thuế, thuê nhà, đầu tư), có thể lặp hàng tháng.",
                "Xem báo cáo dự báo: hệ thống tự lấy công nợ đến hạn, vay và tiền gửi đáo hạn, hồ sơ chưa giải ngân, cộng khoản đã khai báo.",
                "Báo cáo kiểm soát dòng tiền so kế hoạch với thực tế theo tháng để xử lý chênh lệch.",
            }),
            M("vay-gui-bao-cao", "Báo cáo vay và tiền gửi", A, "Tổng hợp hồ sơ, giao dịch và chi tiết thanh toán.", "fin-summary", new[] { "fin-txreport", "fin-paydetail" }, new[]
            {
                "Tổng hợp hồ sơ: dư nợ / số dư và lãi dự tính của từng hồ sơ.",
                "Báo cáo giao dịch: mọi giải ngân, gửi, trả, tất toán trong kỳ.",
                "Chi tiết thanh toán: gốc và lãi đã trả / nhận; lọc theo kỳ rồi xuất Excel.",
            }, "Lãi dự tính = dư nợ × lãi suất × số ngày kể từ lần trả lãi gần nhất ÷ 365 (lãi đơn)."),
        },

        // ============================================================ KHO
        ["kho"] = new[]
        {
            M("kho-yeu-cau-xuat", "Yêu cầu xuất, điều chuyển, kiểm kê và lấy hàng", C, "Bộ phận đề nghị, kho duyệt và thực hiện.", "wh-req-out", new[] { "wh-req-transfer", "wh-req-count", "wh-pick", "wh-issue-tx" }, new[]
            {
                "Lập yêu cầu xuất / điều chuyển / kiểm kê: kho, ngày cần, lý do và dòng hàng.",
                "Người có thẩm quyền duyệt; kho thực hiện thành phiếu tương ứng.",
                "Lấy hàng: soạn theo phiếu xuất, hệ thống gợi ý vị trí / lô theo FEFO hoặc FIFO.",
                "Tra cứu lại ở Giao dịch xuất kho (lọc theo ngày, loại, kho, trạng thái).",
            }),
            M("kho-truy-vet", "Serial, lịch sử vị trí và pallet", C, "Biết hàng đang ở đâu và đã đi đâu.", "stock-pallets", new[] { "wh-serials", "wh-binhistory" }, new[]
            {
                "Pallet: tạo pallet (hoặc Nhập Excel), đặt tại vị trí, xếp hàng vào pallet, chuyển vị trí, đóng pallet và in tem.",
                "Hàng theo serial: mỗi số serial là một lô số lượng 1; khai báo cách theo dõi ở danh mục hàng hóa.",
                "Lịch sử vị trí: ghi nhận từ chuyển vị trí, công việc cất hàng và phiếu kho có chỉ định vị trí.",
            }),
            M("kho-bao-cao-ton", "Báo cáo nhập xuất tồn", C, "Các góc nhìn tồn kho theo kho, khu vực, tháng và mặt hàng.", "rpt-matrix", new[] { "rpt-total", "rpt-monthly", "rpt-area", "rpt-value", "rpt-card", "rpt-history" }, new[]
            {
                "Tổng hợp xuất nhập tồn / theo tổng kho: số đầu kỳ, nhập, xuất, cuối kỳ.",
                "Theo tháng và theo khu vực kho: so sánh biến động giữa các tháng, khu vực.",
                "Giá trị tồn kho theo kho chi tiết: đối chiếu với tài khoản 15x.",
                "Thẻ kho / sổ chi tiết nhiều vật tư và lịch sử giao dịch: truy từng phiếu của mặt hàng.",
                "Chọn kỳ và kho, xem rồi xuất Excel hoặc in.",
            }),
            M("kho-bao-cao-phieu", "Bảng kê phiếu, hàng chậm luân chuyển và bàn giao ca", C, "Rà soát phiếu, hàng ứ đọng và giao nhận giữa các ca.", "rpt-handover", new[] { "rpt-receipts", "rpt-issues", "rpt-slow" }, new[]
            {
                "Bảng kê phiếu nhập / xuất: liệt kê phiếu trong kỳ để đối chiếu với chứng từ giấy.",
                "Hàng chậm luân chuyển: danh sách ít hoặc không xuất, dùng để lên phương án xử lý.",
                "Bàn giao ca: chọn kho, ca, người nhận, ghi nội dung, có thể kèm tồn kho tại thời điểm bàn giao rồi “Lập biên bản”; người nhận xác nhận.",
            }),
            M("kho-dat-hang", "Tồn kho an toàn và điểm đặt hàng", C, "Tính mức đặt hàng từ nhu cầu thực tế và thời gian giao.", "stock-reorder", null, new[]
            {
                "Bấm “Tính”: nhu cầu và độ lệch lấy từ phiếu xuất đã ghi sổ, thời gian giao lấy trung bình từ đơn mua đến nhập kho.",
                "Bật “Chỉ hàng cần đặt” để xem mặt hàng dưới điểm đặt.",
                "Ghi điểm đặt hàng / mức tối đa vào hàng hóa nếu đồng ý với số tính.",
                "Lập đề nghị mua hàng cho các dòng đã chọn.",
            }),
            M("kho-gia-tb", "Chạy giá trung bình tháng", A, "Tính giá bình quân gia quyền tháng và so với giá xuất đã ghi.", "wh-avgjob", null, new[]
            {
                "Chốt đủ phiếu nhập xuất của tháng trước khi chạy.",
                "Chọn tháng / năm và chạy; giá tính theo mặt hàng trên toàn công ty, không tính chuyển kho.",
                "Xem chênh lệch giữa giá bình quân tháng và giá đã xuất, xử lý trước khi khóa sổ.",
            }),
        },

        // ============================================================ MUA HÀNG
        ["mua-hang"] = new[]
        {
            M("mua-cau-hinh", "Cấu hình nhập kho tự động và kiểm soát chênh lệch giá", A, "Thiết lập cách hệ thống xử lý đơn mua được duyệt và đơn giá vượt dung sai.", "pur-cfg-gr", new[] { "pur-cfg-variance" }, new[]
            {
                "Nhập kho tự động: bật để phiếu nhập được ghi sổ khi đơn mua được duyệt; có thể tự lập thêm hóa đơn mua nháp.",
                "Chênh lệch giá: đặt cách xử lý khi đơn giá PO vượt giá dự kiến trên đề nghị mua và khi vượt bảng giá mua.",
                "Nhập dung sai phần trăm rồi lưu; lỗi hiện ra lúc gửi duyệt đơn mua.",
            }, "Chỉ bật nhập kho tự động khi kho thực nhận đủ đúng số đặt, nếu không tồn kho sẽ sai."),
            M("mua-bao-cao", "Bộ báo cáo mua hàng", C, "Theo dõi từ đề nghị mua đến công nợ phải trả.", "pur-rpt-journal", new[] { "pur-rpt-pr", "pur-rpt-receipts", "pur-rpt-ledger", "pur-rpt-byitem", "pur-rpt-stats", "pur-rpt-payable" }, new[]
            {
                "Yêu cầu mua hàng: tình trạng xử lý từng đề nghị.",
                "Nhật ký mua hàng và sổ chi tiết mua hàng: chứng từ phát sinh theo ngày / theo mặt hàng.",
                "Nhập hàng về kho: số đã nhận so với đơn đặt.",
                "Theo mặt hàng và nhà cung cấp, thống kê giao dịch: phân tích chi tiêu.",
                "Chi tiết phải trả mua hàng: đối chiếu công nợ với nhà cung cấp; chọn kỳ, xem và xuất Excel.",
            }),
            M("mua-gia", "Lịch sử giá và chênh lệch giá PR/PO", C, "Kiểm soát đơn giá mua theo thời gian.", "pur-pricehist", new[] { "pur-rpt-variance", "pur-invoices" }, new[]
            {
                "Lịch sử giá: chọn mặt hàng để xem giá từng lần mua, theo nhà cung cấp.",
                "Chênh lệch giá PR/PO: liệt kê dòng đơn mua cao hơn giá dự kiến trên đề nghị.",
                "Hóa đơn mua hàng: lọc hóa đơn còn nợ để đối chiếu đơn giá và lên lịch trả.",
            }),
        },

        // ============================================================ BÁN HÀNG
        ["ban-hang"] = new[]
        {
            M("ban-to-chuc", "Cơ cấu và nhóm bán hàng, danh mục khách", A, "Tổ chức đội bán hàng để lọc và tính doanh số.", "sales-org", new[] { "sales-groups", "sales-customers" }, new[]
            {
                "Khai báo cây đơn vị bán hàng: công ty → khu vực → chi nhánh / kênh → phòng.",
                "Tạo nhóm bán hàng, gắn vào đơn vị và thêm thành viên; đơn bán tự lấy nhóm theo nhân viên kinh doanh.",
                "Danh mục khách hàng: hạn mức công nợ, số ngày nợ; thêm hàng loạt bằng Nhập Excel.",
            }),
            M("ban-gia", "Giá bán chuẩn, chiết khấu và công thức giá", C, "Thiết lập giá mặc định và các chương trình giảm giá.", "price-standard", new[] { "price-discounts", "price-conditions", "price-sources", "price-formulas" }, new[]
            {
                "Bảng giá chuẩn: sửa giá bán chuẩn, so với giá vốn bình quân và lãi gộp %, bấm “Lưu thay đổi giá”; mọi thay đổi có lịch sử.",
                "Chiết khấu: tạo chương trình theo mặt hàng, nhóm khách, số lượng tối thiểu và hiệu lực; được cộng khi bấm “Áp dụng bảng giá” trên đơn nháp.",
                "Chính sách giá nâng cao: khai báo loại điều kiện giá, nguồn dữ liệu (giá chuẩn, giá vốn, giá mua gần nhất, số cố định) và công thức.",
                "Công thức dùng biến BASE, COST, QTY, DISC, MARKUP; hệ thống kiểm tra cú pháp khi lưu.",
            }),
            M("ban-bao-cao", "Báo cáo công nợ theo mặt hàng, doanh số và thực hiện đơn", C, "Đánh giá bán hàng theo khách, mặt hàng và tiến độ đơn.", "sales-rpt-customer", new[] { "sales-rpt-ar-item", "sales-rpt-exec" }, new[]
            {
                "Doanh số theo khách hàng: chọn kỳ để xếp hạng khách.",
                "Công nợ phải thu theo mặt hàng: biết mặt hàng nào còn treo nợ.",
                "Thực hiện đơn bán: so số đặt, đã giao, đã xuất hóa đơn để đôn đốc đơn trễ.",
            }),
        },

        // ============================================================ SẢN XUẤT
        ["san-xuat"] = new[]
        {
            M("sx-danh-muc", "Danh mục sản xuất: loại lệnh, trạm, quy trình, quy cách", C, "Dữ liệu nền để lập lệnh và lập lịch.", "mfg-stations", new[] { "mfg-ordertypes", "mfg-stationtypes", "mfg-specs", "mfg-routings", "mfg-calendar" }, new[]
            {
                "Khai báo loại trạm rồi tới trạm / chuyền / máy: giờ mỗi ngày, hiệu suất, số công nhân.",
                "Loại lệnh gắn sẵn hình thức (theo kho / theo đơn), mức ưu tiên và tự trừ NVL.",
                "Quy trình sản xuất: chuỗi công đoạn chuẩn, ghi đè trạm / thời gian từng dòng rồi “Áp vào BOM”.",
                "Sản phẩm & quy cách: thông số kỹ thuật và dung sai, mỗi sản phẩm một quy cách đang áp dụng.",
                "Lịch làm việc: lịch tuần và ngày ngoại lệ (làm thêm, nghỉ lễ, bảo trì).",
            }),
            M("sx-nang-luc", "Tổ nhân công, tổ hợp sản xuất và tham số hoạch định", A, "Thông tin dùng cho điều độ và tính nhu cầu vật tư.", "mfg-planparams", new[] { "mfg-crews", "mfg-combos", "mfg-capcal", "mfg-config" }, new[]
            {
                "Tổ nhân công: tổ trưởng, thành viên, trạm phụ trách.",
                "Tổ hợp sản xuất: máy – khuôn – tổ hợp lệ cho sản phẩm kèm năng suất.",
                "Tham số hoạch định từng mặt hàng: thời gian chờ, tồn an toàn, cỡ lô, hao hụt.",
                "Lịch năng lực: xem tải và năng lực theo ngày.",
                "Cấu hình sản xuất: kho mặc định và có bắt buộc xác nhận sản lượng hay không.",
            }),
            M("sx-thuc-hien", "Yêu cầu vật tư, xác nhận sản lượng và kiểm tra đơn", Q, "Cấp vật tư, xác nhận số làm được trước khi hoàn thành lệnh.", "mfg-confirm", new[] { "mfg-matreq", "mfg-ordercheck", "mfg-interplant" }, new[]
            {
                "Cổng kiểm tra đơn hàng: soát đơn bán trước khi đưa vào sản xuất.",
                "Phiếu yêu cầu vật tư: xưởng lập, người khác duyệt, kho xuất (Nợ 154 / Có 152), xưởng xác nhận nhận; thừa thì trả bằng phiếu trả.",
                "Xác nhận sản xuất: giám sát chọn các dòng đạt / phế / thời gian rồi xác nhận.",
                "Liên nhà máy: chuyển lệnh sang chi nhánh khác khi chưa xuất vật tư và chưa ghi sản lượng.",
            }),
            M("sx-bao-cao", "Cảnh báo, kế hoạch so thực tế và chênh lệch định mức", C, "Phát hiện sớm lệnh trễ và chi phí vượt định mức.", "mfg-planvsactual", new[] { "mfg-alerts", "mfgvar", "mfg-os-recon", "pack-actual-cust" }, new[]
            {
                "Cảnh báo sản xuất: mở mỗi ngày để xử lý lệnh trễ, thiếu vật tư.",
                "So sánh kế hoạch – thực tế: số lượng và tiến độ từng lệnh.",
                "Định mức vs thực tế: chọn kỳ hoàn thành và ngưỡng %, dòng đỏ là vượt định mức.",
                "Hao hụt gia công ngoài: đối chiếu vật tư giao đối tác với thành phẩm nhận lại.",
                "Lãi lỗ bao bì theo khách: so giá thành thực tế với giá đã báo.",
            }),
            M("sx-phan-bo", "Phân bổ chi phí chung, WIP và định khoản sản xuất", A, "Công việc cuối tháng để tính giá thành.", "mfg-wip", new[] { "mfg-costobj", "mfg-coef", "mfg-posting" }, new[]
            {
                "Khai báo đối tượng nhận phân bổ và hệ số theo tháng / năm.",
                "Khi tính giá thành, chọn tiêu thức “Hệ số” để chia chi phí sản xuất chung.",
                "Chốt WIP cuối tháng và kết chuyển vào sổ cái.",
                "Định khoản GL dùng chung: đổi tài khoản cho từng dòng định khoản (có thể theo điều kiện), hoặc đưa về mặc định.",
            }),
        },

        // ============================================================ BAO BÌ
        ["bao-bi"] = new[]
        {
            M("sx-giay", "Giấy carton và biến động giá giấy", C, "Giữ báo giá bao bì đúng với giá giấy hiện tại.", "pack-pricewatch", new[] { "pack-papers" }, new[]
            {
                "Khai báo loại giấy, định lượng, đơn giá và kiểu sóng.",
                "Mở Biến động giá giấy, đặt ngưỡng lệch giá thành (%).",
                "Xem các báo giá chưa chuyển đơn bị lệch, bấm “Tính lại” cho báo giá cần cập nhật.",
            }),
        },

        // ============================================================ BẢO DƯỠNG
        ["bao-tri"] = new[]
        {
            M("bt-tong-quan", "Tổng quan và loại bảo dưỡng", C, "Nắm tình hình thiết bị và khai báo các hình thức bảo dưỡng.", "mt-dash", new[] { "mt-types" }, new[]
            {
                "Mở Tổng quan bảo dưỡng để xem phiếu đang mở, quá hạn và chỉ số thiết bị.",
                "Khai báo loại bảo dưỡng: mã, tên, hình thức (định kỳ, TPM, hiệu chuẩn…), chu kỳ mặc định.",
                "Loại đã khai báo được chọn khi lập kế hoạch và phiếu bảo dưỡng.",
            }),
        },

        // ============================================================ NHÂN SỰ
        ["nhan-su"] = new[]
        {
            M("hr-thue-bh", "BHXH, thuế TNCN và tạm ứng lương", C, "Báo cáo bắt buộc từ bảng lương đã hạch toán.", "hr-compliance", null, new[]
            {
                "Hạch toán bảng lương các tháng trong kỳ trước (báo cáo chỉ lấy bảng lương đã hạch toán).",
                "Chọn kỳ, xem thu nhập chịu thuế và thuế đã khấu trừ từng người.",
                "Xuất Excel hoặc XML để nộp; mọi người lao động được coi là cá nhân cư trú.",
            }),
        },

        // ============================================================ DANH MỤC
        ["danh-muc"] = new[]
        {
            M("dm-nho", "Nhóm hàng, nhà cung cấp, nhóm tài sản và phòng ban", C, "Danh mục nền dùng trong chứng từ và báo cáo.", "item-groups", new[] { "vendors", "asset-cats", "depts" }, new[]
            {
                "Nhóm hàng: tạo cây nhóm (có nhóm cha) để lọc và báo cáo.",
                "Nhà cung cấp: thêm tay hoặc Nhập Excel; hệ thống cảnh báo trùng mã số thuế, tên.",
                "Nhóm tài sản cố định: tài khoản nguyên giá, hao mòn, chi phí khấu hao và thời gian khấu hao mặc định.",
                "Phòng ban / bộ phận: mã, tên, thứ tự; ngừng dùng thay vì xóa khi đã có chứng từ.",
            }),
        },

        // ============================================================ HỆ THỐNG
        ["he-thong"] = new[]
        {
            M("ht-schema", "Phiên bản cơ sở dữ liệu", A, "Kiểm tra các bước nâng cấp dữ liệu sau khi cập nhật phần mềm.", "schema", null, new[]
            {
                "Sao lưu cơ sở dữ liệu trước khi nâng cấp.",
                "Mở trang, xem bước đã áp dụng và bước còn chờ; bấm “Áp dụng” cho bước chờ.",
                "Chỉ hoàn tác bước mới nhất, và chỉ khi đã có bản sao lưu.",
            }, "Bảng và cột mới được tạo tự động khi khởi động; chỉ mục, dữ liệu và ràng buộc đi qua các bước nâng cấp này."),
        },
    };
}
