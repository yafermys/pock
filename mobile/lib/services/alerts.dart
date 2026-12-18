import 'package:flutter/widgets.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:workmanager/workmanager.dart';

import '../models/rules_view.dart';
import 'l10n.dart';
import 'pc_client.dart';
import 'pc_store.dart';
import 'usb_watch.dart';

/// Runs in the background (Android WorkManager, about every 15 minutes).
@pragma('vm:entry-point')
void alertsDispatcher() {
  Workmanager().executeTask((task, input) async {
    WidgetsFlutterBinding.ensureInitialized();
    try {
      if (task == PhoneAlerts.usbTask) {
        await PhoneAlerts.checkUsb();
      } else {
        await PhoneAlerts.check();
      }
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
  static const usbTask = 'pock-usb';
  static const _usbPayload = 'usb-approve:';
  static const _storage = FlutterSecureStorage();
  static final _plugin = FlutterLocalNotificationsPlugin();
  static bool _ready = false;

  /// Computer id from a tapped "approve over cable" notification; the home screen opens the page.
  static final usbApproveRequest = ValueNotifier<String?>(null);

  static void _onTap(NotificationResponse r) {
    final p = r.payload;
    if (p != null && p.startsWith(_usbPayload)) usbApproveRequest.value = p.substring(_usbPayload.length);
  }

  static Future<void> _init() async {
    if (_ready) return;
    await _plugin.initialize(
      settings: const InitializationSettings(android: AndroidInitializationSettings('@mipmap/ic_launcher')),
      onDidReceiveNotificationResponse: _onTap,
    );
    _ready = true;
  }

  /// The USB check runs when the phone starts charging (plugging the cable into the computer
  /// does that), then again every few minutes while it stays plugged in.
  static Future<void> _scheduleUsb({Duration? delay}) => Workmanager().registerOneOffTask(
        usbTask,
        usbTask,
        initialDelay: delay,
        constraints: Constraints(networkType: NetworkType.notRequired, requiresCharging: true),
        existingWorkPolicy: ExistingWorkPolicy.replace,
      );

  /// Background: waits a little for USB tethering to come up, then asks the computers over the
  /// cable whether a gate screen is waiting. If so, shows a notification that opens the approval page.
  static Future<int> checkUsb({PcStore? store, PcClient? client}) async {
    var shown = 0;
    try {
      await _init();
      Lang.setting = await _storage.read(key: 'language') ?? 'system';
      store ??= PcStore();
      if (!store.loaded) await store.load();
      client ??= PcClient();
      if (store.pcs.isEmpty) return 0;
      final watch = UsbGateWatch(store: store, client: client);
      // The cable was just plugged in; tethering is usually turned on a few seconds later.
      for (var i = 0; i < 15 && !await client.usb.available; i++) {
        await Future<void>.delayed(const Duration(seconds: 3));
      }
      final found = await watch.check();
      if (found != null) {
        final (pc, gate) = found;
        final seenKey = 'usb_offered_${pc.id}';
        if (await _storage.read(key: seenKey) != gate.since) {
          await _storage.write(key: seenKey, value: gate.since ?? '');
          await _plugin.show(
            id: 'usb/${pc.id}'.hashCode & 0x7fffffff,
            title: t('${pc.label} onay bekliyor', '${pc.label} is waiting for approval'),
            body: t('Telefon USB kabloyla bağlı. Onaylamak için dokunun.', 'The phone is connected by USB cable. Tap to approve.'),
            payload: '$_usbPayload${pc.id}',
            notificationDetails: NotificationDetails(
              android: AndroidNotificationDetails(
                'pock-usb',
                t('Kabloyla onay', 'Approve over cable'),
                channelDescription: t('Telefon bilgisayara kabloyla takılınca', 'When the phone is plugged into the computer'),
                importance: Importance.max,
                priority: Priority.max,
                category: AndroidNotificationCategory.call,
              ),
            ),
          );
          shown++;
        }
      }
    } finally {
      try {
        await _scheduleUsb(delay: const Duration(minutes: 5));
      } catch (_) {}
    }
    return shown;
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
      await _scheduleUsb();
      // Opened by tapping the "approve over cable" notification while the app was closed.
      final launch = await _plugin.getNotificationAppLaunchDetails();
      final r = launch?.notificationResponse;
      if (launch?.didNotificationLaunchApp == true && r != null) _onTap(r);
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