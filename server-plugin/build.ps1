# Builds a Flimmer server plugin and prepares the Jellyfin plugin repository files.
#
#   powershell -ExecutionPolicy Bypass -File build.ps1                       # Flimmer Companion, version + changelog from meta.json
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Plugin werkzeuge     # Flimmer Werkzeuge (werkzeuge\meta.json)
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Version 1.0.1.0 -Changelog "..."
#
# Result:
#   dist\flimmer-companion_<version>.zip   (release tag "plugin-v<version>")
#   dist\flimmer-werkzeuge_<version>.zip   (release tag "werkzeuge-v<version>")
#   manifest.json                          (one repository manifest for all Flimmer plugins; the other plugins' entries stay as they are)
param(
    [ValidateSet('companion', 'werkzeuge')]
    [string]$Plugin = 'companion',
    [string]$Version,
    [string]$Changelog,
    [string]$JellyfinDir = 'C:\Program Files\Jellyfin\Server',
    [string]$GitHubRepo = 'ErikEdits/Flimmer'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding $false

if ($Plugin -eq 'werkzeuge') {
    $pluginRoot = Join-Path $root 'werkzeuge'
    $projName = 'Jellyfin.Plugin.FlimmerTools'
    $zipPrefix = 'flimmer-werkzeuge'
    $tagPrefix = 'werkzeuge-v'
    $imageUrl = "https://raw.githubusercontent.com/$GitHubRepo/main/server-plugin/werkzeuge/thumb.png"
} else {
    $pluginRoot = $root
    $projName = 'Jellyfin.Plugin.Flimmer'
    $zipPrefix = 'flimmer-companion'
    $tagPrefix = 'plugin-v'
    $imageUrl = "https://raw.githubusercontent.com/$GitHubRepo/main/server-plugin/thumb.png"
}

# meta.json is read/written through .NET (UTF-8) because Windows PowerShell 5.1 mangles UTF-8 otherwise.
$metaPath = Join-Path $pluginRoot 'meta.json'
$meta = [System.IO.File]::ReadAllText($metaPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
if (-not $Version) { $Version = $meta.version }
if (-not $Changelog) { $Changelog = $meta.changelog }
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "Version must look like 1.0.0.0 (got '$Version')" }
$timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$assemblyVersion = $Version

# 1) Build
$dotnet = 'dotnet'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { $dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
$proj = Join-Path $root "$projName\$projName.csproj"
$v3 = ($Version.Split('.')[0..2]) -join '.'
& $dotnet build $proj -c Release "-p:JellyfinDir=$JellyfinDir" "-p:Version=$v3" "-p:AssemblyVersion=$assemblyVersion" "-p:FileVersion=$assemblyVersion" -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }
$dll = Join-Path $root "$projName\bin\Release\net10.0\$projName.dll"

# 2) Stage folder + zip
$dist = Join-Path $root 'dist'
$name = "$($zipPrefix)_$Version"
$stage = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item $dll $stage
Copy-Item (Join-Path $pluginRoot 'thumb.png') $stage

$meta.version = $Version
$meta.changelog = $Changelog
$meta.timestamp = $timestamp
$metaJson = $meta | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText($metaPath, $metaJson, $utf8)
[System.IO.File]::WriteAllText((Join-Path $stage 'meta.json'), $metaJson, $utf8)

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
$md5 = (Get-FileHash $zip -Algorithm MD5).Hash.ToLowerInvariant()

# 3) Repository manifest (format of MediaBrowser.Model.Updates.PackageInfo / VersionInfo)
$manifestPath = Join-Path $root 'manifest.json'
$sourceUrl = "https://github.com/$GitHubRepo/releases/download/$tagPrefix$Version/$name.zip"
$newVersion = [ordered]@{
    version   = $Version
    changelog = $Changelog
    targetAbi = $meta.targetAbi
    sourceUrl = $sourceUrl
    checksum  = $md5
    timestamp = $timestamp
}
$versions = @($newVersion)
$packages = @()
$placed = $false
if (Test-Path $manifestPath) {
    $old = [System.IO.File]::ReadAllText($manifestPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    foreach ($pkg in @($old)) {
        if ($pkg.guid -ne $meta.guid) { $packages += $pkg; continue }
        $packages += 'THIS'
        $placed = $true
        if ($pkg.guid -eq $meta.guid) {
            foreach ($ver in @($pkg.versions)) {
                if ($ver.version -ne $Version) {
                    $versions += [ordered]@{
                        version = $ver.version; changelog = $ver.changelog; targetAbi = $ver.targetAbi
                        sourceUrl = $ver.sourceUrl; checksum = $ver.checksum; timestamp = $ver.timestamp
                    }
                }
            }
        }
    }
}
# newest first
$versions = @($versions | Sort-Object -Descending -Property { [version]$_.version })
$package = [ordered]@{
    guid        = $meta.guid
    name        = $meta.name
    description = $meta.description
    overview    = $meta.overview
    owner       = $meta.owner
    category    = $meta.category
    imageUrl    = $imageUrl
    versions    = $versions
}
if (-not $placed) { $packages += 'THIS' }
$packages = @($packages | ForEach-Object { if ($_ -is [string] -and $_ -eq 'THIS') { $package } else { $_ } })
$manifestJson = ConvertTo-Json -InputObject $packages -Depth 6
[System.IO.File]::WriteAllText($manifestPath, $manifestJson, $utf8)

"Built   : $dll"
"Package : $zip"
"MD5     : $md5"
"Manifest: $manifestPath"
"Release : tag $tagPrefix$Version, asset $name.zip"
"Repo URL: https://raw.githubusercontent.com/$GitHubRepo/main/server-plugin/manifest.json"
