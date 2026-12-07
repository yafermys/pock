import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:pc_kontrol/services/l10n.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pc_kontrol/models/paired_pc.dart';
import 'package:pc_kontrol/screens/processes_screen.dart';
import 'package:pc_kontrol/screens/rules_screen.dart';
import 'package:pc_kontrol/services/auth_gate.dart';
import 'package:pc_kontrol/services/envelope.dart';
import 'package:pc_kontrol/services/pc_api.dart';
import 'package:pc_kontrol/services/pc_client.dart';
import 'package:pc_kontrol/services/pc_store.dart';

final key = List<int>.generate(32, (i) => i);

const rules = {
  'date': '2026-12-02',
  'screenTime': {'action': 'lock', 'enabled': false, 'bonusMin': 0, 'usedSec': 0, 'bedtime': []},
  'groups': [
    {
      'id': 'g1', 'name': 'Oyunlar', 'single': false, 'enabled': true, 'blocked': false, 'limitMode': 'shared',
      'limitMin': 60, 'bonusMin': 0, 'hasPassword': true, 'unlocked': false, 'usedSec': 600, 'remainingSec': 3000,
      'schedule': [], 'apps': [
        {'exe': 'a.exe', 'name': 'A', 'usedSec': 300},
        {'exe': 'b.exe', 'name': 'B', 'usedSec': 300},
      ],
    },
    {
      'id': 's1', 'name': 'Chrome', 'single': true, 'enabled': true, 'blocked': true, 'limitMode': 'none',
      'bonusMin': 0, 'hasPassword': false, 'unlocked': false, 'usedSec': 0, 'schedule': [],
      'apps': [{'exe': 'chrome.exe', 'name': 'Chrome', 'usedSec': 0}],
    },
  ],
  'timers': [],
  'pendingRequests': 0,
};

const processes = [
  {'exe': 'steam.exe', 'name': 'Steam', 'count': 1, 'memoryMb': 200, 'groupIds': []},
  {'exe': 'discord.exe', 'name': 'Discord', 'count': 4, 'memoryMb': 300, 'groupIds': []},
];

/// v2 PC'yi taklit eder: komuta göre sabit veri döndürür.
MockClient fakePc() => MockClient((req) async {
      final body = jsonDecode(req.body) as Map<String, dynamic>;
      final nonce = body['nonce'] as String;
      final encKey = await Envelope.deriveEncKey(key);
      final inner = jsonDecode(utf8.decode((await Envelope.decrypt(encKey, body['iv'], body['payload'], nonce))!));
      final data = switch (inner['cmd']) {
        'rules-get' => rules,
        'requests-get' => [],
        'processes-list' => processes,
        _ => null,
      };
      final (iv, payload) = await Envelope.encrypt(encKey, utf8.encode(jsonEncode({'ok': true, 'nonce': nonce, 'data': data})), nonce);
      final resp = utf8.encode(jsonEncode({'v': 2, 'nonce': nonce, 'iv': iv, 'payload': payload}));
      return http.Response.bytes(resp, 200, headers: {'x-pc-signature': PcClient.sign(key, resp)});
    });

Future<PcApi> makeApi() async {
  FlutterSecureStorage.setMockInitialValues({});
  final store = PcStore();
  await store.load();
  await store.upsert(PairedPc(id: '0123456789abcdef', keyB64: base64Encode(key), host: '10.0.0.2', port: 47800, machineName: 'PC', label: 'PC'));
  return PcApi(pcId: '0123456789abcdef', store: store, client: PcClient(client: fakePc()), authGate: AuthGate());
}

void main() {
  // These tests check the Turkish texts.
  setUpAll(() => Lang.setting = 'tr');

  testWidgets('Kurallar ekranında grup bölümü ve "Grup oluştur" görünür', (tester) async {
    final api = await makeApi();
    await tester.pumpWidget(MaterialApp(home: RulesScreen(api: api)));
    await tester.runAsync(() => Future.delayed(const Duration(milliseconds: 500)));
    await tester.pump();

    expect(find.text('Uygulama grupları'), findsOneWidget);
    expect(find.text('Grup oluştur'), findsOneWidget);
    expect(find.text('Oyunlar'), findsOneWidget);
    expect(find.textContaining('Ortak havuz'), findsOneWidget);
    expect(find.textContaining('2 uygulama'), findsOneWidget);
    expect(find.text('Tek uygulama kuralları'), findsOneWidget);
    expect(find.text('Chrome'), findsOneWidget);
  });

  testWidgets('Açık uygulamalarda seçince "Grup oluştur" çıkar', (tester) async {
    final api = await makeApi();
    await tester.pumpWidget(MaterialApp(home: ProcessesScreen(api: api)));
    await tester.runAsync(() => Future.delayed(const Duration(milliseconds: 500)));
    await tester.pump();

    expect(find.text('Steam'), findsOneWidget);
    expect(find.text('Grup oluştur'), findsNothing);

    await tester.tap(find.byType(Checkbox).at(0));
    await tester.tap(find.byType(Checkbox).at(1));
    await tester.pump();

    expect(find.text('2 seçildi'), findsOneWidget);
    expect(find.text('Grup oluştur'), findsOneWidget);
    expect(find.text('Gruba ekle'), findsOneWidget);
  });
}
