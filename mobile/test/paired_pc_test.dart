import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:pc_kontrol/services/l10n.dart';
import 'package:pc_kontrol/models/paired_pc.dart';

String qr(Map<String, Object?> overrides) => jsonEncode({
      'v': 1,
      'id': '0123456789abcdef',
      'k': base64Encode(List<int>.filled(32, 7)),
      'h': '192.168.1.20',
      'p': 47800,
      'n': 'MASAUSTU',
      ...overrides,
    });

void main() {
  // These tests check the Turkish texts.
  setUpAll(() => Lang.setting = 'tr');

  test('geçerli QR çözülür', () {
    final pc = PairedPc.parseQr(qr({}));
    expect(pc.id, '0123456789abcdef');
    expect(pc.key.length, 32);
    expect(pc.commandUri(pc.host).toString(), 'http://192.168.1.20:47800/v1/command');
    expect(pc.label, 'MASAUSTU');
  });

  test('JSON gidiş-dönüş', () {
    final pc = PairedPc.parseQr(qr({})).copyWith(label: 'Ofis');
    final back = PairedPc.fromJson(jsonDecode(jsonEncode(pc.toJson())) as Map<String, dynamic>);
    expect(back.label, 'Ofis');
    expect(back.keyB64, pc.keyB64);
  });

  for (final (name, bad) in [
    ('JSON değil', 'merhaba'),
    ('sürüm', qr({'v': 2})),
    ('id', qr({'id': 'xyz'})),
    ('kısa anahtar', qr({'k': base64Encode([1, 2, 3])})),
    ('port', qr({'p': 70000})),
    ('adres', qr({'h': ''})),
  ]) {
    test('geçersiz QR reddedilir: $name', () {
      expect(() => PairedPc.parseQr(bad), throwsFormatException);
    });
  }
}
