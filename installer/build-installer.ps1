# Build the VAGEDCSuite+ installer (installer\VAGEDCSuitePlus.iss) from bin\Release, after build.ps1.
# Output: dist\VAGEDCSuitePlus-Setup-v<version>.exe (path printed last, and written to $env:GITHUB_OUTPUT
# as "installer=" in GitHub Actions).
#   -Version: the installer's version; default: the file version of bin\Release\VAGSuite.exe, which
#             build.ps1 -Version stamps.
#   -Tag:     the name suffix (release tag, e.g. v2026.12.11.5 or pr12-34); default: v<Version>.
# Needs Inno Setup 6 or 7 (https://jrsoftware.org/isinfo.php; on PATH, in Program Files or in
# %LOCALAPPDATA%\Programs; winget install JRSoftware.InnoSetup). The release workflow installs it if missing.
param([string]$Version, [string]$Tag)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'bin\Release\VAGSuite.exe'
if (-not (Test-Path $exe)) { Write-Error "$exe not found: run build.ps1 first."; exit 1 }

if (-not $Version) { $Version = (Get-Item $exe).VersionInfo.FileVersion }
$Version = ([version]$Version).ToString()
if (-not $Tag) { $Tag = "v$Version" }

$iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (-not $iscc) {
    $iscc = foreach ($v in 7, 6) {
        "$env:ProgramFiles\Inno Setup $v\ISCC.exe"
        "${env:ProgramFiles(x86)}\Inno Setup $v\ISCC.exe"
        "$env:LOCALAPPDATA\Programs\Inno Setup $v\ISCC.exe"
    }
    $iscc = $iscc | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { Write-Error 'Inno Setup (ISCC.exe) not found. Install it: winget install JRSoftware.InnoSetup'; exit 1 }

$outDir = Join-Path $root 'dist'
$name = "VAGEDCSuitePlus-Setup-$Tag"
& $iscc /Q "/DAppVersion=$Version" "/DOutputDir=$outDir" "/DOutputName=$name" (Join-Path $PSScriptRoot 'VAGEDCSuitePlus.iss')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$setup = Join-Path $outDir "$name.exe"
if ($env:GITHUB_OUTPUT) { "installer=$setup" >> $env:GITHUB_OUTPUT }
Write-Host "Installer -> $setup"
$setup
