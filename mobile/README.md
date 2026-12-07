# Pock for Android and iOS

The phone side of [Pock](../README.md). Pair it with a PC by scanning the QR code from
Pock > Phones > Pair a phone on the computer.

## Running it

```powershell
flutter pub get
flutter run
flutter test
```

A release APK is built by `..\build.ps1` (or `flutter build apk --release`).

## Layout

- `lib/services/pc_client.dart` signs and encrypts every request and picks the route
  (local network, Tailscale, Bluetooth).
- `lib/services/alerts.dart` checks the paired PCs in the background and shows notifications for
  unlock and extra time requests and other events.
- `lib/services/l10n.dart` holds the language setting. Texts are written inline in both
  languages: `t('Kilitle', 'Lock')`.
- `lib/screens/` has one file per screen.

`test/live_service_test.dart` talks to a real PC service and only runs when `PC_LIVE_QR` is set to
a pairing QR payload.