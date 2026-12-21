# Writes the update manifest for a release from the installers build-installer.ps1 made:
# build\Paperboy-<version>-<arch>-setup.exe → build\paperboy-update.json (version, download URLs, SHA-256s).
# Put the installers and paperboy-update.json in public/paperboy/downloads/ on www.tecnicl.com, where the app looks.
#
#   pwsh scripts/make-update-manifest.ps1 -Notes "What changed"
#   pwsh scripts/make-update-manifest.ps1 -BaseUrl https://example.com/paperboy   # installers hosted elsewhere
param(
    [string]$Notes = '',
    # Where the installers will be downloadable from.
    [string]$BaseUrl = 'https://www.tecnicl.com/paperboy/downloads',
    [string]$BuildDir = (Join-Path $PSScriptRoot '..\build'),
    [string]$Out
)
$ErrorActionPreference = 'Stop'

$root = Join-Path $PSScriptRoot '..'
$version = ([xml](Get-Content (Join-Path $root 'Paperboy.csproj'))).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if (-not $Out) { $Out = Join-Path $BuildDir 'paperboy-update.json' }

$installers = [ordered]@{}
foreach ($file in Get-ChildItem $BuildDir -Filter "Paperboy-$version-*-setup.exe") {
    if ($file.Name -notmatch "^Paperboy-$([regex]::Escape($version))-(arm64|x64|x86)-setup\.exe$") { continue }
    $installers[$Matches[1]] = [ordered]@{
        url    = "$($BaseUrl.TrimEnd('/'))/$($file.Name)"
        sha256 = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}
if ($installers.Count -eq 0) { throw "No Paperboy-$version-<arch>-setup.exe in $BuildDir. Run build-installer.ps1 first." }

$manifest = [ordered]@{
    version    = $version
    notes      = $Notes
    url        = 'https://www.tecnicl.com/paperboy/'
    installers = $installers
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content $Out -Encoding utf8NoBOM
"Wrote $Out ($($installers.Keys -join ', '))"
