import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;

/// Địa chỉ mặc định: máy ảo Android gọi về máy tính đang chạy ERP qua 10.0.2.2.
const defaultServer = String.fromEnvironment('ERP_URL', defaultValue: 'http://10.0.2.2:8130');

class ApiException implements Exception {
  ApiException(this.message, {this.status = 0, this.needTwoFactor = false});
  final String message;
  final int status;
  final bool needTwoFactor;
  @override
  String toString() => message;
}

/// Nơi lưu địa chỉ máy chủ và token (tách ra để thay bằng bộ nhớ tạm khi kiểm thử).
abstract class Store {
  Future<String?> read(String key);
  Future<void> write(String key, String? value);
}

class SecureStore implements Store {
  static const _storage = FlutterSecureStorage();
  @override
  Future<String?> read(String key) => _storage.read(key: key);
  @override
  Future<void> write(String key, String? value) => _storage.write(key: key, value: value);
}

class Me {
  Me(Map<String, dynamic> json)
    : username = json['username'] as String? ?? '',
      fullName = json['fullName'] as String? ?? '',
      role = json['role'] as String? ?? '',
      features = Map<String, dynamic>.from(json['features'] as Map? ?? {});
  final String username;
  final String fullName;
  final String role;
  final Map<String, dynamic> features;
  bool can(String feature) => features[feature] == true;
}

/// Gọi API /api/mobile của ERP; giữ phiên đăng nhập.
class Api extends ChangeNotifier {
  Api({Store? store, http.Client? client}) : _store = store ?? SecureStore(), _http = client ?? http.Client();

  final Store _store;
  final http.Client _http;
  String server = defaultServer;
  String? _token;
  Me? me;
  bool ready = false;

  bool get signedIn => _token != null && me != null;

  /// Khôi phục phiên đã lưu khi mở ứng dụng.
  Future<void> restore() async {
    try {
      server = await _store.read('server') ?? defaultServer;
      _token = await _store.read('token');
      if (_token != null) me = Me(await get('me') as Map<String, dynamic>);
    } catch (_) {
      // Không lấy lại được phiên (mất mạng, token hết hạn): quay về màn hình đăng nhập.
      _token = null;
      me = null;
    }
    ready = true;
    notifyListeners();
  }

  Future<void> login(String url, String username, String password, String? code) async {
    server = url.trim().replaceAll(RegExp(r'/+$'), '');
    _token = null;
    final result = await post('login', {'username': username.trim(), 'password': password, 'code': code}) as Map<String, dynamic>;
    _token = result['accessToken'] as String?;
    me = Me(await get('me') as Map<String, dynamic>);
    await _store.write('server', server);
    await _store.write('token', _token);
    notifyListeners();
  }

  Future<void> logout() async {
    _token = null;
    me = null;
    await _store.write('token', null);
    notifyListeners();
  }

  /// Lưu dữ liệu tại máy (danh mục bán lẻ, hóa đơn chờ đồng bộ khi mất mạng).
  Future<String?> readLocal(String key) => _store.read(key);
  Future<void> writeLocal(String key, String? value) => _store.write(key, value);

  Future<dynamic> get(String path) => _send('GET', path, null);
  Future<dynamic> post(String path, [Object? body]) => _send('POST', path, body);

  Future<dynamic> _send(String method, String path, Object? body) async {
    final uri = Uri.tryParse('$server/api/mobile/$path');
    if (uri == null || !uri.hasScheme || uri.host.isEmpty) {
      throw ApiException('Địa chỉ máy chủ không hợp lệ. Ví dụ: $defaultServer');
    }
    final request = http.Request(method, uri);
    request.headers['Accept'] = 'application/json';
    if (_token != null) request.headers['Authorization'] = 'Bearer $_token';
    if (body != null) {
      request.headers['Content-Type'] = 'application/json; charset=utf-8';
      request.body = jsonEncode(body);
    }

    final http.Response response;
    try {
      response = await http.Response.fromStream(await _http.send(request).timeout(const Duration(seconds: 20)))
          .timeout(const Duration(seconds: 20));
    } on TimeoutException {
      throw ApiException('Máy chủ phản hồi quá lâu.');
    } catch (_) {
      throw ApiException('Không kết nối được máy chủ $server.');
    }

    dynamic data;
    try {
      data = response.bodyBytes.isEmpty ? null : jsonDecode(utf8.decode(response.bodyBytes));
    } on FormatException {
      data = null;
    }
    if (response.statusCode >= 200 && response.statusCode < 300) return data;

    final error = data is Map ? data['error'] as String? : null;
    if (response.statusCode == 401 && path != 'login') {
      await logout();
      throw ApiException('Phiên đăng nhập đã hết, vui lòng đăng nhập lại.', status: 401);
    }
    throw ApiException(
      error ?? 'Máy chủ trả lỗi ${response.statusCode}.',
      status: response.statusCode,
      needTwoFactor: data is Map && data['needTwoFactor'] == true,
    );
  }
}
