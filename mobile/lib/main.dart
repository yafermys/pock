import 'package:material_ui/material_ui.dart';

import 'screens/home_screen.dart';
import 'services/alerts.dart';
import 'services/app_settings.dart';
import 'services/auth_gate.dart';
import 'services/pc_client.dart';
import 'services/l10n.dart';
import 'services/pc_store.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  final store = PcStore()..load();
  final settings = AppSettings()..load();
  final client = PcClient();
  runApp(PcKontrolApp(store: store, client: client, authGate: AuthGate(), settings: settings));
  PhoneAlerts.start();
  // Coming back to the app: check the computers for requests right away.
  AppLifecycleListener(onResume: () => PhoneAlerts.check(store: store, client: client).ignore());
}

class PcKontrolApp extends StatelessWidget {
  const PcKontrolApp({super.key, required this.store, required this.client, required this.authGate, required this.settings});

  final PcStore store;
  final PcClient client;
  final AuthGate authGate;
  final AppSettings settings;

  static const _seed = Color(0xFF2E6BE6);

  static ThemeData _theme(Brightness b) => ThemeData(
        colorSchemeSeed: _seed,
        brightness: b,
        useMaterial3: true,
        cardTheme: const CardThemeData(margin: EdgeInsets.symmetric(vertical: 4)),
      );

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: settings,
      builder: (context, _) => MaterialApp(
        // A new key rebuilds every screen when the language changes.
        key: ValueKey(Lang.code),
        title: 'Pock',
        locale: Locale(Lang.code),
        supportedLocales: const [Locale('en'), Locale('tr')],
        localizationsDelegates: GlobalMaterialLocalizations.delegates,
        debugShowCheckedModeBanner: false,
        theme: _theme(Brightness.light),
        darkTheme: _theme(Brightness.dark),
        themeMode: settings.theme,
        home: HomeScreen(store: store, client: client, authGate: authGate, settings: settings),
      ),
    );
  }
}
