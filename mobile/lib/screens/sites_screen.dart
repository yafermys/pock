import 'package:material_ui/material_ui.dart';

import '../models/rules_view.dart';
import '../services/l10n.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';
import '../widgets/windows_editor.dart';

/// Blocked websites (through the computer's hosts file).
class SitesScreen extends StatefulWidget {
  const SitesScreen({super.key, required this.api});

  final PcApi api;

  @override
  State<SitesScreen> createState() => _SitesScreenState();
}

class _SitesScreenState extends State<SitesScreen> {
  List<SiteView>? _sites;
  String? _error;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final r = await widget.api.read(PcCommand.rulesGet);
    if (!mounted) return;
    final view = RulesView.tryParse(r.data);
    setState(() {
      _sites = view?.sites;
      _error = view == null ? r.displayMessage : null;
    });
  }

  Future<void> _mutate(PcCommand cmd, Map<String, Object?> args) async {
    setState(() => _busy = true);
    final r = await widget.api.run(context, cmd, args: args, reason: t('Site kurallarını değiştirmek için doğrulayın', 'Confirm to change website rules'));
    if (!mounted) return;
    final view = RulesView.tryParse(r?.data);
    setState(() {
      _busy = false;
      if (view != null) _sites = view.sites;
    });
  }

  Future<void> _edit([SiteView? site]) async {
    final domain = TextEditingController(text: site?.domain ?? '');
    var always = site?.always ?? true;
    var enabled = site?.enabled ?? true;
    var schedule = [...?site?.schedule];

    final ok = await showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (ctx) => StatefulBuilder(
        builder: (ctx, setLocal) => Padding(
          padding: EdgeInsets.fromLTRB(16, 0, 16, 16 + MediaQuery.of(ctx).viewInsets.bottom),
          child: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Text(site == null ? t('Site engelle', 'Block a website') : site.domain, style: Theme.of(ctx).textTheme.titleLarge),
                const SizedBox(height: 12),
                TextField(
                  controller: domain,
                  enabled: site == null,
                  autofocus: site == null,
                  keyboardType: TextInputType.url,
                  decoration: InputDecoration(
                    labelText: t('Alan adı', 'Domain'),
                    hintText: 'youtube.com',
                    border: const OutlineInputBorder(),
                  ),
                ),
                SwitchListTile(
                  contentPadding: EdgeInsets.zero,
                  title: Text(t('Kural açık', 'Rule on')),
                  value: enabled,
                  onChanged: (v) => setLocal(() => enabled = v),
                ),
                SegmentedButton<bool>(
                  segments: [
                    ButtonSegment(value: true, label: Text(t('Her zaman', 'Always')), icon: const Icon(Icons.block)),
                    ButtonSegment(value: false, label: Text(t('Belirli saatlerde', 'At set times')), icon: const Icon(Icons.schedule)),
                  ],
                  selected: {always},
                  onSelectionChanged: (s) => setLocal(() => always = s.first),
                ),
                if (!always)
                  WindowsEditor(
                    windows: schedule,
                    onChanged: (w) => setLocal(() => schedule = w),
                    emptyText: t('Site bu saatlerde engellenir. Örnek: hafta içi 08:00–16:00.',
                        'The site is blocked during these times. Example: weekdays 08:00–16:00.'),
                  ),
                const SizedBox(height: 12),
                FilledButton(onPressed: () => Navigator.pop(ctx, true), child: Text(t('Kaydet', 'Save'))),
                if (site != null)
                  TextButton(
                    onPressed: () => Navigator.pop(ctx, false),
                    style: TextButton.styleFrom(foregroundColor: Theme.of(ctx).colorScheme.error),
                    child: Text(t('Kuralı sil', 'Delete rule')),
                  ),
              ],
            ),
          ),
        ),
      ),
    );
    final text = domain.text.trim();
    domain.dispose();
    if (ok == null) return;
    if (ok == false && site != null) {
      await _mutate(PcCommand.siteRemove, {'id': site.id});
      return;
    }
    if (text.isEmpty) return;
    await _mutate(PcCommand.siteSet, {
      if (site != null) 'id': site.id,
      if (site == null) 'domain': text,
      'enabled': enabled,
      'always': always,
      'schedule': schedule.map((w) => w.toJson()).toList(),
    });
  }

  @override
  Widget build(BuildContext context) {
    final sites = _sites;
    return Scaffold(
      appBar: AppBar(
        title: Text(t('Web siteleri', 'Websites')),
        bottom: _busy ? const PreferredSize(preferredSize: Size.fromHeight(2), child: LinearProgressIndicator(minHeight: 2)) : null,
      ),
      floatingActionButton: sites == null
          ? null
          : FloatingActionButton.extended(
              onPressed: _busy ? null : () => _edit(),
              icon: const Icon(Icons.add),
              label: Text(t('Site ekle', 'Add site')),
            ),
      body: sites == null
          ? Center(
              child: _error == null
                  ? const CircularProgressIndicator()
                  : Padding(
                      padding: const EdgeInsets.all(24),
                      child: Column(mainAxisSize: MainAxisSize.min, children: [
                        Text(_error!, textAlign: TextAlign.center),
                        const SizedBox(height: 12),
                        FilledButton(onPressed: _load, child: Text(t('Tekrar dene', 'Try again'))),
                      ]),
                    ),
            )
          : RefreshIndicator(
              onRefresh: _load,
              child: ListView(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 96),
                children: [
                  Text(
                    t('Engellenen siteler bu bilgisayardaki tüm tarayıcılarda açılmaz. Alt alan adları (ör. music.youtube.com) '
                        'ayrıca eklenmelidir. Engel açıkken tarayıcıların "güvenli DNS" ayarı kapatılır.',
                        'Blocked sites won\'t open in any browser on this computer. Subdomains (e.g. music.youtube.com) need '
                        'their own entry. While something is blocked, the browsers\' "secure DNS" setting is turned off.'),
                    style: Theme.of(context).textTheme.bodySmall,
                  ),
                  const SizedBox(height: 8),
                  if (sites.isEmpty)
                    Padding(
                      padding: const EdgeInsets.symmetric(vertical: 32),
                      child: Text(t('Henüz engellenen site yok.', 'No blocked sites yet.'), textAlign: TextAlign.center),
                    ),
                  for (final s in sites)
                    Card(
                      child: ListTile(
                        leading: Icon(s.blockedNow ? Icons.block : Icons.public, color: s.blockedNow ? Theme.of(context).colorScheme.error : null),
                        title: Text(s.domain),
                        subtitle: Text([
                          if (!s.enabled) t('Kapalı', 'Off')
                          else if (s.always) t('Her zaman engelli', 'Always blocked')
                          else ...s.schedule.map((w) => w.description),
                          if (s.enabled && !s.always) s.blockedNow ? t('Şu an engelli', 'Blocked now') : t('Şu an açık', 'Open now'),
                        ].join(' · ')),
                        trailing: const Icon(Icons.chevron_right),
                        onTap: _busy ? null : () => _edit(s),
                      ),
                    ),
                ],
              ),
            ),
    );
  }
}