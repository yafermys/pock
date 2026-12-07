import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:flutter_blue_plus/flutter_blue_plus.dart';

/// Bluetooth LE üzerinden PC ajanına istek gönderir (PC tarafı: service/Agent/BleServer.cs).
///
/// İçerik HTTP ile gönderilen imzalı + şifreli isteğin aynısıdır; yalnızca taşıma yolu değişir.
/// Çerçeve: [mesaj no][parça sırası][parça sayısı][veri…]
class BleTransport {
  static final serviceUuid = Guid('7e1a0001-5c2b-4c8e-9a51-2f7d3c9b8a10');
  static final rxUuid = Guid('7e1a0002-5c2b-4c8e-9a51-2f7d3c9b8a10');
  static final txUuid = Guid('7e1a0003-5c2b-4c8e-9a51-2f7d3c9b8a10');

  BluetoothDevice? _device;
  BluetoothCharacteristic? _rx;
  BluetoothCharacteristic? _tx;
  int _msgId = Random().nextInt(256);
  Future<void>? _connecting;

  Future<bool> get available async {
    try {
      return await FlutterBluePlus.isSupported && FlutterBluePlus.adapterStateNow == BluetoothAdapterState.on;
    } catch (_) {
      return false;
    }
  }

  /// İstek gönderir; yanıt: status, imza, ham gövde. Bluetooth yok / PC bulunamadı ise null.
  Future<({int status, String? sig, List<int> body})?> request(String framed, Duration timeout) async {
    if (!await available) return null;
    try {
      await (_connecting ??= _connect().whenComplete(() => _connecting = null));
    } catch (_) {
      await _reset();
      return null;
    }
    final rx = _rx, tx = _tx, device = _device;
    if (rx == null || tx == null || device == null) return null;

    final id = _msgId = (_msgId + 1) & 0xff;
    final parts = <int, List<int>>{};
    final done = Completer<String>();
    final sub = tx.onValueReceived.listen((v) {
      if (v.length < 3 || v[0] != id) return;
      parts[v[1]] = v.sublist(3);
      if (parts.length == v[2] && !done.isCompleted) {
        final keys = parts.keys.toList()..sort();
        done.complete(utf8.decode([for (final k in keys) ...parts[k]!]));
      }
    });

    try {
      final data = utf8.encode(framed);
      final chunk = max(17, device.mtuNow - 3 - 3);
      final count = (data.length + chunk - 1) ~/ chunk;
      if (count > 255) return null;
      for (var i = 0; i < count; i++) {
        final part = data.sublist(i * chunk, min(data.length, (i + 1) * chunk));
        await rx.write([id, i, count, ...part], withoutResponse: false);
      }
      final json = jsonDecode(await done.future.timeout(timeout)) as Map<String, dynamic>;
      return (
        status: json['status'] as int? ?? 500,
        sig: json['sig'] as String?,
        body: utf8.encode(json['body'] as String? ?? ''),
      );
    } catch (_) {
      await _reset();
      return null;
    } finally {
      await sub.cancel();
    }
  }

  Future<void> _connect() async {
    if (_device?.isConnected == true && _rx != null && _tx != null) return;

    final found = Completer<BluetoothDevice>();
    final scanSub = FlutterBluePlus.onScanResults.listen((results) {
      for (final r in results) {
        if (r.advertisementData.serviceUuids.contains(serviceUuid) && !found.isCompleted) found.complete(r.device);
      }
    });
    try {
      await FlutterBluePlus.startScan(withServices: [serviceUuid], timeout: const Duration(seconds: 8));
      _device = await found.future.timeout(const Duration(seconds: 9));
    } finally {
      await scanSub.cancel();
      await FlutterBluePlus.stopScan();
    }

    final device = _device!;
    await device.connect(license: License.nonprofit, timeout: const Duration(seconds: 12));
    final services = await device.discoverServices();
    final svc = services.firstWhere((s) => s.uuid == serviceUuid);
    _rx = svc.characteristics.firstWhere((c) => c.uuid == rxUuid);
    _tx = svc.characteristics.firstWhere((c) => c.uuid == txUuid);
    await _tx!.setNotifyValue(true);
  }

  Future<void> _reset() async {
    final d = _device;
    _device = null;
    _rx = null;
    _tx = null;
    try {
      await d?.disconnect();
    } catch (_) {}
  }
}
