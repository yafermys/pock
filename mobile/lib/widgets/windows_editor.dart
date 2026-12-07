import 'package:material_ui/material_ui.dart';
import '../services/l10n.dart';

import '../models/rules_view.dart';

/// Saat aralıkları listesi (yatma saati, ders saati vb.). Ekle / düzenle / sil.
class WindowsEditor extends StatelessWidget {
  const WindowsEditor({super.key, required this.windows, required this.onChanged, required this.emptyText});

  final List<TimeWindowView> windows;
  final ValueChanged<List<TimeWindowView>> onChanged;
  final String emptyText;

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (windows.isEmpty)
          Padding(
            padding: const EdgeInsets.symmetric(vertical: 8),
            child: Text(emptyText, style: Theme.of(context).textTheme.bodySmall),
          ),
        for (var i = 0; i < windows.length; i++)
          ListTile(
            contentPadding: EdgeInsets.zero,
            leading: const Icon(Icons.schedule),
            title: Text('${windows[i].from} – ${windows[i].to}'),
            subtitle: Text(windows[i].daysText),
            onTap: () async {
              final w = await editWindow(context, windows[i]);
              if (w != null) onChanged([...windows]..[i] = w);
            },
            trailing: IconButton(
              tooltip: t('Sil', 'Delete'),
              icon: const Icon(Icons.delete_outline),
              onPressed: () => onChanged([...windows]..removeAt(i)),
            ),
          ),
        Align(
          alignment: Alignment.centerLeft,
          child: TextButton.icon(
            icon: const Icon(Icons.add),
            label: Text(t('Saat aralığı ekle', 'Add time range')),
            onPressed: () async {
              final w = await editWindow(context, const TimeWindowView(days: [1, 2, 3, 4, 5, 6, 7], from: '22:00', to: '07:00'));
              if (w != null) onChanged([...windows, w]);
            },
          ),
        ),
      ],
    );
  }

  static Future<TimeWindowView?> editWindow(BuildContext context, TimeWindowView initial) {
    var days = {...initial.days};
    var from = initial.from;
    var to = initial.to;

    TimeOfDay parse(String s) => TimeOfDay(hour: int.parse(s.split(':')[0]), minute: int.parse(s.split(':')[1]));
    String fmt(TimeOfDay t) => '${t.hour.toString().padLeft(2, '0')}:${t.minute.toString().padLeft(2, '0')}';

    return showDialog<TimeWindowView>(
      context: context,
      builder: (ctx) => StatefulBuilder(
        builder: (ctx, setLocal) => AlertDialog(
          title: Text(t('Saat aralığı', 'Time range')),
          content: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Wrap(
                spacing: 6,
                runSpacing: 6,
                children: [
                  for (var d = 1; d <= 7; d++)
                    FilterChip(
                      label: Text(TimeWindowView.dayNames[d - 1]),
                      selected: days.contains(d),
                      onSelected: (v) => setLocal(() => v ? days.add(d) : days.remove(d)),
                    ),
                ],
              ),
              const SizedBox(height: 12),
              Row(
                children: [
                  Expanded(
                    child: OutlinedButton(
                      onPressed: () async {
                        final t = await showTimePicker(context: ctx, initialTime: parse(from));
                        if (t != null) setLocal(() => from = fmt(t));
                      },
                      child: Text(t('Başlangıç $from', 'Start $from')),
                    ),
                  ),
                  const SizedBox(width: 8),
                  Expanded(
                    child: OutlinedButton(
                      onPressed: () async {
                        final t = await showTimePicker(context: ctx, initialTime: parse(to));
                        if (t != null) setLocal(() => to = fmt(t));
                      },
                      child: Text(t('Bitiş $to', 'End $to')),
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 8),
              Text(t('Bitiş başlangıçtan önceyse aralık ertesi güne taşar (ör. 22:00–07:00).', 'If the end is before the start, the range runs into the next day (e.g. 22:00–07:00).'),
                  style: Theme.of(ctx).textTheme.bodySmall),
            ],
          ),
          actions: [
            TextButton(onPressed: () => Navigator.pop(ctx), child: Text(t('İptal', 'Cancel'))),
            FilledButton(
              onPressed: days.isEmpty || from == to
                  ? null
                  : () => Navigator.pop(ctx, TimeWindowView(days: days.toList()..sort(), from: from, to: to)),
              child: Text(t('Tamam', 'OK')),
            ),
          ],
        ),
      ),
    );
  }
}

/// Dakika seçimi (önayarlar + mevcut değer).
class MinutesDropdown extends StatelessWidget {
  const MinutesDropdown({
    super.key,
    required this.label,
    required this.value,
    required this.presets,
    required this.onChanged,
    this.enabled = true,
  });

  final String label;
  final int value;
  final List<int> presets;
  final ValueChanged<int> onChanged;
  final bool enabled;

  @override
  Widget build(BuildContext context) {
    final options = {...presets, value}.toList()..sort();
    return DropdownButtonFormField<int>(
      initialValue: value,
      decoration: InputDecoration(labelText: label, border: const OutlineInputBorder()),
      items: [for (final m in options) DropdownMenuItem(value: m, child: Text(formatDuration(Duration(minutes: m))))],
      onChanged: enabled ? (v) => onChanged(v ?? value) : null,
    );
  }
}
