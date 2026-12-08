import 'package:material_ui/material_ui.dart';

import '../api.dart';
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
  static const _next = {
    1: ('checkin', 'Xe đến'),
    5: ('checkin', 'Xe đến'),
    2: ('start', 'Bắt đầu bốc dỡ'),
    3: ('done', 'Hoàn thành'),
  };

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
        Row(
          mainAxisAlignment: MainAxisAlignment.center,
          children: [
            IconButton(icon: const Icon(Icons.chevron_left), onPressed: () => _move(-1)),
            TextButton.icon(onPressed: _pick, icon: const Icon(Icons.calendar_month), label: Text(date(_param))),
            IconButton(icon: const Icon(Icons.chevron_right), onPressed: () => _move(1)),
          ],
        ),
        Expanded(
          child: Loader<List<dynamic>>(
            key: ValueKey(_param),
            load: () async => await widget.api.get('dock?day=$_param') as List<dynamic>,
            builder: (context, list, reload) {
              if (list.isEmpty) return const [Message(icon: Icons.local_shipping_outlined, text: 'Không có lịch xe trong ngày.')];
              return [for (final a in list) _card(context, a as Map<String, dynamic>, canEdit, reload)];
            },
          ),
        ),
      ],
    );
  }

  Widget _card(BuildContext context, Map<String, dynamic> a, bool canEdit, Future<void> Function() reload) {
    final next = canEdit ? _next[a['status']] : null;
    final vehicle = [a['plate'], a['driver']].whereType<String>().join(' · ');
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text('${time(a['start'] as String?)} – ${time(a['end'] as String?)}', style: Theme.of(context).textTheme.titleMedium),
            Chip(label: Text(a['statusName'] as String), visualDensity: VisualDensity.compact),
            Text('Cửa ${a['door']} · ${a['inbound'] == true ? 'Nhận hàng' : 'Giao hàng'} · ${a['number']}'),
            if (a['partner'] != null) Text(a['partner'] as String),
            if (vehicle.isNotEmpty) Text(vehicle),
            if (next != null)
              Align(
                alignment: Alignment.centerRight,
                child: FilledButton.tonal(onPressed: () => _act(a['id'] as num, next.$1, reload), child: Text(next.$2)),
              ),
          ],
        ),
      ),
    );
  }
}
