# Builds the Windows installers: build\Paperboy-<version>-<arch>-setup.exe for ARM64 and x64.
# Pass -Arch arm64 or -Arch x64 to build just one.
# Bundles the .NET runtime (self-contained), so target PCs don't need .NET installed.
# Requires the .NET SDK and Inno Setup 6.3+ (scoop install extras/inno-setup).
param([ValidateSet('arm64', 'x64')][string[]]$Arch = @('arm64', 'x64'))
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content Paperboy.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

$iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source
if (-not $iscc) {
    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
              "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup (ISCC.exe) not found. Install it with: scoop install extras/inno-setup' }

foreach ($a in $Arch) {
    $payload = "build\installer-payload-$a"
    Remove-Item $payload -Recurse -Force -ErrorAction SilentlyContinue

    dotnet publish Paperboy.csproj -c Release -r "win-$a" --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $payload
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $iscc /Q "/DAppVersion=$version" "/DArch=$a" "/DPayloadDir=$PSScriptRoot\$payload" installer\Paperboy.iss
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    "Built build\Paperboy-$version-$a-setup.exe"
}
