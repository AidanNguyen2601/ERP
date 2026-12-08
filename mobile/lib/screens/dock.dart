import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';

class DockScreen extends StatefulWidget {
  const DockScreen({super.key, required this.api});
  final Api api;

  @override
  State<DockScreen> createState() => _DockScreenState();
}

class _DockScreenState extends State<DockScreen> {
  DateTime _day = DateUtils.dateOnly(DateTime.now());

  /// Trạng thái → bước tiếp theo (1 đã đặt, 2 xe đến, 3 đang bốc dỡ, 5 không đến).
  static const _next = {1: ('checkin', 'Xe đến'), 5: ('checkin', 'Xe đến'), 2: ('start', 'Bắt đầu bốc dỡ'), 3: ('done', 'Hoàn thành')};

  String get _param => _day.toIso8601String().substring(0, 10);

  void _move(int days) => setState(() => _day = DateUtils.addDaysToDate(_day, days));

  Future<void> _pick() async {
    final picked = await showDatePicker(context: context, initialDate: _day, firstDate: DateTime(2020), lastDate: DateTime(2100));
    if (picked != null) setState(() => _day = picked);
  }

  Future<void> _act(num id, String what, Future<void> Function() reload) async {
    try {
      final result = await widget.api.post('dock/$id/$what') as Map;
      if (mounted) toast(context, result['message'] as String);
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    }
    if (mounted) await reload();
  }

  @override
  Widget build(BuildContext context) {
    final canEdit = widget.api.me!.can('dockEdit');
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 12, 16, 0),
          child: DecoratedBox(
            decoration: BoxDecoration(
              color: Colors.white,
              borderRadius: BorderRadius.circular(14),
              border: Border.all(color: AppColors.border),
            ),
            child: Row(
              mainAxisAlignment: MainAxisAlignment.spaceBetween,
              children: [
                IconButton(icon: const Icon(Icons.chevron_left), onPressed: () => _move(-1)),
                TextButton.icon(onPressed: _pick, icon: const Icon(Icons.calendar_month, size: 20), label: Text(date(_param))),
                IconButton(icon: const Icon(Icons.chevron_right), onPressed: () => _move(1)),
              ],
            ),
          ),
        ),
        Expanded(
          child: Loader<List<dynamic>>(
            key: ValueKey(_param),
            load: () async => await widget.api.get('dock?day=$_param') as List<dynamic>,
            builder: (context, list, reload) {
              if (list.isEmpty) return const [Message(icon: Icons.local_shipping_outlined, text: 'Không có lịch xe trong ngày.')];
              return [for (final a in list) _card(a as Map<String, dynamic>, canEdit, reload)];
            },
          ),
        ),
      ],
    );
  }

  static Color _statusColor(Object? status) => switch (status) {
    2 => AppColors.warning,
    3 => AppColors.accent,
    4 => AppColors.success,
    5 => AppColors.danger,
    _ => AppColors.muted,
  };

  Widget _card(Map<String, dynamic> a, bool canEdit, Future<void> Function() reload) {
    final next = canEdit ? _next[a['status']] : null;
    final vehicle = [a['plate'], a['driver']].whereType<String>().join(' · ');
    final color = _statusColor(a['status']);
    return SoftCard(
      stripe: color,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              Text(
                '${time(a['start'] as String?)} – ${time(a['end'] as String?)}',
                style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: Align(
                  alignment: Alignment.centerRight,
                  child: Pill(a['statusName'] as String, color: color),
                ),
              ),
            ],
          ),
          MetaLine(Icons.warehouse_outlined, 'Cửa ${a['door']} · ${a['inbound'] == true ? 'Nhận hàng' : 'Giao hàng'} · ${a['number']}'),
          if (a['partner'] != null) MetaLine(Icons.business_outlined, a['partner'] as String),
          if (vehicle.isNotEmpty) MetaLine(Icons.local_shipping_outlined, vehicle),
          if (next != null) ...[
            const SizedBox(height: 12),
            FilledButton(onPressed: () => _act(a['id'] as num, next.$1, reload), child: Text(next.$2)),
          ],
        ],
      ),
    );
  }
}
