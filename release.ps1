# Publishes a built version as a GitHub release. Installed copies of Pock check
# https://github.com/<repo>/releases/latest/download/manifest.json for updates, so the
# release has to carry manifest.json, manifest.json.sig, Pock.exe and Pock.apk as assets.
#
#   .\build.ps1 -Version 3.1.0 -Notes "What changed"
#   .\release.ps1 -Version 3.1.0 -Notes "What changed"
#
# Needs the GitHub CLI (gh) signed in with push access to the repository.
param(
    [Parameter(Mandatory)] [string]$Version,
    [string]$Notes = '',
    [string]$Repo = 'yafermys/pock'
)

$ErrorActionPreference = 'Stop'
$bin = Join-Path $PSScriptRoot 'bin'
$release = Join-Path $bin 'release'
$setup = Join-Path $bin "Pock-Setup-$Version.exe"

$manifest = Get-Content (Join-Path $release 'manifest.json') -Raw | ConvertFrom-Json
if ($manifest.version -ne $Version) { throw "bin\release holds version $($manifest.version), not $Version. Run .\build.ps1 -Version $Version first." }
foreach ($f in 'manifest.json', 'manifest.json.sig', 'Pock.exe', 'Pock.apk') {
    if (-not (Test-Path (Join-Path $release $f))) { throw "Missing $f in $release" }
}
if (-not (Test-Path $setup)) { throw "Missing $setup" }

$assets = @((Join-Path $release 'manifest.json'), (Join-Path $release 'manifest.json.sig'),
            (Join-Path $release 'Pock.exe'), (Join-Path $release 'Pock.apk'), $setup)
if (-not $Notes) { $Notes = $manifest.notes }
if (-not $Notes) { $Notes = "Pock $Version" }

gh release create "v$Version" @assets --repo $Repo --title "Pock $Version" --notes $Notes
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
Write-Host "Published: https://github.com/$Repo/releases/tag/v$Version" -ForegroundColor Green