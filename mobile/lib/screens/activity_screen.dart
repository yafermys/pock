import 'package:material_ui/material_ui.dart';
import '../services/l10n.dart';

import '../models/rules_view.dart';
import '../services/pc_api.dart';
import '../services/pc_client.dart';

/// Bilgisayardaki olay geçmişi.
class ActivityScreen extends StatefulWidget {
  const ActivityScreen({super.key, required this.api});

  final PcApi api;

  @override
  State<ActivityScreen> createState() => _ActivityScreenState();
}

class _ActivityScreenState extends State<ActivityScreen> {
  List<ActivityView>? _items;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final r = await widget.api.read(PcCommand.activityGet, args: {'limit': 200});
    if (!mounted) return;
    setState(() {
      if (r.ok) _items = ActivityView.listFrom(r.data);
      _error = r.ok ? null : r.displayMessage;
    });
  }

  static (IconData, Color?) _look(String type, ColorScheme s) => switch (type) {
        'app-blocked' || 'app-killed' => (Icons.block, s.error),
        'password-ok' => (Icons.lock_open, Colors.green),
        'password-fail' => (Icons.password, Colors.orange),
        'password-lockout' => (Icons.gpp_bad, s.error),
        'time-request' => (Icons.more_time, s.tertiary),
        'screen-time' => (Icons.schedule, s.primary),
        'timer' => (Icons.timer, s.primary),
        _ => (Icons.phone_android, null),
      };

  @override
  Widget build(BuildContext context) {
    final items = _items;
    final scheme = Theme.of(context).colorScheme;
    return Scaffold(
      appBar: AppBar(title: Text(t('Geçmiş', 'History')), actions: [IconButton(icon: const Icon(Icons.refresh), onPressed: _load)]),
      body: items == null
          ? Center(child: _error != null ? Text(_error!) : const CircularProgressIndicator())
          : RefreshIndicator(
              onRefresh: _load,
              child: items.isEmpty
                  ? ListView(children: [ListTile(title: Text(t('Henüz kayıt yok.', 'Nothing here yet.')))])
                  : ListView.builder(
                      itemCount: items.length,
                      itemBuilder: (_, i) {
                        final e = items[i];
                        final (icon, color) = _look(e.type, scheme);
                        return ListTile(
                          leading: Icon(icon, color: color),
                          title: Text(e.text),
                          subtitle: Text([formatAgo(e.ts), if (e.detail != null) e.detail!].join(' · ')),
                        );
                      },
                    ),
            ),
    );
  }
}
