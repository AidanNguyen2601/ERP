import 'package:material_ui/material_ui.dart';

String number(num value) {
  final negative = value < 0;
  final fixed = value.abs().toStringAsFixed(value == value.roundToDouble() ? 0 : 2).split('.');
  final grouped = fixed[0].replaceAllMapped(RegExp(r'\B(?=(\d{3})+(?!\d))'), (_) => '.');
  return '${negative ? '-' : ''}$grouped${fixed.length > 1 ? ',${fixed[1]}' : ''}';
}

String money(num value) => '${number(value.round())} đ';

String _two(int n) => n.toString().padLeft(2, '0');
String date(String? iso) {
  final d = iso == null ? null : DateTime.tryParse(iso);
  return d == null ? '' : '${_two(d.day)}/${_two(d.month)}/${d.year}';
}

String time(String? iso) {
  final d = iso == null ? null : DateTime.tryParse(iso);
  return d == null ? '' : '${_two(d.hour)}:${_two(d.minute)}';
}

void toast(BuildContext context, String message, {bool error = false}) {
  ScaffoldMessenger.of(context)
    ..hideCurrentSnackBar()
    ..showSnackBar(SnackBar(
      content: Text(message),
      backgroundColor: error ? Theme.of(context).colorScheme.error : null,
    ));
}

/// Tải dữ liệu, hiện vòng chờ / lỗi / nội dung, kéo xuống để tải lại.
class Loader<T> extends StatefulWidget {
  const Loader({super.key, required this.load, required this.builder});
  final Future<T> Function() load;
  final List<Widget> Function(BuildContext context, T data, Future<void> Function() reload) builder;

  @override
  State<Loader<T>> createState() => _LoaderState<T>();
}

class _LoaderState<T> extends State<Loader<T>> {
  late Future<T> _future = widget.load();

  Future<void> _reload() async {
    final next = widget.load();
    setState(() {
      _future = next;
    });
    try {
      await next;
    } catch (_) {
      // Lỗi được hiển thị bởi FutureBuilder.
    }
  }

  @override
  Widget build(BuildContext context) {
    return FutureBuilder<T>(
      future: _future,
      builder: (context, snapshot) {
        if (snapshot.connectionState != ConnectionState.done) {
          return const Center(child: CircularProgressIndicator());
        }
        final children = snapshot.hasError
            ? [
                Message(icon: Icons.cloud_off, text: '${snapshot.error}'),
                Center(child: FilledButton.tonal(onPressed: _reload, child: const Text('Thử lại'))),
              ]
            : widget.builder(context, snapshot.data as T, _reload);
        return RefreshIndicator(
          onRefresh: _reload,
          child: ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.all(12),
            children: children,
          ),
        );
      },
    );
  }
}

class Message extends StatelessWidget {
  const Message({super.key, required this.icon, required this.text});
  final IconData icon;
  final String text;

  @override
  Widget build(BuildContext context) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 48, horizontal: 24),
        child: Column(children: [
          Icon(icon, size: 48, color: Theme.of(context).colorScheme.outline),
          const SizedBox(height: 12),
          Text(text, textAlign: TextAlign.center),
        ]),
      );
}
