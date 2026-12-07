@echo off
rem PC Kontrol kaldirma: yonetici izni ister ve kaldirma betigini calistirir.
powershell -NoProfile -ExecutionPolicy Bypass -Command "try { Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','\"%~dp0araclar\kaldir.ps1\"' } catch { Write-Host 'Yonetici izni verilmedi.'; Read-Host 'Enter' }"
