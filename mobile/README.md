# ERP Mobile (Flutter)

Ứng dụng Android cho ERP: đăng nhập (có xác thực hai lớp), việc hôm nay, duyệt chứng từ và bản kê chi phí,
tra tồn kho, lịch xe tại cửa kho, báo sự cố an toàn, chấm giờ dự án dịch vụ (ghi giờ, quản lý duyệt giờ), giao hàng cho tài xế (mốc hành trình, xác nhận giao có ảnh, chữ ký, tiền thu hộ và tọa độ, chia sẻ vị trí GPS của chuyến), kho 3PL (quét mã thực hiện lệnh nhập / xuất), bán hàng theo tuyến (check-in, xem báo giá có hàng tặng, lên đơn bán nháp tại điểm bán, ghi lý do không đặt hàng), bán lẻ tại quầy (quét mã bằng camera hoặc máy quét, thành viên và điểm, thu tiền; mất mạng vẫn bán được, tự gửi lại khi có mạng). Dữ liệu lấy từ API `/api/mobile` của `src/ERP.Web`.

## Cần có
- Flutter (kênh stable), JDK 17, Android SDK 36 và một máy ảo Android.
- ERP đang chạy: ở thư mục gốc repo, `docker compose up -d --build` (http://localhost:8130).

## Chạy trên máy ảo
```
flutter emulators --launch <tên máy ảo>
cd mobile
flutter run
```
Máy ảo gọi về máy tính qua `http://10.0.2.2:8130` (mặc định). Đổi địa chỉ ở mục **Máy chủ** trên màn hình
đăng nhập, hoặc khi build: `--dart-define=ERP_URL=https://...`.

HTTP không mã hóa chỉ được phép ở bản debug; bản phát hành phải trỏ tới ERP chạy HTTPS.

## Kiểm thử
```
flutter analyze
flutter test
```
API được kiểm thử ở `src/ERP.Tests/MobileApiTests.cs`.
