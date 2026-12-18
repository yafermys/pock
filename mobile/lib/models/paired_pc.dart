import 'dart:convert';

import '../services/l10n.dart';

/// Bağlantı yolu tercihi.
enum RoutePref {
  auto('auto'),
  lan('lan'),
  tailscale('tailscale'),
  bluetooth('bluetooth'),
  usb('usb');

  const RoutePref(this.wire);
  final String wire;

  String get label => switch (this) {
        auto => t('Otomatik', 'Automatic'),
        lan => t('Yerel ağ', 'Local network'),
        tailscale => 'Tailscale',
        bluetooth => 'Bluetooth',
        usb => t('USB kablo', 'USB cable'),
      };

  static RoutePref parse(String? s) => RoutePref.values.firstWhere((r) => r.wire == s, orElse: () => RoutePref.auto);
}

/// Eşleşmiş bir bilgisayar. Anahtar yalnızca güvenli depolamada tutulur.
class PairedPc {
  const PairedPc({
    required this.id,
    required this.keyB64,
    required this.host,
    required this.port,
    required this.machineName,
    required this.label,
    this.tailscaleHost,
    this.route = RoutePref.auto,
    this.mac,
    this.broadcast,
  });

  final String id;
  final String keyB64;
  final String host;
  final int port;
  final String machineName;
  final String label;

  /// Tailscale (100.x.y.z) adresi; uzaktan erişim için.
  final String? tailscaleHost;
  final RoutePref route;

  /// LAN adapter MAC (AA:BB:CC:DD:EE:FF) and broadcast address, for Wake-on-LAN.
  final String? mac;
  final String? broadcast;

  List<int> get key => base64Decode(keyB64);

  Uri commandUri(String h) => Uri(scheme: 'http', host: h, port: port, path: '/v1/command');

  PairedPc copyWith(
          {String? label,
          String? host,
          int? port,
          String? tailscaleHost,
          bool clearTailscale = false,
          RoutePref? route,
          String? mac,
          String? broadcast}) =>
      PairedPc(
        id: id,
        keyB64: keyB64,
        host: host ?? this.host,
        port: port ?? this.port,
        machineName: machineName,
        label: label ?? this.label,
        tailscaleHost: clearTailscale ? null : tailscaleHost ?? this.tailscaleHost,
        route: route ?? this.route,
        mac: mac ?? this.mac,
        broadcast: broadcast ?? this.broadcast,
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'k': keyB64,
        'h': host,
        'p': port,
        'n': machineName,
        'label': label,
        if (tailscaleHost != null) 't': tailscaleHost,
        'route': route.wire,
        if (mac != null) 'mac': mac,
        if (broadcast != null) 'bc': broadcast,
      };

  factory PairedPc.fromJson(Map<String, dynamic> j) => PairedPc(
        id: j['id'] as String,
        keyB64: j['k'] as String,
        host: j['h'] as String,
        port: j['p'] as int,
        machineName: j['n'] as String? ?? '',
        label: j['label'] as String? ?? j['n'] as String? ?? t('Bilgisayar', 'Computer'),
        tailscaleHost: j['t'] as String?,
        route: RoutePref.parse(j['route'] as String?),
        mac: j['mac'] as String?,
        broadcast: j['bc'] as String?,
      );

  static final _ipv4 = RegExp(r'^\d{1,3}(\.\d{1,3}){3}$');

  /// Tailscale adresi (100.64.0.0/10) veya MagicDNS adı mı?
  static bool isValidTailscaleHost(String h) {
    h = h.trim();
    if (h.isEmpty || h.length > 253) return false;
    if (_ipv4.hasMatch(h)) {
      final p = h.split('.').map(int.parse).toList();
      return p.every((x) => x <= 255) && p[0] == 100 && (p[1] & 0xC0) == 64;
    }
    return RegExp(r'^[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?(\.[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)*$').hasMatch(h);
  }

  /// PC'de `PhoneControlService pair` komutunun gösterdiği QR içeriğini çözer.
  /// Biçim: {"v":1,"id":"..","k":"base64 32 bayt","h":"192.168.1.20","p":47800,"n":"PC-ADI","t":"100.x.y.z"}
  static PairedPc parseQr(String raw) {
    final Object? obj;
    try {
      obj = jsonDecode(raw.trim());
    } on FormatException {
      throw FormatException(t('Bu bir Pock QR kodu değil.', "This isn't a Pock QR code."));
    }
    if (obj is! Map<String, dynamic>) {
      throw FormatException(t('Bu bir Pock QR kodu değil.', "This isn't a Pock QR code."));
    }
    if (obj['v'] != 1) {
      throw FormatException(t('Desteklenmeyen QR sürümü. Uygulamayı güncelleyin.', 'Unsupported QR version. Update the app.'));
    }

    final id = obj['id'];
    final k = obj['k'];
    final h = obj['h'];
    final p = obj['p'];
    final n = obj['n'];
    final ts = obj['t'];

    if (id is! String || !RegExp(r'^[0-9a-f]{16}$').hasMatch(id)) {
      throw FormatException(t('QR kodunda geçersiz cihaz kimliği.', 'The QR code has an invalid device id.'));
    }
    if (k is! String) throw FormatException(t('QR kodunda anahtar yok.', 'The QR code has no key.'));
    final List<int> keyBytes;
    try {
      keyBytes = base64Decode(k);
    } on FormatException {
      throw FormatException(t('QR kodundaki anahtar bozuk.', 'The key in the QR code is damaged.'));
    }
    if (keyBytes.length != 32) throw FormatException(t('QR kodundaki anahtar bozuk.', 'The key in the QR code is damaged.'));
    if (h is! String || h.isEmpty) throw FormatException(t('QR kodunda adres yok.', 'The QR code has no address.'));
    if (p is! int || p < 1 || p > 65535) throw FormatException(t('QR kodunda geçersiz port.', 'The QR code has an invalid port.'));

    final name = n is String && n.isNotEmpty ? n : t('Bilgisayar', 'Computer');
    return PairedPc(
      id: id,
      keyB64: k,
      host: h,
      port: p,
      machineName: name,
      label: name,
      tailscaleHost: ts is String && isValidTailscaleHost(ts) ? ts : null,
    );
  }
}
