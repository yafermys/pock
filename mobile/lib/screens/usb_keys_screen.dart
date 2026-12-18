import 'package:material_ui/material_ui.dart';

import '../services/l10n.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';

/// USB flash drives that open the computer: plugging a registered drive in while the gate screen
/// is up approves it, no phone needed. Adding and removing asks for the phone's lock.
class UsbKeysScreen extends StatefulWidget {
  const UsbKeysScreen({super.key, required this.api});

  final PcApi api;

  @override
  State<UsbKeysScreen> createState() => _UsbKeysScreenState();
}

class UsbKeyItem {
  const UsbKeyItem(this.id, this.name);
  final String id;
  final String name;
}

class UsbDriveItem {
  const UsbDriveItem(this.root, this.label, this.isKey);
  final String root;
  final String label;
  final bool isKey;
}

/// `usb-keys-get` / `usb-key-add` / `usb-key-remove` data: {keys:[{id,name}], drives:[{root,label,isKey}]}.
(List<UsbKeyItem>, List<UsbDriveItem>)? parseUsbKeys(Object? data) {
  if (data is! Map<String, dynamic>) return null;
  final keys = data['keys'], drives = data['drives'];
  if (keys is! List || drives is! List) return null;
  return (
    [
      for (final k in keys)
        if (k is Map<String, dynamic> && k['id'] is String) UsbKeyItem(k['id'] as String, k['name'] as String? ?? ''),
    ],
    [
      for (final d in drives)
        if (d is Map<String, dynamic> && d['root'] is String)
          UsbDriveItem(d['root'] as String, d['label'] as String? ?? d['root'] as String, d['isKey'] == true),
    ],
  );
}

class _UsbKeysScreenState extends State<UsbKeysScreen> {
  List<UsbKeyItem>? _keys;
  List<UsbDriveItem> _drives = const [];
  String? _error;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  void _apply(Object? data) {
    final parsed = parseUsbKeys(data);
    if (parsed == null) return;
    setState(() {
      _keys = parsed.$1;
      _drives = parsed.$2;
    });
  }

  Future<void> _load() async {
    final r = await widget.api.read(PcCommand.usbKeysGet);
    if (!mounted) return;
    if (r.ok) {
      _apply(r.data);
      setState(() => _error = null);
    } else {
      setState(() => _error = r.displayMessage);
    }
  }

  Future<void> _add(UsbDriveItem drive) async {
    final ctrl = TextEditingController(text: drive.label);
    final name = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('USB anahtar yap', 'Make a USB key')),
        content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(t('Belleğe gizli bir anahtar dosyası (.pock) yazılır; içindeki diğer dosyalara dokunulmaz. '
                  'Kapı ekranı açıkken bu bellek takılınca bilgisayar açılır. Belleği bir anahtar gibi saklayın.',
              'A hidden key file (.pock) is written to the drive; nothing else on it is touched. '
                  'Plugging this drive in while the gate screen is up opens the computer. Keep it safe like a key.')),
          const SizedBox(height: 12),
          TextField(controller: ctrl, maxLength: 40, decoration: InputDecoration(labelText: t('Ad', 'Name'))),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text.trim()), child: Text(t('Anahtar yap', 'Make key'))),
        ],
      ),
    );
    if (name == null || !mounted) return;
    setState(() => _busy = true);
    final r = await widget.api.run(context, PcCommand.usbKeyAdd,
        args: {'drive': drive.root, 'name': name}, everyTime: true, reason: t('USB anahtar eklemek için doğrulayın', 'Confirm to add a USB key'));
    if (!mounted) return;
    setState(() => _busy = false);
    if (r?.ok == true) _apply(r!.data);
  }

  Future<void> _remove(UsbKeyItem key) async {
    if (!await confirmDialog(context, t('USB anahtarı kaldır', 'Remove USB key'),
        t('${key.name} artık bilgisayarı açmayacak.', "${key.name} won't open the computer anymore."), ok: t('Kaldır', 'Remove'))) {
      return;
    }
    if (!mounted) return;
    setState(() => _busy = true);
    final r = await widget.api.run(context, PcCommand.usbKeyRemove,
        args: {'id': key.id}, reason: t('USB anahtarı kaldırmak için doğrulayın', 'Confirm to remove the USB key'));
    if (!mounted) return;
    setState(() => _busy = false);
    if (r?.ok == true) _apply(r!.data);
  }

  @override
  Widget build(BuildContext context) {
    final keys = _keys;
    final text = Theme.of(context).textTheme;
    final newDrives = _drives.where((d) => !d.isKey).toList();
    return Scaffold(
      appBar: AppBar(
        title: Text(t('USB bellek anahtarları', 'USB drive keys')),
        bottom: _busy ? const PreferredSize(preferredSize: Size.fromHeight(2), child: LinearProgressIndicator(minHeight: 2)) : null,
        actions: [IconButton(tooltip: t('Yenile', 'Refresh'), icon: const Icon(Icons.refresh), onPressed: _busy ? null : _load)],
      ),
      body: keys == null
          ? Center(child: _error == null ? const CircularProgressIndicator() : Padding(padding: const EdgeInsets.all(24), child: Text(_error!)))
          : RefreshIndicator(
              onRefresh: _load,
              child: ListView(
                padding: const EdgeInsets.symmetric(vertical: 8),
                children: [
                  Padding(
                    padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
                    child: Text(t(
                        'Kapı ekranı açıkken kayıtlı bir USB bellek takılınca bilgisayar telefonsuz açılır. '
                            'Yalnızca yeni takılan bellek sayılır: takılı bırakılan bellek kapıyı açık tutmaz.',
                        'Plugging a registered USB drive in while the gate screen is up opens the computer without the phone. '
                            "Only a fresh plug-in counts: a drive left in the computer doesn't keep the gate open.")),
                  ),
                  Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text(t('Anahtarlar', 'Keys'), style: text.titleMedium)),
                  if (keys.isEmpty) ListTile(title: Text(t('Henüz USB anahtar yok.', 'No USB keys yet.'))),
                  for (final k in keys)
                    ListTile(
                      leading: const Icon(Icons.key),
                      title: Text(k.name),
                      trailing: IconButton(
                        tooltip: t('Kaldır', 'Remove'),
                        icon: const Icon(Icons.delete_outline),
                        onPressed: _busy ? null : () => _remove(k),
                      ),
                    ),
                  const Divider(),
                  Padding(
                    padding: const EdgeInsets.fromLTRB(16, 8, 16, 0),
                    child: Text(t('Bilgisayara takılı bellekler', 'Drives plugged into the computer'), style: text.titleMedium),
                  ),
                  if (newDrives.isEmpty)
                    ListTile(
                      leading: const Icon(Icons.info_outline),
                      title: Text(t('Anahtar yapılacak belleği bilgisayara takıp yenileyin.', 'Plug the drive into the computer and refresh.')),
                    ),
                  for (final d in newDrives)
                    ListTile(
                      leading: const Icon(Icons.usb),
                      title: Text(d.label),
                      trailing: FilledButton.tonal(onPressed: _busy ? null : () => _add(d), child: Text(t('Anahtar yap', 'Make key'))),
                    ),
                ],
              ),
            ),
    );
  }
}
