import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';
import 'scanner.dart';

/// Kho 3PL: thủ kho thực hiện lệnh nhập / xuất của chủ hàng, quét mã từng kiện rồi hoàn thành lệnh.
class TplScreen extends StatefulWidget {
  const TplScreen({super.key, required this.api});
  final Api api;

  @override
  State<TplScreen> createState() => _TplScreenState();
}

class _TplScreenState extends State<TplScreen> {
  int _version = 0;

  @override
  Widget build(BuildContext context) {
    return Loader<List<dynamic>>(
      key: ValueKey(_version),
      load: () async => await widget.api.get('tpl/orders') as List<dynamic>,
      builder: (context, list, _) {
        if (list.isEmpty) return const [Message(icon: Icons.inventory_outlined, text: 'Không có lệnh kho 3PL đang chờ thực hiện.')];
        return [
          for (final x in list.cast<Map>())
            SoftCard(
              child: InkWell(
                onTap: () async {
                  await Navigator.of(context).push(MaterialPageRoute(builder: (_) => TplOrderPage(api: widget.api, id: x['id'] as int)));
                  setState(() => _version++);
                },
                child: Row(children: [
                  IconBadge(icon: x['isIn'] == true ? Icons.move_to_inbox_outlined : Icons.outbox_outlined, color: AppColors.accent),
                  const SizedBox(width: 12),
                  Expanded(
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      Text('${x['number']} · ${x['kind']}', style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600)),
                      Text('${x['owner'] ?? ''}${x['ref'] == null ? '' : ' · ${x['ref']}'}'),
                    ]),
                  ),
                  Pill('${number(x['scanned'] as num)} / ${number(x['quantity'] as num)}', color: AppColors.warning),
                ]),
              ),
            ),
        ];
      },
    );
  }
}

class TplOrderPage extends StatefulWidget {
  const TplOrderPage({super.key, required this.api, required this.id});
  final Api api;
  final int id;

  @override
  State<TplOrderPage> createState() => _TplOrderPageState();
}

class _TplOrderPageState extends State<TplOrderPage> {
  Map<String, dynamic>? _order;
  final _code = TextEditingController();
  final _focus = FocusNode();

  @override
  void dispose() {
    _focus.dispose();
    super.dispose();
  }
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final o = Map<String, dynamic>.from(await widget.api.get('tpl/orders/${widget.id}') as Map);
      if (mounted) setState(() => _order = o);
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    }
  }

  Future<void> _scan(String code) async {
    if (code.trim().isEmpty) return;
    try {
      final r = await widget.api.post('tpl/orders/${widget.id}/scan', {'code': code.trim(), 'quantity': 1}) as Map;
      if (!mounted) return;
      toast(context, r['message'] as String);
      _code.clear();
      await _load();
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
      _code.clear();
    } finally {
      if (mounted) _focus.requestFocus();   // giữ con trỏ ở ô quét cho lần quét tiếp theo (máy quét cầm tay gõ như bàn phím)
    }
  }

  Future<void> _complete(bool useScanned) async {
    setState(() => _busy = true);
    try {
      final r = await widget.api.post('tpl/orders/${widget.id}/complete', {'useScanned': useScanned}) as Map;
      if (!mounted) return;
      toast(context, r['message'] as String);
      Navigator.of(context).pop();
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final o = _order;
    return Scaffold(
      appBar: AppBar(title: Text(o == null ? 'Lệnh kho' : '${o['number']} · ${o['kind']}')),
      body: o == null
          ? const Center(child: CircularProgressIndicator())
          : Column(children: [
              if (o['open'] == true)
                Padding(
                  padding: const EdgeInsets.all(12),
                  child: TextField(
                    controller: _code,
                    focusNode: _focus,
                    autofocus: true,
                    decoration: InputDecoration(
                      hintText: 'Quét mã vạch / gõ mã hàng',
                      prefixIcon: IconButton(icon: const Icon(Icons.qr_code_scanner), tooltip: 'Quét bằng camera', onPressed: () async { final c = await ScannerPage.scan(context); if (c != null && mounted) _scan(c); }),
                    ),
                    onSubmitted: _scan,
                  ),
                ),
              Expanded(
                child: ListView(children: [
                  for (final l in (o['lines'] as List))
                    ListTile(
                      title: Text('${l['sku']} · ${l['name']}'),
                      subtitle: Text([if (l['lotNo'] != null) 'Lô ${l['lotNo']}', if (l['expiryDate'] != null) 'HSD ${date(l['expiryDate'] as String)}', if (l['bin'] != null) 'Vị trí ${l['bin']}'].join(' · ')),
                      trailing: Text('${number(l['scanned'] as num)} / ${number(l['quantity'] as num)}',
                          style: TextStyle(fontWeight: FontWeight.w700, color: (l['scanned'] as num) >= (l['quantity'] as num) ? AppColors.success : null)),
                    ),
                ]),
              ),
              if (o['open'] == true)
                SafeArea(
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Row(children: [
                      Expanded(child: OutlinedButton(onPressed: _busy ? null : () => _complete(false), child: const Text('Theo số trên lệnh'))),
                      const SizedBox(width: 8),
                      Expanded(child: FilledButton(onPressed: _busy ? null : () => _complete(true), child: const Text('Hoàn thành theo số đã quét'))),
                    ]),
                  ),
                ),
            ]),
    );
  }
}
