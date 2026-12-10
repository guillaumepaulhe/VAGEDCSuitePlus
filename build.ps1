# Build VAGSuite.exe into bin\Release without editing the project, the same way locally and in CI
# (.github/workflows/release.yml):
# - references: the third-party DLLs committed in lib\ (DevExpress 11.2, Nevron, HexBox, Office interop,
#   VSTO 9.0 runtime; also the EDCSuite DLLs that ..\edc15-eoi loads). One folder on purpose: MSBuild
#   resolves the .resx types only from a single ReferencePath folder;
# - the license compiler (lc.exe) and the Dutch resources (al.exe) are skipped, since only the
#   VS Build Tools are installed, not the .NET Framework SDK that has those tools.
# Then publishes the bundled kw1281 tool (the kw1281\ subfolder, a fork of
# https://github.com/gmenounos/kw1281test, .NET 11 SDK) next to VAGSuite.exe as kw1281.exe, for
# Tools > ECU read / write. It is only republished when its sources are newer than the exe
# (-ForceKw1281test: always).
param([switch]$ForceKw1281test)

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { Write-Error 'MSBuild not found (Visual Studio 2022 Build Tools).'; exit 1 }

$refs = Join-Path $PSScriptRoot 'lib'

$skip = Join-Path $PSScriptRoot 'build-skip-sdk-tools.targets'
& $msbuild (Join-Path $PSScriptRoot 'VAGSuite.csproj') /nologo /v:m /p:Configuration=Release "/p:ReferencePath=$refs" "/p:CustomAfterMicrosoftCommonTargets=$skip"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$kwDir = Join-Path $PSScriptRoot 'kw1281'
$kwExe = Join-Path $PSScriptRoot 'bin\Release\kw1281.exe'
$kwPublish = Join-Path $kwDir 'bin\SuitePublish'
$newest = Get-ChildItem $kwDir -Recurse -File -Include *.cs, *.csproj, *.bin |
    Where-Object { $_.FullName -notmatch '\\(bin|obj|Tests)\\' } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $ForceKw1281test -and (Test-Path $kwExe) -and $newest -and $newest.LastWriteTime -le (Get-Item $kwExe).LastWriteTime) {
    Write-Host 'kw1281.exe is up to date.'
    exit 0
}

# dotnet is often installed but not on PATH (e.g. a shell opened before the SDK install).
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) {
    Write-Error "dotnet not found (PATH or $env:ProgramFiles\dotnet). Install the .NET 11 SDK."
    exit 1
}

Write-Host 'Publishing kw1281...'
& $dotnet publish (Join-Path $kwDir 'kw1281.csproj') -c Release -f net11.0 -r win-x86 --self-contained true -o $kwPublish -p:Platform=AnyCPU -v:m
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item (Join-Path $kwPublish 'kw1281.exe') $kwExe -Force -ErrorAction Stop
Write-Host "kw1281 -> $kwExe"
exit 0
