# Builds KLineTest.exe (console, .NET 3.5) from KLine.cs + KLineTest.cs, no MSBuild needed.
$csc = "$env:WINDIR\Microsoft.NET\Framework\v3.5\csc.exe"
$out = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
& $csc /nologo /target:exe /platform:x86 /optimize+ "/out:$out\KLineTest.exe" `
    (Join-Path $PSScriptRoot 'KLine.cs') (Join-Path $PSScriptRoot 'KLineTest.cs')
if ($LASTEXITCODE -eq 0) { Write-Host "OK: $out\KLineTest.exe" }
