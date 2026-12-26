$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$base = Join-Path $root "tools\toolchain"
New-Item -ItemType Directory -Force -Path $base | Out-Null

function Get-CheckedDownload {
    param(
        [Parameter(Mandatory)][string]$Url,
        [Parameter(Mandatory)][string]$Destination,
        [Parameter(Mandatory)][string]$Sha1
    )

    $expected = $Sha1.ToLowerInvariant()
    $needsDownload = $true
    if (Test-Path $Destination) {
        $existing = (Get-FileHash -Algorithm SHA1 -Path $Destination).Hash.ToLowerInvariant()
        if ($existing -eq $expected) {
            $needsDownload = $false
        } else {
            Remove-Item -Force $Destination
        }
    }

    if ($needsDownload) {
        Write-Host "Downloading $Url ..."
        & curl.exe -L --fail --retry 5 --retry-delay 2 $Url -o $Destination
        if ($LASTEXITCODE -ne 0) { throw "Download failed: $Url" }
    }

    $actual = (Get-FileHash -Algorithm SHA1 -Path $Destination).Hash.ToLowerInvariant()
    if ($actual -ne $expected) {
        Remove-Item -Force $Destination -ErrorAction SilentlyContinue
        throw "Checksum mismatch for $Url (expected $expected, got $actual)"
    }
}

$btZip = Join-Path $base "bt.zip"
$platZip = Join-Path $base "plat.zip"

# Link or copy a JDK 17+. JAVA_HOME (set by CI setup-java or the developer) wins,
# then a local machine-wide Microsoft JDK install.
$jdkTarget = Join-Path $base "jdk"
if (-not (Test-Path (Join-Path $jdkTarget "bin\javac.exe"))) {
    $candidates = @()
    if ($env:TETHER_ANDROID_JDK) { $candidates += $env:TETHER_ANDROID_JDK }
    if ($env:JAVA_HOME) { $candidates += $env:JAVA_HOME }
    $candidates += "C:\Program Files\Microsoft\jdk-17.0.20.101-hotspot"

    $jdkSource = $null
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path (Join-Path $candidate "bin\javac.exe"))) {
            $jdkSource = $candidate
            break
        }
    }
    if (-not $jdkSource) {
        throw "JDK 17 not found. Install JDK 17 or set JAVA_HOME (or TETHER_ANDROID_JDK)."
    }

    Write-Host "Using JDK from $jdkSource"
    if (Test-Path $jdkTarget) { Remove-Item -Recurse -Force $jdkTarget -ErrorAction SilentlyContinue }
    New-Item -ItemType Junction -Path $jdkTarget -Target $jdkSource -ErrorAction SilentlyContinue | Out-Null
    if (-not (Test-Path (Join-Path $jdkTarget "bin\javac.exe"))) {
        Copy-Item -Path $jdkSource -Destination $jdkTarget -Recurse -Force
    }
}

if (-not (Test-Path (Join-Path $base "sdk\build-tools\34.0.0\aapt2.exe"))) {
    Get-CheckedDownload -Url "https://dl.google.com/android/repository/build-tools_r34-windows.zip" -Destination $btZip -Sha1 "62cfde1b6fcc3ad12a4d2ba1b537e752768bfd47"
    Write-Host "Extracting build-tools 34..."
    $tempBt = Join-Path $base "bt_temp"
    if (Test-Path $tempBt) { Remove-Item -Recurse -Force $tempBt }
    Expand-Archive -Path $btZip -DestinationPath $tempBt -Force
    $inner = Get-ChildItem $tempBt -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Force -Path (Join-Path $base "sdk\build-tools") | Out-Null
    $buildToolsTarget = Join-Path $base "sdk\build-tools\34.0.0"
    if (Test-Path $buildToolsTarget) { Remove-Item -Recurse -Force $buildToolsTarget }
    Move-Item -Path $inner.FullName -Destination $buildToolsTarget -Force
    Remove-Item $btZip -Force -ErrorAction SilentlyContinue
    Remove-Item $tempBt -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not (Test-Path (Join-Path $base "sdk\platforms\android-29\android.jar"))) {
    Get-CheckedDownload -Url "https://dl.google.com/android/repository/platform-29_r05.zip" -Destination $platZip -Sha1 "9d8a7e0ffa5168dbca6c60355b9129c6c7572aff"
    Write-Host "Extracting platform-29..."
    $tempPlat = Join-Path $base "plat_temp"
    if (Test-Path $tempPlat) { Remove-Item -Recurse -Force $tempPlat }
    Expand-Archive -Path $platZip -DestinationPath $tempPlat -Force
    $inner = Get-ChildItem $tempPlat -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Force -Path (Join-Path $base "sdk\platforms") | Out-Null
    $platformTarget = Join-Path $base "sdk\platforms\android-29"
    if (Test-Path $platformTarget) { Remove-Item -Recurse -Force $platformTarget }
    Move-Item -Path $inner.FullName -Destination $platformTarget -Force
    Remove-Item $platZip -Force -ErrorAction SilentlyContinue
    Remove-Item $tempPlat -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Android Toolchain is ready at $base"
