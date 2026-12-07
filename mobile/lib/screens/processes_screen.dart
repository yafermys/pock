import 'package:material_ui/material_ui.dart';
import '../services/l10n.dart';

import '../models/rules_view.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';
import 'group_edit_screen.dart';

/// Bilgisayarda şu an açık uygulamalar: kapat, kural ekle veya birkaçını seçip grupla.
class ProcessesScreen extends StatefulWidget {
  const ProcessesScreen({super.key, required this.api});

  final PcApi api;

  @override
  State<ProcessesScreen> createState() => _ProcessesScreenState();
}

class _ProcessesScreenState extends State<ProcessesScreen> {
  List<ProcessView>? _list;
  String? _error;
  final Set<String> _killing = {};
  final Map<String, ProcessView> _selected = {};

  bool get _selecting => _selected.isNotEmpty;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final r = await widget.api.read(PcCommand.processesList, timeout: const Duration(seconds: 15));
    if (!mounted) return;
    setState(() {
      _list = r.ok ? ProcessView.listFrom(r.data) : _list;
      _error = r.ok ? null : r.displayMessage;
    });
  }

  void _toggle(ProcessView p) =>
      setState(() => _selected.containsKey(p.exe) ? _selected.remove(p.exe) : _selected[p.exe] = p);

  List<GroupAppView> get _selectedApps =>
      _selected.values.map((p) => GroupAppView(exe: p.exe, name: p.name, path: p.path, used: Duration.zero)).toList();

  Future<void> _kill(ProcessView p) async {
    if (!await confirmDialog(context, t('${p.name} kapatılsın mı?', 'Close ${p.name}?'),
        t('Kaydedilmemiş çalışmalar kaybolabilir.${p.count > 1 ? ' (${p.count} süreç)' : ''}', "Unsaved work may be lost.${p.count > 1 ? ' (${p.count} processes)' : ''}"), ok: t('Kapat', 'Close'))) {
      return;
    }
    if (!mounted) return;
    setState(() => _killing.add(p.exe));
    final r = await widget.api.run(context, PcCommand.processKill, args: {'exe': p.exe}, reason: t('${p.name} uygulamasını kapatmak için doğrulayın', 'Confirm to close ${p.name}'));
    if (!mounted) return;
    setState(() {
      _killing.remove(p.exe);
      if (r != null && r.ok) _list = ProcessView.listFrom(r.data);
    });
  }

  Future<void> _openEditor({GroupView? group, required bool single, required List<GroupAppView> apps}) async {
    final saved = await Navigator.of(context).push<bool>(MaterialPageRoute(
      builder: (_) => GroupEditScreen(api: widget.api, group: group, single: single, initialApps: apps),
    ));
    if (saved == true) setState(_selected.clear);
    _load();
  }

  /// Seçilenleri mevcut bir gruba ekle.
  Future<void> _addToGroup() async {
    final r = await widget.api.read(PcCommand.rulesGet);
    if (!mounted) return;
    final groups = RulesView.tryParse(r.data)?.groups.where((g) => !g.single).toList() ?? [];
    final picked = await showModalBottomSheet<GroupView>(
      context: context,
      showDragHandle: true,
      builder: (ctx) => SafeArea(
        child: ListView(
          shrinkWrap: true,
          children: [
            ListTile(title: Text(t('Hangi gruba eklensin?', 'Add to which group?'), style: TextStyle(fontWeight: FontWeight.w600))),
            for (final g in groups)
              ListTile(
                leading: const Icon(Icons.folder_outlined),
                title: Text(g.name),
                subtitle: Text('${g.apps.length} uygulama'),
                onTap: () => Navigator.pop(ctx, g),
              ),
            if (groups.isEmpty) ListTile(title: Text(t('Henüz grup yok. "Grup oluştur" ile başlayın.', 'No groups yet. Start with "Create group".'))),
          ],
        ),
      ),
    );
    if (picked != null) await _openEditor(group: picked, single: false, apps: _selectedApps);
  }

  @override
  Widget build(BuildContext context) {
    final list = _list;
    return Scaffold(
      appBar: _selecting
          ? AppBar(
              leading: IconButton(icon: const Icon(Icons.close), onPressed: () => setState(_selected.clear)),
              title: Text(t('${_selected.length} seçildi', '${_selected.length} selected')),
              actions: [
                TextButton.icon(
                  onPressed: _addToGroup,
                  icon: const Icon(Icons.drive_file_move_outline),
                  label: Text(t('Gruba ekle', 'Add to group')),
                ),
              ],
            )
          : AppBar(
              title: Text(t('Açık uygulamalar', 'Running apps')),
              actions: [IconButton(tooltip: t('Yenile', 'Refresh'), icon: const Icon(Icons.refresh), onPressed: _load)],
            ),
      floatingActionButton: _selecting
          ? FloatingActionButton.extended(
              onPressed: () => _openEditor(single: false, apps: _selectedApps),
              icon: const Icon(Icons.create_new_folder_outlined),
              label: Text(t('Grup oluştur', 'Create group')),
            )
          : null,
      body: list == null
          ? Center(child: _error != null ? Text(_error!) : const CircularProgressIndicator())
          : RefreshIndicator(
              onRefresh: _load,
              child: ListView(
                padding: const EdgeInsets.only(bottom: 96),
                children: [
                  if (!_selecting)
                    Padding(
                      padding: EdgeInsets.fromLTRB(16, 12, 16, 4),
                      child: Text(t('Gruplamak için uygulamaların solundaki kutuları işaretleyin.', 'Tick the boxes next to apps to group them.')),
                    ),
                  if (_error != null) ListTile(title: Text(_error!)),
                  for (final p in list)
                    ListTile(
                      leading: Checkbox(value: _selected.containsKey(p.exe), onChanged: (_) => _toggle(p)),
                      title: Text(p.name),
                      subtitle: Text([
                        p.exe,
                        '${p.memoryMb.toStringAsFixed(0)} MB',
                        if (p.count > 1) t('${p.count} süreç', '${p.count} processes'),
                        if (p.groupIds.isNotEmpty) t('kurallı', 'has a rule'),
                      ].join(' · ')),
                      onTap: _selecting ? () => _toggle(p) : null,
                      onLongPress: () => _toggle(p),
                      trailing: _killing.contains(p.exe)
                          ? const SizedBox(width: 24, height: 24, child: CircularProgressIndicator(strokeWidth: 2))
                          : _selecting
                              ? null
                              : PopupMenuButton<String>(
                                  onSelected: (v) => v == 'kill'
                                      ? _kill(p)
                                      : _openEditor(
                                          single: true,
                                          apps: [GroupAppView(exe: p.exe, name: p.name, path: p.path, used: Duration.zero)]),
                                  itemBuilder: (_) => [
                                    PopupMenuItem(value: 'kill', child: ListTile(leading: Icon(Icons.close), title: Text(t('Kapat', 'Close')))),
                                    PopupMenuItem(value: 'rule', child: ListTile(leading: Icon(Icons.rule), title: Text(t('Kural ekle', 'Add rule')))),
                                  ],
                                ),
                    ),
                  if (list.isEmpty) ListTile(title: Text(t('Açık uygulama yok.', 'No apps running.'))),
                  Padding(
                    padding: EdgeInsets.all(16),
                    child: Text(t('Windows sistem bileşenleri listelenmez ve kapatılamaz.', "Windows system components aren't listed and can't be closed.")),
                  ),
                ],
              ),
            ),
    );
  }
}
