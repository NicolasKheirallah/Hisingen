[CmdletBinding()]
param(
    [string] $Base64EnvironmentVariable = 'WINDOWS_CODE_SIGNING_PFX_BASE64',
    [string] $PasswordEnvironmentVariable = 'WINDOWS_CODE_SIGNING_PASSWORD'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$base64 = [Environment]::GetEnvironmentVariable($Base64EnvironmentVariable)
$password = [Environment]::GetEnvironmentVariable($PasswordEnvironmentVariable)
if ([string]::IsNullOrWhiteSpace($base64) -or [string]::IsNullOrWhiteSpace($password)) {
    throw 'Signing certificate import requires both configured environment values.'
}

$certificate = $null
$store = [System.Security.Cryptography.X509Certificates.X509Store]::new(
    [System.Security.Cryptography.X509Certificates.StoreName]::My,
    [System.Security.Cryptography.X509Certificates.StoreLocation]::CurrentUser)
try {
    $bytes = [Convert]::FromBase64String($base64)
    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::UserKeySet -bor
        [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::PersistKeySet
    $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
        $bytes, $password, $flags)
    if (-not $certificate.HasPrivateKey) {
        throw 'The configured signing material has no private key.'
    }
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    $existing = @($store.Certificates.Find(
        [System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint,
        $certificate.Thumbprint, $false))
    if ($existing.Count -eq 0) {
        $store.Add($certificate)
    }
    Write-Output $certificate.Thumbprint
}
finally {
    $store.Close()
    if ($null -ne $certificate) { $certificate.Dispose() }
}
