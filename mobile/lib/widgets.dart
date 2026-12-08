import 'package:material_ui/material_ui.dart';

import 'theme.dart';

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
    ..showSnackBar(SnackBar(content: Text(message), backgroundColor: error ? Theme.of(context).colorScheme.error : null));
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
                Center(
                  child: FilledButton.tonal(onPressed: _reload, child: const Text('Thử lại')),
                ),
              ]
            : widget.builder(context, snapshot.data as T, _reload);
        return RefreshIndicator(
          onRefresh: _reload,
          child: ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.fromLTRB(16, 12, 16, 16),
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
    child: Column(
      children: [
        IconBadge(icon: icon, color: AppColors.accent, size: 72),
        const SizedBox(height: 12),
        Text(
          text,
          textAlign: TextAlign.center,
          style: const TextStyle(color: AppColors.muted, fontSize: 15),
        ),
      ],
    ),
  );
}

/// Thẻ nội dung: nền trắng, viền mảnh; có thể thêm vạch màu bên trái.
class SoftCard extends StatelessWidget {
  const SoftCard({super.key, required this.child, this.onTap, this.stripe, this.padding = const EdgeInsets.all(14)});
  final Widget child;
  final VoidCallback? onTap;
  final Color? stripe;
  final EdgeInsetsGeometry padding;

  @override
  Widget build(BuildContext context) {
    final content = Padding(padding: padding, child: child);
    return Padding(
      padding: const EdgeInsets.only(bottom: 10),
      child: Material(
        color: Colors.white,
        clipBehavior: Clip.antiAlias,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(16),
          side: const BorderSide(color: AppColors.border),
        ),
        child: InkWell(
          onTap: onTap,
          child: stripe == null
              ? content
              : DecoratedBox(
                  decoration: BoxDecoration(
                    border: Border(left: BorderSide(color: stripe!, width: 4)),
                  ),
                  child: content,
                ),
        ),
      ),
    );
  }
}

/// Biểu tượng trên nền màu nhạt.
class IconBadge extends StatelessWidget {
  const IconBadge({super.key, required this.icon, required this.color, this.size = 44});
  final IconData icon;
  final Color color;
  final double size;

  @override
  Widget build(BuildContext context) => Container(
    width: size,
    height: size,
    decoration: BoxDecoration(color: color.withValues(alpha: 0.12), borderRadius: BorderRadius.circular(size * 0.3)),
    child: Icon(icon, color: color, size: size * 0.52),
  );
}

/// Nhãn nhỏ dạng viên thuốc (trạng thái, mức độ).
class Pill extends StatelessWidget {
  const Pill(this.text, {super.key, required this.color});
  final String text;
  final Color color;

  @override
  Widget build(BuildContext context) => Container(
    padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
    decoration: BoxDecoration(color: color.withValues(alpha: 0.12), borderRadius: BorderRadius.circular(99)),
    child: Text(
      text,
      style: TextStyle(color: color, fontSize: 12, fontWeight: FontWeight.w600),
    ),
  );
}

/// Dòng thông tin phụ có biểu tượng nhỏ phía trước.
class MetaLine extends StatelessWidget {
  const MetaLine(this.icon, this.text, {super.key});
  final IconData icon;
  final String text;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.only(top: 6),
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Icon(icon, size: 16, color: AppColors.muted),
        const SizedBox(width: 6),
        Expanded(
          child: Text(text, style: const TextStyle(color: AppColors.muted, fontSize: 13.5)),
        ),
      ],
    ),
  );
}

class SectionTitle extends StatelessWidget {
  const SectionTitle(this.text, {super.key});
  final String text;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.fromLTRB(4, 8, 4, 10),
    child: Text(
      text,
      style: const TextStyle(color: AppColors.muted, fontSize: 13, fontWeight: FontWeight.w700, letterSpacing: 0.4),
    ),
  );
}
