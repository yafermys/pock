Update signing key
==================

private.key   The private key that signs updates. Don't share it, don't upload it anywhere and
              don't put it in an installer. It is listed in .gitignore. If you lose it you can't
              publish updates that installed copies will accept (they'd need to be reinstalled
              with a new key), so keep a backup somewhere safe.

public.key    The public key. It is built into the PC app (service/Updater.cs) and the phone app
              (mobile/lib/services/update_key.dart), and every update is checked against it.

build.ps1 signs bin\release\manifest.json with private.key on every build.

To start over with your own key:

    Pock.exe update-keygen update-key

then copy the new public key into the two files above and rebuild.