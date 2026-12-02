[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')]
    [string] $Platform = 'x64',
    [string] $Version = '',
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $SigningCertificateThumbprint,
    [string] $Publisher = 'CN=Hisingen Development',
    [uri] $AppInstallerUri,
    [switch] $Unsigned,
    [switch] $NoLaunchSmokeTest,
    [uri] $TimestampUri,
    [switch] $Release
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'publish-validation.ps1')

$releaseVersion = Resolve-HisingenReleaseVersion -WindowsPackageVersion $Version
$Version = $releaseVersion.PackageVersion
if ($Unsigned -eq [bool]$SigningCertificateThumbprint) {
    throw 'Specify a trusted signing certificate thumbprint or explicitly select -Unsigned for development.'
}
if (-not $Unsigned -and $null -eq $TimestampUri) {
    throw 'Signed distribution requires an HTTPS timestamp URL.'
}
if ($Release -and ($Unsigned -or $null -eq $AppInstallerUri -or
        $Publisher -ceq 'CN=Hisingen Development')) {
    throw 'Release distribution requires signing, a production publisher and a stable App Installer URL.'
}

$dotnet = (Get-Command dotnet.exe -CommandType Application).Source
$packageArgs = @{
    Platform = $Platform
    Version = $Version
    Dotnet = $dotnet
    Publisher = $Publisher
}
if ($SigningCertificateThumbprint) {
    $packageArgs.SigningCertificateThumbprint = $SigningCertificateThumbprint
    $packageArgs.TimestampUri = $TimestampUri
} else {
    $packageArgs.Unsigned = $true
}
if ($null -ne $AppInstallerUri) {
    $packageArgs.AppInstallerUri = $AppInstallerUri
}
if ($Release) { $packageArgs.Release = $true }

& (Join-Path $PSScriptRoot 'package-msix.ps1') @packageArgs
if ($LASTEXITCODE -ne 0) { throw "Installer generation failed with exit code $LASTEXITCODE." }

$skipLaunchSmokeTest = $NoLaunchSmokeTest -or -not (Test-HisingenCanLaunchPlatform $Platform)
if (-not $NoLaunchSmokeTest -and $skipLaunchSmokeTest) {
    Write-Warning "$Platform cannot be launched on $(Get-HisingenHostArchitecture); standalone launch smoke test skipped."
}
$releaseArgs = @{
    Platform = $Platform
    Dotnet = $dotnet
    NoCheckpoint = $true
    NoLaunchSmokeTest = $skipLaunchSmokeTest
}
if ($SigningCertificateThumbprint) {
    $releaseArgs.SigningCertificateThumbprint = $SigningCertificateThumbprint
    $releaseArgs.SigningPublisher = $Publisher
    $releaseArgs.TimestampUri = $TimestampUri
} else {
    $releaseArgs.Unsigned = $true
}
if ($Release) { $releaseArgs.Release = $true }
& (Join-Path $PSScriptRoot 'publish-release.ps1') @releaseArgs
if ($LASTEXITCODE -ne 0) { throw "Standalone executable generation failed with exit code $LASTEXITCODE." }
