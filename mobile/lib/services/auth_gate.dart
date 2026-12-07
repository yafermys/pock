import 'package:local_auth/local_auth.dart';

enum AuthOutcome { approved, cancelled, noDeviceLock }

/// Hassas komutlardan önce parmak izi / yüz / telefon PIN'i ister.
/// Telefonda ekran kilidi yoksa hassas komutlar engellenir: aksi halde telefonu
/// eline alan herkes bilgisayarın kilidini açabilir veya kendine süre verebilirdi.
class AuthGate {
  AuthGate({LocalAuthentication? auth}) : _auth = auth ?? LocalAuthentication();

  static const validFor = Duration(minutes: 2);

  final LocalAuthentication _auth;
  DateTime? _approvedUntil;

  /// Son onaydan sonra 2 dakika içinde tekrar sormaz (ayar ekranlarında art arda değişiklik için).
  Future<AuthOutcome> confirmCached(String reason) async {
    final until = _approvedUntil;
    if (until != null && DateTime.now().isBefore(until)) return AuthOutcome.approved;
    final r = await confirm(reason);
    if (r == AuthOutcome.approved) _approvedUntil = DateTime.now().add(validFor);
    return r;
  }

  /// Her seferinde sorar (kilit açma, kapatma gibi).
  Future<AuthOutcome> confirm(String reason) async {
    try {
      if (!await _auth.isDeviceSupported()) return AuthOutcome.noDeviceLock;
      final ok = await _auth.authenticate(
        localizedReason: reason,
        biometricOnly: false,
        sensitiveTransaction: true,
        persistAcrossBackgrounding: true,
      );
      return ok ? AuthOutcome.approved : AuthOutcome.cancelled;
    } on LocalAuthException catch (e) {
      return switch (e.code) {
        LocalAuthExceptionCode.noCredentialsSet => AuthOutcome.noDeviceLock,
        _ => AuthOutcome.cancelled,
      };
    }
  }
}
