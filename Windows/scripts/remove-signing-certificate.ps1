[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $Thumbprint
)

$ErrorActionPreference = 'Stop'
$store = [System.Security.Cryptography.X509Certificates.X509Store]::new(
    [System.Security.Cryptography.X509Certificates.StoreName]::My,
    [System.Security.Cryptography.X509Certificates.StoreLocation]::CurrentUser)
try {
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    $matches = @($store.Certificates.Find(
        [System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint,
        $Thumbprint, $false))
    if ($matches.Count -eq 0) {
        return
    }
    foreach ($certificate in $matches) {
        $privateKey = $null
        $keyHandle = $null
        try {
            $rsa = $certificate.GetRSAPrivateKey()
            if ($rsa -is [System.Security.Cryptography.RSACng]) {
                $privateKey = $rsa
                $keyHandle = $rsa.Key
            }
            elseif ($null -eq $rsa) {
                $ecdsa = $certificate.GetECDsaPrivateKey()
                if ($ecdsa -is [System.Security.Cryptography.ECDsaCng]) {
                    $privateKey = $ecdsa
                    $keyHandle = $ecdsa.Key
                }
                elseif ($certificate.HasPrivateKey) {
                    throw 'The imported signing key uses an unsupported private-key provider and cannot be cleared.'
                }
            }
            elseif ($certificate.HasPrivateKey) {
                throw 'The imported signing key uses an unsupported private-key provider and cannot be cleared.'
            }
            $store.Remove($certificate)
            if ($null -ne $keyHandle) {
                $keyHandle.Delete()
            }
        }
        finally {
            if ($null -ne $privateKey) { $privateKey.Dispose() }
            if ($null -ne $keyHandle) { $keyHandle.Dispose() }
            $certificate.Dispose()
        }
    }
}
finally {
    $store.Close()
}
