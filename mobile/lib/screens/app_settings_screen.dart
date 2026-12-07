import 'package:material_ui/material_ui.dart';

import '../services/l10n.dart';

import '../services/app_settings.dart';
import '../services/app_updater.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';
import '../services/pc_store.dart';

/// Telefon uygulamasının ayarları: tema ve kendi güncellemesi.
class AppSettingsScreen extends StatefulWidget {
  const AppSettingsScreen({super.key, required this.settings, required this.store, required this.client});

  final AppSettings settings;
  final PcStore store;
  final PcClient client;

  @override
  State<AppSettingsScreen> createState() => _AppSettingsScreenState();
}

class _AppSettingsScreenState extends State<AppSettingsScreen> {
  final _updater = AppUpdater();
  String _version = '…';
  int _build = 0;
  String? _feedFromPc;
  AppUpdateInfo? _update;
  String? _status;
  double? _progress;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    AppUpdater.current().then((v) {
      if (mounted) {
        setState(() {
          _version = v.$1;
          _build = v.$2;
        });
      }
    });
    _loadFeedFromPc();
  }

  /// Kaynak telefonda ayarlı değilse bilgisayardaki güncelleme kaynağı kullanılır.
  Future<void> _loadFeedFromPc() async {
    for (final pc in widget.store.pcs) {
      final r = await widget.client.send(pc, PcCommand.settingsGet, timeout: const Duration(seconds: 4));
      final url = (r.data as Map<String, dynamic>?)?['updateFeedUrl'] as String?;
      if (url != null) {
        if (mounted) setState(() => _feedFromPc = url);
        return;
      }
    }
  }

  String? get _feed => widget.settings.feedUrl ?? _feedFromPc;

  Future<void> _check() async {
    final feed = _feed;
    if (feed == null) {
      setState(() => _status = t('Güncelleme kaynağı ayarlanmadı.', 'No update source set.'));
      return;
    }
    setState(() {
      _busy = true;
      _status = t('Denetleniyor…', 'Checking…');
      _update = null;
    });
    try {
      final u = await _updater.check(feed, currentBuild: _build);
      setState(() {
        _update = u;
        _status = u == null ? t('Uygulama güncel.', 'The app is up to date.') : t('Yeni sürüm: ${u.version}', 'New version: ${u.version}');
      });
    } catch (e) {
      setState(() => _status = e.toString());
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _install() async {
    final u = _update;
    if (u == null) return;
    setState(() {
      _busy = true;
      _progress = 0;
      _status = t('İndiriliyor…', 'Downloading…');
    });
    try {
      final file = await _updater.download(u, onProgress: (p) {
        if (mounted) setState(() => _progress = p);
      });
      setState(() => _status = t('Doğrulandı. Kurulum ekranı açılıyor…', 'Verified. Opening the installer…'));
      await _updater.install(file);
    } catch (e) {
      setState(() => _status = e.toString());
    } finally {
      if (mounted) {
        setState(() {
          _busy = false;
          _progress = null;
        });
      }
    }
  }

  Future<void> _editFeed() async {
    final ctrl = TextEditingController(text: widget.settings.feedUrl ?? '');
    final value = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('Güncelleme kaynağı', 'Update source')),
        content: Column(mainAxisSize: MainAxisSize.min, children: [
          Text(t('manifest.json adresi (https). Boş bırakılırsa bilgisayarda ayarlı kaynak kullanılır.', "manifest.json address (https). Leave empty to use the computer's source.")),
          const SizedBox(height: 12),
          TextField(
            controller: ctrl,
            keyboardType: TextInputType.url,
            decoration: const InputDecoration(hintText: 'https://…/manifest.json', border: OutlineInputBorder()),
          ),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text.trim()), child: Text(t('Kaydet', 'Save'))),
        ],
      ),
    );
    ctrl.dispose();
    if (value == null) return;
    if (value.isNotEmpty && !value.startsWith('https://')) {
      if (mounted) showSnack(context, t('Adres https:// ile başlamalı.', 'The address must start with https://.'), error: true);
      return;
    }
    await widget.settings.setFeedUrl(value);
    if (mounted) setState(() {});
  }

  @override
  Widget build(BuildContext context) {
    final text = Theme.of(context).textTheme;
    return Scaffold(
      appBar: AppBar(title: Text(t('Uygulama ayarları', 'App settings'))),
      body: ListView(
        children: [
          Padding(padding: const EdgeInsets.fromLTRB(16, 16, 16, 4), child: Text(t('Tema', 'Theme'), style: text.titleMedium)),
          ListenableBuilder(
            listenable: widget.settings,
            builder: (context, _) => Padding(
              padding: const EdgeInsets.symmetric(horizontal: 16),
              child: SegmentedButton<ThemeMode>(
                segments: [
                  ButtonSegment(value: ThemeMode.system, label: Text(t('Sistem', 'System')), icon: Icon(Icons.brightness_auto)),
                  ButtonSegment(value: ThemeMode.light, label: Text(t('Açık', 'Light')), icon: Icon(Icons.light_mode)),
                  ButtonSegment(value: ThemeMode.dark, label: Text(t('Koyu', 'Dark')), icon: Icon(Icons.dark_mode)),
                ],
                selected: {widget.settings.theme},
                onSelectionChanged: (s) => widget.settings.setTheme(s.first),
              ),
            ),
          ),
          Padding(padding: const EdgeInsets.fromLTRB(16, 16, 16, 4), child: Text(t('Dil', 'Language'), style: text.titleMedium)),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: SegmentedButton<String>(
              segments: [
                ButtonSegment(value: 'system', label: Text(Lang.label('system')), icon: const Icon(Icons.phone_android)),
                const ButtonSegment(value: 'tr', label: Text('Türkçe')),
                const ButtonSegment(value: 'en', label: Text('English')),
              ],
              selected: {widget.settings.language},
              onSelectionChanged: (s) => widget.settings.setLanguage(s.first),
            ),
          ),
          const Divider(height: 32),
          Padding(padding: const EdgeInsets.fromLTRB(16, 0, 16, 4), child: Text(t('Güncelleme', 'Updates'), style: text.titleMedium)),
          ListTile(leading: const Icon(Icons.info_outline), title: Text(t('Sürüm', 'Version')), subtitle: Text('$_version ($_build)')),
          ListTile(
            leading: const Icon(Icons.cloud_outlined),
            title: Text(t('Güncelleme kaynağı', 'Update source')),
            subtitle: Text(widget.settings.feedUrl ?? (_feedFromPc != null ? t('Bilgisayardan: $_feedFromPc', 'From the computer: $_feedFromPc') : t('Ayarlanmadı', 'Not set'))),
            trailing: const Icon(Icons.edit),
            onTap: _editFeed,
          ),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Row(children: [
              OutlinedButton.icon(
                onPressed: _busy ? null : _check,
                icon: const Icon(Icons.refresh),
                label: Text(t('Güncellemeleri denetle', 'Check for updates')),
              ),
              const SizedBox(width: 8),
              if (_update != null)
                FilledButton.icon(
                  onPressed: _busy ? null : _install,
                  icon: const Icon(Icons.system_update),
                  label: Text(t('İndir ve kur', 'Download and install')),
                ),
            ]),
          ),
          if (_progress != null)
            Padding(padding: const EdgeInsets.all(16), child: LinearProgressIndicator(value: _progress)),
          if (_status != null) Padding(padding: const EdgeInsets.all(16), child: Text(_status!)),
          if (_update?.notes != null) Padding(padding: const EdgeInsets.symmetric(horizontal: 16), child: Text(_update!.notes!)),
          Padding(
            padding: EdgeInsets.all(16),
            child: Text(t('Güncellemeler imzalıdır: imza veya dosya özeti tutmazsa kurulum yapılmaz. '
                'Android ilk seferde "bilinmeyen uygulamaları yükleme" izni isteyebilir.', "Updates are signed: if the signature or the file hash doesn't match, nothing is installed. " 'The first time, Android may ask you to allow installing unknown apps.')),
          ),
        ],
      ),
    );
  }
}
