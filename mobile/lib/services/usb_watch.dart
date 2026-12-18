import '../models/paired_pc.dart';
import '../models/rules_view.dart';
import 'pc_client.dart';
import 'pc_store.dart';

/// Looks for a paired computer at the other end of a USB cable whose gate screen is up.
///
/// Each gate is offered once (by its start time), so closing the approval page with "Not now"
/// doesn't bring it straight back. Unplugging the cable forgets what was offered.
class UsbGateWatch {
  UsbGateWatch({required this.store, required this.client});

  final PcStore store;
  final PcClient client;
  final Map<String, String> _offered = {};
  bool _busy = false;

  /// Asks the computers over the cable only. Null when there's nothing new to approve.
  /// [force]: offer it again even if this gate was already offered (e.g. after tapping a notification).
  Future<(PairedPc, GateView)?> check({String? onlyPcId, bool force = false}) async {
    if (_busy) return null;
    _busy = true;
    try {
      if (!await client.usb.available) {
        _offered.clear();
        return null;
      }
      for (final pc in store.pcs) {
        if (onlyPcId != null && pc.id != onlyPcId) continue;
        final r = await client.send(pc, PcCommand.gateStatus, only: Route.usb, timeout: const Duration(seconds: 5));
        if (!r.ok) continue;
        final gate = GateView.tryParse(r.data);
        if (gate == null || !gate.active) {
          _offered.remove(pc.id);
          continue;
        }
        final key = gate.since ?? '';
        if (!force && _offered[pc.id] == key) continue;
        _offered[pc.id] = key;
        return (pc, gate);
      }
      return null;
    } finally {
      _busy = false;
    }
  }
}
