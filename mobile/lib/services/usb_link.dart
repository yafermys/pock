import 'dart:async';
import 'dart:io';

/// The phone's side of a USB cable to the computer ("USB tethering").
///
/// With USB tethering on, the phone and the computer share a small private network over the cable.
/// No Wi-Fi, mobile data or internet is needed for that. The phone is the DHCP server there, so
/// the computer's address is somewhere in the phone's /24; it's found by trying Pock's port.
class UsbLink {
  UsbLink({
    Future<List<NetworkInterface>> Function()? interfaces,
    Future<bool> Function(String host, int port, Duration timeout)? probe,
  })  : _interfaces = interfaces ?? (() => NetworkInterface.list(type: InternetAddressType.IPv4)),
        _probe = probe ?? _tcpProbe;

  /// Android names the tethering interface rndis0, ncm0 or usb0.
  static final _names = RegExp(r'^(rndis|ncm|usb)\d*$');
  static const _probeTimeout = Duration(milliseconds: 700);
  static const _batch = 64;

  final Future<List<NetworkInterface>> Function() _interfaces;
  final Future<bool> Function(String host, int port, Duration timeout) _probe;

  /// The last computer address found on the cable; tried first next time.
  String? lastFound;

  static Future<bool> _tcpProbe(String host, int port, Duration timeout) async {
    try {
      final s = await Socket.connect(host, port, timeout: timeout);
      s.destroy();
      return true;
    } catch (_) {
      return false;
    }
  }

  /// The phone's own address on the cable, or null when USB tethering is off.
  Future<InternetAddress?> phoneAddress() async {
    try {
      for (final i in await _interfaces()) {
        if (!_names.hasMatch(i.name)) continue;
        for (final a in i.addresses) {
          if (a.type == InternetAddressType.IPv4 && !a.isLoopback && !a.isLinkLocal) return a;
        }
      }
    } catch (_) {}
    return null;
  }

  Future<bool> get available async => await phoneAddress() != null;

  /// The computer's address on the cable: [hint] first (the last one that worked), then the rest of the /24.
  Future<String?> findPc(int port, {String? hint}) async {
    final me = await phoneAddress();
    if (me == null) return null;
    final parts = me.address.split('.');
    final prefix = '${parts[0]}.${parts[1]}.${parts[2]}.';
    if (hint != null && hint.startsWith(prefix) && hint != me.address && await _probe(hint, port, _probeTimeout)) {
      return lastFound = hint;
    }
    final candidates = [for (var i = 1; i < 255; i++) '$prefix$i']..removeWhere((h) => h == me.address || h == hint);
    for (var start = 0; start < candidates.length; start += _batch) {
      final batch = candidates.sublist(start, start + _batch > candidates.length ? candidates.length : start + _batch);
      final found = Completer<String?>();
      var left = batch.length;
      for (final h in batch) {
        _probe(h, port, _probeTimeout).then((ok) {
          left--;
          if (ok && !found.isCompleted) found.complete(h);
          if (left == 0 && !found.isCompleted) found.complete(null);
        });
      }
      final h = await found.future;
      if (h != null) return lastFound = h;
    }
    return null;
  }
}
