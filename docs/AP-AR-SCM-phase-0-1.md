# AP / AR / SCM: quy trình mục tiêu và đợt ưu tiên 1

## Phạm vi

Tài liệu này chốt phạm vi triển khai đầu tiên cho ERP hiện tại, tập trung vào doanh nghiệp sản xuất và thương mại vừa và nhỏ. Các ngưỡng duyệt tiếp tục lấy từ cấu hình quy tắc duyệt; không hard-code hạn mức tài chính.

## Quy trình mục tiêu

### AP — phải trả nhà cung cấp

1. Đề nghị mua được duyệt → RFQ/so sánh báo giá (nếu cần) → đơn mua được duyệt.
2. Kho nhận và kiểm tra hàng; nhận một phần được phép. Hàng lỗi đi qua NCR/trả hàng.
3. Kế toán ghi nhận hóa đơn nhà cung cấp. Hóa đơn hàng tồn kho phải đối chiếu được với đơn mua và lượng đã nhận, trừ hàng đã trả.
4. Chênh lệch số lượng hoặc đơn giá phải được xử lý trước khi ghi sổ; không tự động bỏ qua cảnh báo.
5. Kế toán lập phiếu chi nhà cung cấp → người duyệt theo quy tắc → mới ghi sổ và giảm công nợ. Phiếu chi bị từ chối không tạo bút toán.

### AR — phải thu khách hàng

1. Đơn bán được kiểm tra hạn mức/duyệt → giao hàng → phát hành hóa đơn.
2. Hóa đơn đến hạn được theo dõi theo tuổi nợ; kế toán/kinh doanh ghi lịch sử liên hệ, cam kết thanh toán hoặc tranh chấp trên hồ sơ khách hàng.
3. Tiền thu được phân bổ vào hóa đơn; tiền chưa phân bổ vẫn theo dõi là khoản khách trả trước.
4. Hàng trả lại/giảm giá xử lý bằng chứng từ điều chỉnh có liên kết hóa đơn gốc.

### SCM — chuỗi cung ứng

Đợt 1 chỉ siết điểm giao giữa hóa đơn mua và nhận hàng, cùng phê duyệt chi tiền. Dự báo nhu cầu, năng lực cung ứng, truy xuất/thu hồi và giao hàng nâng cao để đợt sau.

## Quyết định và giả định triển khai

- Duyệt chi dùng chung `ApprovalRule`, theo loại chứng từ, giá trị, chi nhánh, cấp và vai trò/người duyệt.
- Cấu hình mặc định được seed: Ban Giám đốc duyệt mọi phiếu chi nhà cung cấp từ 0 đồng; quản trị có thể thay bằng ngưỡng/nhiều cấp phù hợp.
- Phiếu chi trả nhà cung cấp chưa được duyệt không ghi sổ, không làm giảm công nợ, không làm giảm số dư tiền.
- Nếu quy tắc bị xóa/vô hiệu hóa hoặc không khớp theo chi nhánh/giá trị, hệ thống giữ hành vi hiện tại để tương thích dữ liệu tích hợp; vì vậy cần giữ ít nhất một quy tắc áp dụng cho toàn bộ phạm vi chi AP trước khi vận hành thật.
- Đợt 1 không áp đặt hạn mức hoặc dung sai giá mới. Giữ ngưỡng chênh lệch đơn giá hiện có là 0,5 đồng/đơn vị; nhận vượt số lượng đặt hoặc lập hóa đơn vượt số lượng nhận sau trả hàng là lỗi phải xử lý.
- Theo dõi thu hồi công nợ dùng lịch sử hoạt động trên hồ sơ khách hàng; không tự gửi email/tin nhắn trong đợt này.

## Tiêu chí hoàn tất đợt 1

- Phiếu chi AP có thể được đưa vào hộp duyệt theo quy tắc; chỉ khi duyệt xong mới có bút toán và phân bổ công nợ.
- Đối chiếu mua–nhận–hóa đơn chặn lượng hóa đơn vượt lượng nhận ròng; chênh lệch giá vượt dung sai cần được xử lý trước khi ghi sổ.
- Màn hình công nợ hỗ trợ xem hóa đơn quá hạn và mở hồ sơ khách hàng để ghi hoạt động thu hồi nợ.
- Người dùng tra được trạng thái, người duyệt và lịch sử quyết định trên hộp duyệt/chứng từ.
