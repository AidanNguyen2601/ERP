import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../widgets.dart';

class TodayScreen extends StatelessWidget {
  const TodayScreen({super.key, required this.api, required this.onOpen});
  final Api api;
  final void Function(String tab) onOpen;

  /// Việc nào mở được ngay trong ứng dụng.
  static const _tabs = {
    'approvals': 'approvals',
    'expense-approve': 'approvals',
    'low-stock': 'stock',
    'dock': 'dock',
    'safety': 'safety',
  };

  VoidCallback? _action(String key) {
    final tab = _tabs[key];
    return tab != null && api.me!.can(tab) ? () => onOpen(tab) : null;
  }

  @override
  Widget build(BuildContext context) {
    return Loader<List<dynamic>>(
      load: () async => await api.get('today') as List<dynamic>,
      builder: (context, tasks, _) {
        if (tasks.isEmpty) {
          return const [Message(icon: Icons.celebration_outlined, text: 'Không có việc cần xử lý hôm nay.')];
        }
        final scheme = Theme.of(context).colorScheme;
        return [
          for (final t in tasks)
            Card(
              child: ListTile(
                leading: CircleAvatar(
                  backgroundColor: switch (t['level']) { 'danger' => scheme.error, 'warning' => Colors.orange, _ => scheme.primary },
                  foregroundColor: Colors.white,
                  child: Text('${t['count']}'),
                ),
                title: Text(t['title'] as String),
                trailing: _action(t['key'] as String) != null ? const Icon(Icons.chevron_right) : null,
                onTap: _action(t['key'] as String),
              ),
            ),
        ];
      },
    );
  }
}
