[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')]
    [string] $Platform = 'x64',
    [string] $Tag = '',
    [string] $Dotnet = 'dotnet',
    [string] $Python = 'python',
    [string] $WindowsSdkVersion = '10.0.26100.0',
    [switch] $NoLaunchSmokeTest,
    [switch] $NoCheckpoint,
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $SigningCertificateThumbprint,
    [string] $SigningPublisher = 'CN=Hisingen Development',
    [uri] $TimestampUri,
    [switch] $Unsigned,
    [switch] $Release
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'publish-validation.ps1')

if (-not $NoCheckpoint -and [string]::IsNullOrWhiteSpace($Tag)) {
    throw '-Tag is required unless -NoCheckpoint is set.'
}
$releaseVersion = Resolve-HisingenReleaseVersion -Tag $Tag
$hasSigningCertificate = -not [string]::IsNullOrWhiteSpace($SigningCertificateThumbprint)
if ($Unsigned -eq $hasSigningCertificate) {
    throw 'Select exactly one mode: -Unsigned for development or a signing-certificate thumbprint.'
}
if ($hasSigningCertificate -and $null -eq $TimestampUri) {
    throw 'Signed executable publishing requires an HTTPS timestamp URL.'
}
if ($Release -and (-not $hasSigningCertificate -or
        $SigningPublisher -ceq 'CN=Hisingen Development')) {
    throw 'Release executable publishing requires a production signing certificate and publisher.'
}
if ($hasSigningCertificate) {
    Get-HisingenSigningCertificate $SigningCertificateThumbprint $SigningPublisher | Out-Null
    Assert-HisingenHttpsUri $TimestampUri 'Signing timestamp URL'
}
$windowsRoot = Split-Path -Parent $PSScriptRoot
$repoRoot = Split-Path -Parent $windowsRoot
$artifacts = [System.IO.Path]::GetFullPath((Join-Path $windowsRoot 'artifacts'))
$runtime = 'win-' + $Platform.ToLowerInvariant()
$artifactName = "Hisingen-$runtime"
$exeName = "$artifactName.exe"
$exe = Join-Path $artifacts $exeName
$checkpoint = Join-Path $artifacts 'windows-checkpoint.json'
$workspace = Join-Path $artifacts ("publish-single-" + [guid]::NewGuid().ToString('N'))
$buildArtifacts = Join-Path $workspace 'build'
$staging = Join-Path $workspace 'publish'
$previousBuildConfiguration = $env:HISINGEN_BUILD_CONFIGURATION

New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
New-Item -ItemType Directory -Path $workspace -Force | Out-Null
Push-Location -LiteralPath $windowsRoot
try {
    $env:HISINGEN_BUILD_CONFIGURATION = 'fixture'
    & (Join-Path $PSScriptRoot 'build-lane.ps1') -Command $Dotnet -WaitSeconds 1800 -CommandArguments @(
        'publish', 'src/Hisingen.App/Hisingen.App.csproj', '-c', 'Release',
        '--self-contained', "-p:Platform=$Platform", "-p:HisingenStandaloneName=$artifactName",
        "-p:Version=$($releaseVersion.MarketingVersion)",
        "-p:AssemblyVersion=$($releaseVersion.PackageVersion)",
        "-p:FileVersion=$($releaseVersion.PackageVersion)",
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        # The single-file analyzer pulls in an implicit ILLink package that is absent from the
        # committed lock files. Locked restore stays authoritative for a release build.
        '-p:EnableSingleFileAnalyzer=false', '-p:DebugSymbols=false', '-p:DebugType=None',
        '-p:RestoreLockedMode=true', '-p:NuGetAuditMode=all', '--disable-build-servers',
        '--artifacts-path', $buildArtifacts, '--output', $staging
    )
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

    $published = Join-Path $staging 'Hisingen.App.exe'
    if (-not (Test-Path -LiteralPath $published -PathType Leaf)) {
        throw "Single-file publish did not produce $published"
    }
    if (-not (Test-HisingenPeImage -Path $published -TargetPlatform $Platform -MinimumLength 32MB)) {
        throw "$exeName is not a self-contained $Platform PE image"
    }
    Assert-HisingenSingleFileManifest -Path $published -Workspace $workspace `
        -WindowsSdkVersion $WindowsSdkVersion

    if ($hasSigningCertificate) {
        Invoke-HisingenSignFile -Path $published -Thumbprint $SigningCertificateThumbprint `
            -Publisher $SigningPublisher -TimestampUri $TimestampUri `
            -WindowsSdkVersion $WindowsSdkVersion
    } else {
        Assert-HisingenUnsignedFile -Path $published
    }

    $prepared = Join-Path $workspace $exeName
    Copy-Item -LiteralPath $published -Destination $prepared -Force

    if (-not $NoLaunchSmokeTest) {
        if (-not (Test-HisingenCanLaunchPlatform $Platform)) {
            throw "$Platform cannot be launched on $(Get-HisingenHostArchitecture). Use -NoLaunchSmokeTest for a cross-architecture build."
        }

        Invoke-HisingenCliExitSmokeTest -Path $prepared -Workspace $workspace
        Invoke-HisingenLaunchSmokeTest -Path $prepared -Workspace $workspace
    }

    Copy-Item -LiteralPath $prepared -Destination $exe -Force

    if (-not $NoCheckpoint) {
        $support = Join-Path (Join-Path $repoRoot 'Scripts') 'release-support.py'
        & $Python $support windows-manifest $checkpoint $Tag $exe
        if ($LASTEXITCODE -ne 0) { throw "Windows checkpoint generation failed with exit code $LASTEXITCODE." }
        Get-Item -LiteralPath $checkpoint
    }

    Get-Item -LiteralPath $exe
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $workspace -PathType Container) {
        $resolved = (Resolve-Path -LiteralPath $workspace).Path
        if ((Split-Path -Parent $resolved) -eq $artifacts -and $resolved -eq $workspace) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
    $env:HISINGEN_BUILD_CONFIGURATION = $previousBuildConfiguration
}
