[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Tag,
    [Parameter(Mandatory)]
    [string] $Executable,
    [Parameter(Mandatory)]
    [string] $Package,
    [Parameter(Mandatory)]
    [string] $AppInstaller,
    [Parameter(Mandatory)]
    [string] $Sbom,
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $SigningCertificateThumbprint,
    [Parameter(Mandatory)]
    [string] $Publisher,
    [Parameter(Mandatory)]
    [uri] $TimestampUri,
    [Parameter(Mandatory)]
    [uri] $AppInstallerUri,
    [string] $Checkpoint = '',
    [string] $Python = 'python',
    [string] $WindowsSdkVersion = '10.0.26100.0'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'publish-validation.ps1')

if ($Tag -notmatch '^v\d+\.\d+\.\d+$') {
    throw 'The release tag must be a stable vMAJOR.MINOR.PATCH value.'
}
$releaseVersion = Resolve-HisingenReleaseVersion -Tag $Tag
foreach ($path in @($Executable, $Package, $AppInstaller, $Sbom)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or
        (Get-Item -LiteralPath $path).Attributes -band
            [System.IO.FileAttributes]::ReparsePoint) {
        throw "Signing input is missing or is a reparse point: $path"
    }
}
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$Package = (Resolve-Path -LiteralPath $Package).Path
$AppInstaller = (Resolve-Path -LiteralPath $AppInstaller).Path
$Sbom = (Resolve-Path -LiteralPath $Sbom).Path
if (-not (Test-HisingenPeImage -Path $Executable -TargetPlatform x64 -MinimumLength 32MB)) {
    throw 'The signing input executable is not a self-contained x64 PE image.'
}
Assert-HisingenHttpsUri $TimestampUri 'Signing timestamp URL'
Get-HisingenSigningCertificate $SigningCertificateThumbprint $Publisher | Out-Null
Assert-HisingenUnsignedFile -Path $Executable -WindowsSdkVersion $WindowsSdkVersion
Assert-HisingenUnsignedFile -Path $Package -WindowsSdkVersion $WindowsSdkVersion

$version = $releaseVersion.PackageVersion
$expectedPackage = "Hisingen-win-x64-$version.msix"
if ([System.IO.Path]::GetFileName($Package) -cne $expectedPackage) {
    throw "The signing input package must be named '$expectedPackage'."
}
if ([System.IO.Path]::GetFileName($AppInstaller) -cne
    'Hisingen-win-x64.appinstaller') {
    throw 'The signing input descriptor must be Hisingen-win-x64.appinstaller.'
}

[xml] $sourceManifest = Get-Content -LiteralPath (
    Join-Path (Split-Path -Parent $PSScriptRoot) 'packaging/AppxManifest.xml') -Raw
$identity = $sourceManifest.Package.Identity.Name
Assert-HisingenAppInstaller -Path $AppInstaller `
    -AppInstallerUri $AppInstallerUri `
    -PackageName $expectedPackage -Identity $identity `
    -Publisher $Publisher -Version $version -Platform x64

Invoke-HisingenSignFile -Path $Executable `
    -Thumbprint $SigningCertificateThumbprint -Publisher $Publisher `
    -TimestampUri $TimestampUri -WindowsSdkVersion $WindowsSdkVersion
Invoke-HisingenSignFile -Path $Package `
    -Thumbprint $SigningCertificateThumbprint -Publisher $Publisher `
    -TimestampUri $TimestampUri -WindowsSdkVersion $WindowsSdkVersion
Assert-HisingenSignedFile -Path $Executable -Publisher $Publisher `
    -WindowsSdkVersion $WindowsSdkVersion
Assert-HisingenSignedFile -Path $Package -Publisher $Publisher `
    -WindowsSdkVersion $WindowsSdkVersion
if (-not (Test-HisingenPeImage -Path $Executable -TargetPlatform x64 -MinimumLength 32MB)) {
    throw 'The signed executable no longer validates as the expected x64 image.'
}

$checkpointPath = if ([string]::IsNullOrWhiteSpace($Checkpoint)) {
    Join-Path (Split-Path -Parent $Package) 'windows-checkpoint.json'
} else {
    if ([System.IO.Path]::IsPathRooted($Checkpoint)) {
        [System.IO.Path]::GetFullPath($Checkpoint)
    } else {
        [System.IO.Path]::GetFullPath((Join-Path (Get-Location).Path $Checkpoint))
    }
}
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$support = Join-Path (Join-Path $repositoryRoot 'Scripts') 'release-support.py'
& $Python $support windows-manifest $checkpointPath $Tag `
    $Executable $Sbom $Package $AppInstaller
if ($LASTEXITCODE -ne 0) {
    throw "Signed Windows checkpoint creation failed with exit code $LASTEXITCODE."
}
& $Python $support verify-windows-manifest $checkpointPath $Tag `
    $Executable $Sbom $Package $AppInstaller
if ($LASTEXITCODE -ne 0) {
    throw "Signed Windows checkpoint verification failed with exit code $LASTEXITCODE."
}

Get-Item -LiteralPath $checkpointPath
