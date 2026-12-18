import 'package:material_ui/material_ui.dart' hide Route;

import '../models/paired_pc.dart';
import '../models/rules_view.dart';
import '../services/auth_gate.dart';
import '../services/l10n.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';

/// Opens by itself when the phone is plugged into a computer with a USB cable (USB tethering)
/// while that computer's gate screen is up. Approving still asks for the phone's own lock
/// (PIN, pattern or biometrics) every time. Everything goes over the cable: no Wi-Fi or internet.
class UsbApproveScreen extends StatefulWidget {
  const UsbApproveScreen({super.key, required this.pc, required this.gate, required this.client, required this.authGate});

  final PairedPc pc;
  final GateView gate;
  final PcClient client;
  final AuthGate authGate;

  @override
  State<UsbApproveScreen> createState() => _UsbApproveScreenState();
}

class _UsbApproveScreenState extends State<UsbApproveScreen> {
  bool _busy = false;
  String? _error;

  Future<void> _approve() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    final outcome = await widget.authGate.confirm(t('${widget.pc.label}: açmayı onaylayın', '${widget.pc.label}: confirm to unlock'));
    if (!mounted) return;
    if (outcome != AuthOutcome.approved) {
      setState(() {
        _busy = false;
        _error = outcome == AuthOutcome.noDeviceLock
            ? t('Bu işlem telefonda ekran kilidi (PIN, desen veya biyometri) gerektirir.', 'This needs a screen lock on the phone (PIN, pattern or biometrics).')
            : null;
      });
      return;
    }
    final r = await widget.client.send(widget.pc, PcCommand.gateApprove, only: Route.usb, timeout: const Duration(seconds: 10));
    if (!mounted) return;
    if (r.ok) {
      showSnack(context, t('${widget.pc.label} açıldı.', '${widget.pc.label} is unlocked.'));
      Navigator.of(context).pop(true);
      return;
    }
    setState(() {
      _busy = false;
      _error = r.isOffline
          ? t('Kablo üzerinden bilgisayara ulaşılamadı. Kablo takılı ve USB tethering açık mı?', "Couldn't reach the computer over the cable. Is it plugged in with USB tethering on?")
          : r.displayMessage;
    });
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final gate = widget.gate;
    return Scaffold(
      appBar: AppBar(title: Text(t('Kabloyla onay', 'Approve over cable'))),
      body: SafeArea(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              const SizedBox(height: 24),
              Icon(Icons.usb, size: 72, color: scheme.primary),
              const SizedBox(height: 16),
              Text(widget.pc.label, textAlign: TextAlign.center, style: Theme.of(context).textTheme.headlineSmall),
              const SizedBox(height: 8),
              Text(t('USB kabloyla bağlı. Bilgisayar onay bekliyor.', 'Connected by USB cable. The computer is waiting for approval.'),
                  textAlign: TextAlign.center),
              const SizedBox(height: 16),
              Card(
                child: ListTile(
                  leading: const Icon(Icons.lock_outline),
                  title: Text(gate.title),
                  subtitle: gate.message.isEmpty ? null : Text(gate.message),
                ),
              ),
              if (_error != null) ...[
                const SizedBox(height: 12),
                Text(_error!, textAlign: TextAlign.center, style: TextStyle(color: scheme.error)),
              ],
              const Spacer(),
              FilledButton.icon(
                onPressed: _busy ? null : _approve,
                icon: _busy
                    ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))
                    : const Icon(Icons.lock_open),
                label: Text(t('Onayla ve aç', 'Approve and unlock')),
                style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
              ),
              const SizedBox(height: 8),
              TextButton(
                onPressed: _busy ? null : () => Navigator.of(context).pop(false),
                child: Text(t('Şimdi değil', 'Not now')),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
