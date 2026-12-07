import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:pc_kontrol/services/l10n.dart';
import 'package:pc_kontrol/models/paired_pc.dart';
import 'package:pc_kontrol/models/rules_view.dart';
import 'package:pc_kontrol/services/pc_client.dart';

// PhoneControl servisinin gerçek v2 "group-set" yanıtından alınmış veri.
const sample = '''
{"date":"2026-12-02","screenTime":{"action":"lock","enabled":false,"bonusMin":0,"usedSec":15.0,"bedtime":[]},
 "groups":[{"id":"8d5426a1","name":"Oyunlar","single":false,"enabled":true,"blocked":false,"limitMode":"shared","limitMin":45,
  "bonusMin":15,"hasPassword":true,"unlocked":false,"usedSec":0,"remainingSec":3600,
  "schedule":[{"days":[1,2,3,4,5],"from":"22:00","to":"07:00"}],
  "apps":[{"exe":"oyun1-yok.exe","name":"Oyun 1","usedSec":0,"blockReason":"şu an izin verilen saatlerin dışında"},
          {"exe":"oyun2-yok.exe","name":"oyun2-yok.exe","usedSec":0}]}],
 "timers":[{"id":"t1","action":"close-app","groupId":"8d5426a1","name":"Oyunlar","dueUtc":"2026-12-01T22:25:00.39+00:00","remainingSec":60}],
 "pendingRequests":2}
''';

void main() {
  // These tests check the Turkish texts.
  setUpAll(() => Lang.setting = 'tr');

  test('v2 servis yanıtı çözülür', () {
    final v = RulesView.tryParse(jsonDecode(sample))!;
    final g = v.groups.single;
    expect(g.name, 'Oyunlar');
    expect(g.limitMode, 'shared');
    expect(g.hasLimit, isTrue);
    expect(g.hasPassword, isTrue);
    expect(g.displayRemaining, const Duration(hours: 1));
    expect(g.blockReason, 'şu an izin verilen saatlerin dışında');
    expect(g.schedule.single.description, 'Hafta içi 22:00–07:00');
    expect(g.apps.first.toArg(), {'exe': 'oyun1-yok.exe', 'name': 'Oyun 1'});
    expect(v.timers.single.description, 'Oyunlar kapat');
    expect(v.timers.single.due.isUtc, isTrue);
    expect(v.pendingRequests, 2);
    expect(v.group('8d5426a1'), same(g));
  });

  test('v1 yanıtı (eski servis) v2 olarak çözülmez', () {
    expect(RulesView.tryParse(jsonDecode('{"date":"x","screenTime":{},"apps":[],"timers":[]}')), isNull);
    expect(RulesView.tryParse(null), isNull);
  });

  test('her uygulamaya ayrı modunda en az kalan gösterilir', () {
    final g = GroupView.fromJson(jsonDecode('''
      {"id":"g","name":"G","limitMode":"each","limitMin":30,"apps":[
        {"exe":"a.exe","usedSec":0,"remainingSec":600},{"exe":"b.exe","usedSec":0,"remainingSec":120}]}''') as Map<String, dynamic>);
    expect(g.displayRemaining, const Duration(minutes: 2));
  });

  test('saat aralığı metni', () {
    expect(const TimeWindowView(days: [1, 2, 3, 4, 5, 6, 7], from: '21:00', to: '07:00').daysText, 'Her gün');
    expect(const TimeWindowView(days: [6, 7], from: '21:00', to: '07:00').daysText, 'Hafta sonu');
    expect(const TimeWindowView(days: [1, 3], from: '21:00', to: '07:00').daysText, 'Pzt, Çar');
    expect(const TimeWindowView(days: [1], from: '21:00', to: '07:00').toJson(), {'days': [1], 'from': '21:00', 'to': '07:00'});
  });

  test('süre ve zaman biçimi', () {
    expect(formatDuration(Duration.zero), '0 dk');
    expect(formatDuration(const Duration(seconds: 30)), "1 dk'dan az");
    expect(formatDuration(const Duration(minutes: 80)), '1 sa 20 dk');
    final now = DateTime(2026, 12, 2, 15, 0);
    expect(formatAgo(now.subtract(const Duration(seconds: 20)), now), 'az önce');
    expect(formatAgo(now.subtract(const Duration(minutes: 5)), now), '5 dk önce');
    expect(formatAgo(DateTime(2026, 12, 1, 14, 5), now), 'dün 14:05');
  });

  test('kural değiştiren komutlar onay ister, okuyanlar istemez', () {
    for (final c in [PcCommand.groupSet, PcCommand.bonusAdd, PcCommand.settingsSet, PcCommand.processKill, PcCommand.requestResolve]) {
      expect(c.isSensitive, isTrue, reason: c.wire);
    }
    for (final c in [PcCommand.rulesGet, PcCommand.processesList, PcCommand.appsInstalled, PcCommand.relock, PcCommand.hello]) {
      expect(c.isSensitive, isFalse, reason: c.wire);
    }
  });

  test('süreç, yüklü uygulama, ayar ve istek listeleri', () {
    final p = ProcessView.listFrom(jsonDecode('[{"exe":"brave.exe","name":"Brave","count":3,"memoryMb":512.5,"groupIds":["g1"]}]'));
    expect(p.single.groupIds, ['g1']);
    final a = InstalledAppView.listFrom(jsonDecode('[{"exe":"x.exe","name":"X","path":"C:\\\\x.exe","source":"start-menu","icon":"iVBORw0KGgo="}]'));
    expect(a.single.icon!.length, 8);
    final s = SettingsView.tryParse(jsonDecode('{"allowRemoteUnlock":true,"relockOnScreenLock":false,"hasParentPin":true,"tailscale":"100.80.1.2","instantDetection":true,"agentConnected":false}'))!;
    expect(s.tailscale, '100.80.1.2');
    final r = TimeRequestView.listFrom(jsonDecode('[{"id":"r","ts":"2026-12-02T10:00:00Z","target":"screen","targetName":"Ekran süresi","minutes":15,"status":"pending"}]'));
    expect(r.single.pending, isTrue);
  });

  test('kapı ekranı QR ve durum', () {
    final qr = GateQr.tryParse('{"t":"pc-gate","c":"abc_-1","n":"CENAVAR","h":"192.168.1.4","p":47800}')!;
    expect(qr.challenge, 'abc_-1');
    expect(qr.machine, 'CENAVAR');
    expect(GateQr.tryParse('{"v":1,"id":"x"}'), isNull);  // eşleştirme QR'ı kapı QR'ı değildir
    expect(GateQr.tryParse('merhaba'), isNull);

    final g = GateView.tryParse(jsonDecode('{"active":true,"reason":"hours","message":"Saat dışı","exceptionUntil":null}'))!;
    expect(g.timeBased, isTrue);
    expect(g.title, 'Kullanım saatleri dışında');
    expect(GateView.tryParse(jsonDecode('{"active":true,"reason":"manual","message":""}'))!.timeBased, isFalse);
  });

  test('kullanım saatleri, ayarlar ve açma isteği', () {
    final st = ScreenTimeView.fromJson(jsonDecode(
        '{"action":"lock","enabled":false,"bonusMin":0,"usedSec":0,"bedtime":[],"allowedHours":[{"days":[1,2,3,4,5],"from":"15:00","to":"21:00"}]}'));
    expect(st.allowedHours.single.description, 'Hafta içi 15:00–21:00');

    final s = SettingsView.tryParse(jsonDecode('{"allowRemoteUnlock":false,"relockOnScreenLock":false,"hasParentPin":false,'
        '"instantDetection":true,"agentConnected":true,"hasGatePassword":false,"hasRecoveryCode":true,"requireApprovalAtLogon":true,'
        '"requireApprovalAfterRemoteShutdown":true,"lockWindowsToo":false,"showWidget":true}'))!;
    expect(s.hasFallback, isTrue);
    expect(s.showWidget, isTrue);
    expect(s.lockWindowsToo, isFalse);

    final r = TimeRequestView.listFrom(jsonDecode('[{"id":"r","kind":"unlock","ts":"2026-12-02T10:00:00Z","target":"gate","targetName":"x","minutes":0,"status":"pending"}]'));
    expect(r.single.isUnlock, isTrue);
  });

  test('kapı onayı ve kurtarma kodu hassas işlemdir', () {
    expect(PcCommand.gateApprove.isSensitive, isTrue);
    expect(PcCommand.recoveryCodeCreate.isSensitive, isTrue);
    expect(PcCommand.gateStatus.isSensitive, isFalse);
  });

  test('Tailscale adres doğrulaması', () {
    expect(PairedPc.isValidTailscaleHost('100.101.5.9'), isTrue);
    expect(PairedPc.isValidTailscaleHost('100.128.0.1'), isFalse);
    expect(PairedPc.isValidTailscaleHost('192.168.1.5'), isFalse);
    expect(PairedPc.isValidTailscaleHost('masaustu'), isTrue);
    expect(PairedPc.isValidTailscaleHost('kötü adres'), isFalse);
  });
}
