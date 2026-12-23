import 'package:material_ui/material_ui.dart';

import '../api.dart';
import 'approvals.dart';
import 'delivery.dart';
import 'route.dart';
import 'pos.dart';
import 'tpl.dart';
import 'dock.dart';
import 'safety.dart';
import 'timesheet.dart';
import 'stock.dart';
import 'today.dart';

class _Tab {
  const _Tab(this.key, this.label, this.icon, this.build);
  final String key;
  final String label;
  final IconData icon;
  final Widget Function() build;
}

/// Khung chính: chỉ hiện các mục người dùng có quyền.
class HomeScreen extends StatefulWidget {
  const HomeScreen({super.key, required this.api});
  final Api api;

  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends State<HomeScreen> {
  String _current = 'today';

  void _open(String tab) => setState(() => _current = tab);

  @override
  Widget build(BuildContext context) {
    final api = widget.api;
    final me = api.me!;
    final tabs = [
      _Tab('today', 'Hôm nay', Icons.today, () => TodayScreen(api: api, onOpen: _open)),
      if (me.can('approvals')) _Tab('approvals', 'Duyệt', Icons.task_alt, () => ApprovalsScreen(api: api)),
      if (me.can('stock')) _Tab('stock', 'Tồn kho', Icons.inventory_2_outlined, () => StockScreen(api: api)),
      if (me.can('dock')) _Tab('dock', 'Cửa kho', Icons.local_shipping_outlined, () => DockScreen(api: api)),
      if (me.can('safety')) _Tab('safety', 'An toàn', Icons.health_and_safety_outlined, () => SafetyScreen(api: api)),
      if (me.can('logistics')) _Tab('delivery', 'Giao hàng', Icons.local_shipping, () => DeliveryScreen(api: api)),
      if (me.can('distribution')) _Tab('route', 'Tuyến', Icons.alt_route, () => RouteScreen(api: api)),
      if (me.can('retail')) _Tab('pos', 'Bán lẻ', Icons.point_of_sale, () => PosScreen(api: api)),
      if (me.can('tpl')) _Tab('tpl', 'Kho 3PL', Icons.inventory_outlined, () => TplScreen(api: api)),
      if (me.can('timesheet')) _Tab('timesheet', 'Chấm giờ', Icons.timer_outlined, () => TimesheetScreen(api: api)),
    ];
    var index = tabs.indexWhere((t) => t.key == _current);
    if (index < 0) index = 0;

    return Scaffold(
      appBar: AppBar(
        title: Text(tabs[index].label),
        actions: [
          PopupMenuButton<String>(
            tooltip: 'Tài khoản',
            position: PopupMenuPosition.under,
            icon: CircleAvatar(
              radius: 17,
              backgroundColor: Colors.white.withValues(alpha: 0.18),
              child: Text(
                me.fullName.trim().isEmpty ? '?' : me.fullName.trim().characters.first.toUpperCase(),
                style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w700),
              ),
            ),
            onSelected: (_) => api.logout(),
            itemBuilder: (context) => [
              PopupMenuItem(enabled: false, child: Text('${me.fullName}\n${me.username} · ${me.role}')),
              const PopupMenuItem(
                value: 'logout',
                child: Row(children: [Icon(Icons.logout, size: 20), SizedBox(width: 10), Text('Đăng xuất')]),
              ),
            ],
          ),
          const SizedBox(width: 6),
        ],
      ),
      body: KeyedSubtree(key: ValueKey(tabs[index].key), child: tabs[index].build()),
      bottomNavigationBar: tabs.length < 2
          ? null
          : NavigationBar(
              selectedIndex: index,
              labelBehavior: tabs.length > 5 ? NavigationDestinationLabelBehavior.onlyShowSelected : NavigationDestinationLabelBehavior.alwaysShow,
              onDestinationSelected: (i) => _open(tabs[i].key),
              destinations: [for (final t in tabs) NavigationDestination(icon: Icon(t.icon), label: t.label)],
            ),
    );
  }
}
