import 'package:material_ui/material_ui.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import '../services/l10n.dart';

import '../models/paired_pc.dart';
import '../models/rules_view.dart';
import '../services/auth_gate.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';
import '../services/pc_store.dart';

/// Bilgisayarın kapı ekranındaki QR'ı okutup açar. QR'daki tek kullanımlık kod bilgisayara
/// geri gönderilir; bilgisayar yalnızca ekranında gösterdiği güncel kodu kabul eder.
class GateScanScreen extends StatefulWidget {
  const GateScanScreen({super.key, required this.store, required this.client, required this.authGate});

  final PcStore store;
  final PcClient client;
  final AuthGate authGate;

  @override
  State<GateScanScreen> createState() => _GateScanScreenState();
}

class _GateScanScreenState extends State<GateScanScreen> {
  final _scanner = MobileScannerController(detectionSpeed: DetectionSpeed.noDuplicates, formats: const [BarcodeFormat.qrCode]);
  bool _busy = false;
  String _info = t('Bilgisayarın kilit (kapı) ekranındaki QR kodu kameraya tutun.', "Point the camera at the QR code on the computer's lock (gate) screen.");

  @override
  void dispose() {
    _scanner.dispose();
    super.dispose();
  }

  /// QR'daki makine adı / adres ile eşleşen bilgisayarlar önce denenir.
  List<PairedPc> _candidates(GateQr qr) {
    final all = widget.store.pcs;
    final matched = all.where((p) => p.machineName == qr.machine || (qr.host != null && p.host == qr.host)).toList();
    return [...matched, ...all.where((p) => !matched.contains(p))];
  }

  Future<void> _onDetect(BarcodeCapture capture) async {
    if (_busy) return;
    final raw = capture.barcodes.isEmpty ? null : capture.barcodes.first.rawValue;
    if (raw == null) return;
    final qr = GateQr.tryParse(raw);
    if (qr == null) {
      setState(() => _info = t('Bu bir Pock kilit ekranı QR kodu değil.', "This isn't a Pock lock screen QR code."));
      return;
    }
    setState(() => _busy = true);
    await _scanner.stop();
    if (!mounted) return;

    final outcome = await widget.authGate.confirm(t('${qr.machine ?? 'Bilgisayarı'} açmak için doğrulayın', 'Confirm to unlock ${qr.machine ?? 'the computer'}'));
    if (!mounted) return;
    if (outcome != AuthOutcome.approved) {
      if (outcome == AuthOutcome.noDeviceLock) {
        showSnack(context, t('Bu işlem telefonda ekran kilidi (PIN, desen veya biyometri) gerektirir.', 'This needs a screen lock on the phone (PIN, pattern or biometrics).'), error: true);
      }
      setState(() => _busy = false);
      await _scanner.start();
      return;
    }

    setState(() => _info = t('Bilgisayara bağlanılıyor…', 'Connecting to the computer…'));
    CommandResult? last;
    for (final pc in _candidates(qr)) {
      final r = await widget.client.send(pc, PcCommand.gateApprove, args: {'challenge': qr.challenge}, timeout: const Duration(seconds: 10));
      last = r;
      if (r.ok) {
        if (!mounted) return;
        showSnack(context, t('${pc.label} açıldı.', '${pc.label} is unlocked.'));
        Navigator.of(context).pop();
        return;
      }
      // Yanlış bilgisayar (kod eşleşmedi) veya ulaşılamadı: sıradakini dene.
    }
    if (!mounted) return;
    setState(() {
      _busy = false;
      _info = last?.displayMessage ?? t('Eşleşmiş bilgisayar yok.', 'No paired computers.');
    });
    await _scanner.start();
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: Text(t('Kilit ekranı QR\'ı', 'Lock screen QR'))),
      body: Stack(
        children: [
          MobileScanner(controller: _scanner, onDetect: _onDetect),
          Align(
            alignment: Alignment.bottomCenter,
            child: Container(
              width: double.infinity,
              margin: const EdgeInsets.all(16),
              padding: const EdgeInsets.all(16),
              decoration: BoxDecoration(
                color: Theme.of(context).colorScheme.surface.withValues(alpha: 0.92),
                borderRadius: BorderRadius.circular(12),
              ),
              child: Row(children: [
                if (_busy) const Padding(padding: EdgeInsets.only(right: 12), child: SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2))),
                Expanded(child: Text(_info, textAlign: TextAlign.center)),
              ]),
            ),
          ),
        ],
      ),
    );
  }
}
