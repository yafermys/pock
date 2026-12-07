import 'package:flutter_test/flutter_test.dart';
import 'package:pc_kontrol/models/rules_view.dart';
import 'package:pc_kontrol/services/l10n.dart';
import 'package:pc_kontrol/services/wake_on_lan.dart';

void main() {
  tearDown(() => Lang.setting = 'system');

  test('t() follows the language setting', () {
    Lang.setting = 'en';
    expect(t('Kilitle', 'Lock'), 'Lock');
    expect(formatDuration(const Duration(minutes: 75)), '1 h 15 min');
    expect(const TimeWindowView(days: [1, 2, 3, 4, 5], from: '15:00', to: '21:00').description, 'Weekdays 15:00–21:00');
    Lang.setting = 'tr';
    expect(t('Kilitle', 'Lock'), 'Kilitle');
    expect(formatDuration(const Duration(minutes: 75)), '1 sa 15 dk');
  });

  test('Wake-on-LAN magic packet', () {
    final p = WakeOnLan.packet('AA:BB:CC:DD:EE:01');
    expect(p.length, 102);
    expect(p.take(6), everyElement(0xFF));
    expect(p.sublist(6, 12), [0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0x01]);
    expect(p.sublist(96), [0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0x01]);
    expect(WakeOnLan.isValidMac('nope'), isFalse);
    expect(() => WakeOnLan.packet('nope'), throwsArgumentError);
  });

  test('sites, users and alerts parse from rules-get', () {
    final view = RulesView.tryParse({
      'date': '2026-12-07',
      'screenTime': {'action': 'lock', 'enabled': false, 'bonusMin': 0, 'usedSec': 0, 'bedtime': [], 'allowedHours': []},
      'groups': [
        {'id': 'g1', 'name': 'Games', 'apps': [], 'users': ['S-1-5-21-1']}
      ],
      'timers': [],
      'pendingRequests': 0,
      'sites': [
        {'id': 's1', 'domain': 'youtube.com', 'enabled': true, 'always': false, 'schedule': [
          {'days': [1, 2, 3, 4, 5], 'from': '08:00', 'to': '16:00'}
        ], 'blockedNow': true}
      ],
      'users': [
        {'sid': 'S-1-5-21-1', 'name': 'kid', 'exempt': false, 'ownRules': true, 'current': true},
        {'sid': 'S-1-5-21-2', 'name': 'parent', 'exempt': true, 'ownRules': false, 'current': false},
      ],
      'user': 'S-1-5-21-1',
      'userOwnRules': true,
    })!;
    expect(view.sites.single.domain, 'youtube.com');
    expect(view.sites.single.schedule.single.from, '08:00');
    expect(view.groups.single.users, ['S-1-5-21-1']);
    expect(view.currentUser?.name, 'kid');
    expect(view.users.last.exempt, isTrue);
    expect(view.userOwnRules, isTrue);

    final alerts = AlertItem.listFrom([
      {'id': 'req-1', 'kind': 'unlock-request', 'ts': '2026-12-07T10:00:00Z', 'text': 'x'}
    ]);
    Lang.setting = 'en';
    expect(alerts.single.title, 'Unlock request');
  });
}