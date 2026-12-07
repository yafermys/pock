// Gerçek PhoneControl servisine karşı uçtan uca test.
// Yalnızca PC_LIVE_QR ortam değişkeni (pair komutunun QR JSON içeriği) verilirse çalışır.
// Ekranı kilitleyen / kapatan komutlar GÖNDERİLMEZ.
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:pc_kontrol/services/l10n.dart';
import 'package:pc_kontrol/models/paired_pc.dart';
import 'package:pc_kontrol/models/rules_view.dart';
import 'package:pc_kontrol/services/pc_client.dart';

void main() {
  // These tests check the Turkish texts.
  setUpAll(() => Lang.setting = 'tr');

  final raw = Platform.environment['PC_LIVE_QR'];
  final skip = raw == null ? 'PC_LIVE_QR verilmedi' : null;

  group('canlı servis', () {
    late PairedPc pc;
    late PcClient client;

    setUp(() {
      pc = PairedPc.parseQr(raw!);
      client = PcClient();
    });
    tearDown(() => client.close());

    test('ping: imzalı yanıt döner', () async {
      final r = await client.send(pc, PcCommand.ping);
      expect(r.ok, isTrue, reason: r.displayMessage);
      expect(r.locked, isNotNull);
    });

    test('ekran açıkken unlock güvenli şekilde "zaten açık" döner', () async {
      final r = await client.send(pc, PcCommand.unlock);
      expect(r.ok, isTrue, reason: r.displayMessage);
      expect(r.locked, isFalse);
    });

    test('eski zaman damgası reddedilir', () async {
      final r = await client.send(pc, PcCommand.ping,
          now: DateTime.now().subtract(const Duration(minutes: 2)));
      expect(r.error, 'expired');
    });

    test('yanlış anahtar reddedilir', () async {
      final wrong = PairedPc.parseQr(raw!.replaceFirst(RegExp(r'"k":"[^"]+"'),
          '"k":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="'));
      final r = await client.send(wrong, PcCommand.ping);
      expect(r.error, 'unauthorized');
    });

    // Yalnızca bilgisayarda bulunmayan sahte bir uygulamayla ve hemen iptal edilen
    // zamanlayıcıyla çalışır; hiçbir şeyi kilitlemez veya kapatmaz.
    test('hello: v2 ve özellikler', () async {
      final r = await client.send(pc, PcCommand.hello);
      expect(r.ok, isTrue, reason: r.displayMessage);
      final data = r.data as Map<String, dynamic>;
      expect(data['version'], 2);
      expect(data['features'], contains('groups'));
    });

    test('grup, şifre, ek süre ve zamanlayıcı ekle / kaldır', () async {
      final set = await client.send(pc, PcCommand.groupSet, args: {
        'name': 'Dart Test',
        'apps': [
          {'exe': 'dart-test-yok1.exe', 'name': 'Bir'},
          {'exe': 'dart-test-yok2.exe'},
        ],
        'limitMode': 'shared',
        'limitMin': 20,
        'schedule': [
          {'days': [1, 2, 3, 4, 5], 'from': '23:00', 'to': '06:00'}
        ],
        'password': '4321',
      });
      expect(set.ok, isTrue, reason: set.displayMessage);
      var view = RulesView.tryParse(set.data)!;
      final g = view.groups.firstWhere((g) => g.name == 'Dart Test');
      expect(g.apps.length, 2);
      expect(g.hasPassword, isTrue);
      expect(g.limitMode, 'shared');
      expect(g.schedule.single.from, '23:00');

      final bonus = await client.send(pc, PcCommand.bonusAdd, args: {'target': g.id, 'minutes': 10});
      expect(RulesView.tryParse(bonus.data)!.group(g.id)!.bonusMin, 10);

      final timer = await client.send(pc, PcCommand.timerAdd, args: {'action': 'close-app', 'minutes': 600, 'groupId': g.id});
      expect(timer.ok, isTrue, reason: timer.displayMessage);
      final id = RulesView.tryParse(timer.data)!.timers.last.id;
      final cancel = await client.send(pc, PcCommand.timerCancel, args: {'id': id});
      expect(RulesView.tryParse(cancel.data)!.timers.any((t) => t.id == id), isFalse);

      final remove = await client.send(pc, PcCommand.groupRemove, args: {'id': g.id});
      view = RulesView.tryParse(remove.data)!;
      expect(view.group(g.id), isNull);
    });

    test('sistem sürecine kural reddedilir', () async {
      final r = await client.send(pc, PcCommand.groupSet, args: {
        'name': 'X',
        'apps': [
          {'exe': 'explorer.exe'}
        ],
        'blocked': true,
      });
      expect(r.error, 'bad-args');
    });

    // Kapı ekranı bilerek açılmaz (ajan yokken servis Windows'u kilitler).
    test('kapı durumu, yedeksiz açılış onayı reddi, kurtarma kodu', () async {
      final status = GateView.tryParse((await client.send(pc, PcCommand.gateStatus)).data)!;
      expect(status.active, isFalse);

      final approve = await client.send(pc, PcCommand.gateApprove, args: {'challenge': 'eski'});
      expect(approve.ok, isTrue, reason: 'kapı kapalıyken "zaten açık"');

      await client.send(pc, PcCommand.settingsSet, args: {'clearGatePassword': true, 'clearParentPin': true});
      final settings = SettingsView.tryParse((await client.send(pc, PcCommand.settingsGet)).data)!;
      if (!settings.hasRecoveryCode) {
        final refused = await client.send(pc, PcCommand.settingsSet, args: {'requireApprovalAtLogon': true});
        expect(refused.error, 'bad-args', reason: 'yedek yol olmadan açılış onayı açılamamalı');
      }

      final code = await client.send(pc, PcCommand.recoveryCodeCreate);
      expect((code.data as Map)['code'], matches(RegExp(r'^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$')));

      final hours = await client.send(pc, PcCommand.screenTimeSet, args: {
        'allowedHours': [
          {'days': [1, 2, 3, 4, 5, 6, 7], 'from': '00:00', 'to': '23:59'}
        ],
      });
      expect(RulesView.tryParse(hours.data)!.screenTime.allowedHours, hasLength(1));
      await client.send(pc, PcCommand.screenTimeSet, args: {'allowedHours': <Object>[]});
    });

    test('ayarlar, açık uygulamalar ve geçmiş okunur', () async {
      expect(SettingsView.tryParse((await client.send(pc, PcCommand.settingsGet)).data), isNotNull);
      final procs = await client.send(pc, PcCommand.processesList);
      expect(ProcessView.listFrom(procs.data), isNotEmpty);
      final act = await client.send(pc, PcCommand.activityGet, args: {'limit': 5});
      expect(act.ok, isTrue);
    });
  }, skip: skip);
}
