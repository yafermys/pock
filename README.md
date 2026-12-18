# Pock

Pock lets you run a Windows PC from your phone. Lock it, unlock it, shut it down, decide which apps
can be used and for how long, and set the hours the computer is allowed to be on. It was built for a
family computer, but nothing about it is kid-specific.

The PC side is a Windows service plus a small tray app. The phone side is a Flutter app (Android
today, iOS builds from the same code). They talk over your home Wi-Fi, over Tailscale when you're
away, over Bluetooth when you're in the same room, or over a USB cable. There's no cloud account
and no server in the middle: the phone and the PC pair once with a QR code and every request after
that is signed and encrypted with the key they share.

Pock works in English and Turkish, on both the PC and the phone.

## What it does

**Locking and power**
- Lock, unlock, shut down, restart, or cancel a scheduled shutdown from the phone.
- When you lock from the phone you pick what happens to open apps: leave them running and only
  block the screen, keyboard, mouse and sound; pause them and resume them where they were; or
  close them.
- The lock screen ("gate") only goes away with approval from the phone, by scanning the QR code
  shown on it, with a registered USB flash drive, with an unlock password or parent PIN, or with a
  one-time recovery code. It covers every monitor and keeps working even when the Windows account
  has no password.
- Wi-Fi, Bluetooth, network settings and Windows recovery options stay reachable from the gate, so
  a locked machine is never stuck offline.
- By default the PC asks for the phone's approval every time it starts or someone signs in.
- Plug the phone into the PC with a USB cable (USB tethering) and the approval page opens on the
  phone; it still asks for the phone's own lock, and needs no Wi-Fi or internet.

**Time and apps**
- Usage hours: "the PC can be used 15:00 to 21:00 on weekdays". Outside those hours the gate comes
  up. Bedtime and an optional daily total are there too.
- Rules per app or per group of apps: a daily limit (shared by the whole group or separately for
  each app), blocked hours, a full block, or a password that's asked once per session.
- Apps can be picked from what's running right now or from everything installed.
- Warnings at 10, 5 and 1 minutes, extra time from the phone, and "ask for more time" requests from
  the PC that show up as notifications on the phone.
- One-off timers: "lock in 45 minutes", "close Minecraft in 20 minutes".
- A running apps page to see and close what's open.
- Website blocking, all the time or at set hours.
- Different rules per Windows account. Your own account can be exempt.

**On the PC**
- Time left, per app and in total, in a tray window and an optional desktop widget.
- A normal installer with a Start menu entry and an uninstaller. Uninstalling asks for the parent
  PIN once a phone is paired and a PIN is set.
- Light and dark themes.
- Signed self-updates for both the PC app and the phone app.

## Getting started

1. Run `Pock-Setup-<version>.exe` on the PC and follow the installer. Write down the recovery code
   it shows at the end. That code is how you get back in if your phone is ever lost.
2. Open Pock from the Start menu and go to **Phone app**. Scan the QR code with your phone to
   download and install the app (Android will ask you to allow installing it).
3. In Pock on the PC, go to **Phones** > **Pair a phone**. In the phone app tap **Add computer** and
   scan the code.

That's it. Everything else (rules, hours, lock mode, passwords) is set from the phone.

The phone and the PC have to be on the same network for pairing. Guest Wi-Fi networks usually
block devices from seeing each other.

The [installation guide](docs/INSTALL.md) goes through every step in detail, including the first
settings, Tailscale, the USB cable and USB drive keys, Wake-on-LAN, updating, uninstalling and
troubleshooting.

### Away from home: Tailscale

On your home Wi-Fi the phone talks to the PC directly. Away from home it goes through
[Tailscale](https://tailscale.com), a free (for personal use) private network between your own
devices. Nothing has to be opened on your router and there's no Pock server in between.

1. Install Tailscale on the PC and sign in. On a child's PC, use **your** account.
2. Install Tailscale on the phone and sign in with the same account.
3. Open the computer in the Pock app once at home. The app learns the PC's Tailscale address
   (`100.x.y.z`) by itself.

After that the phone tries the local network first, then Tailscale, then Bluetooth, and the
computer's page shows which one was used. Locking, approvals, rules and extra time all work over
Tailscale. A few details:

- Pock opens its port to Tailscale addresses (`100.64.0.0/10`) only, and every request is still
  signed and encrypted with the pairing key. Other devices on your tailnet can't do anything without
  being paired.
- Unlocking the Windows lock screen over Tailscale is off by default; turn on **Remote unlock** in
  the computer's settings if you want it.
- Locking never closes or pauses Tailscale, so the connection survives a lock.
- If the child can sign out of Tailscale, remote access stops. A standard Windows account for the
  child prevents that.

### Waking a PC that's off

If the PC is asleep or shut down, the phone shows a **Wake up** button (Wake-on-LAN). This only
works on the same network, and the PC has to allow it: turn on "Wake on LAN" in the BIOS/UEFI, and
if waking from a full shutdown doesn't work, turn off Fast Startup in Windows power options. Pock
enables "Wake on magic packet" on the network adapters during setup.

## How it fits together

```
 Phone (Flutter)                       Windows PC
 ───────────────                       ──────────
 Pock app  ── LAN / Tailscale / USB ──▶  Pock service (SYSTEM, port 47800)
           ── Bluetooth LE (GATT)  ──▶     │  rules engine, gate, app watcher, site blocker
                                           │  named pipe
                                           ▼
                                        Pock agent (signed-in user)
                                           gate screen, password prompts, tray, widget, BLE

                                        PhoneUnlockCP.dll (optional credential provider)
                                           unlocks the Windows lock screen on request
```

- `service/` is a .NET 10 app that runs as both the Windows service and the user-session agent
  (`Pock.exe serve`, `Pock.exe agent`, `Pock.exe app`). The service owns all the decisions and
  checks every password itself; the agent only shows windows and passes along what was typed.
- `mobile/` is the Flutter app.
- `src/` and `tools/` are the optional C++ credential provider and its setup tool (`punlock.exe`).
- `installer/` is the Inno Setup script.
- `service-tests/` holds the unit tests for the rules engine, the gate and the newer features.

### Security notes

- Pairing creates a random 256-bit key per phone. It's stored with DPAPI on the PC and in the
  Android Keystore / iOS Keychain on the phone.
- Every request is signed with HMAC-SHA256, carries a one-time nonce and a timestamp, and its
  payload is encrypted with AES-256-GCM. Replies are signed too, so a device pretending to be your
  PC on the network gets caught.
- Rule changes, unlocking and power commands need the phone's own screen lock or biometrics.
- Updates are signed with Ed25519. The public key is built into both apps; an update whose
  signature or file hash doesn't match is thrown away.
- Rules use a clock the person at the keyboard can't move: Pock starts from network time and
  counts forward on its own, so setting the Windows clock back or switching time zones doesn't buy
  more time. Clock changes show up on the phone.
- The service also runs in Safe Mode, restarts itself if it's killed, and the phone hears about it
  if the service was stopped while Windows kept running.

Nothing stops someone who is an administrator on the PC from taking Pock apart. If you're setting
it up for a child, give them a standard (non-admin) Windows account.

## Building from source

You'll need:

- Windows 10 2004 or later
- .NET 10 SDK
- Visual Studio 2022 Build Tools with the C++ workload (for the credential provider), CMake and Ninja
- Flutter 3.x and the Android SDK
- Inno Setup 6

```powershell
.\build.ps1 -Version 3.2.0 -Notes "What changed"
```

This builds the C++ add-on, a self-contained single-file `Pock.exe`, the release APK and the
installer into `bin\`. If `update-key\private.key` exists it also writes the signed update files to
`bin\release\`.

Run the tests with:

```powershell
dotnet test service-tests
cd mobile; flutter test
```

### Publishing an update

Installed copies check the latest GitHub release of this repository for `manifest.json`. After a
build:

```powershell
.\release.ps1 -Version 3.2.0 -Notes "What changed"
```

That creates the `v3.2.0` release with the manifest, its signature, `Pock.exe`, `Pock.apk` and the
installer attached. You can also host `bin\release\` anywhere over https and point the phone app at
that `manifest.json` instead.

To sign your own builds, generate a key pair with `Pock.exe update-keygen update-key` and put the
new public key into `service/Updater.cs` and `mobile/lib/services/update_key.dart`. See
[update-key/README.txt](update-key/README.txt).

## Known limitations

- Website blocking goes through the hosts file, so it blocks whole host names (`youtube.com`,
  `www.youtube.com`, `m.youtube.com`) and not paths. Other subdomains need their own entry.
  While something is blocked, Pock turns off "secure DNS" in Chrome, Edge, Brave and Firefox
  through their policies, since DNS over HTTPS would skip the hosts file. A tab that already has
  a connection open can keep working for a minute.
- Phone notifications are checked about every 15 minutes in the background (that's the minimum
  Android allows without a push server), and right away when you open the app.
- The Windows unlock add-on is experimental. Try it in a virtual machine first. If it ever gets in
  the way, boot into Safe Mode and run `punlock.exe unregister`.
- The iOS app builds from the same code but hasn't been through App Store signing.

## Troubleshooting

- **The phone can't reach the PC.** Check that both are on the same network and that the network
  is set to *Private* in Windows. Pock only opens its port on private networks (and to Tailscale
  addresses).
- **Locked out and the phone is gone.** Type the recovery code or the unlock password into the
  password box on the gate screen.
- **Something else.** In Pock on the PC, open **Language & help** and create a diagnostics report.
  It's a zip with the version, a summary of the settings (no passwords) and recent logs. Logs live
  in `%ProgramData%\PhoneControl\logs`.

## License

Pock is free software under the [GNU General Public License v3.0](LICENSE). You can use, change and
share it; if you distribute a modified version, you have to release your changes under the same
license.
