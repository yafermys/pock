import 'package:material_ui/material_ui.dart';

import '../models/rules_view.dart';
import '../services/l10n.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';

/// Windows accounts on the computer: exempt (no rules, e.g. the parent's) or own usage hours.
class UsersScreen extends StatefulWidget {
  const UsersScreen({super.key, required this.api});

  final PcApi api;

  @override
  State<UsersScreen> createState() => _UsersScreenState();
}

class _UsersScreenState extends State<UsersScreen> {
  List<UserView>? _users;
  String? _error;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final r = await widget.api.read(PcCommand.usersList);
    if (!mounted) return;
    setState(() {
      _users = r.ok ? UserView.listFrom(r.data) : null;
      _error = r.ok ? null : r.displayMessage;
    });
  }

  Future<void> _set(UserView u, Map<String, Object?> change) async {
    setState(() => _busy = true);
    final r = await widget.api.run(context, PcCommand.userSet,
        args: {'sid': u.sid, ...change}, reason: t('Hesap ayarını değiştirmek için doğrulayın', 'Confirm to change the account setting'));
    if (!mounted) return;
    setState(() => _busy = false);
    final view = RulesView.tryParse(r?.data);
    if (view != null) {
      setState(() => _users = view.users);
    } else {
      _load();
    }
  }

  @override
  Widget build(BuildContext context) {
    final users = _users;
    return Scaffold(
      appBar: AppBar(
        title: Text(t('Windows hesapları', 'Windows accounts')),
        bottom: _busy ? const PreferredSize(preferredSize: Size.fromHeight(2), child: LinearProgressIndicator(minHeight: 2)) : null,
      ),
      body: users == null
          ? Center(
              child: _error == null
                  ? const CircularProgressIndicator()
                  : Padding(padding: const EdgeInsets.all(24), child: Text(_error!, textAlign: TextAlign.center)),
            )
          : RefreshIndicator(
              onRefresh: _load,
              child: ListView(
                padding: const EdgeInsets.all(16),
                children: [
                  Text(
                    t('Muaf hesaplarda hiçbir kural ve açılış onayı uygulanmaz (örneğin kendi hesabınız). '
                        '"Ayrı kullanım saatleri" açık olan hesabın saatleri ve günlük süresi Kurallar ekranında, '
                        'üstten o hesap seçilerek düzenlenir. Uygulama gruplarının hangi hesaplara uygulanacağı grup ekranından seçilir.',
                        'Exempt accounts get no rules and no sign-in approval (your own account, for example). '
                        'For an account with "Separate usage hours", edit its hours and daily limit on the Rules screen '
                        'by picking the account at the top. Which accounts an app group applies to is set on the group screen.'),
                    style: Theme.of(context).textTheme.bodySmall,
                  ),
                  const SizedBox(height: 8),
                  for (final u in users)
                    Card(
                      child: Column(children: [
                        ListTile(
                          leading: Icon(u.exempt ? Icons.shield_outlined : Icons.person_outline),
                          title: Text(u.name),
                          subtitle: Text(u.current ? t('Şu an oturum açık', 'Signed in now') : u.sid, maxLines: 1, overflow: TextOverflow.ellipsis),
                        ),
                        SwitchListTile(
                          title: Text(t('Muaf (kural yok)', 'Exempt (no rules)')),
                          value: u.exempt,
                          onChanged: _busy ? null : (v) => _set(u, {'exempt': v}),
                        ),
                        SwitchListTile(
                          title: Text(t('Ayrı kullanım saatleri', 'Separate usage hours')),
                          subtitle: Text(t('Kapalıysa tüm hesaplar için olan saatler geçerli', 'When off, the computer-wide hours apply')),
                          value: u.ownRules,
                          onChanged: _busy || u.exempt ? null : (v) => _set(u, {'ownRules': v}),
                        ),
                      ]),
                    ),
                ],
              ),
            ),
    );
  }
}