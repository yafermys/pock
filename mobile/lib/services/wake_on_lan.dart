import 'dart:io';

import '../models/paired_pc.dart';

/// Wake-on-LAN: wakes a sleeping or powered-off computer on the same network with a "magic packet".
///
/// Only works on the local network (not over Tailscale) and the computer's BIOS/UEFI and network
/// adapter have to allow it.
class WakeOnLan {
  WakeOnLan._();

  static final _mac = RegExp(r'^([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$');

  static bool isValidMac(String? mac) => mac != null && _mac.hasMatch(mac);

  /// 6 x 0xFF followed by the MAC address 16 times.
  static List<int> packet(String mac) {
    if (!isValidMac(mac)) throw ArgumentError.value(mac, 'mac');
    final bytes = mac.split(RegExp('[:-]')).map((h) => int.parse(h, radix: 16)).toList();
    return [for (var i = 0; i < 6; i++) 0xFF, for (var i = 0; i < 16; i++) ...bytes];
  }

  /// Sends the packet a few times to the LAN broadcast address and 255.255.255.255 (ports 9 and 7).
  static Future<bool> send(PairedPc pc) async {
    final mac = pc.mac;
    if (!isValidMac(mac)) return false;
    final data = packet(mac!);
    final targets = {if (pc.broadcast != null) pc.broadcast!, '255.255.255.255'};
    RawDatagramSocket? socket;
    try {
      socket = await RawDatagramSocket.bind(InternetAddress.anyIPv4, 0);
      socket.broadcastEnabled = true;
      var sent = false;
      for (var round = 0; round < 3; round++) {
        for (final target in targets) {
          final address = InternetAddress.tryParse(target);
          if (address == null) continue;
          for (final port in const [9, 7]) {
            sent |= socket.send(data, address, port) > 0;
          }
        }
        await Future<void>.delayed(const Duration(milliseconds: 150));
      }
      return sent;
    } catch (_) {
      return false;
    } finally {
      socket?.close();
    }
  }
}