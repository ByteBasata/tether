# Rebuilds Tether with the running copy stopped first.
#
# A running Tether locks Tether.Core.dll in the output folder, so a plain
# `dotnet build` fails with MSB3027. This script stops the app, builds, and
# starts it again when it was running before.

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'src\Tether.App\bin\Release\net10.0-windows10.0.19041.0\Tether.exe'

$running = @(Get-Process Tether -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Write-Host 'Stopping Tether so the build can replace its files...'
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 700
}

dotnet build (Join-Path $root 'Tether.slnx') -c Release
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

if ($running.Count -gt 0 -and (Test-Path $exe)) {
    Write-Host 'Starting Tether again...'
    Start-Process $exe
}
