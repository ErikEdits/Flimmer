# Builds dist\Flimmer-Setup-<version>.exe: self-contained publish + Inno Setup.
# Usage: powershell -ExecutionPolicy Bypass -File installer\build.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'client\Flimmer\Flimmer.csproj'
[xml]$xml = Get-Content $proj
$version = ($xml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not (Test-Path (Join-Path $root 'client\third_party\mpv\libmpv-2.dll'))) { throw 'client\third_party\mpv\libmpv-2.dll fehlt (siehe README).' }
$pub = Join-Path $root 'dist\publish'
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
dotnet publish $proj -c Release -r win-x64 --self-contained true -o $pub
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) nicht gefunden.' }
& $iscc "/DAppVersion=$version" (Join-Path $PSScriptRoot 'Flimmer.iss')
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }
Get-Item (Join-Path $root "dist\Flimmer-Setup-$version.exe") | Select-Object Name, Length
