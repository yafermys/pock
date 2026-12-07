import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:pc_kontrol/services/l10n.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:pc_kontrol/services/app_updater.dart';

/// Manifest, .NET aracıyla (PhoneControlService sign-manifest) gerçek özel anahtarla imzalandı:
/// iki dil arasında Ed25519 uyumluluğu ve gömülü açık anahtar doğrulanır.
void main() {
  // These tests check the Turkish texts.
  setUpAll(() => Lang.setting = 'tr');

  final manifest = File('test/fixtures/manifest.json').readAsBytesSync();
  final sig = File('test/fixtures/manifest.json.sig').readAsStringSync().trim();
  const feed = 'https://ornek.com/pc/manifest.json';

  MockClient server({List<int>? body, String? signature}) => MockClient((req) async {
        if (req.url.toString() == feed) return http.Response.bytes(body ?? manifest, 200);
        if (req.url.toString() == '$feed.sig') return http.Response(signature ?? sig, 200);
        return http.Response('yok', 404);
      });

  test('.NET ile imzalanan manifest doğrulanır', () async {
    expect(await AppUpdater().verify(manifest, sig), isTrue);
  });

  test('değiştirilmiş manifest reddedilir', () async {
    final tampered = [...manifest]..[10] ^= 1;
    expect(await AppUpdater().verify(tampered, sig), isFalse);
    expect(
      () => AppUpdater(client: server(body: tampered)).check(feed, currentBuild: 1),
      throwsA(isA<UpdateException>().having((e) => e.message, 'mesaj', contains('imza'))),
    );
  });

  test('başka anahtarla imzalanan manifest reddedilir', () async {
    final other = AppUpdater(publicKeyBase64: 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=');
    expect(await other.verify(manifest, sig), isFalse);
  });

  test('yeni sürüm bulunur, adres manifeste göre çözülür', () async {
    final u = (await AppUpdater(client: server()).check(feed, currentBuild: 30000))!;
    expect(u.version, '3.1.0');
    expect(u.versionCode, 30100);
    expect(u.url.toString(), 'https://ornek.com/pc/PCKontrol.apk');
    expect(u.sha256, 'bb');
  });

  test('güncel sürümde güncelleme yok', () async {
    expect(await AppUpdater(client: server()).check(feed, currentBuild: 30100), isNull);
  });

  test('https olmayan kaynak reddedilir', () async {
    expect(() => AppUpdater(client: server()).check('http://ornek.com/manifest.json', currentBuild: 1), throwsA(isA<UpdateException>()));
  });
}
