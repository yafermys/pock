# PC Kontrol kurulumu. Kurulum.cmd tarafından yönetici olarak çalıştırılır.
. (Join-Path $PSScriptRoot 'ortak.ps1')
$Host.UI.RawUI.WindowTitle = 'PC Kontrol Kurulumu'

# Telefon uygulamasını (APK) geçici bir HTTP sunucusuyla yerel ağda sunar ve indirme QR'ı gösterir.
function Uygulamayi-Telefona-Sun {
    $ip = & $ServisExe lan-ip
    if (-not $ip) {
        Uyari "Yerel ağ adresi bulunamadı. APK'yı USB kablosuyla aktarın: $Apk"
        return
    }

    $port = 47801
    $url = "http://${ip}:$port/PCKontrol.apk"
    $qr = Join-Path $KurulumKoku 'indirme-qr.png'
    $kural = 'PCKontrol-Indirme'
    $dinleyici = $null

    try {
        netsh advfirewall firewall add rule name=$kural dir=in action=allow protocol=TCP localport=$port profile=private | Out-Null
        $dinleyici = [System.Net.HttpListener]::new()
        $dinleyici.Prefixes.Add("http://+:$port/")
        $dinleyici.Start()

        & $ServisExe qr $url --png $qr
        Resmi-Ac $qr

        Write-Host 'İndirme QR kodu bir pencerede açıldı.'
        Write-Host "Telefonun kamerasıyla okutun veya telefonun tarayıcısında açın: $url"
        Write-Host 'Telefon "zararlı olabilir" uyarısı verirse "Yine de indir" deyin, sonra APK''yı açıp kurun.'
        Write-Host 'Kurulum bitince bu pencereye dönüp Enter tuşuna basın.' -ForegroundColor White

        $istek = $dinleyici.GetContextAsync()
        while ($true) {
            if ([Console]::KeyAvailable -and [Console]::ReadKey($true).Key -eq 'Enter') { break }
            if (-not $istek.Wait(200)) { continue }

            $ctx = $istek.Result
            $istek = $dinleyici.GetContextAsync()
            try {
                if ($ctx.Request.Url.AbsolutePath -eq '/PCKontrol.apk') {
                    Write-Host "Telefon indiriyor: $($ctx.Request.RemoteEndPoint.Address)"
                    $dosya = [System.IO.File]::OpenRead($Apk)
                    try {
                        $ctx.Response.ContentType = 'application/vnd.android.package-archive'
                        $ctx.Response.ContentLength64 = $dosya.Length
                        $ctx.Response.AddHeader('Content-Disposition', 'attachment; filename=PCKontrol.apk')
                        $dosya.CopyTo($ctx.Response.OutputStream)
                    } finally {
                        $dosya.Dispose()
                    }
                    Tamam 'İndirme tamamlandı.'
                } else {
                    $ctx.Response.StatusCode = 404
                }
            } catch {
                Uyari "İndirme yarıda kaldı: $($_.Exception.Message)"
            } finally {
                try { $ctx.Response.Close() } catch { }
            }
        }
    } finally {
        if ($dinleyici) { $dinleyici.Stop(); $dinleyici.Close() }
        netsh advfirewall firewall delete rule name=$kural | Out-Null
        Dosyayi-Sil $qr
    }
}

try {
    Tamam 'PC Kontrol kurulumu'
    Write-Host 'Bu kurulum bilgisayarı telefondan kilitleme, kapatma ve süre sınırı koyma için hazırlar.'

    # 1) Servis
    Baslik '1/4  Servis kuruluyor'
    & $ServisExe install
    if ($LASTEXITCODE -ne 0) { throw 'Servis kurulamadı.' }

    # Kurtarma kodu: telefona ulaşılamazsa kapı ekranını bir kez açar. Yalnızca ilk kurulumda üretilir.
    $kod = & $ServisExe recovery-code --if-missing
    if ($LASTEXITCODE -eq 0) {
        Write-Host ''
        $kod | Write-Host -ForegroundColor Yellow
        Write-Host ''
        Read-Host 'Kodu bir kâğıda yazdıktan sonra Enter tuşuna basın' | Out-Null
        Clear-Host
    }

    # 2) Ağ profili: güvenlik duvarı kuralı yalnızca "Özel" ağlarda açık.
    Baslik '2/4  Ağ ayarı kontrol ediliyor'
    $aglar = @(Get-NetConnectionProfile | Where-Object { $_.IPv4Connectivity -ne 'Disconnected' })
    if ($aglar.Count -eq 0) { Uyari 'Bağlı bir ağ bulunamadı. Telefonla aynı Wi-Fi ağına bağlanın.' }
    foreach ($ag in $aglar) {
        if ($ag.NetworkCategory -eq 'Private') {
            Tamam "'$($ag.Name)' ağı Özel - uygun."
            continue
        }
        Uyari "'$($ag.Name)' ağı '$($ag.NetworkCategory)' olarak ayarlı; telefon bu ağda bilgisayara bağlanamaz."
        Write-Host 'Yalnızca ev ağı gibi güvendiğiniz bir ağı Özel yapın. Kafe, okul, otel ağlarında yapmayın.'
        if ($ag.NetworkCategory -eq 'Public' -and (Sor "'$($ag.Name)' ağı Özel yapılsın mı?" 'H')) {
            Set-NetConnectionProfile -InterfaceIndex $ag.InterfaceIndex -NetworkCategory Private
            Tamam 'Özel yapıldı.'
        }
    }

    # 3) Telefon uygulaması
    Baslik '3/4  Telefon uygulaması'
    if (Test-Path $Apk) {
        if (Sor 'Telefon uygulamasını QR kodla indirmek ister misiniz? (Zaten kuruluysa H)' 'E') {
            Uygulamayi-Telefona-Sun
        }
    } else {
        Uyari "PCKontrol.apk bulunamadı; uygulamayı telefona ayrıca kurun."
    }

    # 4) Eşleştirme
    Baslik '4/4  Telefonu eşleştirme'
    $mevcut = (& $ServisExe devices) -join "`n"
    if ($LASTEXITCODE -eq 0 -and $mevcut -notmatch 'Eşleşmiş cihaz yok') {
        Write-Host 'Bu bilgisayarla eşleşmiş telefon(lar):'
        Write-Host $mevcut
        Write-Host 'Güncelleme yapıyorsanız telefonunuz eşleşmiş kalır; yeniden eşleştirmeniz gerekmez.'
        if (-not (Sor 'Yeni bir telefon eşleştirilsin mi?' 'H')) {
            Baslik 'Kurulum tamamlandı'
            Tamam 'Servis güncellendi. Telefondaki uygulama mevcut eşleşmeyle çalışmaya devam eder.'
            Bitir 0
        }
    }
    $ad = Read-Host 'Telefona bir ad verin (boş = Telefonum)'
    if ([string]::IsNullOrWhiteSpace($ad)) { $ad = 'Telefonum' }

    $qr = Join-Path $KurulumKoku 'eslestirme-qr.png'
    $cikti = & $ServisExe pair --name $ad --png $qr 2>&1
    if ($LASTEXITCODE -ne 0) {
        $cikti | Write-Host
        throw 'Eşleştirme kodu oluşturulamadı.'
    }

    try {
        Resmi-Ac $qr
        Write-Host 'Eşleştirme QR kodu bir pencerede açıldı.'
        Write-Host 'Telefonda: PC Kontrol uygulaması > "Bilgisayar ekle" > QR kodu okutun.' -ForegroundColor White
        Uyari 'Bu QR kod bilgisayarı kontrol etmeye yetecek anahtarı içerir. Fotoğrafını çekmeyin, paylaşmayın.'
        Read-Host 'Okuttuktan sonra Enter tuşuna basın (QR dosyası silinecek)' | Out-Null
    } finally {
        Dosyayi-Sil $qr
    }

    Baslik 'Kurulum tamamlandı'
    Tamam 'Telefondan bilgisayarı kilitleyebilir, kapatabilir ve süre sınırları koyabilirsiniz.'
    Write-Host 'Başka bir telefon eklemek için Kurulum.cmd''yi yeniden çalıştırın.'
    Write-Host 'Telefondan kilit açma isteğe bağlıdır: KilitAcma-Kur.cmd (önce sanal makinede deneyin).'
    Bitir 0
} catch {
    Write-Host ''
    Write-Host "HATA: $($_.Exception.Message)" -ForegroundColor Red
    Bitir 1
}
