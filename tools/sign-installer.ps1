param(
    [Parameter(Mandatory)][string]$ExePath,
    [Parameter(Mandatory)][string]$CertificateThumbprint,
    [string]$TimestampServer = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $ExePath)) { throw "Installer not found: $ExePath" }

$cert = Get-Item "Cert:\CurrentUser\My\$CertificateThumbprint" -ErrorAction SilentlyContinue
if (-not $cert) { throw "Code-signing certificate $CertificateThumbprint is not in Cert:\CurrentUser\My" }
if (-not $cert.HasPrivateKey) { throw "Code-signing certificate $CertificateThumbprint has no private key" }

$sig = Set-AuthenticodeSignature -FilePath $ExePath -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampServer
if ($sig.Status -ne 'Valid') {
    $untrustedRoot = ($sig.Status -eq 'UnknownError' -and $sig.SignerCertificate -and
        $sig.SignerCertificate.Thumbprint -eq $cert.Thumbprint -and
        $sig.StatusMessage -match 'trust|root|chain')
    if (-not $untrustedRoot) {
        throw "Authenticode signing failed: $($sig.Status) - $($sig.StatusMessage)"
    }
    Write-Host "Signed with self-signed certificate (untrusted root on this machine): $($sig.StatusMessage)"
}

if (-not $sig.SignerCertificate -or $sig.SignerCertificate.Thumbprint -ne $cert.Thumbprint) {
    throw "Signature certificate mismatch after signing."
}

Write-Host ("Signed {0} with {1} ({2})" -f (Split-Path -Leaf $ExePath), $sig.SignerCertificate.Subject, $sig.SignerCertificate.Thumbprint)
