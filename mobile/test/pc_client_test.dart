import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:pc_kontrol/services/l10n.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:pc_kontrol/models/paired_pc.dart';
import 'package:pc_kontrol/services/envelope.dart';
import 'package:pc_kontrol/services/pc_client.dart';

final key = List<int>.generate(32, (i) => i);

PairedPc makePc({String? tailscale, RoutePref route = RoutePref.auto}) => PairedPc(
      id: '0123456789abcdef',
      keyB64: base64Encode(key),
      host: '192.168.1.20',
      port: 47800,
      machineName: 'PC',
      label: 'PC',
      tailscaleHost: tailscale,
      route: route,
    );

/// PhoneControl servisini (v2) taklit eder: isteği doğrular ve çözer, yanıtı şifreler ve imzalar.
MockClient fakeServer({
  bool tamperResponse = false,
  bool wrongNonce = false,
  int? status,
  Set<String> offlineHosts = const {},
  List<String>? seenHosts,
  void Function(Map<String, dynamic> inner)? onInner,
}) =>
    MockClient((req) async {
      seenHosts?.add(req.url.host);
      if (offlineHosts.contains(req.url.host)) throw http.ClientException('ulaşılamıyor');
      if (!PcClient.verify(key, req.bodyBytes, req.headers[PcClient.signatureHeader])) {
        return http.Response(jsonEncode({'ok': false, 'error': 'unauthorized'}), 401);
      }
      if (status != null && status != 200) return http.Response(jsonEncode({'ok': false, 'error': 'expired'}), status);

      final body = jsonDecode(req.body) as Map<String, dynamic>;
      expect(body['v'], 2);
      expect(body.containsKey('cmd'), isFalse, reason: 'komut açık metin gitmemeli');
      final nonce = body['nonce'] as String;
      final encKey = await Envelope.deriveEncKey(key);
      final inner = jsonDecode(utf8.decode((await Envelope.decrypt(encKey, body['iv'], body['payload'], nonce))!)) as Map<String, dynamic>;
      onInner?.call(inner);

      final innerResp = utf8.encode(jsonEncode({
        'ok': true,
        'message': 'Kilitlendi.',
        'locked': true,
        'nonce': nonce,
        'data': {'echo': inner['cmd']},
      }));
      final (iv, payload) = await Envelope.encrypt(encKey, innerResp, nonce);
      final resp = utf8.encode(jsonEncode({'v': 2, 'nonce': wrongNonce ? 'AAAAAAAAAAAAAAAAAAAAAA==' : nonce, 'iv': iv, 'payload': payload}));
      return http.Response.bytes(tamperResponse ? [...resp, 32] : resp, 200, headers: {'x-pc-signature': PcClient.sign(key, resp)});
    });

void main() {
  // These tests check the Turkish texts.
  setUpAll(() => Lang.setting = 'tr');

  test('HMAC, .NET servisiyle aynı test vektörünü üretir', () {
    expect(PcClient.sign(key, utf8.encode('{"a":1}')), 'tM694wmCRD7DbBj6ma0Qpw5wW7p3n1fDfoTey2SuUPs=');
  });

  test('HKDF şifreleme anahtarı .NET ile aynı', () async {
    final k = await (await Envelope.deriveEncKey(key)).extractBytes();
    final hex = k.map((b) => b.toRadixString(16).padLeft(2, '0')).join().toUpperCase();
    expect(hex, '8A943D6BAD55B823AF4003D8014F62A1EAE417DF21C2EC84D61D56F35645C9C9');
  });

  test('şifreli komut: argümanlar iletilir, yanıt çözülür', () async {
    Map<String, dynamic>? seen;
    final r = await PcClient(client: fakeServer(onInner: (i) => seen = i))
        .send(makePc(), PcCommand.groupSet, args: {'name': 'Oyunlar', 'password': '1234'});
    expect(r.ok, isTrue);
    expect(r.locked, isTrue);
    expect(r.data, {'echo': 'group-set'});
    expect(r.route, Route.lan);
    expect(seen!['args'], {'name': 'Oyunlar', 'password': '1234'});
  });

  test('değiştirilmiş yanıt reddedilir', () async {
    final r = await PcClient(client: fakeServer(tamperResponse: true)).send(makePc(), PcCommand.lock);
    expect(r.error, 'bad-response-signature');
  });

  test('başka isteğe ait yanıt reddedilir', () async {
    final r = await PcClient(client: fakeServer(wrongNonce: true)).send(makePc(), PcCommand.lock);
    expect(r.error, 'nonce-mismatch');
  });

  test('401 hata kodu kullanıcı mesajına çevrilir', () async {
    final r = await PcClient(client: fakeServer(status: 401)).send(makePc(route: RoutePref.lan), PcCommand.unlock);
    expect(r.error, 'expired');
    expect(r.displayMessage, contains('Saat'));
  });

  test('yerel ağ yoksa Tailscale denenir ve sonraki istek önce onu kullanır', () async {
    final hosts = <String>[];
    final client = PcClient(client: fakeServer(offlineHosts: {'192.168.1.20'}, seenHosts: hosts));
    final pc = makePc(tailscale: '100.90.1.2', route: RoutePref.lan == RoutePref.auto ? RoutePref.lan : RoutePref.auto);

    // Bluetooth test ortamında yok; otomatik sıra: LAN -> Tailscale.
    final r = await client.send(pc.copyWith(route: RoutePref.auto), PcCommand.ping);
    expect(r.ok, isTrue);
    expect(r.route, Route.tailscale);
    expect(hosts, ['192.168.1.20', '100.90.1.2']);

    hosts.clear();
    await client.send(pc.copyWith(route: RoutePref.auto), PcCommand.ping);
    expect(hosts.first, '100.90.1.2');
  });

  test('sabit yol seçiliyse yalnızca o kullanılır', () async {
    final hosts = <String>[];
    final r = await PcClient(client: fakeServer(offlineHosts: {'192.168.1.20'}, seenHosts: hosts))
        .send(makePc(tailscale: '100.90.1.2', route: RoutePref.lan), PcCommand.ping);
    expect(r.isOffline, isTrue);
    expect(hosts, ['192.168.1.20']);
  });

  test('hassas komutlar işaretli', () {
    expect(PcCommand.unlock.isSensitive, isTrue);
    expect(PcCommand.lock.isSensitive, isFalse);
  });
}
