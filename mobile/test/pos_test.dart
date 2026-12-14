import 'package:erp_mobile/screens/pos.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  test('Làm tròn nửa về số chẵn như máy chủ', () {
    expect(rnd(454.5), 454);
    expect(rnd(455.5), 456);
    expect(rnd(454.4), 454);
  });

  test('Tách thuế khỏi giá đã gồm thuế giống máy chủ', () {
    expect(netFromGross(231000, 5), 220000);
    expect(netFromGross(5500, 10), 5000);
    for (final r in [5, 8, 10]) {
      for (var g = 1.0; g <= 3000; g++) {
        final n = netFromGross(g, r);
        expect(n + rnd(n * r / 100) <= g && n + 1 + rnd((n + 1) * r / 100) > g, isTrue, reason: 'g=$g r=$r');
      }
    }
  });

  test('Tổng tiền tại máy khi mất mạng', () {
    final incl = localTotals([(amount: 99000, rate: 10), (amount: 132000, rate: 10), (amount: 231000, rate: 5)], true);
    expect(incl.total, 231000 + 231000);
    expect(incl.vat, 21000 + 11000);
    final excl = localTotals([(amount: 60000, rate: 10), (amount: 100000, rate: 5)], false);
    expect(excl.total, 171000);
  });
}
