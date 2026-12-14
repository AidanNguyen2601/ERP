import 'package:material_ui/material_ui.dart';
import 'package:mobile_scanner/mobile_scanner.dart';

/// Quét mã vạch / mã QR bằng camera; trả về chuỗi mã đầu tiên đọc được.
class ScannerPage extends StatefulWidget {
  const ScannerPage({super.key});

  static Future<String?> scan(BuildContext context) => Navigator.of(context).push<String>(MaterialPageRoute(builder: (_) => const ScannerPage()));

  @override
  State<ScannerPage> createState() => _ScannerPageState();
}

class _ScannerPageState extends State<ScannerPage> {
  final _controller = MobileScannerController(detectionSpeed: DetectionSpeed.noDuplicates);
  bool _done = false;

  @override
  void dispose() {
    _controller.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: const Text('Quét mã vạch'), actions: [
        IconButton(icon: const Icon(Icons.flash_on), tooltip: 'Đèn', onPressed: () => _controller.toggleTorch()),
      ]),
      body: Stack(children: [
        MobileScanner(
          controller: _controller,
          onDetect: (capture) {
            final code = capture.barcodes.map((b) => b.rawValue).whereType<String>().firstOrNull;
            if (code == null || _done) return;
            _done = true;
            Navigator.of(context).pop(code);
          },
          errorBuilder: (context, error) => Center(
            child: Padding(
              padding: const EdgeInsets.all(24),
              child: Text('Không mở được camera (${error.errorCode.name}). Kiểm tra quyền dùng camera của ứng dụng.', textAlign: TextAlign.center, style: const TextStyle(color: Colors.white)),
            ),
          ),
        ),
        const Align(
          alignment: Alignment.bottomCenter,
          child: Padding(padding: EdgeInsets.all(24), child: Text('Đưa mã vạch vào giữa khung hình', style: TextStyle(color: Colors.white))),
        ),
      ]),
    );
  }
}
