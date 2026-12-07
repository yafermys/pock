# Builds everything and packages it:
#   bin\Pock-Setup-<version>.exe   the Windows installer
#   bin\release\                   signed update files: manifest.json, manifest.json.sig, Pock.exe, Pock.apk
#
#   .\build.ps1                                  build with the version from the csproj
#   .\build.ps1 -Version 3.1.0 -Notes "..."      build a new version (PC and Android versions are set)
#   .\build.ps1 -SkipApk                         reuse the existing bin\Pock.apk
#
# Publish with .\release.ps1 (GitHub Releases), or upload bin\release\ to any https server and
# set its manifest.json address as the update source in the phone app.
param(
    [string]$Version,
    [string]$Notes = '',
    [switch]$SkipApk
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$bin = Join-Path $root 'bin'
$release = Join-Path $bin 'release'
$work = Join-Path $env:TEMP 'pock-build'
$csproj = Join-Path $root 'service\PhoneControlService.csproj'
$privateKey = Join-Path $root 'update-key\private.key'

function Step([string]$m) { Write-Host "== $m" -ForegroundColor Cyan }
function Invoke-Checked([scriptblock]$b, [string]$message) {
    & $b
    if ($LASTEXITCODE -ne 0) { throw $message }
}

if (-not $Version) { $Version = ([xml](Get-Content $csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3: $Version" }
$p = $Version.Split('.') | ForEach-Object { [int]$_ }
$versionCode = $p[0] * 10000 + $p[1] * 100 + $p[2]   # Android version code, must grow with every release
Write-Host "Version $Version (Android version code $versionCode)" -ForegroundColor Green

# 1) Lock screen add-on (C++ credential provider)
Step 'PhoneUnlockCP.dll + punlock.exe'
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1
if (-not $vs) { throw 'Visual Studio C++ Build Tools not found.' }
$cpBuild = Join-Path $work 'cp'
Invoke-Checked { cmd /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul 2>nul && cmake -S `"$root`" -B `"$cpBuild`" -G Ninja -DCMAKE_BUILD_TYPE=Release >nul && cmake --build `"$cpBuild`"" } 'C++ build failed.'

# 2) Pock.exe: single file with the .NET runtime inside (nothing to install on the target PC)
Step 'Pock.exe (self-contained)'
$svcOut = Join-Path $work 'service'
if (Test-Path $svcOut) { Remove-Item $svcOut -Recurse -Force }
Invoke-Checked { dotnet publish $csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:Version=$Version `
    --artifacts-path (Join-Path $work 'net') -o $svcOut | Out-Host } 'Service build failed.'
$svcExe = Join-Path $svcOut 'Pock.exe'

# 3) Phone app
if (-not $SkipApk) {
    Step 'Pock.apk'
    Push-Location (Join-Path $root 'mobile')
    try { Invoke-Checked { flutter build apk --release --build-name $Version --build-number $versionCode | Out-Host } 'APK build failed.' }
    finally { Pop-Location }
    Copy-Item (Join-Path $root 'mobile\build\app\outputs\flutter-apk\app-release.apk') (Join-Path $bin 'Pock.apk') -Force
}
$apk = Join-Path $bin 'Pock.apk'

# 4) Installer (Inno Setup): bin\Pock-Setup-<version>.exe
Step 'Installer'
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup).' }
$stage = Join-Path $work 'stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force "$stage\kilit", "$stage\araclar" | Out-Null
Copy-Item $svcExe $stage
Copy-Item $apk $stage
Copy-Item (Join-Path $root 'service\app.ico') $stage
Copy-Item "$cpBuild\PhoneUnlockCP.dll", "$cpBuild\punlock.exe" "$stage\kilit\"
Copy-Item (Join-Path $root 'kurulum\araclar\ortak.ps1'), (Join-Path $root 'kurulum\araclar\kilitacma.ps1') "$stage\araclar\"
Get-ChildItem $bin -Filter 'Pock-Setup-*.exe' -ErrorAction SilentlyContinue | Remove-Item -Force
Invoke-Checked { & $iscc /Q "/DAppVersion=$Version" "/DStage=$stage" "/DOutDir=$bin" (Join-Path $root 'installer\Pock.iss') } 'Installer build failed.'
$setup = Join-Path $bin "Pock-Setup-$Version.exe"

# 5) Signed update files
Step 'Update files'
if (-not (Test-Path $privateKey)) {
    Write-Host "No private key ($privateKey): skipping the signed update files." -ForegroundColor Yellow
} else {
    if (Test-Path $release) { Remove-Item $release -Recurse -Force }
    New-Item -ItemType Directory -Force $release | Out-Null
    Copy-Item $svcExe $release
    Copy-Item $apk $release
    $exeFile = Get-Item (Join-Path $release 'Pock.exe')
    $apkFile = Get-Item (Join-Path $release 'Pock.apk')
    $manifest = [ordered]@{
        version = $Version
        date    = (Get-Date).ToString('yyyy-MM-dd')
        notes   = $Notes
        pc      = [ordered]@{ version = $Version; url = $exeFile.Name; sha256 = (Get-FileHash $exeFile -Algorithm SHA256).Hash; size = $exeFile.Length }
        android = [ordered]@{ version = $Version; versionCode = $versionCode; url = $apkFile.Name; sha256 = (Get-FileHash $apkFile -Algorithm SHA256).Hash.ToLowerInvariant(); size = $apkFile.Length }
    }
    $manifestPath = Join-Path $release 'manifest.json'
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($false)))
    Invoke-Checked { & $svcExe sign-manifest $manifestPath $privateKey } 'Could not sign the manifest.'
}

Write-Host ''
Write-Host "Installer: $setup" -ForegroundColor Green
if (Test-Path $release) { Write-Host "Update:    $release  (publish with .\release.ps1)" -ForegroundColor Green }