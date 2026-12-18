# Installation guide

This walks through setting Pock up from scratch: the PC, the phone, pairing, the first settings,
remote access with Tailscale, and what to do if something goes wrong. It takes about 15 minutes.

## What you need

- A Windows 10 (version 2004 or later) or Windows 11 PC, 64-bit, and an administrator account on it.
- An Android phone with a screen lock (PIN, pattern, fingerprint or face).
  Pock asks for it before anything sensitive, so someone who picks up the phone can't change rules.
- Both on the same Wi-Fi network for the first pairing.

If the PC is for a child, give the child a **standard** Windows account and keep the administrator
account for yourself. An administrator can always take apart software running on the same machine.

## 1. Install Pock on the PC

1. Download `Pock-Setup-<version>.exe` from the
   [latest release](https://github.com/yafermys/pock/releases/latest).
2. Run it and accept the administrator prompt. Windows SmartScreen may say the publisher is
   unknown (the installer isn't code-signed yet): choose **More info** > **Run anyway**.
3. Pick a language and click through. Setup installs the Pock service, opens the firewall port
   (47800, private networks and Tailscale only) and adds Pock to the Start menu.
4. The last page shows a **recovery code** like `ABCD-EFGH-JKLM-NPQR`. Write it on paper and keep it
   somewhere safe. It opens the computer once if your phone is lost or broken. It isn't shown again,
   but you can create a new one later.

Check that the Wi-Fi network is set to **Private** in Windows (Settings > Network & internet >
Wi-Fi > your network > Network profile type). Pock doesn't accept connections on public networks.

## 2. Install the app on the phone

Either:

- Open Pock on the PC (Start menu > Pock), go to **Phone app** and scan the QR code with the
  phone's camera. The download link works for 15 minutes and only on your local network.
- Or download `Pock.apk` from the [latest release](https://github.com/yafermys/pock/releases/latest)
  on the phone.

Open the downloaded file. Android asks you to allow installing apps from that source (your browser
or file manager) the first time; allow it, install, and you can turn the permission off again.

When the app starts, allow notifications. That's how unlock and extra-time requests reach you.

## 3. Pair the phone

1. On the PC: Pock > **Phones** > **Pair a phone**, give it a name.
2. On the phone: **Add computer** (top right) and scan the code.

The pairing code holds the key that controls the computer, so don't photograph it or share it.
To pair a second phone later you'll need the parent PIN or the unlock password (see below).

## 4. First settings (on the phone)

Open the computer in the app and go to **Settings**:

- **Parent PIN**: opens every password-protected app and the gate screen on the PC. Pick something
  the child doesn't know.
- **Computer unlock password** (optional): a second way to open the gate screen.
- **Ask for the phone's approval at every start-up** is on by default. Every time the PC starts or
  someone signs in, the gate screen appears until you approve it from the phone.
- **Lock mode**: what happens to open apps when the PC is locked (keep running, pause, or close).

Then:

- **Windows accounts**: mark your own account as **Exempt** so it never gets rules or the start-up
  gate. Turn on **Separate usage hours** for an account that should have its own schedule.
- **Rules and limits**: set usage hours (for example weekdays 15:00 to 21:00), bedtime, a daily
  total, and rules for apps or groups of apps.
- **Websites**: block sites all the time or at set hours.

## 5. Remote access with Tailscale

At home the phone talks to the PC over Wi-Fi. When you're away it needs another way in, and that's
what [Tailscale](https://tailscale.com) is for. Tailscale builds a private network between your own
devices, so the phone can reach the PC from anywhere without opening ports on your router. It's free
for personal use.

1. Install Tailscale on the PC from [tailscale.com/download](https://tailscale.com/download) and sign
   in. On the child's PC, sign in with **your** account, not theirs.
2. Install Tailscale on the phone from the Play Store and sign in with the same account.
3. Make sure Tailscale is connected on both (the PC gets an address like `100.x.y.z`).
4. Open the computer in the Pock app once while you're still at home. The app picks up the PC's
   Tailscale address automatically (you can also enter it under Settings > Connection).

That's all. From then on the phone tries the local network first, then Tailscale, then Bluetooth,
and uses whatever works. You'll see which route was used on the computer's page in the app.

Good to know:

- Pock only accepts Tailscale connections from Tailscale addresses (`100.64.0.0/10`), and every
  request is still signed and encrypted with the pairing key, so other devices on your tailnet
  can't control the PC without being paired.
- **Unlocking Windows over Tailscale is off by default.** Locking, the gate screen, rules and
  approvals all work remotely; only the Windows lock screen add-on is limited to the local network
  unless you turn on **Remote unlock** in Settings.
- Pock never closes or pauses Tailscale when it locks the PC, so the connection survives a lock.
- If the child can sign out of Tailscale on the PC, remote access stops. Keep Tailscale signed in to
  your account and the child on a standard Windows account so they can't change it.

## 6. Bluetooth

When you're in the same room and Wi-Fi isn't working, the app can reach the PC over Bluetooth.
Someone has to be signed in on the PC, and the PC needs a Bluetooth adapter that supports
Bluetooth LE peripheral mode. Nothing to set up; the app tries it last.

### USB cable

The phone can also approve over a USB cable, with no Wi-Fi, mobile data or internet:

1. Plug the phone into the PC with a data cable.
2. On the phone, turn on **USB tethering** (tap the "USB" notification, or Settings >
   Network > Hotspot & tethering). It works without mobile data.
3. If the app is open, the approval page opens by itself when the PC's gate screen is up. If the
   app is closed, a notification shows up within a few minutes; tap it.
4. Tap **Approve and unlock** and confirm with the phone's PIN, pattern or fingerprint.

While the cable is in, the app always tries it first. Pock opens its port to the cable link only,
and only while the cable is plugged in. The gate screen shows "Phone connected by USB cable"
when the PC sees the phone. Android only for now.

### USB drive key

A USB flash drive can be a key: plugging it in while the gate screen is up opens the computer
without the phone. To add one, plug the drive into the PC, then in the app open the computer >
**Settings** > **USB drive keys** and tap **Make key**. Pock writes a small hidden `.pock` folder to
the drive and leaves the rest of it alone.

- Only a fresh plug-in counts. A drive left in the PC doesn't keep the gate open, and one that
  was already in when the PC started has to be unplugged and plugged in again.
- Copying the key file to another drive doesn't work: the key is tied to that drive.
- Anyone holding the drive can open the gate, so keep it like a house key. Remove a lost drive
  from the same screen.

## 7. Wake-on-LAN (optional)

To switch on a PC that's asleep or shut down from the phone:

1. In the PC's BIOS/UEFI setup, turn on **Wake on LAN** (sometimes "Power on by PCI-E").
2. In Windows, Control Panel > Power options > "Choose what the power buttons do", turn off
   **Fast startup** if waking from a full shutdown doesn't work.
3. Open the computer in the app once while it's on, so the app learns its network address.

When the PC is offline, the app shows a **Wake up** button. It only works on the same network.
Wi-Fi-only laptops usually can't be woken this way.

## 8. Optional: unlock Windows from the phone

Pock can also unlock the Windows lock screen itself (for accounts with a password). This is an
experimental add-on: try it in a virtual machine first. On the PC, Pock > **Security** >
**Install the add-on**. If it ever causes trouble, start Windows in Safe Mode and run
`C:\Program Files\Pock\kilit\punlock.exe unregister` as administrator.

## Updating

Pock checks GitHub for new versions. On the phone: Settings (top right of the home screen) >
**Check for updates**. For the PC: the computer's Settings in the app > **Computer update**, or turn
on **Install updates automatically**. Updates are signed; anything that doesn't verify is rejected.

You can also install a newer `Pock-Setup-<version>.exe` over the old one. Phones, rules and
settings are kept.

## Uninstalling

Windows Settings > Apps > Pock > Uninstall. Once a phone is paired and a PIN is set, it asks for
the parent PIN, the unlock password or the recovery code. You'll be asked whether to delete the
pairings and rules too; say no if you plan to reinstall.

## If something goes wrong

- **The phone says it can't reach the PC.** Same Wi-Fi? Network set to Private on the PC? Is the
  PC on? Away from home, is Tailscale connected on both?
- **Locked out and no phone.** Type the recovery code, the unlock password or the parent PIN into
  the password box on the gate screen.
- **"The clocks are too far apart."** The phone's and the PC's clocks differ by more than a few
  minutes. Turn on automatic time on both.
- **Notifications don't arrive.** Allow notifications for Pock and exclude it from battery
  optimization on the phone. Requests are checked about every 15 minutes in the background and
  right away when you open the app.
- **Anything else.** On the PC, Pock > **Language & help** > **Create diagnostics report** and attach
  the zip to an [issue](https://github.com/yafermys/pock/issues). It contains no passwords.
