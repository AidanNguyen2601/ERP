import 'dart:convert';

import 'package:erp_mobile/api.dart';
import 'package:erp_mobile/screens/pos.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:material_ui/material_ui.dart';

class MemoryStore implements Store {
  final values = <String, String>{};
  @override
  Future<String?> read(String key) async => values[key];
  @override
  Future<void> write(String key, String? value) async => value == null ? values.remove(key) : values[key] = value;
}

http.Response json(Object body, [int status = 200]) =>
    http.Response.bytes(utf8.encode(jsonEncode(body)), status, headers: {'content-type': 'application/json'});

void main() {
  testWidgets('bán tại quầy: trực tuyến, mất mạng lưu hàng đợi, có mạng gửi lại', (tester) async {
    var online = true;
    final checkouts = <Map<String, dynamic>>[];
    final client = MockClient((r) async {
      if (!online) throw http.ClientException('mất mạng');
      switch (r.url.path) {
        case '/api/mobile/retail/stores':
          return json([{'id': 1, 'code': 'CH1', 'name': 'Quầy 1', 'includeVat': true, 'shift': {'id': 7}}]);
        case '/api/mobile/retail/1/catalog':
          return json({'store': {'id': 1, 'name': 'Quầy 1', 'includeVat': true}, 'shiftId': 7, 'shiftNumber': 'CA1',
            'items': [{'id': 10, 'code': 'NUOC', 'name': 'Nước suối', 'unit': 'Chai', 'barcode': '893', 'price': 5500, 'vat': 10, 'stock': 50}]});
        case '/api/mobile/retail/1/quote':
          final q = (jsonDecode(r.body)['lines'] as List).first['quantity'] as num;
          return json({'lines': [], 'member': null, 'gross': 5500 * q, 'pointsDiscount': 0, 'vat': 500 * q, 'total': 5500 * q, 'pointsEarned': 0});
        case '/api/mobile/retail/checkout':
          final b = Map<String, dynamic>.from(jsonDecode(r.body) as Map);
          checkouts.add(b);
          return json({'id': checkouts.length, 'number': 'BL${checkouts.length}', 'total': 11000, 'change': 0, 'duplicate': false});
      }
      return json({'error': 'không có'}, 404);
    });
    final store = MemoryStore();
    final api = Api(store: store, client: client);
    tester.view.physicalSize = const Size(1080, 2400);
    tester.view.devicePixelRatio = 2.5;
    addTearDown(tester.view.reset);
    await tester.pumpWidget(MaterialApp(home: Scaffold(body: PosScreen(api: api))));
    await tester.pumpAndSettle();
    expect(find.text('Nước suối'), findsOneWidget);
    expect(store.values['pos-catalog-1'], isNotNull);   // danh mục được lưu để bán khi mất mạng

    // Quét mã vạch (máy quét gõ như bàn phím) rồi bấm thêm một chai
    await tester.enterText(find.byType(TextField).first, '893');
    await tester.testTextInput.receiveAction(TextInputAction.done);
    await tester.pumpAndSettle();
    await tester.tap(find.byIcon(Icons.add_circle_outline));
    await tester.pumpAndSettle();
    expect(find.text('11.000 đ'), findsOneWidget);

    Future<void> pay() async {
      await tester.tap(find.widgetWithText(FilledButton, 'Thanh toán'));
      await tester.pumpAndSettle();
      await tester.tap(find.widgetWithText(FilledButton, 'Thanh toán').last);
      await tester.pumpAndSettle();
    }

    await pay();
    expect(checkouts.single['offline'], false);
    expect(checkouts.single['lines'], [{'itemId': 10, 'qty': 2.0, 'price': null}]);
    await tester.pump(const Duration(seconds: 6));   // chờ thông báo (snackbar) tắt
    await tester.pumpAndSettle();

    // Mất mạng: tính tiền tại máy, lưu hàng đợi với giá đã tải
    online = false;
    await tester.tap(find.byIcon(Icons.add_circle_outline));
    await tester.pumpAndSettle();
    await tester.tap(find.byIcon(Icons.add_circle_outline));
    await tester.pumpAndSettle();
    expect(find.text('Mất mạng'), findsOneWidget);
    expect(find.text('11.000 đ'), findsOneWidget);
    await pay();
    final queue = jsonDecode(store.values['pos-queue']!) as List;
    expect(queue, hasLength(1));
    expect(queue.first['body']['offline'], true);
    expect(queue.first['body']['lines'], [{'itemId': 10, 'qty': 2.0, 'price': 5500}]);
    expect(checkouts, hasLength(1));

    // Có mạng lại: gửi hàng đợi, cùng mã máy
    online = true;
    await tester.tap(find.text('Gửi ngay'));
    await tester.pumpAndSettle();
    expect(checkouts, hasLength(2));
    expect(checkouts.last['clientRef'], queue.first['body']['clientRef']);
    expect(jsonDecode(store.values['pos-queue']!) as List, isEmpty);
  });
}
