import 'package:flutter/widgets.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:workmanager/workmanager.dart';

import '../models/rules_view.dart';
import 'l10n.dart';
import 'pc_client.dart';
import 'pc_store.dart';

/// Runs in the background (Android WorkManager, about every 15 minutes).
@pragma('vm:entry-point')
void alertsDispatcher() {
  Workmanager().executeTask((task, input) async {
    WidgetsFlutterBinding.ensureInitialized();
    try {
      await PhoneAlerts.check();
    } catch (_) {
      // Next run will try again.
    }
    return true;
  });
}

/// Phone notifications for things that happen on the computers: unlock and extra time requests,
/// the clock being changed, Pock being stopped or uninstalled, a new phone being paired,
/// wrong passwords.
///
/// The computers can't reach the phone, so the phone asks them (local network or Tailscale)
/// every 15 minutes in the background, and whenever the app comes to the front.
class PhoneAlerts {
  PhoneAlerts._();

  static const _task = 'pock-alerts';
  static const _storage = FlutterSecureStorage();
  static final _plugin = FlutterLocalNotificationsPlugin();
  static bool _ready = false;

  static Future<void> _init() async {
    if (_ready) return;
    await _plugin.initialize(
      settings: const InitializationSettings(android: AndroidInitializationSettings('@mipmap/ic_launcher')),
    );
    _ready = true;
  }

  /// Call once at app start: asks for notification permission and schedules the background check.
  static Future<void> start() async {
    try {
      await _init();
      await _plugin
          .resolvePlatformSpecificImplementation<AndroidFlutterLocalNotificationsPlugin>()
          ?.requestNotificationsPermission();
      await Workmanager().initialize(alertsDispatcher);
      await Workmanager().registerPeriodicTask(
        _task,
        _task,
        frequency: const Duration(minutes: 15),
        constraints: Constraints(networkType: NetworkType.connected),
        existingWorkPolicy: ExistingPeriodicWorkPolicy.keep,
      );
    } catch (_) {
      // Not supported here (tests, desktop): the in-app check still works.
    }
  }

  /// Asks every paired computer what happened since the last check and shows notifications.
  /// Returns how many notifications were shown.
  static Future<int> check({PcStore? store, PcClient? client}) async {
    await _init();
    Lang.setting = await _storage.read(key: 'language') ?? 'system';
    store ??= PcStore();
    if (!store.loaded) await store.load();
    client ??= PcClient();
    var shown = 0;
    for (final pc in store.pcs) {
      final key = 'alerts_since_${pc.id}';
      final saved = int.tryParse(await _storage.read(key: key) ?? '');
      // First check: only the last hour, so an old history doesn't flood the phone.
      final since = saved ?? DateTime.now().subtract(const Duration(hours: 1)).millisecondsSinceEpoch;
      final r = await client.send(pc, PcCommand.alertsGet,
          args: {'since': since}, bluetooth: false, timeout: const Duration(seconds: 8));
      final data = r.data;
      if (!r.ok || data is! Map<String, dynamic>) continue;
      for (final item in AlertItem.listFrom(data['items'])) {
        await _plugin.show(
          id: '${pc.id}/${item.id}'.hashCode & 0x7fffffff,
          title: '${pc.label}: ${item.title}',
          body: item.text,
          notificationDetails: NotificationDetails(
            android: AndroidNotificationDetails(
              'pock-alerts',
              t('Bilgisayar bildirimleri', 'Computer alerts'),
              channelDescription: t('İstekler ve önemli olaylar', 'Requests and important events'),
              importance: item.kind.endsWith('request') ? Importance.high : Importance.defaultImportance,
              priority: item.kind.endsWith('request') ? Priority.high : Priority.defaultPriority,
            ),
          ),
        );
        shown++;
      }
      final now = data['now'];
      if (now is int) await _storage.write(key: key, value: '$now');
    }
    return shown;
  }
}