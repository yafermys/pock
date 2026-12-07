# PC Kontrol kaldırma. Kaldir.cmd tarafından yönetici olarak çalıştırılır.
. (Join-Path $PSScriptRoot 'ortak.ps1')
$Host.UI.RawUI.WindowTitle = 'PC Kontrol Kaldırma'

try {
    Tamam 'PC Kontrol kaldırma'

    if (Test-Path $CpKayit) {
        Baslik 'Kilit açma eklentisi'
        & $PunlockExe unregister
        & $PunlockExe clear
    }

    Baslik 'Servis'
    $temizle = Sor 'Eşleşmiş telefonlar ve süre kuralları da silinsin mi?' 'E'
    if ($temizle) { & $ServisExe uninstall --purge } else { & $ServisExe uninstall }

    Baslik 'Bitti'
    Tamam 'PC Kontrol bu bilgisayardan kaldırıldı. Telefondaki uygulamayı ayrıca silebilirsiniz.'
    Bitir 0
} catch {
    Write-Host "HATA: $($_.Exception.Message)" -ForegroundColor Red
    Bitir 1
}
