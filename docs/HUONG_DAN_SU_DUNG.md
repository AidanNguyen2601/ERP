# Hướng dẫn sử dụng ERP Suite

> Tài liệu dành cho người dùng ứng dụng web ERP trong source này. Tên menu có thể thay đổi theo quyền tài khoản và cấu hình công ty. Hướng dẫn tập trung vào thao tác nghiệp vụ; người dùng chỉ nên ghi nhận nghiệp vụ đã được xác nhận theo quy trình nội bộ.

## 1. Đăng nhập và làm quen

1. Mở địa chỉ ERP do quản trị viên cung cấp. Môi trường Docker mặc định trong README dùng `http://localhost:8130`.
2. Đăng nhập bằng tên tài khoản và mật khẩu được cấp. Bấm **Ghi nhớ đăng nhập** chỉ trên thiết bị cá nhân đáng tin cậy.
3. Sau khi đăng nhập, dùng menu bên trái để vào phân hệ. Phân hệ được gom thành sáu khối: **Mua – bán – kho**, **Sản xuất & chất lượng**, **Theo ngành** (bao bì, logistics, phân phối, bán lẻ, xây dựng, thực phẩm, dịch vụ), **Tài chính – kế toán**, **Nhân sự & hành chính**, **Báo cáo & quản trị**; bấm tên khối để mở hoặc thu gọn. Trang chủ/dashboard có thể hiển thị số liệu và lối tắt tùy theo quyền. Đầu trang chủ có khối **Việc cần làm hôm nay** gom việc theo vai trò của bạn (chứng từ chờ duyệt, khách lỡ hẹn thanh toán, đơn đến hạn giao, đơn mua quá hạn, lệnh sản xuất trễ, lô sắp hết hạn, bản kê chi phí chờ duyệt, biên bản đối chiếu công nợ chưa phản hồi, việc an toàn PCCC, giấy phép sắp hết hạn, xe chưa đến cửa kho...), bấm để mở màn hình xử lý.
4. Mở chức năng **Đổi mật khẩu** trên giao diện để thay mật khẩu. Đăng xuất khi dùng xong.

Các trang yêu cầu đăng nhập. Nếu thiếu menu hoặc nhận thông báo không đủ quyền, liên hệ quản trị viên để kiểm tra vai trò; không dùng chung tài khoản của người khác.

## 2. Nguyên tắc thao tác

- Tìm và mở đúng chứng từ trước khi sửa; dùng bộ lọc ngày, trạng thái, mã hoặc đối tượng nếu có.
- Khi tạo chứng từ, điền thông tin chung, chọn đối tượng/kho/kỳ phù hợp, thêm các dòng hàng hoặc bút toán, rồi kiểm tra số lượng, đơn giá, thuế, tài khoản và tổng tiền.
- Lưu nháp để tiếp tục hoàn thiện. Chỉ **Gửi duyệt**, **Xác nhận**, **Ghi sổ**, **Phát hành** hoặc thao tác tương tự khi dữ liệu đã được kiểm tra và người dùng có thẩm quyền.
- Mã chứng từ thường do hệ thống cấp. Ghi lại mã để tra cứu, đối chiếu và trao đổi với đồng nghiệp.
- Chứng từ đã ghi sổ có thể bị giới hạn chỉnh sửa; dùng chức năng hủy/đảo hoặc chứng từ điều chỉnh theo quy trình và quyền được cấp. Không tạo chứng từ thứ hai để “sửa nhanh” khi chưa kiểm tra ảnh hưởng tồn kho/công nợ/kế toán.
- Lỗi nghiệp vụ thường hiện thành thông báo trên trang. Đọc nội dung, sửa dữ liệu hoặc nhờ người có quyền xử lý; không gửi lặp thao tác nếu chưa biết lần trước đã thành công chưa.

## 3. Các quy trình thường dùng

### Mua hàng và thanh toán nhà cung cấp

1. Trong **Mua hàng**, lập đề nghị mua hoặc đơn mua; chọn nhà cung cấp, mặt hàng, số lượng, giá, thuế, kho nhận và ngày dự kiến.
2. Gửi duyệt nếu hệ thống yêu cầu. Người có quyền duyệt xử lý tại **Duyệt chứng từ** hoặc trên đơn.
3. Khi hàng đến, thủ kho ghi nhận phiếu nhận/nhập theo số lượng thực nhận. Nếu giao nhiều đợt, ghi từng đợt theo chức năng đơn mua.
4. Kế toán đối chiếu đơn mua, phiếu nhận và hóa đơn tại **Đối chiếu 3 bên**/hóa đơn mua vào; chỉ ghi nhận phần khớp hoặc xử lý chênh lệch theo quy trình.
5. Lập phiếu chi hoặc giao dịch ngân hàng để thanh toán; kiểm tra nhà cung cấp, tài khoản tiền, số tiền và hóa đơn được cấn trừ.
6. Bổ sung hàng thương mại: **Tồn kho an toàn & đặt hàng** tính điểm đặt hàng; **Đề xuất đặt hàng** làm tròn số lượng theo MOQ và bội số khai ở danh mục hàng, gợi ý nhà cung cấp theo bảng giá mua, xếp hạng và thời gian giao, rồi lập đơn mua nháp theo từng nhà cung cấp.
7. Quản lý giá và báo cáo: lưu giá thỏa thuận tại **Bảng giá mua** (có **Lịch sử giá**); theo dõi **Nhập hàng về kho**; cấu hình quy trình, luồng nhập kho tự động và ngưỡng chênh lệch giá PR/PO ở nhóm **Cấu hình**; xem các **Báo cáo mua hàng** và xuất Excel.

### Bán hàng, giao hàng và thu tiền

1. Trong **Bán hàng**, tạo báo giá (nếu dùng) rồi lập đơn bán; chọn khách hàng, bảng giá/mặt hàng, số lượng, chiết khấu, thuế, kho và điều khoản thanh toán.
2. Xác nhận đơn (dòng bán dưới giá vốn bị cảnh báo hoặc chặn theo cài đặt Sales.MarginGuard) sau khi kiểm tra tồn khả dụng và hạn mức công nợ. Đơn vượt điều kiện có thể cần cấp quản lý duyệt.
3. Thủ kho/nhân viên giao nhận lập giao hàng, xác nhận số lượng thực xuất và kho. Việc xuất có thể làm thay đổi tồn và giá vốn.
4. Kế toán lập hóa đơn bán ra từ đơn/giao hàng khi đủ căn cứ, rà soát thông tin khách hàng, mã số thuế, thuế suất và ngày hóa đơn.
5. Hàng giao qua đơn vị vận chuyển có thu hộ (COD): ghi tiền COD và phí trên vận đơn, đối soát theo bảng kê ở **Đối soát thu hộ (COD)**; phần thiếu được theo dõi để đòi lại. Khi nhận tiền, lập phiếu thu hoặc ghi nhận giao dịch ngân hàng, chọn khách hàng và phân bổ/cấn trừ đúng hóa đơn.
6. Gom vận đơn lên xe ở **Chuyến giao hàng**: hệ thống gợi ý theo tuyến và tải trọng (khối lượng một đơn vị khai ở danh mục hàng hóa, xe khai ở Xe giao hàng), lập chuyến để có cước dự kiến, xuất phát, hoàn thành kèm cước nhà vận chuyển tính (chia vào từng vận đơn theo khối lượng) và xem **Đối chiếu cước** theo xe, nhà vận chuyển.
7. Hàng của mình gửi bán ở khách hoặc đại lý quản lý ở **Hàng ký gửi**: gửi hàng và nhận lại là phiếu chuyển kho sang kho ký gửi riêng của khách (chưa ghi doanh thu), khách báo bán thì lập đơn bán và hóa đơn nháp xuất từ kho đó; bảng tồn tại khách cảnh báo hàng nằm lâu không bán.
8. Thu nợ khách quá hạn ở **Thu nợ & hẹn thanh toán**: danh sách khách theo thứ tự ưu tiên, ghi lần liên hệ, hẹn ngày và số tiền, gửi email nhắc nợ. Hẹn tự chuyển Đúng hẹn khi có phiếu thu đủ tiền, Lỡ hẹn khi quá ngày hẹn; xem tỷ lệ giữ hẹn theo người phụ trách ở **Thống kê giữ hẹn**. Số ngày giữa hai lần liên hệ và ngày châm chước chỉnh ở Cài đặt (Collect.ContactEveryDays, Collect.GraceDays).
9. Chiết khấu doanh số cuối kỳ cho khách và đại lý ở **Chiết khấu doanh số cuối kỳ**: khai chương trình theo bậc doanh số quý hoặc năm, hệ thống tính chiết khấu trên doanh số thuần chưa thuế, trích trước (Nợ 521 / Có 3388) rồi khi chi trả đảo khoản trích trước và lập hóa đơn điều chỉnh giảm trừ vào công nợ khách.
10. Cuối kỳ lập biên bản ở **Đối chiếu công nợ khách hàng**: mỗi khách còn số dư phải thu một biên bản, gửi email (kèm liên kết xác nhận nếu khai Confirm.PublicBaseUrl), khách xác nhận đúng hoặc báo chênh lệch, kế toán xử lý chênh lệch và có thể in biên bản gửi trực tiếp.
11. Thiết lập giá và theo dõi: khai báo loại bán hàng, cơ cấu/nhóm bán hàng, loại điều kiện giá, công thức, chính sách giá, bảng giá chuẩn và chiết khấu; xử lý **Lệnh giao hàng**; xem báo cáo công nợ theo mặt hàng, doanh số theo người bán/khách hàng, thực hiện đơn bán.

### Kho: nhập, xuất, chuyển và kiểm kê

- Vào **Kho → Phiếu nhập/xuất kho** để lập chứng từ, chọn loại nghiệp vụ, kho, ngày và dòng hàng. Nêu tham chiếu đơn mua, đơn bán hoặc lệnh sản xuất nếu có.
- Chuyển kho cần chọn kho đi/kho đến và xác nhận số lượng. Kiểm tra trạng thái nhận tại kho đích nếu quy trình có bước nhận.
- Kiểm kê: mở **Kiểm kê kho**, chọn kho/phạm vi, nhập số đếm thực tế, rà soát chênh lệch rồi trình duyệt/ghi nhận điều chỉnh theo quyền.
- **Phân tích ABC/XYZ tồn kho** phân hạng hàng theo giá trị xuất dùng và độ biến động nhu cầu, gợi ý chiến lược tồn kho cho từng ô; **Lịch nhận / giao hàng tại cửa kho** đặt khung giờ cho xe theo cửa, ghi xe đến, bốc dỡ và báo cáo đúng giờ theo nhà cung cấp.
- Tra cứu **Tồn kho**, **Thẻ kho**, **Lô/serial & hạn dùng**, cảnh báo tồn và tuổi hàng để kiểm tra trước khi xuất hoặc đặt hàng.
- **Yêu cầu kho** (nhập/xuất/điều chuyển/kiểm kê) → thủ kho xử lý bằng **Cất hàng**/**Lấy hàng** theo vị trí; xem **Lịch sử vị trí**, báo cáo nhập xuất tồn, bàn giao ca. Cuối tháng chạy **Job giá trung bình tháng** trước khi khóa sổ.
- **Kho nâng cao**: **Lấy hàng theo đợt** gom nhiều phiếu xuất thành một danh sách soạn hàng gộp theo vị trí; **Cross-dock** dành hàng vừa nhập cho phiếu xuất để không phải cất rồi lấy lại; **Đóng gói và tem kiện** chia hàng phiếu xuất vào thùng / pallet, cấp mã SSCC 18 số và in tem mã vạch + QR. Gợi ý vị trí cất ưu tiên vị trí đang chứa cùng mặt hàng, rồi vị trí còn trống.

### Sản xuất và MES

1. Kiểm tra danh mục thành phẩm/NVL và **Định mức (BOM)** trước khi lập kế hoạch.
2. Dùng **MPS/MRP** và kế hoạch năng lực để xem nhu cầu, thiếu hụt vật tư hoặc tải nguồn lực; chuyển nhu cầu mua thành đề nghị/đơn mua theo quy trình.
3. Lập lệnh sản xuất, phát hành lệnh khi sẵn sàng. Ghi nhận xuất NVL, công đoạn/tiến độ và sản lượng thực tế tại phân hệ sản xuất hoặc màn hình xưởng MES.
4. Ghi nhận hoàn thành/nhập thành phẩm và kiểm tra phế liệu, sai lệch định mức, truy xuất lô. Các bước ghi nhận thực tế có thể ảnh hưởng kho và giá thành.
5. QC sử dụng kế hoạch/phiếu kiểm tra, ghi kết quả; hàng không đạt xử lý bằng hồ sơ NCR. SOP, hồ sơ lô điện tử, Andon và OEE nằm trong nhóm MES/chất lượng nếu tài khoản có quyền.
6. Danh mục và kế hoạch: khai báo loại lệnh, loại trạm, công đoạn, quy trình, quy cách và lịch làm việc nhà máy; lập **Yêu cầu sản xuất** (duyệt rồi lập lệnh), sinh **Lệnh kế hoạch** theo tham số hoạch định rồi phát hành thành lệnh sản xuất hoặc đề nghị mua.
7. **Xác nhận sản xuất** sản lượng (có thể bắt buộc trước khi hoàn thành lệnh); theo dõi tải công suất, cảnh báo, so sánh kế hoạch – thực tế; chuyển lệnh giữa nhà máy khi cần.
8. Cuối tháng chạy **WIP cuối tháng** và đối chiếu TK 154.

### Kế toán, công nợ và kỳ kế toán

- **Chứng từ kế toán**: tạo bút toán, chọn ngày/kỳ, tài khoản chi tiết, đối tượng công nợ nếu cần; tổng Nợ phải bằng tổng Có trước khi ghi sổ.
- **Phải thu/phải trả**: lọc theo khách hàng/nhà cung cấp, xem số dư và tuổi nợ; đối chiếu với hóa đơn, phiếu thu/chi và lịch thanh toán.
- **Quỹ & ngân hàng**: ghi phiếu thu, chi, chuyển tiền; chọn đúng tài khoản tiền và phân bổ công nợ. Đối chiếu sao kê để tìm giao dịch chưa khớp.
- **Tài sản cố định**: khai báo nhóm/tài sản, ghi tăng, theo dõi khấu hao và thanh lý theo quy trình kế toán.
- Trước khóa sổ, hoàn thành chứng từ trong kỳ, kiểm tra **Đối chiếu phân hệ – kế toán**, cân đối phát sinh và báo cáo liên quan. Chỉ người có quyền mới thực hiện kết chuyển/khóa sổ; kỳ đã khóa có thể chặn chứng từ mới và thao tác mở khóa cần quyền quản lý.

### Logistics và vận tải

- **Đơn vận chuyển**: nhận đơn của khách, chọn bảng cước để tự tính cước, xếp lên chuyến (chặn khi vượt tải trọng, thể tích hoặc xe hết hạn đăng kiểm), ghi mốc hành trình và xác nhận giao có tên người nhận (POD). Đơn đã giao được lập hóa đơn cước theo khách. Tài xế dùng tab **Giao hàng** trên ứng dụng di động.
- **Bảng cước và đội xe**: cước theo kg hoặc m³ (lấy giá cao hơn), cước tối thiểu, phụ phí nhiên liệu; xe có thể tích thùng, hạn đăng kiểm, hạn bảo hiểm và cảnh báo trước 30 ngày.
- **Kho 3PL và phí kho**: hàng của khách gửi kho được theo dõi riêng (không vào tồn kho và sổ kế toán). Hợp đồng lưu kho tính phí theo pallet-ngày cộng phí nhập / xuất, lập hóa đơn nháp theo kỳ.
- **Lô hàng giao nhận**: vận đơn, container, tờ khai hải quan, ETD / ETA, doanh thu, chi phí và hóa đơn của từng lô.
- **Điều phối xe**: bảng kéo thả đơn vào chuyến theo ngày, gợi ý gom đơn theo vùng giao vào xe còn rảnh, xuất phát / hoàn thành chuyến; vị trí xe do ứng dụng tài xế gửi lên. Khách tra cứu hành trình tại trang **/Track** bằng mã tra cứu của đơn (không hiện giá).
- **Chi phí xe và tài xế**: nhiên liệu (kèm số lít), cầu đường, sửa chữa theo xe; tạm ứng và quyết toán chuyến qua bản kê chi phí nhân viên; lương chuyến của tài xế; lãi lỗ và lít / 100 km theo xe.
- **Nhà xe thuê ngoài**: giá cước mua theo tuyến, giao đơn cho nhà xe, bảng kê cước phải trả lập hóa đơn mua nháp, so lãi xe công ty / xe thuê / giao nhà xe.
- **Container và hải quan**: mốc container, phí lưu container (DEM) và lưu vỏ (DET) theo ngày miễn phí, tờ khai hải quan (luồng, thuế, thông quan), danh mục chứng từ của lô.
- **Giao hàng điện tử và thu hộ (COD)**: tài xế chụp ảnh hàng / biên bản, lấy chữ ký người nhận, ghi tọa độ lúc giao và số tiền thu hộ đã thu. Tài xế nộp tiền thu hộ về quỹ (Có TK 3388), công ty trả lại chủ hàng, có thể cấn trừ cước còn nợ.
- **Phụ phí và giá hợp đồng**: phụ phí theo đơn (chờ, bốc xếp, giao lại, quá khổ), nấc trọng lượng, phụ phí nhiên liệu theo giá dầu, bảng cước riêng từng khách.
- **Khoản thu / chi của lô giao nhận**: từng khoản theo đối tác, nhiều loại tiền; hóa đơn mua theo nhà cung cấp; giấy báo nợ cho khách.
- **Lệnh kho 3PL**: nhập / xuất theo chủ hàng, quét mã vạch, lô và hạn dùng (xuất hết hạn trước), kiểm kê theo lô, dịch vụ cộng thêm và phí theo m³-ngày.
- **Báo khách tự động** qua email / Zalo khi đơn được lấy hàng, đang giao, đã giao, giao thất bại.
- **Báo cáo logistics**: lãi lỗ từng chuyến, tỷ lệ giao đúng hạn, giấy tờ xe sắp hết hạn, lãi lỗ lô giao nhận.

### Xây dựng và công trình

- **Dự toán BoQ**: hạng mục của công trình (dự án dịch vụ) kèm khối lượng, đơn giá bán, giá vốn dự toán; hạng mục phát sinh đánh dấu riêng.
- **Nghiệm thu và thanh toán**: biên bản nghiệm thu theo đợt, chặn khi lũy kế vượt khối lượng hợp đồng; duyệt rồi lập hóa đơn bán nháp. Tiền giữ lại bảo hành chỉ được theo dõi và hoàn trả khi hết hạn bảo hành, không trừ vào hóa đơn.
- **Thầu phụ và chi phí**: hợp đồng thầu phụ, xác nhận khối lượng từng đợt, thanh toán sau khi trừ giữ lại; chi phí công trình ghi tay theo loại.
- **Tiến độ và lãi lỗ**: % hoàn thành, chi phí thực tế và dự báo lãi lỗ khi xong (ngoại suy theo tiến độ).

### Phân phối và bán hàng tuyến

- **Tuyến và lịch viếng thăm**: gán khách vào tuyến theo thứ, sinh lịch ghé mỗi ngày (không sinh trùng). Nhân viên check-in và đặt đơn tại điểm bán trên tab **Tuyến** của ứng dụng di động; đơn là đơn bán nháp, có cảnh báo vượt hạn mức công nợ.
- **Khuyến mại mua X tặng Y**: tự thêm dòng hàng tặng giá 0 khi báo giá và đặt đơn; khuyến mại giảm phần trăm vẫn ở bảng giá.
- **Độ phủ và công nợ theo tuyến**: tỷ lệ viếng thăm, tỷ lệ có đơn, doanh số và công nợ từng tuyến. Ứng dụng chỉ ghi tọa độ lúc check-in.

### Bán lẻ và chuỗi cửa hàng

- **Bán tại quầy**: mỗi cửa hàng có kho riêng và bán theo ca. Thu ngân quét mã vạch, nhận thành viên bằng số điện thoại, dùng điểm, thu tiền mặt / thẻ / chuyển khoản. Giá tại quầy có thể niêm yết đã gồm thuế GTGT (chọn theo cửa hàng). Hàng xuất kho ngay khi thanh toán; hàng theo lô tự xuất lô hết hạn trước.
- **In hóa đơn**: in khổ 80 mm qua trình duyệt, hoặc gửi thẳng ra máy in nhiệt ESC/POS qua cổng USB / COM kèm lệnh mở ngăn kéo tiền; in dạng ảnh nên có dấu tiếng Việt, chọn khổ 80 / 58 mm (Chrome / Edge trên máy tính, trang mở qua https hoặc localhost).
- **Mất mạng**: màn hình quầy và tab **Bán lẻ** trên ứng dụng di động vẫn bán được theo giá khách lẻ đã tải (không dùng điểm), lưu hóa đơn trên máy và tự gửi khi có mạng, không ghi trùng; trang quầy mở lại được khi mất mạng. App quét mã bằng camera hoặc máy quét gắn ngoài.
- **Trả hàng**: trả từng dòng hoặc cả hóa đơn. Ca còn mở thì nhập lại kho và giảm doanh số ca; ca đã kết thì hệ thống lập hóa đơn điều chỉnh giảm, nhập lại kho và phiếu chi trả khách. Phiếu trả lập nhầm hủy được.
- **Ca thu ngân**: kết ca thì đếm tiền trong két; hệ thống lập một hóa đơn bán tổng hợp cho Khách lẻ, phiếu thu tiền mặt / ngân hàng, và ghi tiền thiếu vào TK 1381, tiền thừa vào TK 3381; kế toán xử lý tiếp vào chi phí / thu nhập khác hoặc bắt thu ngân bồi thường.
- **Thành viên và tích điểm**: tích điểm theo chi tiêu, dùng điểm để giảm tiền hàng, hạng Bạc / Vàng theo tổng chi tiêu; trả hàng thì hoàn / thu hồi điểm tương ứng.
- **Tồn và điều chuyển giữa cửa hàng**, **Doanh số cửa hàng**: tồn từng cửa hàng trên một bảng, chuyển hàng giữa cửa hàng; doanh thu, lãi gộp, bình quân mỗi hóa đơn và hàng bán chạy (đã trừ hàng trả lại).

### Thực phẩm và đồ uống

- **Thu hồi sản phẩm theo lô**: giữ lô, liệt kê hàng còn trong kho, khách đã nhận và lô thành phẩm liên quan; ghi thông báo và hàng trả về, đóng vụ kèm kết luận.
- **Kho lạnh và yêu cầu bảo quản**: khu bảo quản có khoảng nhiệt độ và chu kỳ đo; số đo sai lệch cho giữ các lô bị ảnh hưởng và ghi hành động khắc phục.
- **Hiệu suất và sản phẩm phụ**: so tỷ lệ thu hồi thực tế với định mức; phụ phẩm tạo phiếu nhập kho nháp giá 0. Kiểm soát điểm tới hạn (CCP) vẫn ở phân hệ sản xuất MES.

### Dịch vụ và dự án

- **Dự án dịch vụ**: lập dự án cho khách (thu theo giờ công hoặc theo mốc nghiệm thu), phân công nhân sự kèm đơn giá giờ, ghi giờ công; người có quyền duyệt giờ ở **Chấm giờ & duyệt giờ**. Bấm **Lập hóa đơn** để gom giờ đã duyệt và mốc đã nghiệm thu thành một hóa đơn bán nháp (mỗi giờ / mốc chỉ lập một lần; xóa hoặc hủy hóa đơn thì được lập lại).
- **Chấm giờ trên điện thoại**: ứng dụng di động có tab Chấm giờ để ghi giờ công cho dự án (chọn dự án, nhân viên được phân công, số giờ) và để quản lý duyệt hoặc từ chối giờ chờ duyệt.
- **Hợp đồng thuê bao**: khai báo phí và chu kỳ; mỗi sáng hệ thống tự lập hóa đơn nháp cho kỳ đến hạn (hoặc bấm chạy ngay), mỗi kỳ một lần.
- **Lãi lỗ dự án & công suất**: doanh thu đã / chưa lập hóa đơn, giá vốn giờ công, lãi gộp theo dự án; tỷ lệ giờ tính tiền trên giờ chuẩn theo nhân viên.

### Nhân sự, chất lượng, bảo trì và báo cáo

- **Nhân sự · Tiền lương**: các màn hình nhân viên, ca/chấm công, nghỉ phép, thành phần lương, bảng lương, bảo hiểm và thuế chỉ hiện cho người được phân quyền. Kiểm tra kỳ, nhân viên và dữ liệu đầu vào trước khi chốt.
- **Quản lý chất lượng**: lập phiếu kiểm tra theo kế hoạch/tiêu chí; ghi kết quả và xử lý NCR theo phân công.
- **Bảo dưỡng thiết bị**: quản lý thiết bị, kế hoạch/lịch, phiếu bảo dưỡng sửa chữa; cập nhật hoàn thành và chi phí để tra cứu lịch sử/KPI.
- **Chi phí & hoàn ứng nhân viên**: kế toán chi tạm ứng (Nợ 141), nhân viên lập bản kê chi phí kèm chứng từ, quản lý duyệt, kế toán thanh toán và cấn trừ tạm ứng cũ nhất trước; báo cáo chi phí theo bộ phận.- **An toàn lao động & PCCC**: sổ sự cố, lịch kiểm tra thiết bị chữa cháy, cấp trang bị bảo hộ, huấn luyện và hạn huấn luyện lại; trang Việc đến hạn và cảnh báo hệ thống nhắc trước hạn.- **Hồ sơ pháp lý & giấy phép** (Hệ thống): giấy phép kinh doanh, PCCC, môi trường, ISO… kèm hạn, người phụ trách và cảnh báo trước khi hết hạn.
- **Báo cáo**: chọn đúng kỳ, đơn vị/chi nhánh, kho hoặc bộ lọc trước khi xem/xuất. Dashboard và báo cáo động phụ thuộc dữ liệu đã nhập và quyền tài khoản.
- **Nạp số dư đầu kỳ**: **Danh mục → Nạp số dư đầu kỳ**. Nạp tồn kho (Mã kho, Mã hàng, Số lượng, Đơn giá) rồi số dư tài khoản (Số hiệu TK, Dư Nợ, Dư Có, Mã đối tượng). File được kiểm tra trước khi ghi: lỗi từng dòng, Nợ = Có, công nợ phải có đối tượng, đối chiếu giá trị tồn với sổ cái; mỗi loại chỉ nạp một lần.
- **Bao bì carton**: **Theo ngành → Bao bì & carton → Báo giá bao bì theo quy cách** tính khổ tấm, trọng lượng giấy, giá thành và giá chào theo kích thước, kiểu sóng, giấy, số màu, bế, dán, khuôn; **Tạo đơn bán** sinh thành phẩm, định mức giấy và đơn bán nháp. **Khuôn bế và bản in** theo dõi khuôn của từng khách (tuổi thọ, số tấm đã chạy tự cộng khi hoàn thành lệnh, cảnh báo, tiền khuôn chưa thu); báo giá chọn khuôn có sẵn thì không tính tiền khuôn. **Khiếu nại chất lượng** truy vết lô thành phẩm về lệnh sản xuất và lô giấy, bắt buộc nguyên nhân và khắc phục trước khi đóng, gắn chứng từ điều chỉnh giảm khi trả hàng hoặc giảm giá. **Ghép đơn theo khổ cuộn** gợi ý ghép các đơn cùng loại giấy lên một lượt chạy máy sóng để giảm phần xén (khổ cuộn khai ở Cài đặt, nhóm Bao bì). Giá khung hợp đồng bán gắn báo giá bao bì được đề xuất **trượt giá** khi giá giấy đổi (Ban Giám đốc áp dụng, đơn đã đặt giữ giá cũ). Giá giấy đổi thì **Biến động giá giấy** cho biết báo giá nào bị lệch và tính lại. **Giá thành thực tế so với báo giá** đặt giá thành thực tế của từng lệnh đã hoàn thành cạnh giá thành báo giá, cho biết lãi lỗ thật theo lệnh và theo khách hàng. **Mẫu và chạy thử** quản lý mẫu gửi khách duyệt (làm mẫu, gửi, khách duyệt kèm thông số chuẩn hoặc không duyệt thì làm lại lần sau); bật Pack.RequireApprovedSample để báo giá chỉ chuyển thành đơn khi đã có mẫu được duyệt. Giấy và kiểu sóng khai ở **Giấy và kiểu sóng carton**, đơn giá gia công ở **Đơn giá gia công**.
- **Giá thành thực tế so với báo giá** và **Lãi lỗ bao bì theo khách hàng** so giá thành thực tế của từng đơn với giá đã chào; **Mẫu và chạy thử** quản lý mẫu khách duyệt trước khi sản xuất hàng loạt.
- **Đánh giá nhà cung cấp**: điểm chất lượng, giao hàng, giá được điền sẵn từ dữ liệu thật; nút **Chấm điểm tự động** chấm cả loạt và cập nhật xếp hạng dùng khi đề xuất đặt hàng.
- **Gia công ngoài (bao bì)**: phiếu gia công ghi công đoạn thuê ngoài và hao hụt cho phép; **Nhận lại NVL dư** nhập kho phần vật tư vượt nhu cầu; báo cáo **Hao hụt vật tư gia công ngoài** đối chiếu thực dùng với định mức và tính giá trị hao vượt mức có thể khấu trừ vào phí gia công.
- **Chốt kỳ cuối tháng**: mở **Danh sách chốt kỳ cuối tháng** để kiểm tra chứng từ nháp, giá trung bình kho, phân bổ chi phí chung, chốt/kết chuyển WIP, khấu hao, đối chiếu công nợ trước khi khóa kỳ; có thể bật chế độ chặn khóa kỳ khi còn việc bắt buộc.
- **Bảo mật**: quản trị đặt **Chính sách bảo mật** (mật khẩu, khóa tạm, phân tách nhiệm vụ); mỗi người có thể bật **Xác thực hai lớp**; trang **Sao lưu** có **Diễn tập phục hồi** để chắc chắn bản sao lưu dùng được.
- **Phê duyệt và hợp đồng**: dùng **Ủy quyền & hạn duyệt** khi vắng mặt; khai báo **giá khung và hạn mức** trong hợp đồng để đơn mua/bán tự lấy giá và không vượt hạn mức.
- **Ngân hàng, ngoại tệ, hóa đơn điện tử**: đặt **quy tắc tự hạch toán sao kê** theo từ khóa; xem **vị thế ngoại tệ**; gửi lại hóa đơn điện tử ở **Hóa đơn điện tử chưa gửi / lỗi**.
- **Dự báo nhu cầu**: xem dự báo theo lịch sử bán và đổ vào kế hoạch tổng thể (MPS) trước khi đề xuất số lượng sản xuất.

### Xuất và nhập danh sách bằng Excel

- Mọi bảng danh sách có nút **Xuất Excel**: đúng cột và dòng đang hiển thị (trang có phân trang chỉ xuất trang đang xem).
- **Nhập Excel** (có file mẫu và bước xem trước): khách hàng, nhà cung cấp, hàng hóa, nhân viên, chấm công, tài khoản, tỷ giá, bảng giá mua, bảng giá bán, định mức, tài sản cố định, kho, vị trí lưu kho, pallet, hợp đồng, thiết bị PCCC, giấy phép. Tồn kho và số dư đầu kỳ nhập ở **Nạp số dư đầu kỳ**.
- Tài sản nhập từ Excel không tạo bút toán: nguyên giá và hao mòn phải có trong số dư đầu kỳ kế toán.
- File CSV: ghi số không có dấu phân cách hàng nghìn.

### Tài sản, dòng tiền và báo cáo định kỳ

- **Tài sản cố định**: khấu hao hằng tháng, kiểm kê, điều chuyển, thẻ và báo cáo tăng giảm.
- **Công nợ phải thu**: tăng / giảm ngoài hóa đơn, khách trả trước và cấn trừ, tổng hợp / sổ chi tiết / tuổi nợ.
- **Vay và tiền gửi**: hợp đồng tín dụng, hồ sơ vay / gửi, trả gốc lãi, dự báo và kiểm soát dòng tiền.
- **Kho**: yêu cầu kho, lấy hàng FEFO / FIFO, báo cáo nhập xuất tồn, bàn giao ca, giá trung bình tháng.
- Hướng dẫn từng bước của mọi mục menu: trang **Hướng dẫn sử dụng → Theo phân hệ**.

## 4. Danh mục và quản trị

Danh mục nền thường gồm hàng hóa/vật tư, nhóm hàng, khách hàng, nhà cung cấp, kho, đơn vị tính, phòng ban và hệ thống tài khoản. Hãy tạo/kiểm tra danh mục trước khi lập chứng từ; dùng mã nhất quán và tránh tạo bản ghi trùng. Chức năng nhập Excel cần kiểm tra mẫu cột và xem kết quả nhập trước khi dùng dữ liệu cho giao dịch.

Quản trị viên có thể quản lý người dùng/vai trò, cấu hình, sao lưu, tích hợp và nhật ký. Chỉ giao quyền tối thiểu cần thiết. Nhật ký thao tác giúp tra cứu ai thực hiện và thời điểm; sao lưu nên được quản trị viên kiểm tra theo lịch của tổ chức.

## 5. Vai trò và quyền truy cập

Ứng dụng khai báo các vai trò: **Quản trị hệ thống**, **Ban Giám đốc**, **Kế toán**, **Kinh doanh**, **Mua hàng**, **Thủ kho**, **Sản xuất**, **Chất lượng** và **Bảo trì**. Menu và quyền thao tác được lọc theo vai trò; một số nghiệp vụ cần người duyệt. Bảng này là định hướng sử dụng, còn ma trận quyền trong ứng dụng là nguồn xác định quyền thực tế.

| Vai trò | Công việc thường gặp |
|---|---|
| Quản trị hệ thống | Tài khoản, vai trò, cấu hình, sao lưu, nhật ký và kết nối hệ thống |
| Ban Giám đốc | Xem báo cáo/điều hành và duyệt nghiệp vụ được phân công |
| Kế toán | Chứng từ, hóa đơn, công nợ, tiền, tài sản, báo cáo và khóa kỳ theo quyền |
| Kinh doanh | CRM, báo giá, đơn bán, giao hàng và chăm sóc khách hàng |
| Mua hàng | Đề nghị mua, báo giá nhà cung cấp, đơn mua và theo dõi nhận hàng |
| Thủ kho | Nhập/xuất/chuyển, nhận/giao hàng, kiểm kê, lô và tồn kho |
| Sản xuất | BOM, kế hoạch, lệnh sản xuất, MES và ghi nhận sản lượng |
| Chất lượng | Kế hoạch/phiếu kiểm tra, NCR và báo cáo chất lượng |
| Bảo trì | Thiết bị, kế hoạch và phiếu bảo dưỡng/sửa chữa |

## 6. Tài khoản dữ liệu mẫu

Khi khởi tạo dữ liệu mẫu (`Database:SeedOnStartup` mặc định bật), source tạo các tài khoản demo như `admin`, `director`, `ketoan`, `kinhdoanh`, `muahang`, `thukho`, `sanxuat`, `qc`, `baotri` và tài khoản cho các vai trò theo ngành: `nhansu` (Nhân sự), `logistics` (Logistics & vận tải), `banle` (Bán lẻ & cửa hàng), `xaydung` (Xây dựng & công trình), `thucpham` (Thực phẩm & đồ uống), `phanphoi` (Phân phối), `dichvu` (Dịch vụ & dự án); mật khẩu khởi tạo trong seeder là `Abc@123`. Chỉ dùng các tài khoản này trong môi trường demo cục bộ được kiểm soát. Đổi mật khẩu ngay sau lần đăng nhập đầu; không dùng thông tin demo trên hệ thống thật. Quản trị viên cần tạo tài khoản riêng cho người dùng thực tế.

## 7. Khi gặp sự cố

- **Không đăng nhập được**: kiểm tra tên/mật khẩu, trạng thái tài khoản và hỏi quản trị viên nếu tài khoản bị khóa/vô hiệu hóa.
- **Không thấy menu hoặc bị từ chối**: nhờ quản trị viên kiểm tra vai trò và ma trận quyền.
- **Không lưu được**: đọc thông báo xác thực; kiểm tra trường bắt buộc, ngày/kỳ đã khóa, tồn kho, hạn mức, số dư và trạng thái duyệt.
- **Số liệu giữa phân hệ không khớp**: chạy đối chiếu phân hệ, kiểm tra chứng từ nguồn và trạng thái ghi sổ; chuyển mã chứng từ cùng mô tả cho kế toán/quản trị viên.
- **Cần hỗ trợ**: cung cấp tên màn hình, mã chứng từ, thời điểm và nội dung lỗi; tránh gửi mật khẩu hoặc dữ liệu nhạy cảm qua kênh không được phép.

## 8. Tài liệu liên quan

- Hướng dẫn chạy và cấu hình môi trường: [README.md](../README.md).
- Ghi chú phạm vi giai đoạn mua hàng/phải thu/phải trả: [AP-AR-SCM-phase-0-1.md](AP-AR-SCM-phase-0-1.md).

