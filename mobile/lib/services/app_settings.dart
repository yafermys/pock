import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:material_ui/material_ui.dart';

import 'l10n.dart';

/// The phone app's own settings: theme, language and update source.
class AppSettings extends ChangeNotifier {
  AppSettings({FlutterSecureStorage? storage}) : _storage = storage ?? const FlutterSecureStorage();

  final FlutterSecureStorage _storage;
  ThemeMode _theme = ThemeMode.system;
  String? _feedUrl;
  String _language = 'system';

  ThemeMode get theme => _theme;
  String get language => _language;
  String? get feedUrl => _feedUrl;

  static String themeLabel(ThemeMode m) => switch (m) {
        ThemeMode.light => t('Açık', 'Light'),
        ThemeMode.dark => t('Koyu', 'Dark'),
        ThemeMode.system => t('Sistem', 'System'),
      };

  Future<void> load() async {
    try {
      _theme = switch (await _storage.read(key: 'theme')) { 'light' => ThemeMode.light, 'dark' => ThemeMode.dark, _ => ThemeMode.system };
      _feedUrl = await _storage.read(key: 'update_feed');
      _language = await _storage.read(key: 'language') ?? 'system';
      Lang.setting = _language;
    } catch (_) {}
    notifyListeners();
  }

  Future<void> setTheme(ThemeMode m) async {
    _theme = m;
    notifyListeners();
    await _storage.write(key: 'theme', value: m.name);
  }

  Future<void> setLanguage(String language) async {
    _language = language;
    Lang.setting = language;
    notifyListeners();
    await _storage.write(key: 'language', value: language);
  }

  Future<void> setFeedUrl(String? url) async {
    _feedUrl = (url == null || url.trim().isEmpty) ? null : url.trim();
    notifyListeners();
    if (_feedUrl == null) {
      await _storage.delete(key: 'update_feed');
    } else {
      await _storage.write(key: 'update_feed', value: _feedUrl);
    }
  }
}
