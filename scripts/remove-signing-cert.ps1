# Removes the local self-signing certificate from the current user's stores.
[CmdletBinding()]
param(
    [string]$Thumbprint = '2A38F0D91D8819FF291E104C774A0806833A22CE',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

if (-not $Force) {
    $answer = Read-Host "Remove certificate $Thumbprint from your user certificate stores? (y/N)"
    if ($answer -notmatch '^[yY]') {
        Write-Host 'Cancelled.'
        exit 0
    }
}

foreach ($entry in @(
    @{ Store = 'My'; Thumbprint = $Thumbprint },
    @{ Store = 'Root'; Thumbprint = $Thumbprint },
    @{ Store = 'TrustedPublisher'; Thumbprint = $Thumbprint }
)) {
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($entry.Store, 'CurrentUser')
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try {
        $found = $store.Certificates | Where-Object { $_.Thumbprint -eq $entry.Thumbprint }
        foreach ($certificate in $found) {
            $store.Remove($certificate)
            Write-Host "Removed from $($entry.Store)."
        }
    }
    finally {
        $store.Close()
    }
}

Write-Host 'Local signing certificate removed.' -ForegroundColor Green
