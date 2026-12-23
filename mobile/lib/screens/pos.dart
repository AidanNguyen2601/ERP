import 'dart:convert';
import 'dart:math';

import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';
import 'scanner.dart';

/// Làm tròn giống máy chủ (.NET Math.Round: nửa về số chẵn) để tổng tiền tính tại máy khớp khi đồng bộ.
double rnd(double x) {
  final f = x.floorToDouble();
  final d = x - f;
  if ((d - 0.5).abs() < 1e-9) return f % 2 == 0 ? f : f + 1;
  return x.roundToDouble();
}

/// Tiền chưa thuế lớn nhất n sao cho n + thuế(n) không vượt số tiền đã gồm thuế.
double netFromGross(double g, int r) {
  if (r == 0 || g <= 0) return max(0, g);
  double f(double n) => n + rnd(n * r / 100);
  var n = (g * 100 / (100 + r)).floorToDouble();
  while (f(n + 1) <= g) {
    n++;
  }
  while (n > 0 && f(n) > g) {
    n--;
  }
  return n;
}

/// Tổng tiền tính tại máy khi mất mạng: giá theo danh mục đã tải, tách thuế theo từng thuế suất như máy chủ.
({double gross, double vat, double total}) localTotals(List<({double amount, int rate})> lines, bool includeVat) {
  final groups = <int, double>{};
  for (final l in lines) {
    groups[l.rate] = (groups[l.rate] ?? 0) + l.amount;
  }
  double sub = 0, vat = 0;
  groups.forEach((r, g) {
    final net = includeVat ? netFromGross(g, r) : g;
    sub += net;
    vat += rnd(net * r / 100);
  });
  return (gross: lines.fold(0.0, (s, l) => s + l.amount), vat: vat, total: sub + vat);
}

/// Bán lẻ tại quầy trên máy cầm tay: chọn cửa hàng, giỏ hàng, thanh toán; mất mạng vẫn bán được (lưu lại, tự gửi khi có mạng, máy chủ không ghi trùng).
class PosScreen extends StatefulWidget {
  const PosScreen({super.key, required this.api});
  final Api api;

  @override
  State<PosScreen> createState() => _PosScreenState();
}

class _PosScreenState extends State<PosScreen> {
  static const _queueKey = 'pos-queue';
  List<dynamic> _stores = [];
  Map<String, dynamic>? _catalog;
  int? _storeId;
  bool _offline = false, _loading = true, _busy = false;
  String? _error;
  final Map<int, double> _cart = {};
  final _search = TextEditingController();
  final _searchFocus = FocusNode();

  @override
  void dispose() {
    _searchFocus.dispose();
    super.dispose();
  }
  final _phone = TextEditingController();
  final _points = TextEditingController();
  Map<String, dynamic>? _quote;
  List<Map<String, dynamic>> _queue = [];

  @override
  void initState() {
    super.initState();
    _start();
  }

  Future<void> _start() async {
    _queue = [for (final x in jsonDecode(await widget.api.readLocal(_queueKey) ?? '[]') as List) Map<String, dynamic>.from(x as Map)];
    final saved = int.tryParse(await widget.api.readLocal('pos-store') ?? '');
    try {
      _stores = await widget.api.get('retail/stores') as List<dynamic>;
      _offline = false;
    } on ApiException catch (e) {
      if (e.status != 0) {
        setState(() { _error = e.message; _loading = false; });
        return;
      }
      _offline = true;
    }
    final ids = _stores.map((s) => (s as Map)['id'] as int).toList();
    await _openStore(saved != null && (ids.isEmpty || ids.contains(saved)) ? saved : (ids.isNotEmpty ? ids.first : null));
    _sync();
  }

  Future<void> _openStore(int? id) async {
    setState(() { _loading = true; _storeId = id; _cart.clear(); _quote = null; });
    if (id == null) {
      setState(() => _loading = false);
      return;
    }
    await widget.api.writeLocal('pos-store', '$id');
    try {
      final c = Map<String, dynamic>.from(await widget.api.get('retail/$id/catalog') as Map);
      await widget.api.writeLocal('pos-catalog-$id', jsonEncode(c));
      _catalog = c;
      _offline = false;
    } on ApiException catch (e) {
      if (e.status != 0) {
        _error = e.message;
      } else {
        _offline = true;
        final cached = await widget.api.readLocal('pos-catalog-$id');
        _catalog = cached == null ? null : Map<String, dynamic>.from(jsonDecode(cached) as Map);
        if (_catalog == null) _error = 'Mất mạng và máy chưa tải danh mục của cửa hàng này.';
      }
    }
    if (mounted) setState(() => _loading = false);
  }

  Future<void> _refreshCatalog() async {
    try {
      final c = Map<String, dynamic>.from(await widget.api.get('retail/$_storeId/catalog') as Map);
      await widget.api.writeLocal('pos-catalog-$_storeId', jsonEncode(c));
      if (mounted) setState(() => _catalog = c);
    } on ApiException catch (_) {
      // giữ danh mục đang có
    }
  }

  List<Map<String, dynamic>> get _items => [for (final i in (_catalog?['items'] as List? ?? [])) Map<String, dynamic>.from(i as Map)];
  Map<String, dynamic>? _item(int id) => _items.where((i) => i['id'] == id).firstOrNull;
  bool get _includeVat => (_catalog?['store'] as Map?)?['includeVat'] == true;
  int? get _shiftId => _catalog?['shiftId'] as int?;

  void _add(int id, [double q = 1]) {
    setState(() => _cart[id] = (_cart[id] ?? 0) + q);
    _requote();
  }

  void _scan(String code) {
    final v = code.trim().toLowerCase();
    if (v.isEmpty) return;
    final hit = _items.where((i) => '${i['barcode'] ?? ''}'.toLowerCase() == v || '${i['code']}'.toLowerCase() == v).firstOrNull;
    if (hit != null) {
      _add(hit['id'] as int);
      _search.clear();
    } else {
      toast(context, 'Không tìm thấy hàng có mã $code.', error: true);
      _search.clear();
    }
    setState(() {});
    _searchFocus.requestFocus();   // giữ con trỏ ở ô quét cho lần quét tiếp theo (máy quét cầm tay gõ như bàn phím)
  }

  Map<String, dynamic> _local() {
    final lines = [
      for (final e in _cart.entries.where((e) => e.value > 0))
        if (_item(e.key) case final it?) (it: it, qty: e.value, amount: rnd(e.value * (it['price'] as num).toDouble())),
    ];
    final t = localTotals([for (final l in lines) (amount: l.amount, rate: l.it['vat'] as int)], _includeVat);
    return {
      'lines': [for (final l in lines) {'id': l.it['id'], 'code': l.it['code'], 'name': l.it['name'], 'qty': l.qty, 'price': l.it['price'], 'amount': l.amount}],
      'gross': t.gross, 'pointsDiscount': 0, 'vat': t.vat, 'total': t.total, 'local': true,
    };
  }

  Future<void> _requote() async {
    if (_cart.values.every((q) => q <= 0)) {
      setState(() => _quote = null);
      return;
    }
    if (_offline) {
      setState(() => _quote = _local());
      return;
    }
    try {
      final q = await widget.api.post('retail/$_storeId/quote', {
        'lines': [for (final e in _cart.entries) if (e.value > 0) {'itemId': e.key, 'quantity': e.value}],
        'phone': _phone.text, 'points': int.tryParse(_points.text) ?? 0,
      });
      if (mounted) setState(() => _quote = Map<String, dynamic>.from(q as Map));
    } on ApiException catch (e) {
      if (!mounted) return;
      if (e.status == 0) {
        setState(() { _offline = true; _quote = _local(); });
      } else {
        toast(context, e.message, error: true);
      }
    }
  }

  Future<void> _openShift() async {
    final c = TextEditingController(text: '0');
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Mở ca bán hàng'),
        content: TextField(controller: c, keyboardType: TextInputType.number, decoration: const InputDecoration(labelText: 'Tiền mặt đầu ca trong két')),
        actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Hủy')), FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Mở ca'))],
      ),
    );
    if (ok != true) return;
    try {
      final r = await widget.api.post('retail/$_storeId/open', {'openingCash': double.tryParse(c.text) ?? 0}) as Map;
      if (mounted) toast(context, r['message'] as String);
      await _openStore(_storeId);
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    }
  }

  Future<void> _pay() async {
    final q = _quote;
    if (q == null || _shiftId == null) return;
    final total = (q['total'] as num).toDouble();
    final cash = TextEditingController(text: total.toStringAsFixed(0)), card = TextEditingController(text: '0'), transfer = TextEditingController(text: '0');
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => StatefulBuilder(builder: (ctx, set) {
        double v(TextEditingController c) => double.tryParse(c.text) ?? 0;
        final due = total - v(card) - v(transfer);
        final change = v(cash) - due;
        final valid = v(card) + v(transfer) <= total && change >= 0;
        return AlertDialog(
          title: Text('Thu ${money(total)}'),
          content: Column(mainAxisSize: MainAxisSize.min, children: [
            TextField(controller: cash, keyboardType: TextInputType.number, onChanged: (_) => set(() {}), decoration: const InputDecoration(labelText: 'Khách đưa tiền mặt')),
            TextField(controller: card, keyboardType: TextInputType.number, onChanged: (_) => set(() {}), decoration: const InputDecoration(labelText: 'Quẹt thẻ')),
            TextField(controller: transfer, keyboardType: TextInputType.number, onChanged: (_) => set(() {}), decoration: const InputDecoration(labelText: 'Chuyển khoản / ví')),
            const SizedBox(height: 8),
            Text(change >= 0 ? 'Trả lại khách ${money(change)}' : 'Còn thiếu ${money(-change)}', style: TextStyle(color: change >= 0 ? AppColors.success : AppColors.danger)),
          ]),
          actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Hủy')), FilledButton(onPressed: valid ? () => Navigator.pop(ctx, true) : null, child: const Text('Thanh toán'))],
        );
      }),
    );
    if (ok != true || !mounted) return;
    setState(() => _busy = true);
    final ref = 'M$_storeId-${DateTime.now().millisecondsSinceEpoch.toRadixString(36)}${Random().nextInt(1 << 20).toRadixString(36)}';
    final body = <String, dynamic>{
      'shiftId': _shiftId, 'clientRef': ref, 'phone': _phone.text, 'points': _offline ? 0 : (int.tryParse(_points.text) ?? 0),
      'cash': double.tryParse(cash.text) ?? 0, 'card': double.tryParse(card.text) ?? 0, 'transfer': double.tryParse(transfer.text) ?? 0,
      'lines': [for (final e in _cart.entries) if (e.value > 0) {'itemId': e.key, 'qty': e.value, 'price': _offline ? (_item(e.key)?['price']) : null}],
      'offline': false, 'at': DateTime.now().toIso8601String().split('.').first,
    };
    Future<void> keep() async {
      body['offline'] = true;
      body['points'] = 0;
      body['lines'] = [for (final e in _cart.entries) if (e.value > 0) {'itemId': e.key, 'qty': e.value, 'price': _item(e.key)?['price']}];
      _queue.add({'body': body, 'total': total, 'error': null});
      await widget.api.writeLocal(_queueKey, jsonEncode(_queue));
      if (mounted) toast(context, 'Mất mạng: đã lưu hóa đơn $ref, sẽ tự gửi khi có mạng.');
      _done();
    }
    if (_offline) {
      await keep();
    } else {
      try {
        final r = await widget.api.post('retail/checkout', body) as Map;
        final change = (r['change'] as num?) ?? 0;
        _refreshCatalog();
        if (mounted) toast(context, 'Đã bán ${r['number']} · ${money(r['total'] as num)}${change > 0 ? ' · trả lại ${money(change)}' : ''}');
        _done();
      } on ApiException catch (e) {
        if (e.status == 0) {
          _offline = true;
          await keep();   // gửi lại sau với cùng mã: máy chủ không ghi trùng nếu lần trước đã tới nơi
        } else if (mounted) {
          toast(context, e.message, error: true);
        }
      }
    }
    if (mounted) setState(() => _busy = false);
  }

  void _done() {
    _cart.clear();
    _phone.clear();
    _points.clear();
    if (mounted) setState(() => _quote = null);
  }

  Future<void> _sync() async {
    var changed = false;
    for (final x in List<Map<String, dynamic>>.from(_queue)) {
      try {
        await widget.api.post('retail/checkout', x['body']);
        _queue.removeWhere((y) => (y['body'] as Map)['clientRef'] == (x['body'] as Map)['clientRef']);
        changed = true;
        _offline = false;
      } on ApiException catch (e) {
        if (e.status == 0) {
          _offline = true;
          break;
        }
        x['error'] = e.message;
        changed = true;
      }
    }
    if (changed) await widget.api.writeLocal(_queueKey, jsonEncode(_queue));
    if (changed && !_offline) _refreshCatalog();
    if (mounted) setState(() {});
  }

  @override
  Widget build(BuildContext context) {
    if (_loading) return const Center(child: CircularProgressIndicator());
    if (_error != null) return ListView(children: [Message(icon: Icons.error_outline, text: _error!)]);
    if (_storeId == null) return ListView(children: const [Message(icon: Icons.storefront_outlined, text: 'Chưa có cửa hàng bán lẻ.')]);
    final filter = _search.text.trim().toLowerCase();
    final items = _items.where((i) => filter.isEmpty || '${i['code']}'.toLowerCase().contains(filter) || '${i['name']}'.toLowerCase().contains(filter)).take(80).toList();
    final q = _quote;
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(12, 8, 12, 0),
          child: Row(children: [
            Expanded(
              child: DropdownButton<int>(
                isExpanded: true,
                value: _storeId,
                items: [
                  for (final s in _stores) DropdownMenuItem(value: (s as Map)['id'] as int, child: Text('${s['code']} · ${s['name']}')),
                  if (_stores.isEmpty) DropdownMenuItem(value: _storeId, child: Text('${(_catalog?['store'] as Map?)?['name'] ?? ''}')),
                ],
                onChanged: (v) => _openStore(v),
              ),
            ),
            const SizedBox(width: 8),
            Pill(_offline ? 'Mất mạng' : (_shiftId == null ? 'Chưa mở ca' : 'Ca ${_catalog?['shiftNumber'] ?? ''}'), color: _offline ? AppColors.danger : (_shiftId == null ? AppColors.warning : AppColors.success)),
          ]),
        ),
        if (_queue.isNotEmpty)
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 12),
            child: Row(children: [
              Expanded(child: Text('${_queue.length} hóa đơn chờ đồng bộ${_queue.any((x) => x['error'] != null) ? ' · có lỗi: ${_queue.firstWhere((x) => x['error'] != null)['error']}' : ''}', style: const TextStyle(color: AppColors.warning))),
              TextButton(onPressed: _sync, child: const Text('Gửi ngay')),
            ]),
          ),
        if (_shiftId == null && !_offline)
          Padding(padding: const EdgeInsets.all(12), child: FilledButton(onPressed: _openShift, child: const Text('Mở ca bán hàng')))
        else ...[
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 12),
            child: TextField(
              controller: _search,
              focusNode: _searchFocus,
              decoration: InputDecoration(
                prefixIcon: IconButton(icon: const Icon(Icons.qr_code_scanner), tooltip: 'Quét bằng camera', onPressed: () async { final c = await ScannerPage.scan(context); if (c != null && mounted) _scan(c); }),
                hintText: 'Quét mã vạch hoặc gõ mã / tên hàng',
              ),
              onChanged: (_) => setState(() {}),
              onSubmitted: _scan,
            ),
          ),
          Expanded(
            child: ListView.separated(
              itemCount: items.length,
              separatorBuilder: (_, _) => const Divider(height: 1),
              itemBuilder: (_, i) {
                final it = items[i];
                final id = it['id'] as int;
                final n = _cart[id] ?? 0;
                return ListTile(
                  dense: true,
                  title: Text('${it['name']}'),
                  subtitle: Text('${it['code']} · ${number(it['price'] as num)} · tồn ${number(it['stock'] as num)}'),
                  trailing: Row(mainAxisSize: MainAxisSize.min, children: [
                    IconButton(icon: const Icon(Icons.remove_circle_outline), onPressed: n > 0 ? () => _add(id, -1) : null),
                    SizedBox(width: 28, child: Text(number(n), textAlign: TextAlign.center)),
                    IconButton(icon: const Icon(Icons.add_circle_outline), onPressed: () => _add(id)),
                  ]),
                );
              },
            ),
          ),
          SoftCard(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Row(children: [
                Expanded(child: TextField(controller: _phone, keyboardType: TextInputType.phone, decoration: const InputDecoration(labelText: 'SĐT thành viên', isDense: true), onSubmitted: (_) => _requote())),
                const SizedBox(width: 8),
                SizedBox(width: 90, child: TextField(controller: _points, enabled: !_offline, keyboardType: TextInputType.number, decoration: const InputDecoration(labelText: 'Dùng điểm', isDense: true), onSubmitted: (_) => _requote())),
              ]),
              if (q?['member'] is Map) MetaLine(Icons.card_membership, '${q!['member']['name']} · ${number(q['member']['points'] as num)} điểm · tích thêm ${number(q['pointsEarned'] as num)}'),
              if (q?['local'] == true) const MetaLine(Icons.cloud_off, 'Tính theo giá đã tải; điểm thành viên được tích khi đồng bộ.'),
              const SizedBox(height: 6),
              Row(children: [
                Expanded(child: Text(q == null ? 'Giỏ hàng trống' : '${_includeVat ? 'Gồm' : 'Thuế'} VAT ${number(q['vat'] as num)}${(q['pointsDiscount'] as num) > 0 ? ' · giảm ${number(q['pointsDiscount'] as num)}' : ''}')),
                Text(q == null ? '' : money(q['total'] as num), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
              ]),
              const SizedBox(height: 6),
              Row(children: [
                TextButton(onPressed: _cart.isEmpty ? null : () { _done(); }, child: const Text('Xóa giỏ')),
                const Spacer(),
                FilledButton(onPressed: q == null || _busy ? null : _pay, child: Text(_busy ? 'Đang xử lý…' : 'Thanh toán')),
              ]),
            ]),
          ),
        ],
      ],
    );
  }
}
