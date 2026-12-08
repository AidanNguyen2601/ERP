import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';

class TodayScreen extends StatelessWidget {
  const TodayScreen({super.key, required this.api, required this.onOpen});
  final Api api;
  final void Function(String tab) onOpen;

  /// Việc nào mở được ngay trong ứng dụng.
  static const _tabs = {'approvals': 'approvals', 'expense-approve': 'approvals', 'low-stock': 'stock', 'dock': 'dock', 'safety': 'safety'};

  static const _icons = {
    'approvals': Icons.task_alt,
    'collect': Icons.phone_in_talk_outlined,
    'ar-due': Icons.south_west,
    'ap-due': Icons.north_east,
    'so-due': Icons.local_shipping_outlined,
    'po-late': Icons.shopping_cart_outlined,
    'low-stock': Icons.inventory_2_outlined,
    'draft-inv': Icons.receipt_long_outlined,
    'credit': Icons.credit_card_outlined,
    'crm-tasks': Icons.event_note_outlined,
    'quotes': Icons.request_quote_outlined,
    'prod-late': Icons.factory_outlined,
    'mes-delay': Icons.schedule,
    'complaints': Icons.feedback_outlined,
    'ncr': Icons.report_gmailerrorred,
    'maintenance': Icons.build_outlined,
    'expense-approve': Icons.receipt_outlined,
    'expense-pay': Icons.payments_outlined,
    'confirm': Icons.handshake_outlined,
    'safety': Icons.health_and_safety_outlined,
    'licenses': Icons.badge_outlined,
    'dock': Icons.warehouse_outlined,
  };

  VoidCallback? _action(String key) {
    final tab = _tabs[key];
    return tab != null && api.me!.can(tab) ? () => onOpen(tab) : null;
  }

  static Color _color(String level) => switch (level) {
    'danger' => AppColors.danger,
    'warning' => AppColors.warning,
    _ => AppColors.accent,
  };

  @override
  Widget build(BuildContext context) {
    return Loader<List<dynamic>>(
      load: () async => await api.get('today') as List<dynamic>,
      builder: (context, tasks, _) {
        final urgent = tasks.where((t) => t['level'] == 'danger').toList();
        final others = tasks.where((t) => t['level'] != 'danger').toList();
        return [
          _Summary(name: api.me!.fullName, urgent: urgent.length, others: others.length),
          if (tasks.isEmpty) const Message(icon: Icons.celebration_outlined, text: 'Không có việc cần xử lý hôm nay.'),
          if (urgent.isNotEmpty) const SectionTitle('CẦN XỬ LÝ NGAY'),
          for (final t in urgent) _task(t as Map<String, dynamic>),
          if (others.isNotEmpty) const SectionTitle('CẦN CHÚ Ý'),
          for (final t in others) _task(t as Map<String, dynamic>),
        ];
      },
    );
  }

  Widget _task(Map<String, dynamic> t) {
    final key = t['key'] as String;
    final color = _color(t['level'] as String);
    final action = _action(key);
    return SoftCard(
      onTap: action,
      padding: const EdgeInsets.all(12),
      child: Row(
        children: [
          IconBadge(icon: _icons[key] ?? Icons.notifications_none, color: color),
          const SizedBox(width: 12),
          Expanded(
            child: Text(t['title'] as String, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w500, height: 1.3)),
          ),
          const SizedBox(width: 8),
          Text(
            '${t['count']}',
            style: TextStyle(color: color, fontSize: 22, fontWeight: FontWeight.w700),
          ),
          SizedBox(width: 24, child: action == null ? null : const Icon(Icons.chevron_right, color: AppColors.muted)),
        ],
      ),
    );
  }
}

class _Summary extends StatelessWidget {
  const _Summary({required this.name, required this.urgent, required this.others});
  final String name;
  final int urgent;
  final int others;

  static const _weekdays = ['Thứ Hai', 'Thứ Ba', 'Thứ Tư', 'Thứ Năm', 'Thứ Sáu', 'Thứ Bảy', 'Chủ nhật'];

  @override
  Widget build(BuildContext context) {
    final now = DateTime.now();
    return Container(
      margin: const EdgeInsets.only(bottom: 8),
      padding: const EdgeInsets.all(18),
      decoration: BoxDecoration(gradient: AppColors.header, borderRadius: BorderRadius.circular(20)),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            'Xin chào, $name',
            style: const TextStyle(color: Colors.white, fontSize: 19, fontWeight: FontWeight.w700),
          ),
          const SizedBox(height: 2),
          Text('${_weekdays[now.weekday - 1]}, ${date(now.toIso8601String())}', style: const TextStyle(color: Colors.white70)),
          const SizedBox(height: 16),
          Row(
            children: [
              _stat('Việc khẩn', urgent, const Color(0xFFFFB4B4)),
              const SizedBox(width: 10),
              _stat('Cần chú ý', others, const Color(0xFFFFD98A)),
            ],
          ),
        ],
      ),
    );
  }

  Widget _stat(String label, int value, Color color) => Expanded(
    child: Container(
      padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
      decoration: BoxDecoration(color: Colors.white.withValues(alpha: 0.12), borderRadius: BorderRadius.circular(14)),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            '$value',
            style: TextStyle(color: color, fontSize: 26, fontWeight: FontWeight.w700),
          ),
          Text(label, style: const TextStyle(color: Colors.white70, fontSize: 13)),
        ],
      ),
    ),
  );
}
