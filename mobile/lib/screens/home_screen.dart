import 'package:material_ui/material_ui.dart';
import '../services/l10n.dart';

import '../models/paired_pc.dart';
import '../services/app_settings.dart';
import '../services/auth_gate.dart';
import '../services/pc_client.dart';
import '../services/pc_store.dart';
import '../widgets/status_chip.dart';
import 'app_settings_screen.dart';
import 'pair_screen.dart';
import 'gate_scan_screen.dart';
import 'pc_screen.dart';

class HomeScreen extends StatefulWidget {
  const HomeScreen({super.key, required this.store, required this.client, required this.authGate, required this.settings});

  final PcStore store;
  final PcClient client;
  final AuthGate authGate;
  final AppSettings settings;

  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends State<HomeScreen> {
  final Map<String, PcStatus> _status = {};
  bool _initialRefreshDone = false;

  @override
  void initState() {
    super.initState();
    widget.store.addListener(_onStoreChanged);
    if (widget.store.loaded) _refreshAll();
  }

  @override
  void dispose() {
    widget.store.removeListener(_onStoreChanged);
    super.dispose();
  }

  void _onStoreChanged() {
    setState(() {});
    if (widget.store.loaded && !_initialRefreshDone) _refreshAll();
  }

  Future<void> _refreshAll() async {
    _initialRefreshDone = true;
    await Future.wait(widget.store.pcs.map(_refresh));
  }

  Future<void> _refresh(PairedPc pc) async {
    setState(() => _status[pc.id] = PcStatus(result: _status[pc.id]?.result, loading: true));
    final result = await widget.client.send(pc, PcCommand.status, timeout: const Duration(seconds: 5));
    if (mounted) setState(() => _status[pc.id] = PcStatus(result: result));
  }

  Future<void> _scanGate() async {
    await Navigator.of(context).push(MaterialPageRoute(
      builder: (_) => GateScanScreen(store: widget.store, client: widget.client, authGate: widget.authGate),
    ));
    _refreshAll();
  }

  Future<void> _addPc() async {
    final pc = await Navigator.of(context).push<PairedPc>(
      MaterialPageRoute(builder: (_) => PairScreen(store: widget.store, client: widget.client)),
    );
    if (pc != null) _refresh(pc);
  }

  Future<void> _openPc(PairedPc pc) async {
    await Navigator.of(context).push(MaterialPageRoute(
      builder: (_) => PcScreen(
        pcId: pc.id,
        store: widget.store,
        client: widget.client,
        authGate: widget.authGate,
      ),
    ));
    final current = widget.store.byId(pc.id);
    if (current != null) _refresh(current);
  }

  @override
  Widget build(BuildContext context) {
    final pcs = widget.store.pcs;
    return Scaffold(
      appBar: AppBar(
        title: const Text('Pock'),
        actions: [
          IconButton(tooltip: t('Bilgisayar ekle', 'Add computer'), icon: const Icon(Icons.add_to_queue), onPressed: _addPc),
          IconButton(
            tooltip: t('Uygulama ayarları', 'App settings'),
            icon: const Icon(Icons.settings),
            onPressed: () => Navigator.of(context).push(MaterialPageRoute(
              builder: (_) => AppSettingsScreen(settings: widget.settings, store: widget.store, client: widget.client),
            )),
          ),
        ],
      ),
      floatingActionButton: pcs.isEmpty
          ? FloatingActionButton.extended(
              onPressed: _addPc,
              icon: const Icon(Icons.qr_code_scanner),
              label: Text(t('Bilgisayar ekle', 'Add computer')),
            )
          : FloatingActionButton.extended(
              onPressed: _scanGate,
              icon: const Icon(Icons.lock_open),
              label: Text(t('Kilit ekranı QR\'ını okut', 'Scan lock screen QR')),
            ),
      body: !widget.store.loaded
          ? const Center(child: CircularProgressIndicator())
          : pcs.isEmpty
              ? const _EmptyState()
              : RefreshIndicator(
                  onRefresh: _refreshAll,
                  child: ListView.separated(
                    padding: const EdgeInsets.fromLTRB(16, 8, 16, 96),
                    itemCount: pcs.length,
                    separatorBuilder: (_, __) => const SizedBox(height: 8),
                    itemBuilder: (context, i) {
                      final pc = pcs[i];
                      return Card(
                        child: ListTile(
                          leading: const Icon(Icons.computer, size: 32),
                          title: Text(pc.label),
                          subtitle: Text('${pc.host}:${pc.port}'),
                          trailing: StatusChip(status: _status[pc.id] ?? const PcStatus()),
                          onTap: () => _openPc(pc),
                        ),
                      );
                    },
                  ),
                ),
    );
  }
}

class _EmptyState extends StatelessWidget {
  const _EmptyState();

  @override
  Widget build(BuildContext context) {
    final text = Theme.of(context).textTheme;
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(32),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            const Icon(Icons.devices, size: 64),
            const SizedBox(height: 16),
            Text(t('Henüz eşleşmiş bilgisayar yok', 'No computers paired yet'), style: text.titleMedium),
            const SizedBox(height: 8),
            Text(
              t("Bilgisayara Pock'u kurun, ardından\n"
                  'Pock > Telefonlar > "Telefon eşleştir"\n'
                  'ile açılan QR kodu okutun.',
                  'Install Pock on the computer, then scan the QR code\n'
                  'from Pock > Phones > "Pair a phone"\n'
                  'on the computer.'),
              textAlign: TextAlign.center,
              style: text.bodyMedium,
            ),
          ],
        ),
      ),
    );
  }
}
