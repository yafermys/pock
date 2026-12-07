import 'package:material_ui/material_ui.dart';

import '../models/paired_pc.dart';
import '../models/rules_view.dart';
import '../services/auth_gate.dart';
import '../services/l10n.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';
import '../services/pc_store.dart';
import '../services/wake_on_lan.dart';
import '../widgets/status_chip.dart';
import 'activity_screen.dart';
import 'pc_settings_screen.dart';
import 'processes_screen.dart';
import 'rules_screen.dart';
import 'sites_screen.dart';
import 'users_screen.dart';

/// Tek bir bilgisayarın kontrol ekranı.
class PcScreen extends StatefulWidget {
  const PcScreen({
    super.key,
    required this.pcId,
    required this.store,
    required this.client,
    required this.authGate,
  });

  final String pcId;
  final PcStore store;
  final PcClient client;
  final AuthGate authGate;

  @override
  State<PcScreen> createState() => _PcScreenState();
}

class _PcScreenState extends State<PcScreen> {
  late final PcApi _api = PcApi(pcId: widget.pcId, store: widget.store, client: widget.client, authGate: widget.authGate);
  PcStatus _status = const PcStatus();
  PcCommand? _running;
  int? _serverVersion;
  GateView? _gate;

  PairedPc? get _pc => widget.store.byId(widget.pcId);

  @override
  void initState() {
    super.initState();
    _refresh();
  }

  /// "hello": durum, sürüm ve PC'nin güncel Tailscale adresi.
  Future<void> _refresh() async {
    final pc = _pc;
    if (pc == null) return;
    setState(() => _status = PcStatus(result: _status.result, loading: true));
    final r = await widget.client.send(pc, PcCommand.hello, timeout: const Duration(seconds: 6));
    if (!mounted) return;

    final data = r.data;
    if (r.ok && data is Map<String, dynamic>) {
      _serverVersion = data['version'] as int?;
      _gate = GateView.tryParse(data['gate']);
      var updated = pc;
      final ts = data['tailscale'] as String?;
      if (ts != null && ts != pc.tailscaleHost && PairedPc.isValidTailscaleHost(ts)) updated = updated.copyWith(tailscaleHost: ts);
      // Remember the MAC so the computer can be woken up later when it's off.
      final mac = data['mac'] as String?;
      final bc = data['broadcast'] as String?;
      if (WakeOnLan.isValidMac(mac) && (mac != pc.mac || bc != pc.broadcast)) updated = updated.copyWith(mac: mac, broadcast: bc);
      if (!identical(updated, pc)) await widget.store.upsert(updated);
    } else if (r.error == 'unknown-command') {
      _serverVersion = 1;
    }
    if (mounted) setState(() => _status = PcStatus(result: r.error == 'unknown-command' ? null : r));
  }

  /// Kilitlerken açık uygulamalara ne olacağını seçtirir.
  Future<void> _lockWithMode() async {
    final mode = await showModalBottomSheet<String>(
      context: context,
      showDragHandle: true,
      builder: (ctx) => SafeArea(
        child: Column(mainAxisSize: MainAxisSize.min, children: [
          Text(t('Nasıl kilitlensin?', 'How should it lock?'), style: Theme.of(ctx).textTheme.titleMedium),
          const SizedBox(height: 4),
          ListTile(
            leading: const Icon(Icons.settings_suggest),
            title: Text(t('Varsayılan', 'Default')),
            subtitle: Text(t('Ayarlarda seçili kilitleme modu', 'The lock mode from settings')),
            onTap: () => Navigator.pop(ctx, ''),
          ),
          for (final e in SettingsView.lockModes.entries)
            ListTile(
              leading: Icon(switch (e.key) { 'close' => Icons.close, 'suspend' => Icons.pause_circle, _ => Icons.fullscreen }),
              title: Text(e.value.$1),
              subtitle: Text(e.value.$2),
              onTap: () => Navigator.pop(ctx, e.key),
            ),
        ]),
      ),
    );
    if (mode == null) return;
    await _run(PcCommand.lock, args: mode.isEmpty ? null : {'mode': mode});
  }

  Future<void> _run(PcCommand cmd, {int? delaySec, Map<String, Object?>? args}) async {
    final pc = _pc;
    if (pc == null || _running != null) return;
    setState(() => _running = cmd);
    final r = await _api.run(context, cmd,
        delaySec: delaySec,
        args: args,
        everyTime: true,
        reason: switch (cmd) {
          PcCommand.unlock => t('${pc.label} kilidini açmak için doğrulayın', 'Confirm to unlock ${pc.label}'),
          PcCommand.shutdown => t('${pc.label} bilgisayarını kapatmak için doğrulayın', 'Confirm to shut down ${pc.label}'),
          PcCommand.restart => t('${pc.label} bilgisayarını yeniden başlatmak için doğrulayın', 'Confirm to restart ${pc.label}'),
          _ => null,
        },
        timeout: const Duration(seconds: 20));
    if (!mounted) return;
    setState(() {
      _running = null;
      if (r != null && r.ok) _status = PcStatus(result: CommandResult(ok: true, locked: r.locked ?? _status.result?.locked, route: r.route));
    });
    if (r != null && r.ok && (cmd == PcCommand.lock || cmd == PcCommand.unlock)) _refresh();
  }

  /// Kapı ekranını kaldır. Süreye bağlı kapıda (saat dışı / süre doldu) ne kadar izin verileceği sorulur.
  Future<void> _approveGate(GateView gate) async {
    int? minutes;
    if (gate.timeBased) {
      minutes = await showModalBottomSheet<int>(
        context: context,
        showDragHandle: true,
        builder: (ctx) => SafeArea(
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            Text(t('Ne kadar süre izin verilsin?', 'Allow for how long?'), style: Theme.of(ctx).textTheme.titleMedium),
            for (final (label, m) in [(t('15 dakika', '15 minutes'), 15), (t('30 dakika', '30 minutes'), 30), (t('1 saat', '1 hour'), 60), (t('2 saat', '2 hours'), 120), (t('4 saat', '4 hours'), 240)])
              ListTile(title: Text(label), onTap: () => Navigator.pop(ctx, m)),
          ]),
        ),
      );
      if (minutes == null) return;
    }
    if (!mounted) return;
    final r = await _api.run(context, PcCommand.gateApprove,
        args: {if (minutes != null) 'minutes': minutes}, everyTime: true, reason: t('Bilgisayarı açmak için doğrulayın', 'Confirm to unlock the computer'));
    if (r != null && r.ok) _refresh();
  }

  Future<void> _powerAction(PcCommand cmd) async {
    final delay = await showModalBottomSheet<int>(
      context: context,
      showDragHandle: true,
      builder: (ctx) => SafeArea(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Padding(
              padding: const EdgeInsets.only(bottom: 8),
              child: Text(
                cmd == PcCommand.shutdown ? t('Ne zaman kapatılsın?', 'When should it shut down?') : t('Ne zaman yeniden başlatılsın?', 'When should it restart?'),
                style: Theme.of(ctx).textTheme.titleMedium,
              ),
            ),
            for (final (label, sec) in [
              (t('10 saniye sonra', 'In 10 seconds'), 10),
              (t('1 dakika sonra', 'In 1 minute'), 60),
              (t('5 dakika sonra', 'In 5 minutes'), 300),
              (t('15 dakika sonra', 'In 15 minutes'), 900),
              (t('Hemen', 'Now'), 0),
            ])
              ListTile(title: Text(label), onTap: () => Navigator.pop(ctx, sec)),
          ],
        ),
      ),
    );
    if (delay == null) return;
    await _run(cmd, delaySec: delay);
  }

  Future<void> _wake(PairedPc pc) async {
    final sent = await WakeOnLan.send(pc);
    if (!mounted) return;
    showSnack(
        context,
        sent
            ? t('Uyandırma sinyali gönderildi. Bilgisayarın açılması bir dakika sürebilir.',
                'Wake-up signal sent. The computer may take a minute to start.')
            : t('Gönderilemedi. Telefon bilgisayarla aynı ağda olmalı.', 'Couldn\'t send it. The phone has to be on the same network as the computer.'),
        error: !sent);
    if (sent) Future<void>.delayed(const Duration(seconds: 30), () => mounted ? _refresh() : null);
  }

  Future<void> _rename(PairedPc pc) async {
    final ctrl = TextEditingController(text: pc.label);
    final name = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('Adı değiştir', 'Rename')),
        content: TextField(controller: ctrl, autofocus: true),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text.trim()), child: Text(t('Kaydet', 'Save'))),
        ],
      ),
    );
    ctrl.dispose();
    if (name != null && name.isNotEmpty) await widget.store.upsert(pc.copyWith(label: name));
    if (mounted) setState(() {});
  }

  Future<void> _remove(PairedPc pc) async {
    final ok = await confirmDialog(
      context,
      t('Bilgisayarı kaldır', 'Remove computer'),
      t('${pc.label} bu telefondan silinecek.\n\n'
          'Telefonun erişimini bilgisayar tarafında da kapatmak için bilgisayarda Pock > Telefonlar bölümünden kaldırın.', '${pc.label} will be removed from this phone.\n\n' "To also revoke the phone's access on the computer, remove it under Pock > Phones there."),
      ok: t('Kaldır', 'Remove'),
    );
    if (!ok) return;
    await widget.store.remove(pc.id);
    if (mounted) Navigator.of(context).pop();
  }

  void _open(Widget screen) async {
    await Navigator.of(context).push(MaterialPageRoute(builder: (_) => screen));
    if (mounted) setState(() {});
  }

  @override
  Widget build(BuildContext context) {
    final pc = _pc;
    if (pc == null) return const Scaffold(body: SizedBox.shrink());
    final route = _status.result?.route;

    return Scaffold(
      appBar: AppBar(
        title: Text(pc.label),
        actions: [
          IconButton(tooltip: t('Yenile', 'Refresh'), icon: const Icon(Icons.refresh), onPressed: _refresh),
          PopupMenuButton<String>(
            onSelected: (v) => v == 'rename' ? _rename(pc) : _remove(pc),
            itemBuilder: (_) => [
              PopupMenuItem(value: 'rename', child: Text(t('Adı değiştir', 'Rename'))),
              PopupMenuItem(value: 'remove', child: Text(t('Kaldır', 'Remove'))),
            ],
          ),
        ],
      ),
      body: RefreshIndicator(
        onRefresh: _refresh,
        child: ListView(
          padding: const EdgeInsets.all(16),
          children: [
            Card(
              child: ListTile(
                leading: const Icon(Icons.computer, size: 36),
                title: Text(pc.machineName),
                subtitle: Text([
                  '${pc.host}:${pc.port}',
                  if (route != null) t('Bağlantı: ${route.label}', 'Connection: ${route.label}'),
                ].join('\n')),
                isThreeLine: route != null,
                trailing: StatusChip(status: _status),
              ),
            ),
            if (_gate case final gate? when gate.active)
              Card(
                color: Theme.of(context).colorScheme.tertiaryContainer,
                child: Padding(
                  padding: const EdgeInsets.all(12),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        leading: const Icon(Icons.shield_moon, size: 32),
                        title: Text(gate.title),
                        subtitle: Text(gate.message),
                      ),
                      Align(
                        alignment: Alignment.centerRight,
                        child: FilledButton.icon(
                          onPressed: () => _approveGate(gate),
                          icon: const Icon(Icons.lock_open),
                          label: Text(gate.timeBased ? t('Süreli izin ver', 'Allow for a while') : t('Onay ver ve aç', 'Approve and unlock')),
                        ),
                      ),
                    ],
                  ),
                ),
              ),
            if (_status.result?.isOffline == true && WakeOnLan.isValidMac(pc.mac))
              Card(
                child: ListTile(
                  leading: const Icon(Icons.power),
                  title: Text(t('Bilgisayar kapalı mı?', 'Is the computer off?')),
                  subtitle: Text(t('Aynı ağdaysanız Wake-on-LAN ile uyandırabilirsiniz.', 'On the same network you can wake it with Wake-on-LAN.')),
                  trailing: FilledButton.tonal(onPressed: () => _wake(pc), child: Text(t('Uyandır', 'Wake up'))),
                ),
              ),
            if (_serverVersion == 1)
              Card(
                color: Theme.of(context).colorScheme.errorContainer,
                child: ListTile(
                  leading: Icon(Icons.system_update),
                  title: Text(t('PC servisi eski sürüm', 'The computer runs an old version')),
                  subtitle: Text(t('Gruplar, şifreler ve Bluetooth için bilgisayarda Kurulum.cmd\'yi yeniden çalıştırın.', 'Update Pock on the computer for groups, passwords and Bluetooth.')),
                ),
              ),
            const SizedBox(height: 16),
            GridView.count(
              crossAxisCount: 2,
              shrinkWrap: true,
              physics: const NeverScrollableScrollPhysics(),
              mainAxisSpacing: 12,
              crossAxisSpacing: 12,
              childAspectRatio: 1.5,
              children: [
                _ActionTile(icon: Icons.lock, label: t('Kilitle', 'Lock'), busy: _running == PcCommand.lock, onTap: _lockWithMode),
                _ActionTile(
                    icon: Icons.lock_open,
                    label: t('Kilidi aç', 'Unlock'),
                    busy: _running == PcCommand.unlock,
                    emphasized: true,
                    onTap: () => _run(PcCommand.unlock)),
                _ActionTile(
                    icon: Icons.power_settings_new,
                    label: t('Kapat', 'Shut down'),
                    busy: _running == PcCommand.shutdown,
                    onTap: () => _powerAction(PcCommand.shutdown)),
                _ActionTile(
                    icon: Icons.restart_alt,
                    label: t('Yeniden başlat', 'Restart'),
                    busy: _running == PcCommand.restart,
                    onTap: () => _powerAction(PcCommand.restart)),
              ],
            ),
            const SizedBox(height: 12),
            OutlinedButton.icon(
              onPressed: _running == null ? () => _run(PcCommand.cancelShutdown) : null,
              icon: const Icon(Icons.cancel_schedule_send),
              label: Text(t('Planlanan kapatmayı iptal et', 'Cancel scheduled shutdown')),
            ),
            const SizedBox(height: 16),
            _NavTile(
              icon: Icons.hourglass_bottom,
              title: t('Kurallar ve süreler', 'Rules and limits'),
              subtitle: t('Ekran süresi, uygulama ve grup sınırları, şifreler, zamanlayıcılar', 'Screen time, app and group limits, passwords, timers'),
              onTap: () => _open(RulesScreen(api: _api)),
            ),
            _NavTile(
              icon: Icons.public_off,
              title: t('Web siteleri', 'Websites'),
              subtitle: t('Siteleri her zaman veya belirli saatlerde engelle', 'Block sites all the time or at set times'),
              onTap: () => _open(SitesScreen(api: _api)),
            ),
            _NavTile(
              icon: Icons.people_outline,
              title: t('Windows hesapları', 'Windows accounts'),
              subtitle: t('Muaf hesaplar ve hesaba özel kullanım saatleri', 'Exempt accounts and per-account usage hours'),
              onTap: () => _open(UsersScreen(api: _api)),
            ),
            _NavTile(
              icon: Icons.apps,
              title: t('Açık uygulamalar', 'Running apps'),
              subtitle: t('Şu an çalışanları gör, kapat veya kural ekle', "See what's running, close it or add a rule"),
              onTap: () => _open(ProcessesScreen(api: _api)),
            ),
            _NavTile(
              icon: Icons.history,
              title: t('Geçmiş', 'History'),
              subtitle: t('Engellenen uygulamalar, şifre denemeleri, komutlar', 'Blocked apps, password attempts, commands'),
              onTap: () => _open(ActivityScreen(api: _api)),
            ),
            _NavTile(
              icon: Icons.settings,
              title: t('Ayarlar', 'Settings'),
              subtitle: t('Bağlantı yolu, Tailscale, uzaktan kilit açma, ebeveyn PIN\'i', 'Connection, Tailscale, remote unlock, parent PIN'),
              onTap: () => _open(PcSettingsScreen(api: _api)),
            ),
          ],
        ),
      ),
    );
  }
}

class _NavTile extends StatelessWidget {
  const _NavTile({required this.icon, required this.title, required this.subtitle, required this.onTap});

  final IconData icon;
  final String title;
  final String subtitle;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => Card(
        child: ListTile(
          leading: Icon(icon),
          title: Text(title),
          subtitle: Text(subtitle),
          trailing: const Icon(Icons.chevron_right),
          onTap: onTap,
        ),
      );
}

class _ActionTile extends StatelessWidget {
  const _ActionTile({
    required this.icon,
    required this.label,
    required this.onTap,
    this.busy = false,
    this.emphasized = false,
  });

  final IconData icon;
  final String label;
  final VoidCallback onTap;
  final bool busy;
  final bool emphasized;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final bg = emphasized ? scheme.primaryContainer : scheme.surfaceContainerHighest;
    final fg = emphasized ? scheme.onPrimaryContainer : scheme.onSurface;
    return Material(
      color: bg,
      borderRadius: BorderRadius.circular(16),
      child: InkWell(
        borderRadius: BorderRadius.circular(16),
        onTap: busy ? null : onTap,
        child: Center(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              busy
                  ? SizedBox(width: 32, height: 32, child: CircularProgressIndicator(color: fg))
                  : Icon(icon, size: 32, color: fg),
              const SizedBox(height: 8),
              Text(label, style: TextStyle(color: fg, fontWeight: FontWeight.w600)),
            ],
          ),
        ),
      ),
    );
  }
}
