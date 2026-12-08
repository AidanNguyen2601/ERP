import 'package:material_ui/material_ui.dart';

import 'api.dart';
import 'screens/home.dart';
import 'screens/login.dart';

void main() => runApp(ErpApp(api: Api()));

class ErpApp extends StatefulWidget {
  const ErpApp({super.key, required this.api});
  final Api api;

  @override
  State<ErpApp> createState() => _ErpAppState();
}

class _ErpAppState extends State<ErpApp> {
  final _navigator = GlobalKey<NavigatorState>();

  @override
  void initState() {
    super.initState();
    widget.api.addListener(_onSessionChanged);
    widget.api.restore();
  }

  @override
  void dispose() {
    widget.api.removeListener(_onSessionChanged);
    super.dispose();
  }

  void _onSessionChanged() {
    // Hết phiên: đóng mọi hộp thoại / trang đang mở để về màn hình đăng nhập.
    if (!widget.api.signedIn) _navigator.currentState?.popUntil((route) => route.isFirst);
  }

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'ERP Mobile',
      navigatorKey: _navigator,
      debugShowCheckedModeBanner: false,
      theme: ThemeData(colorSchemeSeed: const Color(0xFF1D4ED8)),
      locale: const Locale('vi'),
      supportedLocales: const [Locale('vi')],
      localizationsDelegates: GlobalMaterialLocalizations.delegates,
      home: ListenableBuilder(
        listenable: widget.api,
        builder: (context, _) {
          if (!widget.api.ready) return const Scaffold(body: Center(child: CircularProgressIndicator()));
          return widget.api.signedIn ? HomeScreen(api: widget.api) : LoginScreen(api: widget.api);
        },
      ),
    );
  }
}
