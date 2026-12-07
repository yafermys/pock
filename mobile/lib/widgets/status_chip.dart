import 'package:material_ui/material_ui.dart';
import '../services/l10n.dart';

import '../services/pc_client.dart';

/// Bir PC'nin son bilinen durumu.
class PcStatus {
  const PcStatus({this.result, this.loading = false});

  final CommandResult? result;
  final bool loading;
}

class StatusChip extends StatelessWidget {
  const StatusChip({super.key, required this.status});

  final PcStatus status;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final (String text, IconData icon, Color color) = switch (status) {
      PcStatus(loading: true) => (t('Kontrol ediliyor', 'Checking'), Icons.sync, scheme.outline),
      PcStatus(result: null) => (t('Bilinmiyor', 'Unknown'), Icons.help_outline, scheme.outline),
      PcStatus(result: final r?) when r.isOffline => (t('Çevrimdışı', 'Offline'), Icons.cloud_off, scheme.outline),
      PcStatus(result: final r?) when !r.ok => (t('Hata', 'Error'), Icons.error_outline, scheme.error),
      PcStatus(result: final r?) when r.locked == true => (t('Kilitli', 'Locked'), Icons.lock, Colors.orange),
      PcStatus(result: final r?) when r.locked == false => (t('Açık', 'Unlocked'), Icons.lock_open, Colors.green),
      _ => (t('Bağlı', 'Connected'), Icons.check_circle_outline, Colors.green),
    };
    return Chip(
      avatar: status.loading
          ? const SizedBox(width: 16, height: 16, child: CircularProgressIndicator(strokeWidth: 2))
          : Icon(icon, size: 18, color: color),
      label: Text(text),
      visualDensity: VisualDensity.compact,
    );
  }
}
