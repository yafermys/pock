import 'package:material_ui/material_ui.dart';
import '../services/l10n.dart';

import '../models/rules_view.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';

/// Kural için uygulama seçimi: yüklü uygulamalar (çalışmıyor olsa bile) veya şu an açık olanlar.
/// Seçilenleri [GroupAppView] listesi olarak döndürür.
class AppPickerScreen extends StatefulWidget {
  const AppPickerScreen({super.key, required this.api, required this.multi, this.exclude = const {}});

  final PcApi api;
  final bool multi;
  final Set<String> exclude;

  @override
  State<AppPickerScreen> createState() => _AppPickerScreenState();
}

class _AppPickerScreenState extends State<AppPickerScreen> {
  List<InstalledAppView>? _installed;
  List<ProcessView>? _running;
  String? _error;
  String _query = '';
  final Map<String, GroupAppView> _selected = {};

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load({bool refresh = false}) async {
    setState(() => _error = null);
    final results = await Future.wait([
      widget.api.read(PcCommand.appsInstalled, args: {'refresh': refresh}, timeout: const Duration(seconds: 40)),
      widget.api.read(PcCommand.processesList, timeout: const Duration(seconds: 15)),
    ]);
    if (!mounted) return;
    setState(() {
      _installed = InstalledAppView.listFrom(results[0].data);
      _running = ProcessView.listFrom(results[1].data);
      if (!results[0].ok) _error = results[0].displayMessage;
    });
  }

  bool _match(String name, String exe) {
    final q = _query.trim().toLowerCase();
    return q.isEmpty || name.toLowerCase().contains(q) || exe.contains(q);
  }

  void _pick(GroupAppView app) {
    if (!widget.multi) {
      Navigator.pop(context, [app]);
      return;
    }
    setState(() => _selected.containsKey(app.exe) ? _selected.remove(app.exe) : _selected[app.exe] = app);
  }

  Future<void> _manual() async {
    final ctrl = TextEditingController();
    final exe = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('Uygulama exe adı', 'App exe name')),
        content: TextField(
          controller: ctrl,
          autofocus: true,
          decoration: InputDecoration(hintText: t('ör. minecraft.exe', 'e.g. minecraft.exe'), border: OutlineInputBorder()),
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text.trim().toLowerCase()), child: Text(t('Ekle', 'Add'))),
        ],
      ),
    );
    ctrl.dispose();
    if (exe == null || exe.isEmpty) return;
    final full = exe.endsWith('.exe') ? exe : '$exe.exe';
    _pick(GroupAppView(exe: full, name: full, used: Duration.zero));
  }

  Widget _tile({required String exe, required String name, String? path, Widget? leading, String? subtitle}) {
    final excluded = widget.exclude.contains(exe);
    final selected = _selected.containsKey(exe);
    return ListTile(
      enabled: !excluded,
      leading: leading ?? const Icon(Icons.apps),
      title: Text(name),
      subtitle: Text(subtitle ?? exe),
      trailing: widget.multi ? Checkbox(value: selected || excluded, onChanged: excluded ? null : (_) => _pick(_app(exe, name, path))) : null,
      onTap: excluded ? null : () => _pick(_app(exe, name, path)),
    );
  }

  GroupAppView _app(String exe, String name, String? path) => GroupAppView(exe: exe, name: name, path: path, used: Duration.zero);

  @override
  Widget build(BuildContext context) {
    final installed = _installed?.where((a) => _match(a.name, a.exe)).toList();
    final running = _running?.where((a) => _match(a.name, a.exe)).toList();

    return DefaultTabController(
      length: 2,
      child: Scaffold(
        appBar: AppBar(
          title: Text(widget.multi ? t('Uygulamaları seç', 'Choose apps') : t('Uygulama seç', 'Choose app')),
          actions: [
            IconButton(tooltip: t('Elle gir', 'Enter manually'), icon: const Icon(Icons.keyboard), onPressed: _manual),
            IconButton(tooltip: t('Listeyi yenile', 'Refresh list'), icon: const Icon(Icons.refresh), onPressed: () => _load(refresh: true)),
          ],
          bottom: PreferredSize(
            preferredSize: const Size.fromHeight(112),
            child: Column(
              children: [
                Padding(
                  padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
                  child: TextField(
                    decoration: InputDecoration(
                      prefixIcon: Icon(Icons.search),
                      hintText: t('Ara', 'Search'),
                      border: OutlineInputBorder(),
                      isDense: true,
                    ),
                    onChanged: (v) => setState(() => _query = v),
                  ),
                ),
                TabBar(tabs: [Tab(text: t('Yüklü', 'Installed')), Tab(text: t('Şu an açık', 'Running now'))]),
              ],
            ),
          ),
        ),
        floatingActionButton: widget.multi && _selected.isNotEmpty
            ? FloatingActionButton.extended(
                onPressed: () => Navigator.pop(context, _selected.values.toList()),
                icon: const Icon(Icons.check),
                label: Text('${_selected.length} uygulama ekle'),
              )
            : null,
        body: TabBarView(
          children: [
            installed == null
                ? Center(child: Column(mainAxisSize: MainAxisSize.min, children: [
                    CircularProgressIndicator(),
                    SizedBox(height: 12),
                    Text(t('Yüklü uygulamalar taranıyor…', 'Looking for installed apps…')),
                  ]))
                : ListView(
                    padding: const EdgeInsets.only(bottom: 96),
                    children: [
                      if (_error != null) ListTile(title: Text(_error!)),
                      for (final a in installed)
                        _tile(
                          exe: a.exe,
                          name: a.name,
                          path: a.path,
                          leading: a.icon != null ? Image.memory(a.icon!, width: 32, height: 32) : const Icon(Icons.apps),
                          subtitle: a.source == 'store' ? '${a.exe} · Store' : a.exe,
                        ),
                      if (installed.isEmpty) ListTile(title: Text(t('Uygulama bulunamadı. Sağ üstten elle girebilirsiniz.', 'No apps found. You can enter one manually from the top right.'))),
                    ],
                  ),
            running == null
                ? const Center(child: CircularProgressIndicator())
                : ListView(
                    padding: const EdgeInsets.only(bottom: 96),
                    children: [
                      for (final p in running) _tile(exe: p.exe, name: p.name, path: p.path, subtitle: p.exe),
                      if (running.isEmpty) ListTile(title: Text(t('Açık uygulama yok.', 'No apps running.'))),
                    ],
                  ),
          ],
        ),
      ),
    );
  }
}
