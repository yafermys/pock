import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import '../models/paired_pc.dart';

/// Eşleşmiş bilgisayarları (anahtarlarıyla birlikte) Android Keystore / iOS Keychain
/// destekli güvenli depolamada tutar.
class PcStore extends ChangeNotifier {
  PcStore({FlutterSecureStorage? storage}) : _storage = storage ?? const FlutterSecureStorage();

  static const _storageKey = 'paired_pcs_v1';

  final FlutterSecureStorage _storage;
  List<PairedPc> _pcs = [];
  bool _loaded = false;

  List<PairedPc> get pcs => List.unmodifiable(_pcs);
  bool get loaded => _loaded;

  PairedPc? byId(String id) {
    for (final pc in _pcs) {
      if (pc.id == id) return pc;
    }
    return null;
  }

  Future<void> load() async {
    try {
      final raw = await _storage.read(key: _storageKey);
      if (raw != null) {
        final list = jsonDecode(raw) as List<dynamic>;
        _pcs = list.map((e) => PairedPc.fromJson(e as Map<String, dynamic>)).toList();
      }
    } catch (e) {
      debugPrint('Could not read pairings: $e');
      _pcs = [];
    }
    _loaded = true;
    notifyListeners();
  }

  Future<void> upsert(PairedPc pc) async {
    final i = _pcs.indexWhere((p) => p.id == pc.id);
    if (i >= 0) {
      _pcs[i] = pc;
    } else {
      _pcs.add(pc);
    }
    await _save();
  }

  Future<void> remove(String id) async {
    _pcs.removeWhere((p) => p.id == id);
    await _save();
  }

  Future<void> _save() async {
    await _storage.write(key: _storageKey, value: jsonEncode(_pcs.map((p) => p.toJson()).toList()));
    notifyListeners();
  }
}
