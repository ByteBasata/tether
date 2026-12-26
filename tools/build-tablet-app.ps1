<#
.SYNOPSIS
    Builds the Tether companion for the tablet.

.DESCRIPTION
    The app is a few Java files and one manifest. The build is short:

      1. aapt2 links the manifest into an apk;
      2. javac compiles the classes against the android.jar of the platform
         and against the ZXing reader the camera code uses;
      3. d8 turns the classes and that reader into classes.dex;
      4. the dex goes into the apk;
      5. zipalign and apksigner finish it.

    The toolchain (a jdk and the android build tools) is not part of the
    repository. The script looks for it in the folder of the environment
    variable TETHER_ANDROID_TOOLCHAIN, then in the folder the tools script
    prepared, and it says where it looked when it finds nothing.

.PARAMETER Toolchain
    The folder that holds the jdk and the sdk.

.PARAMETER Output
    The folder the apk is written to.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build-tablet-app.ps1
#>
[CmdletBinding()]
param(
    [string] $Toolchain = $env:TETHER_ANDROID_TOOLCHAIN,
    [string] $Output = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\Tether.Tablet"

if (-not $Toolchain) {
    $localToolchain = Join-Path $root "tools\toolchain"
    if (Test-Path (Join-Path $localToolchain "sdk\platforms\android-29\android.jar")) {
        $Toolchain = $localToolchain
    } else {
        $Toolchain = Join-Path $env:TEMP "opencode\androidtoolchain"
    }
}

$jdk = Join-Path $Toolchain "jdk"
$sdk = Join-Path $Toolchain "sdk"
$buildTools = Join-Path $sdk "build-tools\34.0.0"
$platform = Join-Path $sdk "platforms\android-29"
$androidJar = Join-Path $platform "android.jar"
$zxingJar = Join-Path $root "tools\tablet-libs\zxing-core-3.5.3.jar"
$zxingSha256 = "8d8064c1636fdaef7189dd9055c7d59950a8940a12f2293956446ec3c109fd82"

foreach ($needed in @(
    (Join-Path $jdk "bin\javac.exe"),
    (Join-Path $jdk "bin\keytool.exe"),
    (Join-Path $buildTools "aapt2.exe"),
    (Join-Path $buildTools "d8.bat"),
    (Join-Path $buildTools "zipalign.exe"),
    (Join-Path $buildTools "apksigner.bat"),
    $androidJar,
    $zxingJar)) {
    if (-not (Test-Path $needed)) {
        throw "The build is not complete: $needed is missing. Put the jdk and the sdk in $Toolchain (or set TETHER_ANDROID_TOOLCHAIN), and keep the ZXing reader in tools\tablet-libs."
    }
}

if ((Get-FileHash -Algorithm SHA256 -Path $zxingJar).Hash.ToLowerInvariant() -ne $zxingSha256) {
    throw "ZXing reader checksum mismatch: $zxingJar"
}

if (-not $Output) {
    $Output = Join-Path $root "artifacts"
}
New-Item -ItemType Directory -Force -Path $Output | Out-Null

$work = Join-Path $env:TEMP ("tether-tablet-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $work | Out-Null
try {
    $env:JAVA_HOME = $jdk
    $env:PATH = (Join-Path $jdk "bin") + ";" + $env:PATH

    Write-Host "1/6 compiling the resources"
    $res = Join-Path $project "res"
    $baseZip = Join-Path $work "base-res.zip"
    $otherZip = Join-Path $work "other-res.zip"
    if (Test-Path $res) {
        # The base texts come first, the translations on top of them: that is
        # the order the linker expects.
        $base = @(Get-ChildItem (Join-Path $res "values") -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
        $other = @(Get-ChildItem $res -Recurse -File | Where-Object { $_.FullName -notlike "*\res\values\*" } | ForEach-Object { $_.FullName })

        if ($base.Count -gt 0) {
            & (Join-Path $buildTools "aapt2.exe") compile $base -o $baseZip
            if ($LASTEXITCODE -ne 0) { throw "aapt2 compile failed" }
        }

        if ($other.Count -gt 0) {
            & (Join-Path $buildTools "aapt2.exe") compile $other -o $otherZip
            if ($LASTEXITCODE -ne 0) { throw "aapt2 compile failed" }
        }
    }

    Write-Host "2/6 linking the manifest and the resources"
    $baseApk = Join-Path $work "base.apk"
    $generated = Join-Path $work "generated"
    New-Item -ItemType Directory -Force -Path $generated | Out-Null
    $arguments = @(
        "--manifest", (Join-Path $project "AndroidManifest.xml"),
        "-I", $androidJar,
        "--min-sdk-version", "21",
        "--target-sdk-version", "29",
        "--no-version-vectors",
        "--java", $generated,
        "-o", $baseApk)
    if (Test-Path $baseZip) { $arguments += @("-R", $baseZip) }
    if (Test-Path $otherZip) { $arguments += @("-R", $otherZip, "--auto-add-overlay") }
    & (Join-Path $buildTools "aapt2.exe") link $arguments
    if ($LASTEXITCODE -ne 0) { throw "aapt2 link failed" }

    Write-Host "3/6 compiling the classes"
    $classes = Join-Path $work "classes"
    New-Item -ItemType Directory -Force -Path $classes | Out-Null
    $sources = @(Get-ChildItem (Join-Path $project "java") -Recurse -Filter *.java | ForEach-Object { $_.FullName })
    $sources += @(Get-ChildItem $generated -Recurse -Filter *.java | ForEach-Object { $_.FullName })
    # The old Camera API is deprecated and javac writes a note about it; the
    # note is not a failure, so it is shown only when the build really stops.
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $javacOutput = & (Join-Path $jdk "bin\javac.exe") -nowarn -Xlint:-options `
        -encoding UTF-8 `
        -source 8 -target 8 `
        -bootclasspath $androidJar `
        -classpath "$androidJar;$zxingJar" `
        -d $classes $sources 2>&1
    $javacCode = $LASTEXITCODE
    $ErrorActionPreference = $previousErrorAction
    if ($javacCode -ne 0) {
        $javacOutput | ForEach-Object { Write-Host $_ }
        throw "javac failed"
    }

    Write-Host "4/6 turning the classes into dex"
    $dex = Join-Path $work "dex"
    New-Item -ItemType Directory -Force -Path $dex | Out-Null
    $classesJar = Join-Path $work "classes.jar"
    & (Join-Path $jdk "bin\jar.exe") cf $classesJar -C $classes .
    if ($LASTEXITCODE -ne 0) { throw "jar failed" }
    & (Join-Path $buildTools "d8.bat") --lib $androidJar --min-api 21 --output $dex $classesJar $zxingJar
    if ($LASTEXITCODE -ne 0) { throw "d8 failed" }

    Write-Host "5/6 putting the dex into the apk"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::Open($baseApk, "Update")
    try {
        $entry = $zip.CreateEntry("classes.dex", [System.IO.Compression.CompressionLevel]::Optimal)
        $stream = $entry.Open()
        try {
            $bytes = [System.IO.File]::ReadAllBytes((Join-Path $dex "classes.dex"))
            $stream.Write($bytes, 0, $bytes.Length)
        }
        finally { $stream.Dispose() }
    }
    finally { $zip.Dispose() }

    Write-Host "6/6 aligning and signing"
    $aligned = Join-Path $work "aligned.apk"
    & (Join-Path $buildTools "zipalign.exe") -f 4 $baseApk $aligned
    if ($LASTEXITCODE -ne 0) { throw "zipalign failed" }

    $keystore = $env:TETHER_APK_KEYSTORE
    $storePass = $env:TETHER_APK_STORE_PASS
    $keyAlias = $env:TETHER_APK_KEY_ALIAS
    $keyPass = $env:TETHER_APK_KEY_PASS
    $usingReleaseKey = $false
    if ($keystore -or $storePass -or $keyAlias -or $keyPass) {
        if (-not ($keystore -and $storePass -and $keyAlias -and $keyPass)) {
            throw "Set all of TETHER_APK_KEYSTORE, TETHER_APK_STORE_PASS, TETHER_APK_KEY_ALIAS and TETHER_APK_KEY_PASS, or none of them."
        }
        if (-not (Test-Path $keystore)) { throw "APK signing keystore not found: $keystore" }
        $usingReleaseKey = $true
    } else {
        $keystore = Join-Path $project "signing\tether-local.keystore"
        $storePass = "tether-local"
        $keyAlias = "tether"
        $keyPass = "tether-local"
        if (-not (Test-Path $keystore)) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $keystore) | Out-Null
            & (Join-Path $jdk "bin\keytool.exe") -genkeypair `
                -keystore $keystore `
                -storetype PKCS12 `
                -alias $keyAlias `
                -keyalg RSA -keysize 2048 -validity 10000 `
                -storepass $storePass -keypass $keyPass `
                -dname "CN=Tether, OU=Local, O=Tether, L=, S=, C=" | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "keytool failed" }
            Write-Host "   a local development signing key was created in $keystore"
        }
    }

    $apk = Join-Path $Output "tether-tablet.apk"
    & (Join-Path $buildTools "apksigner.bat") sign `
        --ks $keystore `
        --ks-key-alias $keyAlias `
        --ks-pass "pass:$storePass" `
        --key-pass "pass:$keyPass" `
        --out $apk $aligned
    if ($LASTEXITCODE -ne 0) { throw "apksigner failed" }
    & (Join-Path $buildTools "apksigner.bat") verify --verbose --print-certs $apk
    if ($LASTEXITCODE -ne 0) { throw "apksigner verify failed" }
    if ($usingReleaseKey) {
        Write-Host "   signed with the release key from TETHER_APK_KEYSTORE"
    } else {
        Write-Host "   signed with the local development key"
    }

    $size = [math]::Round((Get-Item $apk).Length / 1KB, 1)
    Write-Host "the app is ready: $apk ($size KB)"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}


