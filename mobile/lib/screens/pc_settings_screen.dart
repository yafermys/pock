import 'package:material_ui/material_ui.dart';

import '../models/paired_pc.dart';
import '../models/rules_view.dart';
import '../services/l10n.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';
import 'usb_keys_screen.dart';

/// Bağlantı yolu ve Tailscale (telefonda saklanır) + PC tarafı güvenlik ayarları.
class PcSettingsScreen extends StatefulWidget {
  const PcSettingsScreen({super.key, required this.api});

  final PcApi api;

  @override
  State<PcSettingsScreen> createState() => _PcSettingsScreenState();
}

class _PcSettingsScreenState extends State<PcSettingsScreen> {
  SettingsView? _settings;
  String? _error;
  bool _busy = false;

  PcApi get api => widget.api;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Map<String, dynamic>? _update;

  Future<void> _load() async {
    final r = await api.read(PcCommand.settingsGet);
    final u = await api.read(PcCommand.updateStatus);
    if (!mounted) return;
    setState(() {
      _settings = SettingsView.tryParse(r.data) ?? _settings;
      _error = r.ok ? null : r.displayMessage;
      if (u.data is Map<String, dynamic>) _update = u.data as Map<String, dynamic>;
    });
  }

  Future<void> _updateAction(PcCommand cmd) async {
    setState(() => _busy = true);
    final r = cmd == PcCommand.updateInstall
        ? await api.run(context, cmd, reason: t('Bilgisayar güncellemesini kurmak için doğrulayın', 'Confirm to install the computer update'), timeout: const Duration(minutes: 10))
        : await api.read(cmd, timeout: const Duration(seconds: 40));
    if (!mounted) return;
    setState(() {
      _busy = false;
      if (r?.data is Map<String, dynamic>) _update = r!.data as Map<String, dynamic>;
    });
    final err = _update?['error'] as String?;
    if (cmd == PcCommand.updateCheck) {
      showSnack(context, err ?? ((_update?['available'] == true) ? t('Yeni sürüm: ${_update?['latestVersion']}', 'New version: ${_update?['latestVersion']}') : t('Bilgisayar güncel.', 'The computer is up to date.')),
          error: err != null);
    }
  }

  Future<void> _editFeed(SettingsView s) async {
    final ctrl = TextEditingController(text: s.updateFeedUrl ?? '');
    final value = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('Güncelleme kaynağı', 'Update source')),
        content: Column(mainAxisSize: MainAxisSize.min, children: [
          Text(t('manifest.json adresi (https). Telefon uygulaması da bu kaynağı kullanır.', 'manifest.json address (https). The phone app uses it too.')),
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
    if (value != null) await _set({'updateFeedUrl': value});
  }

  Future<void> _set(Map<String, Object?> args) async {
    setState(() => _busy = true);
    final r = await api.run(context, PcCommand.settingsSet, args: args, reason: t('Ayarları değiştirmek için doğrulayın', 'Confirm to change settings'));
    if (!mounted) return;
    setState(() {
      _busy = false;
      _settings = SettingsView.tryParse(r?.data) ?? _settings;
    });
  }

  Future<void> _createRecoveryCode() async {
    final s = _settings;
    if (s != null && s.hasRecoveryCode &&
        !await confirmDialog(context, t('Yeni kurtarma kodu', 'New recovery code'), t('Eski kod geçersiz olacak. Devam edilsin mi?', 'The old code will stop working. Continue?'), ok: t('Oluştur', 'Create'))) {
      return;
    }
    if (!mounted) return;
    setState(() => _busy = true);
    final r = await api.run(context, PcCommand.recoveryCodeCreate, everyTime: true, snack: false,
        reason: t('Kurtarma kodu oluşturmak için doğrulayın', 'Confirm to create a recovery code'));
    if (!mounted) return;
    setState(() => _busy = false);
    final code = (r?.data as Map<String, dynamic>?)?['code'] as String?;
    if (code == null) {
      if (r != null) showSnack(context, r.displayMessage, error: true);
      return;
    }
    await showDialog<void>(
      context: context,
      barrierDismissible: false,
      builder: (ctx) => AlertDialog(
        title: Text(t('Kurtarma kodu', 'Recovery code')),
        content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
          SelectableText(code, style: const TextStyle(fontSize: 24, fontFamily: 'monospace', fontWeight: FontWeight.w600)),
          const SizedBox(height: 12),
          Text(t('Telefona ulaşılamazsa bilgisayarın kapı ekranındaki şifre alanına girin. '
              'Bir kez kullanılınca geçersiz olur.\n\nBir kâğıda yazıp güvenli bir yerde saklayın; bu kod bir daha gösterilmez.', "If the phone can't be reached, type it into the password box on the computer's gate screen. " "It stops working after one use.\n\nWrite it down and keep it somewhere safe. It won't be shown again.")),
        ]),
        actions: [FilledButton(onPressed: () => Navigator.pop(ctx), child: Text(t('Yazdım', 'I wrote it down')))],
      ),
    );
    _load();
  }

  Future<void> _setSecret(String field, String title, String help) async {
    final ctrl = TextEditingController();
    final value = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(title),
        content: Column(mainAxisSize: MainAxisSize.min, children: [
          Text(help),
          const SizedBox(height: 12),
          TextField(
            controller: ctrl,
            autofocus: true,
            obscureText: true,
            maxLength: 64,
            decoration: InputDecoration(labelText: t('Yeni şifre (en az 4 karakter)', 'New password (at least 4 characters)'), border: OutlineInputBorder()),
          ),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text), child: Text(t('Kaydet', 'Save'))),
        ],
      ),
    );
    ctrl.dispose();
    if (value == null) return;
    if (value.length < 4) {
      if (mounted) showSnack(context, t('En az 4 karakter olmalı.', 'At least 4 characters.'), error: true);
      return;
    }
    await _set({field: value});
  }

  Future<void> _setParentPin() async {
    final ctrl = TextEditingController();
    final pin = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('Ebeveyn PIN\'i', 'Parent PIN')),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(t('Bilgisayarda tüm şifreli uygulamaları ve kapı ekranını açar. Uygulama şifrelerinden ve Windows parolasından farklı olsun.', 'Opens every password-protected app and the gate screen on the computer. Make it different from app passwords and the Windows password.')),
            const SizedBox(height: 12),
            TextField(
              controller: ctrl,
              autofocus: true,
              obscureText: true,
              maxLength: 64,
              decoration: InputDecoration(labelText: t('Yeni PIN (en az 4 karakter)', 'New PIN (at least 4 characters)'), border: OutlineInputBorder()),
            ),
          ],
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: Text(t('İptal', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text), child: Text(t('Kaydet', 'Save'))),
        ],
      ),
    );
    ctrl.dispose();
    if (pin == null) return;
    if (pin.length < 4) {
      if (mounted) showSnack(context, t('PIN en az 4 karakter olmalı.', 'The PIN needs at least 4 characters.'), error: true);
      return;
    }
    await _set({'parentPin': pin});
  }

  Future<void> _editTailscale(PairedPc pc) async {
    final ctrl = TextEditingController(text: pc.tailscaleHost ?? _settings?.tailscale ?? '');
    final value = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(t('Tailscale adresi', 'Tailscale address')),
        content: TextField(
          controller: ctrl,
          autofocus: true,
          decoration: const InputDecoration(hintText: '100.x.y.z veya makine-adi', border: OutlineInputBorder()),
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, ''), child: Text(t('Kaldır', 'Remove'))),
          FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text.trim()), child: Text(t('Kaydet', 'Save'))),
        ],
      ),
    );
    ctrl.dispose();
    if (value == null) return;
    if (value.isEmpty) {
      await api.store.upsert(pc.copyWith(clearTailscale: true));
    } else if (PairedPc.isValidTailscaleHost(value)) {
      await api.store.upsert(pc.copyWith(tailscaleHost: value));
    } else if (mounted) {
      showSnack(context, t('Geçersiz adres. Tailscale adresleri 100.64–100.127 aralığındadır.', 'Invalid address. Tailscale addresses are in the 100.64–100.127 range.'), error: true);
    }
    if (mounted) setState(() {});
  }

  @override
  Widget build(BuildContext context) {
    final pc = api.pc;
    final s = _settings;
    if (pc == null) return const Scaffold(body: SizedBox.shrink());
    final text = Theme.of(context).textTheme;

    return Scaffold(
      appBar: AppBar(
        title: Text(t('Ayarlar', 'Settings')),
        bottom: _busy ? const PreferredSize(preferredSize: Size.fromHeight(2), child: LinearProgressIndicator(minHeight: 2)) : null,
      ),
      body: ListView(
        padding: const EdgeInsets.symmetric(vertical: 8),
        children: [
          Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text(t('Bağlantı', 'Connection'), style: text.titleMedium)),
          RadioGroup<RoutePref>(
            groupValue: pc.route,
            onChanged: (v) async {
              if (v == null) return;
              await api.store.upsert(pc.copyWith(route: v));
              if (mounted) setState(() {});
            },
            child: Column(
              children: [
                for (final r in RoutePref.values)
                  RadioListTile<RoutePref>(
                    value: r,
                    title: Text(r.label),
                    subtitle: Text(switch (r) {
                      RoutePref.auto => t('Kablo takılıysa USB; yoksa yerel ağ, Tailscale, en son Bluetooth', 'USB cable when plugged in; otherwise local network, Tailscale, then Bluetooth'),
                      RoutePref.lan => '${pc.host}:${pc.port}',
                      RoutePref.tailscale => pc.tailscaleHost ?? t('Adres girilmedi', 'No address yet'),
                      RoutePref.bluetooth => t('Yakın mesafe; bilgisayarda oturum açık olmalı', 'Short range; someone has to be signed in on the computer'),
                      RoutePref.usb => t('Telefonda USB tethering açık olmalı; internet gerekmez', 'USB tethering on the phone; no internet needed'),
                    }),
                  ),
              ],
            ),
          ),
          ListTile(
            leading: const Icon(Icons.vpn_lock),
            title: Text(t('Tailscale adresi', 'Tailscale address')),
            subtitle: Text(pc.tailscaleHost ?? (s?.tailscale != null ? t('PC\'nin adresi: ${s!.tailscale}', "The computer's address: ${s.tailscale}") : t('Ayarlanmadı', 'Not set'))),
            trailing: const Icon(Icons.edit),
            onTap: () => _editTailscale(pc),
          ),
          const Divider(),
          Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text(t('Güvenlik', 'Security'), style: text.titleMedium)),
          if (s == null)
            ListTile(title: Text(_error ?? t('Yükleniyor…', 'Loading…')))
          else ...[
            SwitchListTile(
              secondary: const Icon(Icons.lock_open),
              title: Text(t('Uzaktan kilit açma', 'Remote unlock')),
              subtitle: Text(t('Tailscale üzerinden (evde değilken) kilit açmaya izin ver', "Allow unlocking over Tailscale (when you're not home)")),
              value: s.allowRemoteUnlock,
              onChanged: _busy ? null : (v) => _set({'allowRemoteUnlock': v}),
            ),
            SwitchListTile(
              secondary: const Icon(Icons.lock_reset),
              title: Text(t('Ekran kilitlenince şifreleri sıfırla', 'Reset app passwords when the screen locks')),
              subtitle: Text(t('Kapalıysa şifreli uygulama oturum boyunca bir kez sorulur', 'When off, protected apps ask once per session')),
              value: s.relockOnScreenLock,
              onChanged: _busy ? null : (v) => _set({'relockOnScreenLock': v}),
            ),
            ListTile(
              leading: const Icon(Icons.admin_panel_settings),
              title: Text(t('Ebeveyn PIN\'i', 'Parent PIN')),
              subtitle: Text(s.hasParentPin ? t('Ayarlı', 'Set') : t('Ayarlanmadı', 'Not set')),
              onTap: _busy ? null : _setParentPin,
              trailing: s.hasParentPin
                  ? TextButton(onPressed: _busy ? null : () => _set({'clearParentPin': true}), child: Text(t('Kaldır', 'Remove')))
                  : null,
            ),
            const Divider(),
            Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text(t('Bilgisayarın açılması', 'Opening the computer'), style: text.titleMedium)),
            Padding(
              padding: EdgeInsets.fromLTRB(16, 4, 16, 4),
              child: Text(t('Kapı ekranı; telefon onayı (ağ veya USB kablo), kilit ekranındaki QR, USB bellek anahtar, açma şifresi veya kurtarma kodu olmadan kalkmaz.', "The gate screen only goes away with the phone's approval (network or USB cable), the QR on the lock screen, a USB drive key, the unlock password or the recovery code.")),
            ),
            SwitchListTile(
              secondary: const Icon(Icons.power_settings_new),
              title: Text(t('Her açılışta telefon onayı iste', "Ask for the phone's approval at every start-up")),
              subtitle: Text(s.hasFallback
                  ? t('Her açılışta ve oturum açılışında kapı ekranı çıkar (muaf hesaplar hariç)',
                      'The gate screen shows at every start-up and sign-in (except exempt accounts)')
                  : t('Önce açma şifresi veya kurtarma kodu oluşturun (telefona ulaşılamazsa diye)', "Set an unlock password or recovery code first (in case the phone can't be reached)")),
              value: s.requireApprovalAtLogon,
              onChanged: _busy || (!s.hasFallback && !s.requireApprovalAtLogon) ? null : (v) => _set({'requireApprovalAtLogon': v}),
            ),
            SwitchListTile(
              secondary: const Icon(Icons.restart_alt),
              title: Text(t('Telefondan kapatılınca onay iste', 'Ask for approval after a remote shutdown')),
              subtitle: Text(t('Telefondan kapatılan / yeniden başlatılan bilgisayar açılınca kapı ekranı çıkar', 'If it was shut down or restarted from the phone, the gate screen shows when it starts')),
              value: s.requireApprovalAfterRemoteShutdown,
              onChanged: _busy ? null : (v) => _set({'requireApprovalAfterRemoteShutdown': v}),
            ),
            SwitchListTile(
              secondary: const Icon(Icons.lock),
              title: Text(t('Kilitlerken Windows\'u da kilitle', 'Lock Windows too when locking')),
              subtitle: Text(t('Kapalıysa yalnızca kapı ekranı çıkar (Windows parolası sorulmaz)', "When off, only the gate screen shows (no Windows password)")),
              value: s.lockWindowsToo,
              onChanged: _busy ? null : (v) => _set({'lockWindowsToo': v}),
            ),
            ListTile(
              leading: const Icon(Icons.usb),
              title: Text(t('USB bellek anahtarları', 'USB drive keys')),
              subtitle: Text(t('Kayıtlı bellek takılınca kapı ekranı telefonsuz kalkar', 'Plugging a registered drive in opens the gate screen without the phone')),
              trailing: const Icon(Icons.chevron_right),
              onTap: () => Navigator.of(context).push(MaterialPageRoute(builder: (_) => UsbKeysScreen(api: api))),
            ),
            ListTile(
              leading: const Icon(Icons.password),
              title: Text(t('Bilgisayar açma şifresi', 'Computer unlock password')),
              subtitle: Text(s.hasGatePassword ? t('Ayarlı - kapı ekranında girilebilir', 'Set - can be typed on the gate screen') : t('Ayarlanmadı', 'Not set')),
              onTap: _busy ? null : () => _setSecret('gatePassword', t('Bilgisayar açma şifresi', 'Computer unlock password'),
                  t('Kapı ekranında girilince bilgisayarı açar. Windows parolasından ve uygulama şifrelerinden farklı olsun.', 'Typed on the gate screen, it opens the computer. Make it different from the Windows password and app passwords.')),
              trailing: s.hasGatePassword
                  ? TextButton(onPressed: _busy ? null : () => _set({'clearGatePassword': true}), child: Text(t('Kaldır', 'Remove')))
                  : null,
            ),
            ListTile(
              leading: const Icon(Icons.key),
              title: Text(t('Kurtarma kodu', 'Recovery code')),
              subtitle: Text(s.hasRecoveryCode
                  ? t('Var. Yeni kod oluşturursanız eskisi geçersiz olur.', 'Set. Creating a new one makes the old one stop working.')
                  : t('Yok. Telefona ulaşılamazsa bilgisayarı bir kez açar.', "None. It opens the computer once if the phone can't be reached.")),
              trailing: const Icon(Icons.autorenew),
              onTap: _busy ? null : _createRecoveryCode,
            ),
            const Divider(),
            Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text(t('Bilgisayarda', 'On the computer'), style: text.titleMedium)),
            SwitchListTile(
              secondary: const Icon(Icons.widgets_outlined),
              title: Text(t('Masaüstü widget\'ı', 'Desktop widget')),
              subtitle: Text(t('Kalan süreleri (toplam ve uygulama başına) masaüstünde gösterir', 'Shows the time left (total and per app) on the desktop')),
              value: s.showWidget,
              onChanged: _busy ? null : (v) => _set({'showWidget': v}),
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 8, 16, 8),
              child: Row(children: [
                const Icon(Icons.palette_outlined),
                const SizedBox(width: 16),
                Expanded(child: Text(t('Bilgisayar teması', 'Computer theme'))),
                SegmentedButton<String>(
                  showSelectedIcon: false,
                  segments: [
                    ButtonSegment(value: 'system', label: Text(t('Sistem', 'System'))),
                    ButtonSegment(value: 'light', label: Text(t('Açık', 'Light'))),
                    ButtonSegment(value: 'dark', label: Text(t('Koyu', 'Dark'))),
                  ],
                  selected: {s.pcTheme},
                  onSelectionChanged: _busy ? null : (v) => _set({'theme': v.first}),
                ),
              ]),
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 8, 16, 8),
              child: Row(children: [
                const Icon(Icons.translate),
                const SizedBox(width: 16),
                Expanded(child: Text(t('Bilgisayarın dili', 'Computer language'))),
                SegmentedButton<String>(
                  showSelectedIcon: false,
                  segments: [
                    ButtonSegment(value: 'system', label: Text(t('Windows', 'Windows'))),
                    const ButtonSegment(value: 'tr', label: Text('TR')),
                    const ButtonSegment(value: 'en', label: Text('EN')),
                  ],
                  selected: {s.pcLanguage},
                  onSelectionChanged: _busy ? null : (v) => _set({'language': v.first}),
                ),
              ]),
            ),
            ListTile(
              leading: Icon(s.clockSkewSec.abs() > 180 ? Icons.warning_amber : Icons.schedule,
                  color: s.clockSkewSec.abs() > 180 ? Colors.orange : null),
              title: Text(t('Saat ve saat dilimi', 'Clock and time zone')),
              subtitle: Text([
                if (s.timeZone != null) s.timeZone!,
                s.clockSkewSec.abs() > 180
                    ? t('Windows saati ${(s.clockSkewSec / 60).round()} dk farklı; Pock gerçek saati kullanıyor',
                        'Windows clock is off by ${(s.clockSkewSec / 60).round()} min; Pock uses the real time')
                    : t('Windows saati doğru', 'Windows clock is correct'),
              ].join('\n')),
              isThreeLine: s.timeZone != null,
              trailing: TextButton(
                onPressed: _busy ? null : () => api.run(context, PcCommand.clockAcceptZone),
                child: Text(t('Dilimi onayla', 'Accept zone')),
              ),
            ),
            const Divider(),
            Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text(t('Kilitleme modu', 'Lock mode'), style: text.titleMedium)),
            Padding(
              padding: EdgeInsets.fromLTRB(16, 4, 16, 0),
              child: Text(t('Kapı ekranı çıktığında açık uygulamalara ne olacağı. Telefondan kilitlerken ayrıca seçilebilir.', 'What happens to open apps when the gate screen shows. You can also pick it when locking from the phone.')),
            ),
            RadioGroup<String>(
              groupValue: s.lockMode,
              onChanged: (v) {
                if (v != null && !_busy) _set({'lockMode': v});
              },
              child: Column(children: [
                for (final e in SettingsView.lockModes.entries)
                  RadioListTile<String>(value: e.key, title: Text(e.value.$1), subtitle: Text(e.value.$2)),
              ]),
            ),
            const Divider(),
            Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text(t('Bilgisayar güncellemesi', 'Computer update'), style: text.titleMedium)),
            ListTile(
              leading: const Icon(Icons.info_outline),
              title: Text(t('Sürüm ${_update?['currentVersion'] ?? '?'}', "Version ${_update?['currentVersion'] ?? '?'}")),
              subtitle: Text(_update?['available'] == true
                  ? t('Yeni sürüm hazır: ${_update?['latestVersion']}', "New version ready: ${_update?['latestVersion']}")
                  : (_update?['error'] as String?) ?? (_update?['lastCheck'] != null ? t('Güncel', 'Up to date') : t('Henüz denetlenmedi', 'Not checked yet'))),
            ),
            ListTile(
              leading: const Icon(Icons.cloud_outlined),
              title: Text(t('Güncelleme kaynağı', 'Update source')),
              subtitle: Text(s.updateFeedUrl ?? t('Ayarlanmadı', 'Not set')),
              trailing: const Icon(Icons.edit),
              onTap: _busy ? null : () => _editFeed(s),
            ),
            SwitchListTile(
              secondary: const Icon(Icons.autorenew),
              title: Text(t('Güncellemeleri otomatik kur', 'Install updates automatically')),
              subtitle: Text(t('12 saatte bir denetlenir; imzası doğrulanan sürüm kurulur', 'Checked every 12 hours; only signed versions are installed')),
              value: s.autoInstallUpdates,
              onChanged: _busy ? null : (v) => _set({'autoInstallUpdates': v}),
            ),
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 16),
              child: Wrap(spacing: 8, children: [
                OutlinedButton.icon(
                  onPressed: _busy ? null : () => _updateAction(PcCommand.updateCheck),
                  icon: const Icon(Icons.refresh),
                  label: Text(t('Denetle', 'Check')),
                ),
                if (_update?['available'] == true)
                  FilledButton.icon(
                    onPressed: _busy ? null : () => _updateAction(PcCommand.updateInstall),
                    icon: const Icon(Icons.system_update_alt),
                    label: Text(t('Şimdi kur', 'Install now')),
                  ),
              ]),
            ),
            const Divider(),
            ListTile(
              leading: const Icon(Icons.lock_person),
              title: Text(t('Açılmış şifreli uygulamaları kilitle', 'Lock unlocked protected apps')),
              subtitle: Text(t('Bir sonraki açılışta şifre yeniden sorulur', 'They ask for the password again next time')),
              onTap: () => api.run(context, PcCommand.relock),
            ),
            const Divider(),
            Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text(t('Bilgisayar durumu', 'Computer status'), style: text.titleMedium)),
            ListTile(
              leading: Icon(s.agentConnected ? Icons.check_circle : Icons.error_outline, color: s.agentConnected ? Colors.green : Colors.orange),
              title: Text(t('Bilgisayar yardımcısı', 'Computer helper')),
              subtitle: Text(s.agentConnected
                  ? t('Çalışıyor: şifre penceresi, bildirimler ve Bluetooth hazır', 'Running: password window, notifications and Bluetooth are ready')
                  : t('Çalışmıyor: oturum açık değilse normaldir', "Not running: that's normal if nobody is signed in")),
            ),
            ListTile(
              leading: Icon(s.instantDetection ? Icons.bolt : Icons.timelapse),
              title: Text(t('Uygulama algılama', 'App detection')),
              subtitle: Text(s.instantDetection ? t('Anında', 'Instant') : t('Her 5 saniyede bir', 'Every 5 seconds')),
            ),
            if (s.lan != null) ListTile(leading: const Icon(Icons.lan), title: Text(t('Yerel adres', 'Local address')), subtitle: Text(s.lan!)),
          ],
        ],
      ),
    );
  }
}
