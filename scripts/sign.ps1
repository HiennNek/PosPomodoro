# Signs the published Posture Pomodoro binaries after scripts\publish.ps1.
# By default it creates/reuses a local self-signed code-signing certificate and
# trusts it for the current user. That makes signatures valid on this PC, but
# Smart App Control requires a publisher with an established reputation, so it
# will still block the binaries. Use -CertificateThumbprint with an EV/OV
# Authenticode certificate from a public CA for machines with SAC enabled.
[CmdletBinding()]
param(
    [string]$CertificateThumbprint,
    [string]$Source,
    [string]$Subject = 'CN=Posture Pomodoro Local Signing',
    [switch]$SkipTrustStore
)

$ErrorActionPreference = 'Stop'
if (-not $Source) {
    $Source = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\publish'
}

if ($CertificateThumbprint) {
    $certificate = Get-Item (Join-Path 'Cert:\CurrentUser\My' $CertificateThumbprint) -ErrorAction SilentlyContinue
    if (-not $certificate) {
        $certificate = Get-Item (Join-Path 'Cert:\LocalMachine\My' $CertificateThumbprint) -ErrorAction SilentlyContinue
    }

    if (-not $certificate) {
        throw "Certificate with thumbprint $CertificateThumbprint was not found in My store."
    }
}
else {
    $certificate = Get-ChildItem Cert:\CurrentUser\My |
        Where-Object { $_.Subject -eq $Subject -and $_.HasPrivateKey } |
        Sort-Object NotAfter -Descending |
        Select-Object -First 1

    if (-not $certificate) {
        Write-Host "Creating self-signed code-signing certificate '$Subject'..." -ForegroundColor Cyan
        $certificate = New-SelfSignedCertificate `
            -Type CodeSigningCert `
            -Subject $Subject `
            -KeyUsage DigitalSignature `
            -CertStoreLocation Cert:\CurrentUser\My `
            -NotAfter (Get-Date).AddYears(10)
    }

    if (-not $SkipTrustStore) {
        foreach ($storeName in @('Root', 'TrustedPublisher')) {
            $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, 'CurrentUser')
            $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
            try {
                $store.Add($certificate)
            }
            finally {
                $store.Close()
            }
        }

        Write-Warning 'The self-signed certificate was added to your user Root and TrustedPublisher stores. Remove it with scripts\remove-signing-cert.ps1 if you no longer need it.'
    }
}

$files = @(
    'Agent\PosturePomodoro.Agent.exe',
    'Agent\PosturePomodoro.Agent.dll',
    'Agent\PosturePomodoro.Core.dll',
    'Guardian\PosturePomodoro.Guardian.exe',
    'Guardian\PosturePomodoro.Guardian.dll',
    'Guardian\PosturePomodoro.Core.dll',
    'Agent\Konscious.Security.Cryptography.Argon2.dll',
    'Agent\Konscious.Security.Cryptography.Blake2.dll',
    'Guardian\Konscious.Security.Cryptography.Argon2.dll',
    'Guardian\Konscious.Security.Cryptography.Blake2.dll'
)

foreach ($relative in $files) {
    $path = Join-Path $Source $relative
    if (-not (Test-Path -LiteralPath $path)) {
        throw "File not found: $path. Run scripts\publish.ps1 first."
    }

    $result = Set-AuthenticodeSignature -FilePath $path -Certificate $certificate -HashAlgorithm SHA256
    if ($result.Status -ne 'Valid') {
        throw "Signing failed for $path : $($result.StatusMessage)"
    }

    Write-Host "Signed $relative" -ForegroundColor Green
}

Write-Host ''
$setup = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\installer\PosturePomodoro.Setup.exe'
if (Test-Path -LiteralPath $setup) {
    $result = Set-AuthenticodeSignature -FilePath $setup -Certificate $certificate -HashAlgorithm SHA256
    if ($result.Status -ne 'Valid') {
        throw "Signing failed for $setup : $($result.StatusMessage)"
    }

    Write-Host 'Signed installer\PosturePomodoro.Setup.exe' -ForegroundColor Green
}
else {
    Write-Warning 'Installer not found at artifacts\installer\PosturePomodoro.Setup.exe. Run scripts\publish.ps1 first.'
}

Write-Host ''
Write-Host "Signer: $($certificate.Subject)" -ForegroundColor Cyan
Write-Host "Thumbprint: $($certificate.Thumbprint)" -ForegroundColor Cyan
Write-Host ''
Write-Host 'Note: a local self-signed certificate will not satisfy Smart App Control. Use a real Authenticode (preferably EV) certificate with -CertificateThumbprint for those machines.'
