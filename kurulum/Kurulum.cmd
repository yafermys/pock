@echo off
rem PC Kontrol kurulumu: yonetici izni ister ve kurulum betigini calistirir.
powershell -NoProfile -ExecutionPolicy Bypass -Command "try { Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','\"%~dp0araclar\kurulum.ps1\"' } catch { Write-Host 'Yonetici izni verilmedi, kurulum yapilmadi.'; Read-Host 'Enter' }"
