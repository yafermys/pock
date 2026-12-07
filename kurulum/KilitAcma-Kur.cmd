@echo off
rem Telefondan kilit acma eklentisini kurar. ONCE SANAL MAKINEDE DENEYIN.
powershell -NoProfile -ExecutionPolicy Bypass -Command "try { Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','\"%~dp0araclar\kilitacma.ps1\"' } catch { Write-Host 'Yonetici izni verilmedi.'; Read-Host 'Enter' }"
