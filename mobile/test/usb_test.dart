import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:pc_kontrol/models/paired_pc.dart';
import 'package:pc_kontrol/screens/usb_keys_screen.dart';
import 'package:pc_kontrol/services/l10n.dart';
import 'package:pc_kontrol/services/pc_client.dart';
import 'package:pc_kontrol/services/usb_link.dart';

import 'pc_client_test.dart' show fakeServer, makePc;

class FakeAddr implements InterfaceAddress {
  FakeAddr(String ip) : _a = InternetAddress(ip);
  final InternetAddress _a;

  @override
  String get address => _a.address;
  @override
  InternetAddressType get type => _a.type;
  @override
  bool get isLoopback => _a.isLoopback;
  @override
  bool get isLinkLocal => _a.isLinkLocal;
  @override
  int get prefixLength => 24;
  @override
  InternetAddress? get broadcast => null;
  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}

class FakeIface implements NetworkInterface {
  FakeIface(this.name, String ip) : addresses = [FakeAddr(ip)];

  @override
  final String name;
  @override
  final List<InterfaceAddress> addresses;
  @override
  int get index => 1;
}

UsbLink fakeUsb({bool tethered = true, String pcHost = '192.168.42.57'}) => UsbLink(
      interfaces: () async => [
        FakeIface('wlan0', '192.168.1.33'),
        if (tethered) FakeIface('rndis0', '192.168.42.129'),
      ],
      probe: (host, port, _) async => host == pcHost && port == 47800,
    );

void main() {
  setUp(() => Lang.setting = 'tr');

  test('USB tethering arayüzü bulunur, Wi-Fi sayılmaz', () async {
    expect((await fakeUsb().phoneAddress())?.address, '192.168.42.129');
    expect(await fakeUsb(tethered: false).available, isFalse);
  });

  test('bilgisayar kablodaki /24 içinde bulunur, son adres önce denenir', () async {
    final probed = <String>[];
    final usb = UsbLink(
      interfaces: () async => [FakeIface('ncm0', '10.4.7.1')],
      probe: (host, port, _) async {
        probed.add(host);
        return host == '10.4.7.200';
      },
    );
    expect(await usb.findPc(47800), '10.4.7.200');
    expect(probed, isNot(contains('10.4.7.1')), reason: 'telefonun kendi adresi denenmez');
    probed.clear();
    expect(await usb.findPc(47800, hint: usb.lastFound), '10.4.7.200');
    expect(probed, ['10.4.7.200']);
  });

  test('kablo takılıyken otomatik yol önce USB', () async {
    final seen = <String>[];
    final client = PcClient(client: fakeServer(seenHosts: seen), usb: fakeUsb());
    final r = await client.send(makePc(), PcCommand.gateStatus);
    expect(r.ok, isTrue);
    expect(r.route, Route.usb);
    expect(seen, ['192.168.42.57']);
  });

  test('kablo yoksa USB denenmez', () async {
    final seen = <String>[];
    final client = PcClient(client: fakeServer(seenHosts: seen), usb: fakeUsb(tethered: false));
    final r = await client.send(makePc(), PcCommand.ping);
    expect(r.route, Route.lan);
    expect(seen, ['192.168.1.20']);
  });

  test('kablodaki başka bir bilgisayarsa yerel ağa geçilir', () async {
    final good = fakeServer();
    final mixed = MockClient((req) async {
      if (req.url.host == '192.168.42.57') return http.Response('{"ok":false,"error":"unauthorized"}', 401);
      final copy = http.Request(req.method, req.url)
        ..headers.addAll(req.headers)
        ..bodyBytes = req.bodyBytes;
      return http.Response.fromStream(await good.send(copy));
    });
    final r = await PcClient(client: mixed, usb: fakeUsb()).send(makePc(), PcCommand.ping);
    expect(r.ok, isTrue);
    expect(r.route, Route.lan);
  });

  test('yalnızca USB yolu seçilince kablo yoksa ağa çıkılmaz', () async {
    final seen = <String>[];
    final r = await PcClient(client: fakeServer(seenHosts: seen), usb: fakeUsb(tethered: false))
        .send(makePc(route: RoutePref.usb), PcCommand.ping);
    expect(r.ok, isFalse);
    expect(r.isOffline, isTrue);
    expect(seen, isEmpty);
  });

  test('USB anahtar listesi çözülür', () {
    final parsed = parseUsbKeys({
      'keys': [
        {'id': 'a1b2c3d4', 'name': 'Mavi bellek', 'added': '2026-12-19T10:00:00Z'},
      ],
      'drives': [
        {'root': 'E:\\', 'label': 'KINGSTON (E:)', 'isKey': true},
        {'root': 'F:\\', 'label': 'F:', 'isKey': false},
      ],
    })!;
    expect(parsed.$1.single.name, 'Mavi bellek');
    expect(parsed.$2.where((d) => !d.isKey).single.root, 'F:\\');
    expect(parseUsbKeys({'keys': 1}), isNull);
  });
}
