# Build VAGSuite.exe into bin\Release without editing the project, the same way locally and in CI
# (.github/workflows/release.yml):
# Sources are in src\ (src\VAGSuite.csproj); the output goes to bin\Release at the repository root.
# - references: the third-party DLLs committed in src\lib\ (DevExpress 11.2, Nevron, HexBox, Office interop,
#   VSTO 9.0 runtime; also the EDCSuite DLLs that ..\edc15-eoi loads). One folder on purpose: MSBuild
#   resolves the .resx types only from a single ReferencePath folder;
# - the license compiler (lc.exe) and the Dutch resources (al.exe) are skipped, since only the
#   VS Build Tools are installed, not the .NET Framework SDK that has those tools.
# Then publishes the bundled kw1281 tool (the src\kw1281\ folder, a fork of
# https://github.com/gmenounos/kw1281test, .NET 11 SDK) next to VAGSuite.exe as kw1281.exe, for
# Tools > ECU read / write. It is only republished when its sources are newer than the exe
# (-ForceKw1281test: always).
# -Version (release workflow): the version stamped into VAGSuite.exe, e.g. 2026.12.11.5 for release
# v2026.12.11.5 (file version, and product version unless -ProductVersion is given, e.g. a PR tag).
# GitHubUpdater compares it with the GitHub releases. Without it the exe keeps the 1.0.0-dev of
# src\Properties\AssemblyInfo.cs, which is only patched during the build and then restored.
param([switch]$ForceKw1281test, [string]$Version, [string]$ProductVersion)

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { Write-Error 'MSBuild not found (Visual Studio 2022 Build Tools).'; exit 1 }

$src = Join-Path $PSScriptRoot 'src'
$refs = Join-Path $src 'lib'

$skip = Join-Path $src 'build-skip-sdk-tools.targets'
$asmInfo = Join-Path $src 'Properties\AssemblyInfo.cs'
$asmInfoText = $null
if ($Version) {
    $Version = ([version]$Version).ToString()   # 2026.12.01.5 -> 2026.12.1.5
    if (-not $ProductVersion) { $ProductVersion = $Version }
    $asmInfoText = [IO.File]::ReadAllText($asmInfo)
    $stamped = $asmInfoText -replace 'AssemblyFileVersion\("[^"]*"\)', "AssemblyFileVersion(`"$Version`")" `
                            -replace 'AssemblyInformationalVersion\("[^"]*"\)', "AssemblyInformationalVersion(`"$ProductVersion`")"
    [IO.File]::WriteAllText($asmInfo, $stamped, (New-Object Text.UTF8Encoding $true))
    Write-Host "Version $Version ($ProductVersion)"
}
try {
    & $msbuild (Join-Path $src 'VAGSuite.csproj') /nologo /v:m /p:Configuration=Release "/p:ReferencePath=$refs" "/p:CustomAfterMicrosoftCommonTargets=$skip"
    $buildExit = $LASTEXITCODE
}
finally {
    if ($null -ne $asmInfoText) { [IO.File]::WriteAllText($asmInfo, $asmInfoText, (New-Object Text.UTF8Encoding $true)) }
}
if ($buildExit -ne 0) { exit $buildExit }

$kwDir = Join-Path $src 'kw1281'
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
