import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:crypto/crypto.dart';
import 'package:cryptography/cryptography.dart' show SecretKey;
import 'package:http/http.dart' as http;

import '../models/paired_pc.dart';
import 'ble_transport.dart';
import 'envelope.dart';
import 'l10n.dart';
import 'usb_link.dart';

/// PC'nin desteklediği komutlar.
enum PcCommand {
  hello('hello'),
  ping('ping'),
  status('status'),
  lock('lock'),
  unlock('unlock'),
  shutdown('shutdown'),
  restart('restart'),
  cancelShutdown('cancel-shutdown'),
  rulesGet('rules-get'),
  groupSet('group-set'),
  groupRemove('group-remove'),
  screenTimeSet('screen-time-set'),
  bonusAdd('bonus-add'),
  timerAdd('timer-add'),
  timerCancel('timer-cancel'),
  relock('relock'),
  settingsGet('settings-get'),
  settingsSet('settings-set'),
  activityGet('activity-get'),
  requestsGet('requests-get'),
  requestResolve('request-resolve'),
  processesList('processes-list'),
  processKill('process-kill'),
  appsInstalled('apps-installed'),
  gateStatus('gate-status'),
  gateApprove('gate-approve'),
  recoveryCodeCreate('recovery-code-create'),
  updateStatus('update-status'),
  updateCheck('update-check'),
  updateInstall('update-install'),
  siteSet('site-set'),
  siteRemove('site-remove'),
  usersList('users-list'),
  userSet('user-set'),
  alertsGet('alerts-get'),
  usbKeysGet('usb-keys-get'),
  usbKeyAdd('usb-key-add'),
  usbKeyRemove('usb-key-remove'),
  clockAcceptZone('clock-accept-zone');

  const PcCommand(this.wire);
  final String wire;

  /// Telefonda biyometrik / ekran kilidi onayı gerektiren komutlar.
  /// Kural değiştiren komutlar da dahil: telefonu eline alan biri (ör. çocuk) kendine süre veremesin.
  bool get isSensitive => switch (this) {
        unlock || shutdown || restart => true,
        groupSet || groupRemove || screenTimeSet || bonusAdd || timerAdd || timerCancel => true,
        settingsSet || requestResolve || processKill => true,
        gateApprove || recoveryCodeCreate || updateInstall => true,
        siteSet || siteRemove || userSet || clockAcceptZone => true,
        usbKeyAdd || usbKeyRemove => true,
        _ => false,
      };
}

/// İsteğin gittiği yol.
enum Route { lan, tailscale, bluetooth, usb }

extension RouteLabel on Route {
  String get label => switch (this) {
        Route.lan => t('Yerel ağ', 'Local network'),
        Route.tailscale => 'Tailscale',
        Route.bluetooth => 'Bluetooth',
        Route.usb => t('USB kablo', 'USB cable'),
      };
}

class CommandResult {
  const CommandResult({
    required this.ok,
    this.error,
    this.message,
    this.locked,
    this.httpStatus,
    this.data,
    this.route,
  });

  factory CommandResult.failure(String error, {String? message, int? httpStatus, Route? route}) =>
      CommandResult(ok: false, error: error, message: message, httpStatus: httpStatus, route: route);

  final bool ok;
  final String? error;
  final String? message;
  final bool? locked;
  final int? httpStatus;

  /// Komuta özel veri (ör. rules-get sonucu).
  final Object? data;
  final Route? route;

  /// Hiçbir yoldan ulaşılamadı mı?
  bool get isOffline => error == 'timeout' || error == 'network' || error == 'no-route';

  String get displayMessage {
    final known = _errorTexts[error];
    if (known != null) return known;
    if (message != null && message!.isNotEmpty) return message!;
    return ok ? t('Tamam.', 'OK.') : t('Hata: ${error ?? 'bilinmiyor'}', "Error: ${error ?? 'unknown'}");
  }

  static Map<String, String> get _errorTexts => {
    'timeout': t('Bilgisayara ulaşılamadı (zaman aşımı).', "Couldn't reach the computer (timed out)."),
    'network': t('Bağlantı hatası. Bilgisayar açık ve aynı ağda mı?', 'Connection error. Is the computer on and on the same network?'),
    'no-route': t('Bilgisayara hiçbir yoldan ulaşılamadı (yerel ağ, Tailscale, Bluetooth, USB kablo).', "Couldn't reach the computer any way (local network, Tailscale, Bluetooth, USB cable)."),
    'unauthorized': t('Yetkisiz. Bu telefonun eşleşmesi PC\'de kaldırılmış olabilir.', 'Not authorized. This phone may have been removed on the computer.'),
    'expired': t('Saat farkı çok büyük. Telefonun ve bilgisayarın saatini kontrol edin.', 'The clocks are too far apart. Check the time on the phone and the computer.'),
    'replay': t('İstek tekrar olarak reddedildi. Yeniden deneyin.', 'The request was rejected as a replay. Try again.'),
    'bad-nonce': t('Geçersiz istek. Uygulamayı güncelleyin.', 'Invalid request. Update the app.'),
    'bad-payload': t('Şifreli içerik çözülemedi. Uygulamayı veya PC servisini güncelleyin.', "Couldn't decrypt the content. Update the app or Pock on the computer."),
    'locked-out': t('Çok fazla hatalı deneme. 15 dakika sonra yeniden deneyin.', 'Too many failed attempts. Try again in 15 minutes.'),
    'bad-response-signature': t('Yanıt doğrulanamadı! Ağda bilgisayarınızı taklit eden bir cihaz olabilir.', "The reply couldn't be verified! Something on the network may be pretending to be your computer."),
    'nonce-mismatch': t('Yanıt bu isteğe ait değil. Ağda bir sorun olabilir.', "The reply doesn't belong to this request. Something may be wrong on the network."),
    'bad-response': t('Bilgisayardan anlaşılmayan bir yanıt geldi.', "The computer sent a reply that couldn't be read."),
    'unknown-command': t('PC servisi bu özelliği desteklemiyor. Bilgisayarda Kurulum.cmd\'yi yeniden çalıştırarak güncelleyin.', "Pock on the computer doesn't support this yet. Update it on the computer."),
  };
}

/// PhoneControl servisiyle konuşan istemci.
///
/// Her istek: gövde JSON, `X-PC-Signature` = base64(HMAC-SHA256(anahtar, gövde baytları)),
/// tek kullanımlık 16 baytlık nonce, ms cinsinden zaman damgası. Komut ve parametreler
/// AES-GCM ile şifrelenir (v2). Yanıtın imzası, nonce'u ve şifresi doğrulanmadan güvenilmez.
///
/// "Otomatik" yolda telefon USB kabloyla bağlıysa (USB tethering) önce kablo, sonra sırasıyla
/// yerel ağ, Tailscale ve Bluetooth denenir; son çalışan yol öne alınır.
class PcClient {
  PcClient({http.Client? client, Random? random, BleTransport? ble, UsbLink? usb})
      : _http = client ?? http.Client(),
        _rng = random ?? Random.secure(),
        _ble = ble ?? BleTransport(),
        usb = usb ?? UsbLink();

  static const signatureHeader = 'X-PC-Signature';
  static const _fallbackTimeout = Duration(seconds: 3);

  /// Kablodaki bilgisayar başka bir bilgisayarsa gelen hatalar: o yol bu bilgisayara gitmiyor.
  static const _wrongPcErrors = {'unauthorized', 'bad-response-signature', 'nonce-mismatch'};

  final http.Client _http;
  final Random _rng;
  final BleTransport _ble;
  final UsbLink usb;
  final Map<String, Route> _lastRoute = {};

  /// Bilgisayarın kablodaki adresi (bilgisayar kimliğine göre).
  final Map<String, String> _usbHost = {};

  Route? lastRouteOf(String pcId) => _lastRoute[pcId];

  Future<List<Route>> _routes(PairedPc pc, {bool bluetooth = true}) async {
    final usbUp = pc.route == RoutePref.auto && await usb.available;
    final all = switch (pc.route) {
      RoutePref.lan => [Route.lan],
      RoutePref.tailscale => [Route.tailscale],
      RoutePref.bluetooth => [Route.bluetooth],
      RoutePref.usb => [Route.usb],
      RoutePref.auto => [if (usbUp) Route.usb, Route.lan, Route.tailscale, Route.bluetooth],
    }
        .where((r) => r != Route.tailscale || pc.tailscaleHost != null)
        .where((r) => bluetooth || r != Route.bluetooth)
        .toList();
    final last = _lastRoute[pc.id];
    if (last != null && all.remove(last)) all.insert(0, last);
    // Kablo takılıyken her zaman önce kablo: internet / Wi-Fi gerekmez.
    if (usbUp && all.remove(Route.usb)) all.insert(0, Route.usb);
    return all;
  }

  /// [only]: yalnızca bu yoldan dener (ör. kablo takılınca yalnızca USB'den sorgulamak için).
  Future<CommandResult> send(
    PairedPc pc,
    PcCommand cmd, {
    int? delaySec,
    Map<String, Object?>? args,
    Duration timeout = const Duration(seconds: 15),
    DateTime? now,
    bool bluetooth = true,
    Route? only,
  }) async {
    final routes = only != null ? [only] : await _routes(pc, bluetooth: bluetooth);
    if (routes.isEmpty) return CommandResult.failure('no-route');

    CommandResult? last;
    for (var i = 0; i < routes.length; i++) {
      final route = routes[i];
      // Otomatik modda sıradaki yollar varsa ağ denemesini kısa tut.
      final isLast = i == routes.length - 1;
      final wait = !isLast && route != Route.bluetooth && timeout > _fallbackTimeout ? _fallbackTimeout : timeout;
      var r = await _sendVia(route, pc, cmd, delaySec: delaySec, args: args, timeout: wait, now: now);
      if (route == Route.usb && (r.isOffline || _wrongPcErrors.contains(r.error))) {
        _usbHost.remove(pc.id);
        if (!r.isOffline) r = CommandResult.failure('network', route: route);
      }
      if (!r.isOffline) {
        _lastRoute[pc.id] = route;
        return r;
      }
      last = r;
    }
    return routes.length > 1 ? CommandResult.failure('no-route') : last!;
  }

  Future<CommandResult> _sendVia(
    Route route,
    PairedPc pc,
    PcCommand cmd, {
    int? delaySec,
    Map<String, Object?>? args,
    required Duration timeout,
    DateTime? now,
  }) async {
    final key = pc.key;
    final encKey = await Envelope.deriveEncKey(key);
    final nonce = base64Encode(List<int>.generate(16, (_) => _rng.nextInt(256)));
    final inner = utf8.encode(jsonEncode({
      'cmd': cmd.wire,
      if (delaySec != null) 'delaySec': delaySec,
      if (args != null) 'args': args,
      'lang': Lang.code,
    }));
    final (iv, payload) = await Envelope.encrypt(encKey, inner, nonce);
    final body = utf8.encode(jsonEncode({
      'deviceId': pc.id,
      'ts': (now ?? DateTime.now()).millisecondsSinceEpoch,
      'nonce': nonce,
      'v': 2,
      'iv': iv,
      'payload': payload,
    }));
    final sig = sign(key, body);

    int status;
    List<int> respBody;
    String? respSig;
    if (route == Route.bluetooth) {
      final r = await _ble.request(jsonEncode({'sig': sig, 'body': utf8.decode(body)}), timeout);
      if (r == null) return CommandResult.failure('network', route: route);
      (status, respSig, respBody) = (r.status, r.sig, r.body);
    } else {
      final String host;
      if (route == Route.usb) {
        final found = await usb.findPc(pc.port, hint: _usbHost[pc.id] ?? usb.lastFound);
        if (found == null) return CommandResult.failure('network', route: route);
        host = _usbHost[pc.id] = found;
      } else {
        host = route == Route.lan ? pc.host : pc.tailscaleHost!;
      }
      try {
        final resp = await _http
            .post(pc.commandUri(host), headers: {'Content-Type': 'application/json', signatureHeader: sig}, body: body)
            .timeout(timeout);
        (status, respSig, respBody) = (resp.statusCode, resp.headers[signatureHeader.toLowerCase()], resp.bodyBytes);
      } on TimeoutException {
        return CommandResult.failure('timeout', route: route);
      } catch (_) {
        return CommandResult.failure('network', route: route);
      }
    }
    return _parse(key, encKey, nonce, status, respBody, respSig, route);
  }

  Future<CommandResult> _parse(
      List<int> key, SecretKey encKey, String nonce, int status, List<int> body, String? sig, Route route) async {
    Map<String, dynamic>? json;
    try {
      final decoded = jsonDecode(utf8.decode(body));
      if (decoded is Map<String, dynamic>) json = decoded;
    } catch (_) {
      json = null;
    }

    // 200 ve 403 yanıtları imzalıdır. Kimlik doğrulama hataları imzasızdır
    // (PC isteği doğrulayamadığı için hangi anahtarla imzalayacağını bilemez).
    if (status != 200 && status != 403) {
      return CommandResult.failure(json?['error'] as String? ?? 'http-$status',
          message: json?['message'] as String?, httpStatus: status, route: route);
    }
    if (!verify(key, body, sig)) return CommandResult.failure('bad-response-signature', httpStatus: status, route: route);
    if (json == null) return CommandResult.failure('bad-response', httpStatus: status, route: route);
    if (json['nonce'] != nonce) return CommandResult.failure('nonce-mismatch', httpStatus: status, route: route);

    if (json.containsKey('payload')) {
      final plain = await Envelope.decrypt(encKey, json['iv'] as String?, json['payload'] as String?, nonce);
      if (plain == null) return CommandResult.failure('bad-response', httpStatus: status, route: route);
      json = jsonDecode(utf8.decode(plain)) as Map<String, dynamic>;
    }

    return CommandResult(
      ok: json['ok'] == true,
      error: json['error'] as String?,
      message: json['message'] as String?,
      locked: json['locked'] as bool?,
      httpStatus: status,
      data: json['data'],
      route: route,
    );
  }

  static String sign(List<int> key, List<int> body) => base64Encode(Hmac(sha256, key).convert(body).bytes);

  static bool verify(List<int> key, List<int> body, String? signatureB64) {
    if (signatureB64 == null || signatureB64.isEmpty) return false;
    final List<int> given;
    try {
      given = base64Decode(signatureB64);
    } on FormatException {
      return false;
    }
    final expected = Hmac(sha256, key).convert(body).bytes;
    if (given.length != expected.length) return false;
    var diff = 0;
    for (var i = 0; i < expected.length; i++) {
      diff |= expected[i] ^ given[i];
    }
    return diff == 0;
  }

  void close() => _http.close();
}
