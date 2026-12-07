Pock helper scripts
===================

araclar\ortak.ps1       Shared helpers (paths, service name).
araclar\kilitacma.ps1   Installs the optional Windows unlock add-on (credential provider).
                        The Pock window starts it from Security > "Install the add-on".

The installer (installer\Pock.iss) copies the two scripts above next to Pock.exe.

Kurulum.cmd, Kaldir.cmd, KilitAcma-Kur.cmd and araclar\kurulum.ps1 / kaldir.ps1 are the
script-based install from before the installer existed. They still work, but the installer
is the supported way to install and remove Pock.

The unlock add-on is experimental: try it in a virtual machine first. If it ever gets in the
way, start Windows in Safe Mode and run "punlock.exe unregister" from the kilit folder.