# Telefondan kilit açma eklentisinin (Credential Provider) kurulumu.
. (Join-Path $PSScriptRoot 'ortak.ps1')
$Host.UI.RawUI.WindowTitle = 'Pock - Kilit Açma'

try {
    Tamam 'Telefondan kilit açma eklentisi'
    Write-Host ''
    Uyari 'DİKKAT: Bu eklenti Windows kilit ekranına eklenir ve henüz deneme aşamasındadır.'
    Uyari 'Bir hata olursa kilit ekranında oturum açamayabilirsiniz.'
    Uyari 'Önce bir sanal makinede (Hyper-V / VirtualBox) deneyin ve snapshot alın.'
    Write-Host ''
    Write-Host 'Kurtarma: Güvenli Modda Kaldir.cmd çalıştırın (eklentiler güvenli modda yüklenmez).'
    Write-Host ''
    if ((Read-Host 'Devam etmek için EVET yazın') -cne 'EVET') {
        Write-Host 'Vazgeçildi.'
        Bitir 0
    }

    # Hesap: yerel hesap adı veya Microsoft hesabı e-postası.
    $varsayilan = $env:USERNAME
    $yerel = Get-LocalUser -Name $env:USERNAME -ErrorAction SilentlyContinue
    if ($yerel -and $yerel.PrincipalSource -eq 'MicrosoftAccount') {
        Write-Host 'Bu hesap bir Microsoft hesabı. Kilidi açılacak hesabın e-posta adresini girin.'
        $varsayilan = ''
    }
    $hesap = Read-Host "Kilidi açılacak hesap$(if ($varsayilan) { " (boş = $varsayilan)" })"
    if ([string]::IsNullOrWhiteSpace($hesap)) { $hesap = $varsayilan }
    if ([string]::IsNullOrWhiteSpace($hesap)) { throw 'Hesap girilmedi.' }

    Baslik '1/2  Parola kaydı'
    Write-Host 'Windows parolanızı girin (Windows Hello PIN değil).'
    & $PunlockExe setup $hesap
    if ($LASTEXITCODE -ne 0) { throw 'Parola kaydedilemedi.' }

    Baslik '2/2  Kilit ekranına ekleniyor'
    & $PunlockExe register $KilitDll
    if ($LASTEXITCODE -ne 0) { throw 'Eklenti kaydedilemedi.' }

    Baslik 'Hazır'
    Tamam 'Denemek için Win+L ile kilitleyin, sonra telefondan "Kilidi aç" deyin.'
    Write-Host 'Parolanızı değiştirirseniz bu betiği yeniden çalıştırın.'
    Bitir 0
} catch {
    Write-Host "HATA: $($_.Exception.Message)" -ForegroundColor Red
    Bitir 1
}
