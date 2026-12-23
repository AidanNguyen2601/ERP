import 'dart:convert';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:geolocator/geolocator.dart';
import 'package:image_picker/image_picker.dart';
import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';

/// Xác nhận giao hàng điện tử: người nhận, ảnh hàng / biên bản, chữ ký, tiền thu hộ, tọa độ lúc giao.
class PodPage extends StatefulWidget {
  const PodPage({super.key, required this.api, required this.order, this.picker});
  final Api api;
  final Map<String, dynamic> order;
  /// Cho phép thay nguồn ảnh khi kiểm thử
  final Future<Uint8List?> Function()? picker;

  @override
  State<PodPage> createState() => _PodPageState();
}

class _PodPageState extends State<PodPage> {
  final _receiver = TextEditingController();
  final _note = TextEditingController();
  late final _cod = TextEditingController(text: _codAmount > 0 ? _codAmount.toStringAsFixed(0) : '');
  final _sign = GlobalKey<SignaturePadState>();
  Uint8List? _photo;
  bool _busy = false;

  num get _codAmount => (widget.order['codAmount'] as num?) ?? 0;

  Future<void> _takePhoto() async {
    try {
      final bytes = widget.picker != null
          ? await widget.picker!()
          : await (await ImagePicker().pickImage(source: ImageSource.camera, maxWidth: 1600, maxHeight: 1600, imageQuality: 70))?.readAsBytes();
      if (bytes != null && mounted) setState(() => _photo = bytes);
    } catch (_) {
      if (mounted) toast(context, 'Không mở được camera.', error: true);
    }
  }

  Future<Position?> _position() async {
    try {
      if (!await Geolocator.isLocationServiceEnabled()) return null;
      var perm = await Geolocator.checkPermission();
      if (perm == LocationPermission.denied) perm = await Geolocator.requestPermission();
      if (perm == LocationPermission.denied || perm == LocationPermission.deniedForever) return null;
      return await Geolocator.getCurrentPosition(locationSettings: const LocationSettings(accuracy: LocationAccuracy.high, timeLimit: Duration(seconds: 15)));
    } catch (_) {
      return null;   // không lấy được tọa độ vẫn cho xác nhận giao
    }
  }

  Future<void> _submit() async {
    if (_receiver.text.trim().isEmpty) {
      toast(context, 'Nhập tên người nhận.', error: true);
      return;
    }
    setState(() => _busy = true);
    final signature = await _sign.currentState?.toPng();
    final pos = await _position();
    try {
      final r = await widget.api.post('driver/${widget.order['id']}/pod', {
        'receiver': _receiver.text.trim(),
        'note': _note.text.trim(),
        if (_codAmount > 0) 'codCollected': double.tryParse(_cod.text) ?? 0,
        if (pos != null) 'latitude': pos.latitude,
        if (pos != null) 'longitude': pos.longitude,
        if (_photo != null) 'photo': base64Encode(_photo!),
        if (signature != null) 'signature': base64Encode(signature),
      }) as Map;
      if (!mounted) return;
      toast(context, r['message'] as String);
      Navigator.of(context).pop(true);
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final o = widget.order;
    return Scaffold(
      appBar: AppBar(title: Text('Giao ${o['number']}')),
      body: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          Text('${o['customer'] ?? ''}\n${o['destination'] ?? ''}', style: const TextStyle(height: 1.4)),
          const SizedBox(height: 12),
          TextField(key: const Key('receiver'), controller: _receiver, decoration: const InputDecoration(labelText: 'Tên người nhận (bắt buộc)')),
          TextField(controller: _note, decoration: const InputDecoration(labelText: 'Ghi chú')),
          if (_codAmount > 0) ...[
            const SizedBox(height: 8),
            TextField(key: const Key('cod'), controller: _cod, keyboardType: TextInputType.number, decoration: InputDecoration(labelText: 'Tiền thu hộ đã thu (phải thu ${money(_codAmount)})')),
          ],
          const SizedBox(height: 16),
          Row(children: [
            OutlinedButton.icon(onPressed: _takePhoto, icon: const Icon(Icons.photo_camera_outlined), label: Text(_photo == null ? 'Chụp ảnh hàng / biên bản' : 'Chụp lại')),
            const SizedBox(width: 12),
            if (_photo != null) ClipRRect(borderRadius: BorderRadius.circular(6), child: Image.memory(_photo!, height: 72, width: 72, fit: BoxFit.cover)),
          ]),
          const SizedBox(height: 16),
          Row(children: [
            const Expanded(child: Text('Chữ ký người nhận', style: TextStyle(fontWeight: FontWeight.w600))),
            TextButton(onPressed: () => _sign.currentState?.clear(), child: const Text('Ký lại')),
          ]),
          Container(
            height: 180,
            decoration: BoxDecoration(border: Border.all(color: AppColors.muted), borderRadius: BorderRadius.circular(8), color: Colors.white),
            child: SignaturePad(key: _sign),
          ),
          const SizedBox(height: 20),
          FilledButton(onPressed: _busy ? null : _submit, child: Text(_busy ? 'Đang gửi…' : 'Xác nhận đã giao')),
        ],
      ),
    );
  }
}

/// Ô ký tên bằng ngón tay; xuất ảnh PNG nền trắng
class SignaturePad extends StatefulWidget {
  const SignaturePad({super.key});

  @override
  State<SignaturePad> createState() => SignaturePadState();
}

class SignaturePadState extends State<SignaturePad> {
  final List<List<Offset>> _strokes = [];
  final _boundary = GlobalKey();

  bool get isEmpty => _strokes.every((s) => s.length < 2);

  void clear() => setState(_strokes.clear);

  Future<Uint8List?> toPng() async {
    if (isEmpty) return null;
    final ro = _boundary.currentContext?.findRenderObject();
    if (ro is! RenderRepaintBoundary) return null;
    final image = await ro.toImage(pixelRatio: 2);
    final data = await image.toByteData(format: ui.ImageByteFormat.png);
    return data?.buffer.asUint8List();
  }

  @override
  Widget build(BuildContext context) {
    return RepaintBoundary(
      key: _boundary,
      child: GestureDetector(
        onPanStart: (d) => setState(() => _strokes.add([d.localPosition])),
        onPanUpdate: (d) => setState(() => _strokes.last.add(d.localPosition)),
        child: CustomPaint(painter: _SignPainter(_strokes), size: Size.infinite),
      ),
    );
  }
}

class _SignPainter extends CustomPainter {
  _SignPainter(this.strokes);
  final List<List<Offset>> strokes;

  @override
  void paint(Canvas canvas, Size size) {
    canvas.drawRect(Offset.zero & size, Paint()..color = Colors.white);
    final pen = Paint()
      ..color = Colors.black
      ..strokeWidth = 2.5
      ..strokeCap = StrokeCap.round
      ..style = PaintingStyle.stroke;
    for (final s in strokes) {
      for (var i = 1; i < s.length; i++) {
        canvas.drawLine(s[i - 1], s[i], pen);
      }
    }
  }

  @override
  bool shouldRepaint(_SignPainter old) => true;
}
