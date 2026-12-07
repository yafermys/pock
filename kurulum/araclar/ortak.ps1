# Kurulum betiklerinin ortak yardımcıları.
$ErrorActionPreference = 'Stop'
$KurulumKoku = Split-Path $PSScriptRoot -Parent
# Kurulum düzeni: {app}\Pock.exe, {app}\kilit\, {app}\araclar\
$ServisExe = Join-Path $KurulumKoku 'Pock.exe'
$PunlockExe = Join-Path $KurulumKoku 'kilit\punlock.exe'
$KilitDll = Join-Path $KurulumKoku 'kilit\PhoneUnlockCP.dll'
$Apk = Join-Path $KurulumKoku 'Pock.apk'
$CpKayit = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{6B1A3F2E-9C4D-4E7A-B5F1-2D8C0A9E4F31}'

function Baslik([string]$metin) {
    Write-Host ''
    Write-Host "== $metin" -ForegroundColor Cyan
}

function Uyari([string]$metin) { Write-Host $metin -ForegroundColor Yellow }
function Tamam([string]$metin) { Write-Host $metin -ForegroundColor Green }

# Evet/Hayır sorusu. Boş cevap varsayılanı seçer.
function Sor([string]$soru, [string]$varsayilan = 'E') {
    $cevap = Read-Host "$soru [E/H] (boş = $varsayilan)"
    if ([string]::IsNullOrWhiteSpace($cevap)) { $cevap = $varsayilan }
    return $cevap.Trim().ToUpperInvariant().StartsWith('E')
}

function Bitir([int]$kod) {
    Write-Host ''
    Read-Host 'Pencereyi kapatmak için Enter tuşuna basın' | Out-Null
    exit $kod
}

# Bir resmi kullanıcının normal (yönetici olmayan) oturumunda açar.
function Resmi-Ac([string]$yol) {
    Start-Process explorer.exe -ArgumentList "`"$yol`""
}

function Dosyayi-Sil([string]$yol) {
    for ($i = 0; $i -lt 5; $i++) {
        try {
            if (Test-Path $yol) { Remove-Item $yol -Force }
            return
        } catch {
            Start-Sleep -Milliseconds 500
        }
    }
    Uyari "Dosya silinemedi (resim görüntüleyiciyi kapatıp elle silin): $yol"
}
