import 'package:material_ui/material_ui.dart';

import '../models/paired_pc.dart';
import 'auth_gate.dart';
import 'l10n.dart';
import 'pc_client.dart';
import 'pc_store.dart';

/// Ekranların ortak komut yardımcısı: hassas komutta onay ister, gönderir, sonucu gösterir.
class PcApi {
  PcApi({required this.pcId, required this.store, required this.client, required this.authGate});

  final String pcId;
  final PcStore store;
  final PcClient client;
  final AuthGate authGate;

  PairedPc? get pc => store.byId(pcId);

  /// [everyTime]: kilit açma / kapatma gibi işlemlerde her seferinde onay ister; diğerlerinde
  /// onay 2 dakika geçerlidir. Kullanıcı vazgeçerse null döner.
  Future<CommandResult?> run(
    BuildContext context,
    PcCommand cmd, {
    Map<String, Object?>? args,
    int? delaySec,
    bool everyTime = false,
    bool snack = true,
    String? reason,
    Duration timeout = const Duration(seconds: 15),
  }) async {
    final pc = this.pc;
    if (pc == null) return null;

    if (cmd.isSensitive) {
      final why = reason ?? t('${pc.label}: işlemi onaylayın', '${pc.label}: confirm');
      final outcome = everyTime ? await authGate.confirm(why) : await authGate.confirmCached(why);
      if (!context.mounted) return null;
      if (outcome == AuthOutcome.noDeviceLock) {
        showSnack(context, t('Güvenlik için bu işlem telefonda ekran kilidi (PIN, desen veya biyometri) gerektirir.', 'For safety this needs a screen lock on the phone (PIN, pattern or biometrics).'), error: true);
        return null;
      }
      if (outcome != AuthOutcome.approved) return null;
    }

    final r = await client.send(pc, cmd, args: args, delaySec: delaySec, timeout: timeout);
    if (snack && context.mounted && (!r.ok || r.message != null)) showSnack(context, r.displayMessage, error: !r.ok);
    return r;
  }

  /// Okuma komutu (onay ve bildirim yok).
  Future<CommandResult> read(PcCommand cmd, {Map<String, Object?>? args, Duration timeout = const Duration(seconds: 10)}) async {
    final pc = this.pc;
    if (pc == null) return CommandResult.failure('no-route');
    return client.send(pc, cmd, args: args, timeout: timeout);
  }
}

void showSnack(BuildContext context, String text, {bool error = false}) {
  ScaffoldMessenger.of(context)
    ..hideCurrentSnackBar()
    ..showSnackBar(SnackBar(
      content: Text(text),
      backgroundColor: error ? Theme.of(context).colorScheme.error : null,
    ));
}

Future<bool> confirmDialog(BuildContext context, String title, String body, {String? ok}) async =>
    await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(title),
        content: Text(body),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, true), child: Text(ok ?? t('Tamam', 'OK'))),
        ],
      ),
    ) ==
    true;
