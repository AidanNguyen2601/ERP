import 'dart:async';

import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../widgets.dart';

class StockScreen extends StatefulWidget {
  const StockScreen({super.key, required this.api});
  final Api api;

  @override
  State<StockScreen> createState() => _StockScreenState();
}

class _StockScreenState extends State<StockScreen> {
  String _query = '';
  Timer? _debounce;

  @override
  void dispose() {
    _debounce?.cancel();
    super.dispose();
  }

  void _search(String text) {
    _debounce?.cancel();
    _debounce = Timer(const Duration(milliseconds: 400), () => setState(() => _query = text.trim()));
  }

  @override
  Widget build(BuildContext context) {
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(12, 12, 12, 0),
          child: TextField(
            onChanged: _search,
            decoration: const InputDecoration(
              prefixIcon: Icon(Icons.search),
              hintText: 'Tìm theo mã hoặc tên hàng',
              border: OutlineInputBorder(),
            ),
          ),
        ),
        Expanded(
          child: Loader<List<dynamic>>(
            key: ValueKey(_query),
            load: () async => await widget.api.get('stock?q=${Uri.encodeQueryComponent(_query)}') as List<dynamic>,
            builder: (context, items, _) {
              if (items.isEmpty) return const [Message(icon: Icons.search_off, text: 'Không tìm thấy mặt hàng.')];
              return [
                for (final i in items) _ItemCard(item: i as Map<String, dynamic>),
                if (items.length >= 50)
                  const Padding(
                    padding: EdgeInsets.all(12),
                    child: Text('Hiện 50 mặt hàng đầu, hãy tìm cụ thể hơn.', textAlign: TextAlign.center),
                  ),
              ];
            },
          ),
        ),
      ],
    );
  }
}

class _ItemCard extends StatelessWidget {
  const _ItemCard({required this.item});
  final Map<String, dynamic> item;

  @override
  Widget build(BuildContext context) {
    final total = item['total'] as num;
    final min = item['minStock'] as num;
    return Card(
      child: ExpansionTile(
        shape: const Border(),
        title: Text(item['name'] as String),
        subtitle: Text(item['code'] as String),
        trailing: Text(
          '${number(total)} ${item['unit']}',
          // Đỏ khi dưới tồn tối thiểu.
          style: TextStyle(fontWeight: FontWeight.bold, color: min > 0 && total < min ? Theme.of(context).colorScheme.error : null),
        ),
        children: [
          for (final w in item['warehouses'] as List<dynamic>)
            ListTile(dense: true, title: Text(w['warehouse'] as String), trailing: Text(number(w['quantity'] as num))),
          if (min > 0) ListTile(dense: true, title: const Text('Tồn tối thiểu'), trailing: Text(number(min))),
        ],
      ),
    );
  }
}
