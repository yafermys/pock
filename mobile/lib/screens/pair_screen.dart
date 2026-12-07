import 'package:material_ui/material_ui.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import '../services/l10n.dart';

import '../models/paired_pc.dart';
import '../services/pc_client.dart';
import '../services/pc_store.dart';

/// PC'de gösterilen QR kodu okuyup bilgisayarı eşleştirir.
class PairScreen extends StatefulWidget {
  const PairScreen({super.key, required this.store, required this.client});

  final PcStore store;
  final PcClient client;

  @override
  State<PairScreen> createState() => _PairScreenState();
}

class _PairScreenState extends State<PairScreen> {
  final _scanner = MobileScannerController(
    detectionSpeed: DetectionSpeed.noDuplicates,
    formats: const [BarcodeFormat.qrCode],
  );
  bool _handling = false;
  String? _error;

  @override
  void dispose() {
    _scanner.dispose();
    super.dispose();
  }

  Future<void> _onDetect(BarcodeCapture capture) async {
    if (_handling) return;
    final raw = capture.barcodes.isEmpty ? null : capture.barcodes.first.rawValue;
    if (raw == null) return;
    await _handleRaw(raw);
  }

  Future<void> _handleRaw(String raw) async {
    _handling = true;
    final PairedPc pc;
    try {
      pc = PairedPc.parseQr(raw);
    } on FormatException catch (e) {
      setState(() => _error = e.message);
      _handling = false;
      return;
    }

    await _scanner.stop();
    if (!mounted) return;
    final saved = await _confirmAndSave(pc);
    if (!mounted) return;
    if (saved != null) {
      Navigator.of(context).pop(saved);
    } else {
      _handling = false;
      await _scanner.start();
    }
  }

  Future<PairedPc?> _confirmAndSave(PairedPc pc) async {
    final nameCtrl = TextEditingController(text: pc.label);
    final existing = widget.store.byId(pc.id);
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('Bilgisayarı ekle', 'Add the computer')),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text('${pc.machineName}\n${pc.host}:${pc.port}'),
            if (existing != null) ...[
              const SizedBox(height: 8),
              Text(t('Bu bilgisayar zaten ekli; bilgileri güncellenecek.', "This computer is already added; its details will be updated.")),
            ],
            const SizedBox(height: 16),
            TextField(
              controller: nameCtrl,
              decoration: InputDecoration(labelText: t('Görünen ad', 'Display name'), border: OutlineInputBorder()),
            ),
          ],
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, true), child: Text(t('Kaydet', 'Save'))),
        ],
      ),
    );
    final label = nameCtrl.text.trim();
    nameCtrl.dispose();
    if (ok != true) return null;

    final toSave = pc.copyWith(label: label.isEmpty ? pc.machineName : label);
    await widget.store.upsert(toSave);

    final test = await widget.client.send(toSave, PcCommand.ping, timeout: const Duration(seconds: 5));
    if (mounted) {
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(
        content: Text(test.ok ? t('Eşleşti ve bağlantı doğrulandı.', 'Paired and the connection works.') : t('Eşleşti, ancak: ${test.displayMessage}', 'Paired, but: ${test.displayMessage}')),
      ));
    }
    return toSave;
  }

  Future<void> _manualEntry() async {
    final ctrl = TextEditingController();
    final raw = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('QR içeriğini yapıştır', 'Paste the QR content')),
        content: TextField(
          controller: ctrl,
          maxLines: 5,
          decoration: const InputDecoration(hintText: '{"v":1,"id":...}', border: OutlineInputBorder()),
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text), child: Text(t('Devam', 'Continue'))),
        ],
      ),
    );
    ctrl.dispose();
    if (raw != null && raw.trim().isNotEmpty) await _handleRaw(raw);
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(
        title: Text(t('QR kodu okut', 'Scan QR code')),
        actions: [
          IconButton(
            tooltip: t('Elle gir', 'Enter manually'),
            icon: const Icon(Icons.keyboard),
            onPressed: _manualEntry,
          ),
        ],
      ),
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
              child: Text(
                _error ?? t('Bilgisayarda Pock > Telefonlar > "Telefon eşleştir" ile açılan QR kodu kameraya tutun.', 'On the computer, open Pock > Phones > "Pair a phone" and point the camera at the QR code.'),
                textAlign: TextAlign.center,
                style: TextStyle(color: _error != null ? Theme.of(context).colorScheme.error : null),
              ),
            ),
          ),
        ],
      ),
    );
  }
}
