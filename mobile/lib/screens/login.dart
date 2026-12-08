import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';

class LoginScreen extends StatefulWidget {
  const LoginScreen({super.key, required this.api});
  final Api api;

  @override
  State<LoginScreen> createState() => _LoginScreenState();
}

class _LoginScreenState extends State<LoginScreen> {
  late final _server = TextEditingController(text: widget.api.server);
  final _username = TextEditingController();
  final _password = TextEditingController();
  final _code = TextEditingController();
  bool _needCode = false;
  bool _busy = false;
  bool _showPassword = false;
  String? _error;

  @override
  void dispose() {
    _server.dispose();
    _username.dispose();
    _password.dispose();
    _code.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (_busy) return;
    if (_username.text.trim().isEmpty || _password.text.isEmpty) {
      setState(() => _error = 'Nhập tên đăng nhập và mật khẩu.');
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await widget.api.login(_server.text, _username.text, _password.text, _needCode ? _code.text : null);
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() {
        _error = e.message;
        _needCode = _needCode || e.needTwoFactor;
      });
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      body: DecoratedBox(
        decoration: const BoxDecoration(gradient: AppColors.header),
        child: SafeArea(
          child: Center(
            child: SingleChildScrollView(
              padding: const EdgeInsets.all(20),
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: 420),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [_brand(), const SizedBox(height: 24), _formCard()],
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }

  Widget _brand() => Column(
    children: [
      Container(
        width: 76,
        height: 76,
        decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(22)),
        child: const Icon(Icons.inventory_2_rounded, size: 42, color: AppColors.accent),
      ),
      const SizedBox(height: 14),
      const Text(
        'ERP Mobile',
        style: TextStyle(color: Colors.white, fontSize: 26, fontWeight: FontWeight.w700),
      ),
      const SizedBox(height: 4),
      const Text(
        'Việc cần làm, phê duyệt và kho trong tầm tay',
        textAlign: TextAlign.center,
        style: TextStyle(color: Colors.white70),
      ),
    ],
  );

  Widget _formCard() => Material(
    color: Colors.white,
    borderRadius: BorderRadius.circular(22),
    child: Padding(
      padding: const EdgeInsets.fromLTRB(18, 22, 18, 10),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          TextField(
            key: const Key('username'),
            controller: _username,
            textInputAction: TextInputAction.next,
            autocorrect: false,
            decoration: const InputDecoration(labelText: 'Tên đăng nhập', prefixIcon: Icon(Icons.person_outline)),
          ),
          const SizedBox(height: 14),
          TextField(
            key: const Key('password'),
            controller: _password,
            obscureText: !_showPassword,
            onSubmitted: (_) => _submit(),
            decoration: InputDecoration(
              labelText: 'Mật khẩu',
              prefixIcon: const Icon(Icons.lock_outline),
              suffixIcon: IconButton(
                icon: Icon(_showPassword ? Icons.visibility_off_outlined : Icons.visibility_outlined),
                onPressed: () => setState(() => _showPassword = !_showPassword),
              ),
            ),
          ),
          if (_needCode) ...[
            const SizedBox(height: 14),
            TextField(
              controller: _code,
              keyboardType: TextInputType.number,
              onSubmitted: (_) => _submit(),
              decoration: const InputDecoration(labelText: 'Mã xác thực 6 số', prefixIcon: Icon(Icons.shield_outlined)),
            ),
          ],
          if (_error != null) ...[
            const SizedBox(height: 12),
            Container(
              padding: const EdgeInsets.all(10),
              decoration: BoxDecoration(color: AppColors.danger.withValues(alpha: 0.1), borderRadius: BorderRadius.circular(10)),
              child: Text(_error!, style: const TextStyle(color: AppColors.danger)),
            ),
          ],
          const SizedBox(height: 18),
          FilledButton(
            key: const Key('login'),
            onPressed: _busy ? null : _submit,
            child: _busy
                ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2))
                : const Text('Đăng nhập'),
          ),
          ExpansionTile(
            leading: const Icon(Icons.dns_outlined, size: 20, color: AppColors.muted),
            title: const Text('Máy chủ', style: TextStyle(fontSize: 14, color: AppColors.muted)),
            tilePadding: const EdgeInsets.symmetric(horizontal: 4),
            shape: const Border(),
            collapsedShape: const Border(),
            childrenPadding: const EdgeInsets.only(top: 6, bottom: 10),
            children: [
              TextField(
                controller: _server,
                keyboardType: TextInputType.url,
                autocorrect: false,
                decoration: const InputDecoration(labelText: 'Địa chỉ ERP'),
              ),
            ],
          ),
        ],
      ),
    ),
  );
}
