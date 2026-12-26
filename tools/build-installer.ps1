# Builds the custom design-system Windows installer (TetherSetup-<version>.exe)
# onto the Desktop.
#
# Architecture:
#  1. Publishes Tether.App (Release, win-x64, self-contained, ReadyToRun) with
#     the signed tether-tablet.apk and VB-Cable driver archive.
#  2. Publishes Tether.Setup (TetherSetupUI.exe, framework-dependent) directly
#     into the same folder so it shares the exact .NET 10 runtime (~350 KB overhead).
#  3. Wraps the folder in a silent LZMA NSIS self-extractor (tools/tether-sfx.nsi)
#     that unpacks cleanly and opens Tether's own WPF glass Setup window.

param(
    [string]$Version = '',
    [string]$OutDir = [Environment]::GetFolderPath('Desktop'),
    [switch]$RebuildApk
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
if (-not $Version) {
    $propsPath = Join-Path $root 'Directory.Build.props'
    if (Test-Path $propsPath) {
        $match = [regex]::Match((Get-Content -Raw $propsPath), '<Version>([^<]+)</Version>')
        if ($match.Success) { $Version = $match.Groups[1].Value.Trim() }
    }
    if (-not $Version) { $Version = '1.0.1' }
}
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Force -Path $OutDir | Out-Null }
$OutDir = (Resolve-Path $OutDir).Path
$appProject = Join-Path $root 'src\Tether.App\Tether.App.csproj'
$setupProject = Join-Path $root 'src\Tether.Setup\Tether.Setup.csproj'
$icon = Join-Path $root 'src\Tether.App\AppIcon.ico'
$nsi = Join-Path $PSScriptRoot 'tether-sfx.nsi'
$stage = Join-Path $root 'publish\installer-stage'

function Find-MakeNsis {
    $cmd = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        'C:\Program Files (x86)\NSIS\makensis.exe',
        'C:\Program Files\NSIS\makensis.exe'
    )
    foreach ($c in $candidates) {
        if (Test-Path $c) { return $c }
    }

    $cache = Join-Path $env:LOCALAPPDATA 'electron-builder\Cache\nsis'
    if (Test-Path $cache) {
        $found = Get-ChildItem $cache -Recurse -Filter 'makensis.exe' -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) { return $found.FullName }
    }

    throw 'makensis.exe (NSIS) not found. Install NSIS or put makensis.exe on PATH.'
}

if ($RebuildApk -or -not (Test-Path (Join-Path $root 'artifacts\tether-tablet.apk'))) {
    Write-Host '0/4 Building signed Android companion APK...'
    & (Join-Path $PSScriptRoot 'build-tablet-app.ps1')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$makensis = Find-MakeNsis
Write-Host "1/4 Using NSIS SFX packer: $makensis"

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

Write-Host '2/4 Publishing Tether Desktop (Release, win-x64, self-contained)...'
dotnet publish $appProject `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishReadyToRun=false `
    -p:SatelliteResourceLanguages=en `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:Version=$Version `
    -o $stage
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host '3/4 Publishing custom WPF TetherSetupUI into shared self-contained runtime...'
dotnet publish $setupProject `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishReadyToRun=false `
    -p:SatelliteResourceLanguages=en `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:Version=$Version `
    -o $stage
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$outName = "TetherSetup-$Version.exe"
$outPath = Join-Path $OutDir $outName

Write-Host "4/4 Packing fast ZLIB SFX -> $outPath"
& $makensis `
    "/DAPP_VERSION=$Version" `
    "/DSTAGE_DIR=$stage" `
    "/DICON_FILE=$icon" `
    "/DOUT_FILE=$outPath" `
    $nsi
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Remove temporary staging folder so the repository stays clean.
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$publishRoot = Join-Path $root 'publish'
if ((Test-Path $publishRoot) -and -not (Get-ChildItem $publishRoot -Force)) {
    Remove-Item $publishRoot -Force
}

$info = Get-Item $outPath
Write-Host ("Custom design-system installer ready: {0} ({1:N1} MB)" -f $info.FullName, ($info.Length / 1MB))

# Emit SHA256SUMS.txt next to the installer so releases can be verified.
$hashLines = New-Object System.Collections.Generic.List[string]
$exeHash = (Get-FileHash -Algorithm SHA256 -Path $outPath).Hash.ToLowerInvariant()
$hashLines.Add("$exeHash  $outName")
$apkPath = Join-Path $root 'artifacts\tether-tablet.apk'
if (Test-Path $apkPath) {
    $apkHash = (Get-FileHash -Algorithm SHA256 -Path $apkPath).Hash.ToLowerInvariant()
    $hashLines.Add("$apkHash  tether-tablet.apk")
}
$sumsPath = Join-Path $OutDir 'SHA256SUMS.txt'
[IO.File]::WriteAllLines($sumsPath, $hashLines)
Write-Host ("SHA256SUMS ready: {0}" -f $sumsPath)
