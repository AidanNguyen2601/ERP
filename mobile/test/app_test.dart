import 'dart:convert';

import 'package:erp_mobile/api.dart';
import 'package:erp_mobile/main.dart';
import 'package:erp_mobile/widgets.dart';
import 'package:material_ui/material_ui.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';

class MemoryStore implements Store {
  final values = <String, String>{};
  @override
  Future<String?> read(String key) async => values[key];
  @override
  Future<void> write(String key, String? value) async => value == null ? values.remove(key) : values[key] = value;
}

http.Response json(Object body, [int status = 200]) =>
    http.Response.bytes(utf8.encode(jsonEncode(body)), status, headers: {'content-type': 'application/json'});

MockClient server() => MockClient((request) async {
      switch (request.url.path) {
        case '/api/mobile/login':
          final body = jsonDecode(request.body) as Map;
          return body['password'] == 'dung' ? json({'accessToken': 'T'}) : json({'error': 'Sai mật khẩu'}, 401);
        case '/api/mobile/me':
          return json({'username': 'admin', 'fullName': 'Quản trị', 'role': 'Admin', 'features': {'approvals': true, 'stock': true}});
        case '/api/mobile/today':
          return json([{'key': 'approvals', 'title': 'Chứng từ chờ bạn duyệt', 'count': 3, 'level': 'warning'}]);
        default:
          return json({'error': 'hết phiên'}, 401);
      }
    });

void main() {
  test('định dạng số và ngày kiểu Việt Nam', () {
    expect(money(1234567), '1.234.567 đ');
    expect(number(-1500.5), '-1.500,50');
    expect(date('2026-12-08T09:30:00'), '08/12/2026');
    expect(time('2026-12-08T09:30:00'), '09:30');
  });

  testWidgets('đăng nhập, chỉ hiện mục được phép, hết phiên thì quay về đăng nhập', (tester) async {
    final store = MemoryStore();
    await tester.pumpWidget(ErpApp(api: Api(store: store, client: server())));
    await tester.pumpAndSettle();

    await tester.enterText(find.byKey(const Key('username')), 'admin');
    await tester.enterText(find.byKey(const Key('password')), 'sai');
    await tester.tap(find.byKey(const Key('login')));
    await tester.pumpAndSettle();
    expect(find.text('Sai mật khẩu'), findsOneWidget);

    await tester.enterText(find.byKey(const Key('password')), 'dung');
    await tester.tap(find.byKey(const Key('login')));
    await tester.pumpAndSettle();
    expect(find.text('Chứng từ chờ bạn duyệt'), findsOneWidget);
    expect(find.text('Tồn kho'), findsOneWidget);
    expect(find.text('Cửa kho'), findsNothing);
    expect(store.values['token'], 'T');

    // Máy chủ trả 401 ở trang duyệt → về đăng nhập, xóa token.
    await tester.tap(find.text('Duyệt'));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('login')), findsOneWidget);
    expect(store.values.containsKey('token'), isFalse);
  });
}
