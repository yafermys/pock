import 'dart:ui' as ui;

/// Two-language text (Turkish / English), written inline: `t('Kilitle', 'Lock')`.
///
/// The language setting is "system", "tr" or "en"; "system" follows the phone. Turkish phones
/// get Turkish, everything else gets English.
class Lang {
  Lang._();

  static String setting = 'system';

  /// Resolved language: "tr" or "en".
  static String get code => resolve(setting);

  static bool get english => code == 'en';

  static String resolve(String setting) => switch (setting) {
        'tr' => 'tr',
        'en' => 'en',
        _ => ui.PlatformDispatcher.instance.locale.languageCode == 'tr' ? 'tr' : 'en',
      };

  static String label(String setting) => switch (setting) {
        'tr' => 'Türkçe',
        'en' => 'English',
        _ => t('Telefonun dili', 'Phone language'),
      };
}

String t(String tr, String en) => Lang.english ? en : tr;