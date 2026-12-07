import 'package:material_ui/material_ui.dart';

import '../models/rules_view.dart';
import '../services/l10n.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';
import '../widgets/windows_editor.dart';
import 'app_picker_screen.dart';

/// Tek uygulama kuralı veya uygulama grubu oluşturma / düzenleme.
///
/// Mod: Süre sınırı (grupta ortak havuz veya her uygulamaya ayrı), Engelle, Sadece ölç.
/// Ek olarak: izin verilmeyen saatler, şifre (oturum boyunca bir kez sorulur), açık/kapalı.
class GroupEditScreen extends StatefulWidget {
  const GroupEditScreen({super.key, required this.api, this.group, this.initialApps = const [], required this.single});

  final PcApi api;
  final GroupView? group;
  final List<GroupAppView> initialApps;
  final bool single;

  @override
  State<GroupEditScreen> createState() => _GroupEditScreenState();
}

class _GroupEditScreenState extends State<GroupEditScreen> {
  static const _limitPresets = [15, 30, 45, 60, 90, 120, 180, 240];

  late final TextEditingController _name;
  late List<GroupAppView> _apps;
  late String _mode;       // limit, block, track
  late String _limitMode;  // shared, each
  late int _limit;
  late List<TimeWindowView> _schedule;
  late bool _enabled;
  late bool _passwordOn;
  final _password = TextEditingController();
  bool _saving = false;
  bool _convertToGroup = false;

  /// Windows accounts on the computer and the ones this rule applies to (empty = everyone).
  List<UserView> _accounts = const [];
  late Set<String> _users;

  GroupView? get _g => widget.group;
  bool get _isGroup => _convertToGroup || !(_g?.single ?? widget.single);

  @override
  void initState() {
    super.initState();
    final g = _g;
    _name = TextEditingController(text: g?.name ?? (widget.initialApps.length == 1 ? widget.initialApps.first.name : ''));
    _apps = [...(g?.apps ?? widget.initialApps)];
    // Mevcut gruba "Açık uygulamalar" ekranından eklenenler.
    if (g != null) _apps.addAll(widget.initialApps.where((a) => !_apps.any((x) => x.exe == a.exe)));
    _mode = g == null ? 'limit' : g.blocked ? 'block' : g.hasLimit ? 'limit' : 'track';
    _limitMode = g?.limitMode == 'each' ? 'each' : (_isGroup ? 'shared' : 'each');
    _limit = g?.limitMin ?? 60;
    _schedule = [...(g?.schedule ?? const [])];
    _enabled = g?.enabled ?? true;
    _passwordOn = g?.hasPassword ?? false;
    _users = {...?g?.users};
    widget.api.read(PcCommand.usersList).then((r) {
      if (mounted && r.ok) setState(() => _accounts = UserView.listFrom(r.data).where((u) => !u.exempt).toList());
    });
  }

  @override
  void dispose() {
    _name.dispose();
    _password.dispose();
    super.dispose();
  }

  Future<void> _addApps() async {
    final picked = await Navigator.of(context).push<List<GroupAppView>>(MaterialPageRoute(
      builder: (_) => AppPickerScreen(api: widget.api, multi: _isGroup, exclude: _apps.map((a) => a.exe).toSet()),
    ));
    if (picked == null || picked.isEmpty) return;
    setState(() {
      if (_isGroup) {
        _apps.addAll(picked.where((p) => !_apps.any((a) => a.exe == p.exe)));
      } else {
        _apps = [picked.first];
        if (_name.text.trim().isEmpty) _name.text = picked.first.name;
      }
    });
  }

  Future<void> _save() async {
    if (_apps.isEmpty) {
      showSnack(context, t('En az bir uygulama seçin.', 'Choose at least one app.'), error: true);
      return;
    }
    final newPassword = _password.text;
    if (_passwordOn && !(_g?.hasPassword ?? false) && newPassword.length < 4) {
      showSnack(context, t('Şifre en az 4 karakter olmalı.', 'The password needs at least 4 characters.'), error: true);
      return;
    }

    setState(() => _saving = true);
    final r = await widget.api.run(context, PcCommand.groupSet, args: {
      if (_g != null) 'id': _g!.id,
      'name': _name.text.trim().isEmpty ? _apps.first.name : _name.text.trim(),
      'single': !_isGroup,
      'apps': _apps.map((a) => a.toArg()).toList(),
      'enabled': _enabled,
      'blocked': _mode == 'block',
      'limitMode': _mode == 'limit' ? _limitMode : 'none',
      'limitMin': _mode == 'limit' ? _limit : null,
      'schedule': _schedule.map((w) => w.toJson()).toList(),
      'users': _users.toList(),
      if (_passwordOn && newPassword.isNotEmpty) 'password': newPassword,
      if (!_passwordOn && (_g?.hasPassword ?? false)) 'clearPassword': true,
    }, reason: t('Kuralları değiştirmek için doğrulayın', 'Confirm to change the rules'));
    if (!mounted) return;
    setState(() => _saving = false);
    if (r != null && r.ok) Navigator.of(context).pop(true);
  }

  Future<void> _delete() async {
    final g = _g;
    if (g == null) return;
    if (!await confirmDialog(context, t('Kuralı kaldır', 'Delete rule'), t('${g.name} kuralı silinecek.', 'The ${g.name} rule will be deleted.'), ok: t('Kaldır', 'Remove'))) return;
    if (!mounted) return;
    final r = await widget.api.run(context, PcCommand.groupRemove, args: {'id': g.id}, reason: t('Kuralı silmek için doğrulayın', 'Confirm to delete the rule'));
    if (mounted && r != null && r.ok) Navigator.of(context).pop(true);
  }

  Future<void> _bonus() async {
    final g = _g;
    if (g == null) return;
    final r = await widget.api.run(context, PcCommand.bonusAdd, args: {'target': g.id, 'minutes': 15},
        reason: t('Ek süre vermek için doğrulayın', 'Confirm to give extra time'));
    if (mounted && r != null && r.ok) Navigator.of(context).pop(true);
  }

  @override
  Widget build(BuildContext context) {
    final text = Theme.of(context).textTheme;
    final g = _g;
    return Scaffold(
      appBar: AppBar(
        title: Text(g == null ? (_isGroup ? t('Yeni grup', 'New group') : t('Yeni uygulama kuralı', 'New app rule')) : g.name),
        actions: [if (g != null) IconButton(tooltip: t('Kaldır', 'Remove'), icon: const Icon(Icons.delete_outline), onPressed: _delete)],
      ),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: FilledButton.icon(
            onPressed: _saving ? null : _save,
            icon: _saving
                ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))
                : const Icon(Icons.save),
            label: Text(t('Kaydet', 'Save')),
          ),
        ),
      ),
      body: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          if (_isGroup) ...[
            TextField(
              controller: _name,
              decoration: InputDecoration(labelText: t('Grup adı', 'Group name'), hintText: t('ör. Oyunlar', 'e.g. Games'), border: OutlineInputBorder()),
            ),
            const SizedBox(height: 16),
          ],
          Text(_isGroup ? t('Gruptaki uygulamalar', 'Apps in the group') : t('Uygulama', 'App'), style: text.titleMedium),
          for (final a in _apps)
            ListTile(
              contentPadding: EdgeInsets.zero,
              leading: const Icon(Icons.apps),
              title: Text(a.name),
              subtitle: Text([
                a.exe,
                if (g != null) t('Bugün ${formatDuration(a.used)}', 'Today ${formatDuration(a.used)}'),
                if (a.blockReason != null) a.blockReason!,
              ].join(' · ')),
              trailing: _isGroup
                  ? IconButton(icon: const Icon(Icons.remove_circle_outline), onPressed: () => setState(() => _apps.remove(a)))
                  : null,
            ),
          Align(
            alignment: Alignment.centerLeft,
            child: TextButton.icon(
              onPressed: _addApps,
              icon: Icon(_isGroup || _apps.isEmpty ? Icons.add : Icons.swap_horiz),
              label: Text(_isGroup ? t('Uygulama ekle', 'Add app') : (_apps.isEmpty ? t('Uygulama seç', 'Choose app') : t('Değiştir', 'Change'))),
            ),
          ),
          if (!_isGroup && _apps.isNotEmpty)
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton.icon(
                onPressed: () => setState(() {
                  _convertToGroup = true;
                  if (_name.text.trim().isEmpty || _name.text == _apps.first.name) _name.text = '${_apps.first.name} grubu';
                }),
                icon: const Icon(Icons.create_new_folder_outlined),
                label: Text(t('Gruba dönüştür (başka uygulamalar da ekle)', 'Turn into a group (add more apps)')),
              ),
            ),
          const Divider(height: 32),

          Text(t('Kural', 'Rule'), style: text.titleMedium),
          const SizedBox(height: 8),
          SegmentedButton<String>(
            segments: [
              ButtonSegment(value: 'limit', label: Text(t('Süre sınırı', 'Time limit')), icon: Icon(Icons.timer)),
              ButtonSegment(value: 'block', label: Text(t('Engelle', 'Block')), icon: Icon(Icons.block)),
              ButtonSegment(value: 'track', label: Text(t('Sadece ölç', 'Just track')), icon: Icon(Icons.insights)),
            ],
            selected: {_mode},
            onSelectionChanged: (s) => setState(() => _mode = s.first),
          ),
          if (_mode == 'limit') ...[
            const SizedBox(height: 16),
            MinutesDropdown(label: t('Günlük süre', 'Daily time'), value: _limit, presets: _limitPresets, onChanged: (v) => setState(() => _limit = v)),
            if (_isGroup) ...[
              const SizedBox(height: 8),
              RadioGroup<String>(
                groupValue: _limitMode,
                onChanged: (v) => setState(() => _limitMode = v ?? 'shared'),
                child: Column(
                  children: [
                    RadioListTile(
                      contentPadding: EdgeInsets.zero,
                      value: 'shared',
                      title: Text(t('Ortak havuz', 'Shared pool')),
                      subtitle: Text(t('Gruptaki tüm uygulamalar bu süreyi birlikte kullanır', 'All apps in the group share this time')),
                    ),
                    RadioListTile(
                      contentPadding: EdgeInsets.zero,
                      value: 'each',
                      title: Text(t('Her uygulamaya ayrı', 'Separate for each app')),
                      subtitle: Text(t('Her uygulama bu süreyi ayrı ayrı kullanabilir', 'Each app gets this much time on its own')),
                    ),
                  ],
                ),
              ),
            ],
            if (g != null && g.hasLimit)
              Align(
                alignment: Alignment.centerLeft,
                child: OutlinedButton.icon(
                  onPressed: _bonus,
                  icon: const Icon(Icons.more_time),
                  label: Text(t('Bugün için +15 dk${g.bonusMin > 0 ? ' (şu an +${g.bonusMin})' : ''}', '+15 min today${g.bonusMin > 0 ? ' (now +${g.bonusMin})' : ''}')),
                ),
              ),
          ],
          const Divider(height: 32),

          Text(t('İzin verilmeyen saatler', 'Blocked hours'), style: text.titleMedium),
          WindowsEditor(
            windows: _schedule,
            onChanged: (w) => setState(() => _schedule = w),
            emptyText: t('Örneğin ders saatleri veya hafta içi 22:00–07:00. Bu saatlerde açılırsa kapatılır.', "For example school hours, or weekdays 22:00–07:00. If it's opened during these times it gets closed."),
          ),
          const Divider(height: 32),

          SwitchListTile(
            contentPadding: EdgeInsets.zero,
            title: Text(t('Şifre ile koru', 'Password protect')),
            subtitle: Text(_isGroup
                ? t('Gruptaki uygulamalar açılırken bilgisayarda şifre sorulur (oturum boyunca bir kez). Ebeveyn PIN\'i de açar.', 'Opening apps in the group asks for a password on the computer (once per session). The parent PIN works too.')
                : t('Uygulama açılırken bilgisayarda şifre sorulur (oturum boyunca bir kez). Ebeveyn PIN\'i de açar.', 'Opening the app asks for a password on the computer (once per session). The parent PIN works too.')),
            value: _passwordOn,
            onChanged: (v) => setState(() => _passwordOn = v),
          ),
          if (_passwordOn)
            TextField(
              controller: _password,
              obscureText: true,
              maxLength: 64,
              decoration: InputDecoration(
                labelText: (g?.hasPassword ?? false) ? t('Yeni şifre (değiştirmek için)', 'New password (to change it)') : t('Şifre', 'Password'),
                helperText: t('Bilgisayar şifrenizden farklı bir şifre seçin.', "Pick something different from the computer's password."),
                border: const OutlineInputBorder(),
              ),
            ),
          if (g?.hasPassword == true && g?.unlocked == true)
            ListTile(
              contentPadding: EdgeInsets.zero,
              leading: const Icon(Icons.lock_open),
              title: Text(t('Bu oturumda şifreyle açıldı', 'Opened with the password this session')),
              trailing: TextButton(
                onPressed: () async {
                  await widget.api.run(context, PcCommand.relock, args: {'groupId': g!.id});
                  if (context.mounted) Navigator.of(context).pop(true);
                },
                child: Text(t('Yeniden kilitle', 'Lock again')),
              ),
            ),
          const Divider(height: 32),
          SwitchListTile(
            contentPadding: EdgeInsets.zero,
            title: Text(t('Kural açık', 'Rule on')),
            value: _enabled,
            onChanged: (v) => setState(() => _enabled = v),
          ),
          if (_accounts.length > 1) ...[
            const Divider(height: 32),
            Text(t('Hangi hesaplara uygulansın?', 'Which accounts does it apply to?'), style: Theme.of(context).textTheme.titleMedium),
            const SizedBox(height: 4),
            Text(t('Hiçbiri seçili değilse tüm hesaplara uygulanır.', 'With none selected, it applies to every account.'),
                style: Theme.of(context).textTheme.bodySmall),
            Wrap(spacing: 8, children: [
              for (final a in _accounts)
                FilterChip(
                  label: Text(a.name),
                  selected: _users.contains(a.sid),
                  onSelected: (v) => setState(() => v ? _users.add(a.sid) : _users.remove(a.sid)),
                ),
            ]),
          ],
        ],
      ),
    );
  }
}
