import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';

/// Bán hàng theo tuyến: lịch viếng thăm trong ngày, ghi giờ đến, lên đơn tại cửa hàng (giá và khuyến mại tự tính) hoặc ghi lý do không đặt.
class RouteScreen extends StatefulWidget {
  const RouteScreen({super.key, required this.api});
  final Api api;

  @override
  State<RouteScreen> createState() => _RouteScreenState();
}

class _RouteScreenState extends State<RouteScreen> {
  int _version = 0;
  void _refresh() => setState(() => _version++);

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

  Future<void> _result(Map<String, dynamic> v, String code, String title) async {
    final note = await _askNote(context, title, required: code == 'NoOrder');
    if (note == null || !mounted) return;
    // Mã số khớp enum VisitResult của máy chủ: NoOrder = 4, Closed = 5.
    await _send('route/${v['id']}/result', {'result': code == 'NoOrder' ? 4 : 5, 'note': note});
  }

  Future<void> _order(Map<String, dynamic> v) async {
    final done = await Navigator.of(context).push<bool>(MaterialPageRoute(builder: (_) => _OrderPage(api: widget.api, visit: v)));
    if (done == true) _refresh();
  }

  @override
  Widget build(BuildContext context) {
    return Loader<List<dynamic>>(
      key: ValueKey(_version),
      load: () async => await widget.api.get('route') as List<dynamic>,
      builder: (context, list, _) {
        if (list.isEmpty) return const [Message(icon: Icons.alt_route, text: 'Hôm nay bạn không có lịch viếng thăm.')];
        return [for (final v in list) _visit(v as Map<String, dynamic>)];
      },
    );
  }

  Widget _visit(Map<String, dynamic> v) {
    final code = v['resultCode'] as String;
    final color = code == 'Ordered' ? AppColors.success : (code == 'Planned' ? AppColors.muted : AppColors.warning);
    return SoftCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              IconBadge(icon: Icons.storefront_outlined, color: AppColors.accent),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text('${v['sequence']}. ${v['customer'] ?? ''}', style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600)),
                    if (v['address'] != null) Text('${v['address']}', style: const TextStyle(height: 1.3)),
                  ],
                ),
              ),
            ],
          ),
          if (v['phone'] != null) MetaLine(Icons.phone_outlined, '${v['phone']}'),
          if (v['order'] != null) MetaLine(Icons.receipt_long_outlined, 'Đơn ${v['order']} · ${number(v['orderTotal'] as num)}'),
          if (v['note'] != null) MetaLine(Icons.notes_outlined, '${v['note']}'),
          const SizedBox(height: 8),
          Pill(v['result'] as String, color: color),
          if (v['canAct'] == true) ...[
            const SizedBox(height: 8),
            Row(
              children: [
                if (v['canCheckIn'] == true) Expanded(child: OutlinedButton(onPressed: () => _send('route/${v['id']}/checkin', {}), child: const Text('Đến cửa hàng'))),
                if (v['canCheckIn'] == true) const SizedBox(width: 8),
                Expanded(child: FilledButton(onPressed: () => _order(v), child: const Text('Lên đơn'))),
              ],
            ),
            Row(
              mainAxisAlignment: MainAxisAlignment.end,
              children: [
                TextButton(onPressed: () => _result(v, 'NoOrder', 'Không đặt hàng'), child: const Text('Không đặt')),
                TextButton(onPressed: () => _result(v, 'Closed', 'Cửa hàng đóng cửa'), child: const Text('Đóng cửa')),
              ],
            ),
          ],
        ],
      ),
    );
  }
}

/// Chọn hàng và số lượng, xem trước giá kèm khuyến mại rồi gửi đơn.
class _OrderPage extends StatefulWidget {
  const _OrderPage({required this.api, required this.visit});
  final Api api;
  final Map<String, dynamic> visit;

  @override
  State<_OrderPage> createState() => _OrderPageState();
}

class _OrderPageState extends State<_OrderPage> {
  List<dynamic>? _items;
  String? _error;
  final Map<int, int> _qty = {};
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    widget.api.get('route/catalog').then((r) {
      if (mounted) setState(() => _items = r as List<dynamic>);
    }).catchError((Object e) {
      if (mounted) setState(() => _error = e is ApiException ? e.message : 'Không tải được danh mục hàng.');
    });
  }

  List<Map<String, int>> get _lines => [for (final e in _qty.entries) if (e.value > 0) {'itemId': e.key, 'quantity': e.value}];

  Future<void> _review() async {
    setState(() => _busy = true);
    try {
      final q = await widget.api.post('route/${widget.visit['id']}/quote', {'lines': _lines}) as Map;
      if (!mounted) return;
      final lines = q['lines'] as List;
      final ok = await showDialog<bool>(
        context: context,
        builder: (ctx) => AlertDialog(
          title: const Text('Xác nhận đơn hàng'),
          content: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                for (final l in lines)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 6),
                    child: Text('${l['itemName']} × ${number(l['quantity'] as num)}  →  ${number(l['amount'] as num)}${l['promo'] != null ? '\n   ${l['promo']}' : ''}'),
                  ),
                const Divider(),
                Text('Tổng chưa VAT: ${number(q['total'] as num)}', style: const TextStyle(fontWeight: FontWeight.w600)),
              ],
            ),
          ),
          actions: [
            TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Sửa')),
            FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Gửi đơn')),
          ],
        ),
      );
      if (ok != true || !mounted) return;
      final r = await widget.api.post('route/${widget.visit['id']}/order', {'lines': _lines}) as Map;
      if (!mounted) return;
      toast(context, (r['warning'] as String?) ?? r['message'] as String);
      Navigator.of(context).pop(true);
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final items = _items;
    return Scaffold(
      appBar: AppBar(title: Text('Đơn: ${widget.visit['customer'] ?? ''}')),
      body: _error != null
          ? Center(child: Text(_error!))
          : items == null
              ? const Center(child: CircularProgressIndicator())
              : ListView.separated(
                  padding: const EdgeInsets.only(bottom: 90),
                  itemCount: items.length,
                  separatorBuilder: (_, _) => const Divider(height: 1),
                  itemBuilder: (_, i) {
                    final it = items[i] as Map<String, dynamic>;
                    final id = it['id'] as int;
                    final q = _qty[id] ?? 0;
                    return ListTile(
                      title: Text('${it['name']}'),
                      subtitle: Text('${it['code']} · ${number(it['price'] as num)}/${it['unit']}'),
                      trailing: Row(
                        mainAxisSize: MainAxisSize.min,
                        children: [
                          IconButton(icon: const Icon(Icons.remove_circle_outline), onPressed: q > 0 ? () => setState(() => _qty[id] = q - 1) : null),
                          SizedBox(width: 28, child: Text('$q', textAlign: TextAlign.center)),
                          IconButton(icon: const Icon(Icons.add_circle_outline), onPressed: () => setState(() => _qty[id] = q + 1)),
                        ],
                      ),
                    );
                  },
                ),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: FilledButton(onPressed: _lines.isEmpty || _busy ? null : _review, child: Text(_busy ? 'Đang xử lý…' : 'Xem đơn và gửi')),
        ),
      ),
    );
  }
}

Future<String?> _askNote(BuildContext context, String title, {required bool required}) {
  final c = TextEditingController();
  return showDialog<String>(
    context: context,
    builder: (ctx) => StatefulBuilder(
      builder: (ctx, setState) => AlertDialog(
        title: Text(title),
        content: TextField(controller: c, onChanged: (_) => setState(() {}), decoration: InputDecoration(labelText: required ? 'Lý do (bắt buộc)' : 'Ghi chú')),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: const Text('Hủy')),
          FilledButton(onPressed: !required || c.text.trim().isNotEmpty ? () => Navigator.pop(ctx, c.text.trim()) : null, child: const Text('Gửi')),
        ],
      ),
    ),
  );
}
