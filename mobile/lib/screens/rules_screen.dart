import 'dart:async';

import 'package:material_ui/material_ui.dart';

import '../models/rules_view.dart';
import '../services/l10n.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';
import '../widgets/windows_editor.dart';
import 'group_edit_screen.dart';

/// Ek süre istekleri, ekran süresi + yatma saati, uygulama/grup kuralları ve zamanlayıcılar.
class RulesScreen extends StatefulWidget {
  const RulesScreen({super.key, required this.api});

  final PcApi api;

  @override
  State<RulesScreen> createState() => _RulesScreenState();
}

class _RulesScreenState extends State<RulesScreen> {
  static const _limitPresets = [30, 60, 90, 120, 180, 240, 300];
  static const _timerPresets = [5, 15, 30, 45, 60, 90, 120];

  RulesView? _view;

  /// Windows account whose usage and screen time are shown (null = whoever is signed in).
  String? _user;
  List<TimeRequestView> _requests = const [];
  String? _error;
  bool _loading = true;
  bool _busy = false;
  Timer? _ticker;
  Timer? _refresher;

  PcApi get api => widget.api;

  @override
  void initState() {
    super.initState();
    _load();
    _ticker = Timer.periodic(const Duration(seconds: 1), (_) {
      if (mounted && (_view?.timers.isNotEmpty ?? false)) setState(() {});
    });
    _refresher = Timer.periodic(const Duration(seconds: 30), (_) => _load(silent: true));
  }

  @override
  void dispose() {
    _ticker?.cancel();
    _refresher?.cancel();
    super.dispose();
  }

  Future<void> _load({bool silent = false}) async {
    if (!silent) setState(() => _loading = true);
    final results = await Future.wait([
      api.read(PcCommand.rulesGet, args: _user == null ? null : {'user': _user}),
      api.read(PcCommand.requestsGet),
    ]);
    if (!mounted) return;
    setState(() {
      _loading = false;
      final view = RulesView.tryParse(results[0].data);
      if (view != null) {
        _view = view;
        _user ??= view.user;
        _error = null;
      } else if (!silent || _view == null) {
        _error = results[0].ok ? t('PC servisi eski sürüm. Bilgisayarda Kurulum.cmd\'yi yeniden çalıştırın.', 'The computer runs an old version of Pock. Update it on the computer.') : results[0].displayMessage;
      }
      if (results[1].ok) _requests = TimeRequestView.listFrom(results[1].data).where((r) => r.pending).toList();
    });
  }

  /// Kural değiştiren komut; yanıttaki güncel durumla ekranı tazeler.
  Future<bool> _mutate(PcCommand cmd, Map<String, Object?> args) async {
    if (_busy) return false;
    setState(() => _busy = true);
    if (_user != null && (cmd == PcCommand.screenTimeSet || cmd == PcCommand.bonusAdd)) args = {...args, 'user': _user};
    final r = await api.run(context, cmd, args: args, reason: t('Kuralları değiştirmek için doğrulayın', 'Confirm to change the rules'));
    if (!mounted) return false;
    setState(() {
      _busy = false;
      final view = RulesView.tryParse(r?.data);
      if (view != null) _view = view;
    });
    return r?.ok ?? false;
  }

  Future<void> _resolve(TimeRequestView req, bool approve) async {
    if (await _mutate(PcCommand.requestResolve, {'id': req.id, 'approve': approve})) {
      setState(() => _requests = _requests.where((r) => r.id != req.id).toList());
    }
  }

  Future<void> _editScreenTime(ScreenTimeView st) async {
    var enabled = st.active;
    var limit = st.limitMin ?? 120;
    var action = st.action;
    var bedtime = [...st.bedtime];
    var hours = [...st.allowedHours];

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
                Text(t('Kullanım saatleri', 'Usage hours'), style: Theme.of(ctx).textTheme.titleLarge),
                const SizedBox(height: 4),
                Text(t('Bilgisayar yalnızca bu saatlerde açılır; dışında kapı ekranı çıkar ve telefon onayı gerekir.', "The computer only works during these hours; outside them the gate screen shows and needs the phone's approval."),
                    style: Theme.of(ctx).textTheme.bodySmall),
                WindowsEditor(
                  windows: hours,
                  onChanged: (w) => setLocal(() => hours = w),
                  emptyText: t('Saat sınırı yok. Örnek: hafta içi 15:00–21:00, hafta sonu 10:00–22:00.', 'No hour limits. Example: weekdays 15:00–21:00, weekends 10:00–22:00.'),
                ),
                const Divider(height: 24),
                Text(t('Günlük toplam süre (isteğe bağlı)', 'Daily total (optional)'), style: Theme.of(ctx).textTheme.titleMedium),
                SwitchListTile(
                  contentPadding: EdgeInsets.zero,
                  title: Text(t('Günlük toplam sınır', 'Daily total limit')),
                  value: enabled,
                  onChanged: (v) => setLocal(() => enabled = v),
                ),
                MinutesDropdown(
                  label: t('Günlük süre', 'Daily time'),
                  value: limit,
                  presets: _limitPresets,
                  enabled: enabled,
                  onChanged: (v) => setLocal(() => limit = v),
                ),
                const SizedBox(height: 12),
                DropdownButtonFormField<String>(
                  initialValue: action,
                  decoration: InputDecoration(labelText: t('Süre dolunca', 'When time runs out'), border: OutlineInputBorder()),
                  items: [
                    DropdownMenuItem(value: 'lock', child: Text(t('Kapı ekranı (telefon onayı gerekir)', "Gate screen (needs the phone's approval)"))),
                    DropdownMenuItem(value: 'shutdown', child: Text(t('Bilgisayarı kapat', 'Shut down the computer'))),
                  ],
                  onChanged: enabled ? (v) => setLocal(() => action = v ?? 'lock') : null,
                ),
                const Divider(height: 24),
                Text(t('Yatma saati (isteğe bağlı)', 'Bedtime (optional)'), style: Theme.of(ctx).textTheme.titleMedium),
                WindowsEditor(
                  windows: bedtime,
                  onChanged: (w) => setLocal(() => bedtime = w),
                  emptyText: t('Bu saatlerde bilgisayar kilitli tutulur (ör. hafta içi 22:00–07:00).', 'The computer stays locked during these times (e.g. weekdays 22:00–07:00).'),
                ),
                const SizedBox(height: 8),
                FilledButton(onPressed: () => Navigator.pop(ctx, true), child: Text(t('Kaydet', 'Save'))),
              ],
            ),
          ),
        ),
      ),
    );
    if (ok != true) return;
    await _mutate(PcCommand.screenTimeSet, {
      'limitMin': limit,
      'action': action,
      'enabled': enabled,
      'bedtime': bedtime.map((w) => w.toJson()).toList(),
      'allowedHours': hours.map((w) => w.toJson()).toList(),
    });
  }

  Future<void> _openGroup({GroupView? group, required bool single}) async {
    final saved = await Navigator.of(context).push<bool>(MaterialPageRoute(
      builder: (_) => GroupEditScreen(api: api, group: group, single: single),
    ));
    if (saved == true) _load(silent: true);
  }

  Future<void> _addTimer() async {
    var action = 'lock';
    var minutes = 30;
    String? groupId;
    final groups = _view?.groups ?? const <GroupView>[];

    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => StatefulBuilder(
        builder: (ctx, setLocal) => AlertDialog(
          title: Text(t('Zamanlayıcı ekle', 'Add timer')),
          content: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              DropdownButtonFormField<String>(
                initialValue: action,
                decoration: InputDecoration(labelText: t('Süre dolunca', 'When time runs out'), border: OutlineInputBorder()),
                items: [
                  DropdownMenuItem(value: 'lock', child: Text(t('Ekranı kilitle', 'Lock the screen'))),
                  DropdownMenuItem(value: 'shutdown', child: Text(t('Bilgisayarı kapat', 'Shut down the computer'))),
                  if (groups.isNotEmpty) DropdownMenuItem(value: 'close-app', child: Text(t('Uygulamayı / grubu kapat', 'Close app / group'))),
                ],
                onChanged: (v) => setLocal(() {
                  action = v ?? 'lock';
                  if (action == 'close-app') groupId ??= groups.first.id;
                }),
              ),
              if (action == 'close-app') ...[
                const SizedBox(height: 12),
                DropdownButtonFormField<String>(
                  initialValue: groupId,
                  decoration: InputDecoration(labelText: t('Ne kapatılsın?', 'Close what?'), border: OutlineInputBorder()),
                  items: [for (final g in groups) DropdownMenuItem(value: g.id, child: Text(g.name))],
                  onChanged: (v) => setLocal(() => groupId = v),
                ),
              ],
              const SizedBox(height: 12),
              MinutesDropdown(label: t('Ne kadar sonra', 'In how long'), value: minutes, presets: _timerPresets, onChanged: (v) => setLocal(() => minutes = v)),
            ],
          ),
          actions: [
            TextButton(onPressed: () => Navigator.pop(ctx, false), child: Text(t('İptal', 'Cancel'))),
            FilledButton(onPressed: () => Navigator.pop(ctx, true), child: Text(t('Başlat', 'Start'))),
          ],
        ),
      ),
    );
    if (ok != true) return;
    await _mutate(PcCommand.timerAdd, {'action': action, 'minutes': minutes, if (action == 'close-app') 'groupId': groupId});
  }

  @override
  Widget build(BuildContext context) {
    final view = _view;
    return Scaffold(
      appBar: AppBar(
        title: Text(t('Kurallar ve süreler', 'Rules and limits')),
        bottom: _busy || (_loading && view != null)
            ? const PreferredSize(preferredSize: Size.fromHeight(2), child: LinearProgressIndicator(minHeight: 2))
            : null,
      ),
      body: view == null
          ? Center(
              child: _loading
                  ? const CircularProgressIndicator()
                  : Padding(
                      padding: const EdgeInsets.all(24),
                      child: Column(mainAxisSize: MainAxisSize.min, children: [
                        Text(_error ?? t('Yüklenemedi.', "Couldn't load."), textAlign: TextAlign.center),
                        const SizedBox(height: 12),
                        FilledButton(onPressed: _load, child: Text(t('Tekrar dene', 'Try again'))),
                      ]),
                    ),
            )
          : RefreshIndicator(
              onRefresh: _load,
              child: ListView(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 32),
                children: [
                  for (final req in _requests)
                    Card(
                      color: Theme.of(context).colorScheme.tertiaryContainer,
                      child: ListTile(
                        leading: Icon(req.isUnlock ? Icons.lock_open : Icons.more_time),
                        title: Text(req.isUnlock ? t('Bilgisayarın açılması isteniyor', 'Asking to unlock the computer') : t('Ek süre isteği: ${req.targetName} +${req.minutes} dk', 'More time: ${req.targetName} +${req.minutes} min')),
                        subtitle: Text([formatAgo(req.ts), if (req.note != null) '"${req.note}"'].join(' · ')),
                        trailing: Row(mainAxisSize: MainAxisSize.min, children: [
                          IconButton(tooltip: t('Reddet', 'Decline'), icon: const Icon(Icons.close), onPressed: () => _resolve(req, false)),
                          IconButton(tooltip: t('Onayla', 'Approve'), icon: const Icon(Icons.check), onPressed: () => _resolve(req, true)),
                        ]),
                      ),
                    ),
                  if (view.users.length > 1) ...[
                    SingleChildScrollView(
                      scrollDirection: Axis.horizontal,
                      child: Row(children: [
                        for (final u in view.users)
                          Padding(
                            padding: const EdgeInsets.only(right: 8),
                            child: ChoiceChip(
                              avatar: Icon(u.exempt ? Icons.shield_outlined : Icons.person_outline, size: 18),
                              label: Text(u.current ? '${u.name} (${t('şu an', 'now')})' : u.name),
                              selected: u.sid == (_user ?? view.user),
                              onSelected: (_) {
                                setState(() => _user = u.sid);
                                _load(silent: true);
                              },
                            ),
                          ),
                      ]),
                    ),
                    const SizedBox(height: 8),
                  ],
                  if (view.userExempt)
                    _Hint(t('Bu hesap muaf: kurallar ve açılış onayı uygulanmaz. Windows hesapları ekranından değiştirebilirsiniz.',
                        'This account is exempt: no rules and no sign-in approval. Change it under Windows accounts.')),
                  _ScreenTimeCard(
                    ownRules: view.userOwnRules,
                    st: view.screenTime,
                    onEdit: () => _editScreenTime(view.screenTime),
                    onBonus: view.screenTime.active ? () => _mutate(PcCommand.bonusAdd, {'target': 'screen', 'minutes': 15}) : null,
                  ),
                  const SizedBox(height: 16),
                  // ---- Gruplar ----
                  Row(
                    children: [
                      const Icon(Icons.folder_outlined),
                      const SizedBox(width: 8),
                      Expanded(child: Text(t('Uygulama grupları', 'App groups'), style: Theme.of(context).textTheme.titleMedium)),
                      FilledButton.tonalIcon(
                        onPressed: () => _openGroup(single: false),
                        icon: const Icon(Icons.create_new_folder_outlined),
                        label: Text(t('Grup oluştur', 'Create group')),
                      ),
                    ],
                  ),
                  if (!view.groups.any((g) => !g.single))
                    _Hint(t('Birden fazla uygulamayı tek kuralla yönetin: ortak şifre, ortak süre havuzu veya '
                        'her uygulamaya aynı süre, saat aralığı ve topluca engelleme. Örnek: "Oyunlar" grubu.', 'Manage several apps with one rule: a shared password, a shared time pool or ' 'the same time for each app, hours and blocking them all at once. Example: a "Games" group.')),
                  for (final g in view.groups.where((g) => !g.single))
                    _GroupTile(group: g, onTap: () => _openGroup(group: g, single: false)),
                  const SizedBox(height: 16),

                  // ---- Tek uygulamalar ----
                  Row(
                    children: [
                      const Icon(Icons.apps),
                      const SizedBox(width: 8),
                      Expanded(child: Text(t('Tek uygulama kuralları', 'Single app rules'), style: Theme.of(context).textTheme.titleMedium)),
                      FilledButton.tonalIcon(
                        onPressed: () => _openGroup(single: true),
                        icon: const Icon(Icons.add),
                        label: Text(t('Uygulama ekle', 'Add app')),
                      ),
                    ],
                  ),
                  if (!view.groups.any((g) => g.single))
                    _Hint(t('Tek bir uygulamaya süre sınırı, engel, saat aralığı veya şifre koyun. '
                        'Uygulama o an açık olmasa da yüklü uygulamalar listesinden seçilebilir.', 'Give one app a time limit, a block, hours or a password. ' "You can pick it from installed apps even if it isn't running.")),
                  for (final g in view.groups.where((g) => g.single))
                    _GroupTile(group: g, onTap: () => _openGroup(group: g, single: true)),
                  const SizedBox(height: 16),
                  Row(
                    children: [
                      Expanded(child: Text(t('Zamanlayıcılar', 'Timers'), style: Theme.of(context).textTheme.titleMedium)),
                      IconButton(tooltip: t('Ekle', 'Add'), icon: const Icon(Icons.add), onPressed: _busy ? null : _addTimer),
                    ],
                  ),
                  if (view.timers.isEmpty) _Hint(t('Örneğin "45 dakika sonra kilitle" gibi tek seferlik geri sayım kurun.', 'Set a one-off countdown, like "lock in 45 minutes".')),
                  for (final tm in view.timers)
                    Card(
                      child: ListTile(
                        leading: Icon(switch (tm.action) {
                          'shutdown' => Icons.power_settings_new,
                          'close-app' => Icons.close,
                          _ => Icons.lock_clock,
                        }),
                        title: Text(tm.description),
                        subtitle: Text(t('${formatDuration(tm.due.difference(DateTime.now()))} kaldı', '${formatDuration(tm.due.difference(DateTime.now()))} left')),
                        trailing: IconButton(
                          tooltip: t('İptal et', 'Cancel'),
                          icon: const Icon(Icons.cancel_outlined),
                          onPressed: () => _mutate(PcCommand.timerCancel, {'id': tm.id}),
                        ),
                      ),
                    ),
                ],
              ),
            ),
    );
  }
}

class _ScreenTimeCard extends StatelessWidget {
  const _ScreenTimeCard({required this.st, required this.onEdit, required this.onBonus, this.ownRules = false});

  /// The selected account has its own usage hours (not the computer-wide ones).
  final bool ownRules;

  final ScreenTimeView st;
  final VoidCallback onEdit;
  final VoidCallback? onBonus;

  @override
  Widget build(BuildContext context) {
    final text = Theme.of(context).textTheme;
    final total = st.active ? Duration(minutes: st.limitMin! + st.bonusMin) : null;
    final progress = total == null || total.inSeconds == 0 ? null : (st.used.inSeconds / total.inSeconds).clamp(0.0, 1.0);

    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(children: [
              const Icon(Icons.schedule),
              const SizedBox(width: 8),
              Expanded(
                  child: Text(ownRules ? t('Bu hesabın kullanım saatleri', 'Usage hours for this account') : t('Kullanım saatleri ve süre', 'Usage hours and time'),
                      style: text.titleMedium)),
              IconButton(tooltip: t('Düzenle', 'Edit'), icon: const Icon(Icons.edit), onPressed: onEdit),
            ]),
            if (st.allowedHours.isEmpty)
              Text(t('Saat sınırı yok', 'No hour limits'), style: text.bodyMedium)
            else
              for (final w in st.allowedHours) Text(t('Açık: ${w.description}', 'Open: ${w.description}'), style: text.bodyMedium),
            const SizedBox(height: 8),
            Text(t('Bugün ${formatDuration(st.used)} kullanıldı', '${formatDuration(st.used)} used today'), style: text.titleLarge),
            if (total != null) ...[
              const SizedBox(height: 8),
              LinearProgressIndicator(value: progress, minHeight: 8, borderRadius: BorderRadius.circular(4)),
              const SizedBox(height: 8),
              Text(
                t('Sınır ${formatDuration(total)}${st.bonusMin > 0 ? ' (+${st.bonusMin} dk ek)' : ''} · '
                    'Kalan ${formatDuration(st.remaining ?? Duration.zero)} · '
                    '${st.action == 'shutdown' ? 'dolunca kapatılır' : 'dolunca kilitlenir'}',
                    "Limit ${formatDuration(total)}${st.bonusMin > 0 ? ' (+${st.bonusMin} min extra)' : ''} · "
                    '${formatDuration(st.remaining ?? Duration.zero)} left · '
                    "${st.action == 'shutdown' ? 'shuts down when up' : 'locks when up'}"),
                style: text.bodySmall,
              ),
              Align(
                alignment: Alignment.centerLeft,
                child: TextButton.icon(onPressed: onBonus, icon: const Icon(Icons.more_time), label: Text(t('Bugün için +15 dk', '+15 min today'))),
              ),
            ] else
              Text(t('Günlük sınır yok.', 'No daily limit.'), style: text.bodySmall),
            if (st.bedtime.isNotEmpty)
              Padding(
                padding: const EdgeInsets.only(top: 4),
                child: Text(t('Yatma saati: ${st.bedtime.map((w) => w.description).join(' · ')}', "Bedtime: ${st.bedtime.map((w) => w.description).join(' · ')}"), style: text.bodySmall),
              ),
          ],
        ),
      ),
    );
  }
}

class _GroupTile extends StatelessWidget {
  const _GroupTile({required this.group, required this.onTap});

  final GroupView group;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final g = group;
    final scheme = Theme.of(context).colorScheme;
    final total = g.hasLimit ? Duration(minutes: g.limitMin! + g.bonusMin) : null;
    final used = g.limitMode == 'shared' ? g.used : (g.apps.isEmpty ? g.used : g.apps.map((a) => a.used).reduce((a, b) => a > b ? a : b));

    final chips = <String>[
      if (!g.enabled) t('Kapalı', 'Off'),
      if (g.blocked) t('Engelli', 'Blocked'),
      if (g.hasPassword) g.unlocked ? t('Şifre (açık)', 'Password (open)') : t('Şifreli', 'Password'),
      if (g.schedule.isNotEmpty) t('${g.schedule.length} saat aralığı', '${g.schedule.length} time ranges'),
      if (!g.single) '${g.apps.length} uygulama',
      if (g.hasLimit && !g.single) g.limitMode == 'shared' ? t('Ortak havuz', 'Shared pool') : t('Her birine ayrı', 'Each separately'),
    ];
    final String line;
    if (g.blocked) {
      line = t('Engelli', 'Blocked');
    } else if (total != null) {
      line = t('Bugün ${formatDuration(used)} / ${formatDuration(total)}', 'Today ${formatDuration(used)} / ${formatDuration(total)}');
    } else {
      line = t('Bugün ${formatDuration(used)}', 'Today ${formatDuration(used)}');
    }

    return Card(
      child: ListTile(
        leading: Icon(
          g.blocked ? Icons.block : g.single ? Icons.apps : Icons.folder_outlined,
          color: g.blocked || g.blockReason != null ? scheme.error : null,
        ),
        title: Text(g.name),
        subtitle: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(line),
            if (g.blockReason != null && !g.blocked) Text(t('Şu an: ${g.blockReason}', 'Now: ${g.blockReason}'), style: TextStyle(color: scheme.error)),
            if (chips.isNotEmpty) Text(chips.join(' · '), style: Theme.of(context).textTheme.bodySmall),
            if (total != null && !g.blocked && g.enabled) ...[
              const SizedBox(height: 6),
              LinearProgressIndicator(
                value: total.inSeconds == 0 ? 1 : (used.inSeconds / total.inSeconds).clamp(0.0, 1.0),
                borderRadius: BorderRadius.circular(4),
              ),
            ],
          ],
        ),
        trailing: const Icon(Icons.chevron_right),
        onTap: onTap,
      ),
    );
  }
}

class _Hint extends StatelessWidget {
  const _Hint(this.text);
  final String text;

  @override
  Widget build(BuildContext context) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 8),
        child: Text(text, style: Theme.of(context).textTheme.bodySmall),
      );
}
