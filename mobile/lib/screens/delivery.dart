import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';

/// Tài xế: đơn vận chuyển đã xếp xe, ghi mốc hành trình và xác nhận giao (POD).
class DeliveryScreen extends StatefulWidget {
  const DeliveryScreen({super.key, required this.api});
  final Api api;

  @override
  State<DeliveryScreen> createState() => _DeliveryScreenState();
}

class _DeliveryScreenState extends State<DeliveryScreen> {
  // Mã số khớp enum TransportStatus của máy chủ.
  static const _pickedUp = 3, _inTransit = 4, _failed = 6;
  int _version = 0;

  void _refresh() => setState(() => _version++);

  Future<void> _track(Map<String, dynamic> o, int status, {bool needNote = false}) async {
    final input = await _ask(
      context,
      title: status == _failed ? 'Giao thất bại' : (status == _pickedUp ? 'Đã lấy hàng' : 'Cập nhật hành trình'),
      fields: [('Vị trí hiện tại', false), (needNote ? 'Lý do (bắt buộc)' : 'Ghi chú', needNote)],
    );
    if (input == null || !mounted) return;
    await _send('driver/${o['id']}/track', {'status': status, 'location': input[0], 'note': input[1]});
  }

  Future<void> _pod(Map<String, dynamic> o) async {
    final input = await _ask(context, title: 'Xác nhận giao ${o['number']}', fields: [('Tên người nhận', true), ('Ghi chú', false)]);
    if (input == null || !mounted) return;
    await _send('driver/${o['id']}/pod', {'receiver': input[0], 'note': input[1]});
  }

  Future<void> _send(String path, Object body) async {
    try {
      final r = await widget.api.post(path, body) as Map;
      if (!mounted) return;
      toast(context, r['message'] as String);
      _refresh();
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Loader<List<dynamic>>(
      key: ValueKey(_version),
      load: () async => await widget.api.get('driver') as List<dynamic>,
      builder: (context, list, _) {
        if (list.isEmpty) return const [Message(icon: Icons.local_shipping_outlined, text: 'Không có đơn nào đang chờ giao.')];
        return [for (final o in list) _order(o as Map<String, dynamic>)];
      },
    );
  }

  Widget _order(Map<String, dynamic> o) {
    final due = o['requiredBy'] as String?;
    return SoftCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              IconBadge(icon: Icons.local_shipping_outlined, color: AppColors.accent),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text('${o['number']} · ${o['customer'] ?? ''}', style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600)),
                    const SizedBox(height: 2),
                    Text('${o['origin']} → ${o['destination']}', style: const TextStyle(height: 1.3)),
                  ],
                ),
              ),
            ],
          ),
          MetaLine(Icons.inventory_2_outlined, '${o['cargo'] ?? 'Hàng'} · ${number(o['weightKg'] as num)} kg · ${o['pallets']} pallet'),
          if (o['plate'] != null) MetaLine(Icons.directions_car_outlined, '${o['trip']} · xe ${o['plate']}'),
          if (due != null) MetaLine(Icons.event_outlined, 'Giao trước ${date(due)}'),
          const SizedBox(height: 8),
          Pill(o['status'] as String, color: AppColors.warning),
          const SizedBox(height: 8),
          Row(
            children: [
              if (o['canPickUp'] == true) Expanded(child: FilledButton(onPressed: () => _track(o, _pickedUp), child: const Text('Đã lấy hàng'))),
              if (o['canDeliver'] == true) ...[
                Expanded(child: OutlinedButton(onPressed: () => _track(o, _inTransit), child: const Text('Cập nhật'))),
                const SizedBox(width: 8),
                Expanded(child: FilledButton(onPressed: () => _pod(o), child: const Text('Đã giao'))),
              ],
            ],
          ),
          if (o['canDeliver'] == true || o['canPickUp'] == true)
            Align(
              alignment: Alignment.centerRight,
              child: TextButton(onPressed: () => _track(o, _failed, needNote: true), child: const Text('Giao thất bại')),
            ),
        ],
      ),
    );
  }
}

/// Hộp thoại nhập nhanh nhiều ô; trả về null nếu bỏ qua hoặc thiếu ô bắt buộc.
Future<List<String>?> _ask(BuildContext context, {required String title, required List<(String, bool)> fields}) {
  final controllers = [for (final _ in fields) TextEditingController()];
  return showDialog<List<String>>(
    context: context,
    builder: (ctx) => StatefulBuilder(
      builder: (ctx, setState) {
        final ready = [for (var i = 0; i < fields.length; i++) !fields[i].$2 || controllers[i].text.trim().isNotEmpty].every((x) => x);
        return AlertDialog(
          title: Text(title),
          content: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              for (var i = 0; i < fields.length; i++)
                Padding(
                  padding: const EdgeInsets.only(top: 8),
                  child: TextField(controller: controllers[i], onChanged: (_) => setState(() {}), decoration: InputDecoration(labelText: fields[i].$1)),
                ),
            ],
          ),
          actions: [
            TextButton(onPressed: () => Navigator.pop(ctx), child: const Text('Hủy')),
            FilledButton(onPressed: ready ? () => Navigator.pop(ctx, [for (final c in controllers) c.text.trim()]) : null, child: const Text('Gửi')),
          ],
        );
      },
    ),
  );
}
