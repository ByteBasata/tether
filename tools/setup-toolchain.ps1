$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$base = Join-Path $root "tools\toolchain"
New-Item -ItemType Directory -Force -Path $base | Out-Null

$btZip = Join-Path $base "bt.zip"
$platZip = Join-Path $base "plat.zip"

# Link or copy JDK 17
$jdkTarget = Join-Path $base "jdk"
if (-not (Test-Path (Join-Path $jdkTarget "bin\javac.exe"))) {
    $msJdk = "C:\Program Files\Microsoft\jdk-17.0.20.101-hotspot"
    if (Test-Path (Join-Path $msJdk "bin\javac.exe")) {
        Write-Host "Setting up JDK from $msJdk..."
        New-Item -ItemType SymbolicLink -Path $jdkTarget -Target $msJdk -Force -ErrorAction SilentlyContinue | Out-Null
        if (-not (Test-Path (Join-Path $jdkTarget "bin\javac.exe"))) {
            Copy-Item -Path $msJdk -Destination $jdkTarget -Recurse -Force
        }
    }
}

if (-not (Test-Path (Join-Path $base "sdk\build-tools\34.0.0\aapt2.exe"))) {
    Write-Host "Downloading build-tools 34 via curl..."
    & curl.exe -L --fail "https://dl.google.com/android/repository/build-tools_r34-windows.zip" -o $btZip
    Write-Host "Extracting build-tools 34..."
    $tempBt = Join-Path $base "bt_temp"
    Expand-Archive -Path $btZip -DestinationPath $tempBt -Force
    $inner = Get-ChildItem $tempBt -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Force -Path (Join-Path $base "sdk\build-tools") | Out-Null
    Move-Item -Path $inner.FullName -Destination (Join-Path $base "sdk\build-tools\34.0.0") -Force
    Remove-Item $btZip -Force -ErrorAction SilentlyContinue
    Remove-Item $tempBt -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not (Test-Path (Join-Path $base "sdk\platforms\android-29\android.jar"))) {
    Write-Host "Downloading platform-29 via curl..."
    & curl.exe -L -C - --retry 5 --retry-delay 2 "https://dl.google.com/android/repository/platform-29_r05.zip" -o $platZip
    Write-Host "Extracting platform-29..."
    $tempPlat = Join-Path $base "plat_temp"
    Expand-Archive -Path $platZip -DestinationPath $tempPlat -Force
    $inner = Get-ChildItem $tempPlat -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Force -Path (Join-Path $base "sdk\platforms") | Out-Null
    Move-Item -Path $inner.FullName -Destination (Join-Path $base "sdk\platforms\android-29") -Force
    Remove-Item $platZip -Force -ErrorAction SilentlyContinue
    Remove-Item $tempPlat -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Android Toolchain is ready at $base"
