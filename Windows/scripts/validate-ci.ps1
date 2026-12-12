[CmdletBinding()]
param(
    [string] $Tag = '',
    [string] $Dotnet = 'dotnet',
    [string] $Python = 'python',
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

$hasSigningCertificate = -not [string]::IsNullOrWhiteSpace($SigningCertificateThumbprint)
if ($Unsigned -eq $hasSigningCertificate) {
    throw 'Select exactly one mode: -Unsigned for CI or a signing-certificate thumbprint.'
}
if ($Release -and -not $hasSigningCertificate) {
    throw 'A release signing mode cannot produce unsigned artifacts.'
}
if ($hasSigningCertificate -and $null -eq $TimestampUri) {
    throw 'Signed CI artifacts require an HTTPS timestamp URL.'
}
if ($Release -and $SigningPublisher -ceq 'CN=Hisingen Development') {
    throw 'A signed release requires a production certificate subject.'
}

$windowsRoot = Split-Path -Parent $PSScriptRoot
$repositoryRoot = Split-Path -Parent $windowsRoot
$artifacts = Join-Path $windowsRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$previousBuildConfiguration = $env:HISINGEN_BUILD_CONFIGURATION
$previousDesignTime = $env:EnableWinUIDesignTimeGeneratedXamlCompileItems
$previousNodeReuse = $env:MSBUILDDISABLENODEREUSE
$sourceSha = (& git -C $repositoryRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $sourceSha -notmatch '^[0-9a-f]{40}$') {
    throw 'The checkout has no exact source SHA.'
}

function Invoke-WindowsLane([string[]] $Arguments) {
    & (Join-Path $PSScriptRoot 'build-lane.ps1') -Command $Dotnet `
        -WaitSeconds 1800 -CommandArguments $Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet failed with exit code $LASTEXITCODE : $($Arguments -join ' ')"
    }
}

Push-Location -LiteralPath $windowsRoot
try {
    $env:HISINGEN_BUILD_CONFIGURATION = 'fixture'
    $env:EnableWinUIDesignTimeGeneratedXamlCompileItems = 'false'
    $env:MSBUILDDISABLENODEREUSE = '1'

    & (Join-Path $PSScriptRoot 'test-publish-validation.ps1')
    if ($LASTEXITCODE -ne 0) {
        throw "Windows package validation tests failed with exit code $LASTEXITCODE."
    }

    Invoke-WindowsLane @(
        'restore', 'Hisingen.Windows.slnx', '--locked-mode', '--disable-build-servers',
        '-p:Platform=x64', '-p:NuGetAuditMode=all'
    )
    Invoke-WindowsLane @(
        'build', 'Hisingen.Windows.slnx', '--no-restore', '-c', 'Release',
        '-p:Platform=x64', '--disable-build-servers'
    )
    Invoke-WindowsLane @(
        'format', 'Hisingen.Windows.slnx', '--verify-no-changes', '--no-restore',
        '--severity', 'warn'
    )

    $assemblies = @(
        'tests/Hisingen.App.Tests/bin/x64/Release/net10.0-windows10.0.26100.0/win-x64/Hisingen.App.Tests.dll',
        'tests/Hisingen.Domain.Tests/bin/Release/net10.0/Hisingen.Domain.Tests.dll',
        'tests/Hisingen.Persistence.Tests/bin/Release/net10.0/Hisingen.Persistence.Tests.dll'
    )
    $missing = @($assemblies | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) })
    if ($missing.Count -ne 0) {
        throw "Empty Windows test selection; missing $($missing -join ', ')."
    }
    @(
        "source_sha=$sourceSha"
        'selection=deterministic Windows contract tests'
        "assemblies=$($assemblies -join ',')"
        'filters=FullyQualifiedName~Hisingen.App.Tests,FullyQualifiedName~Hisingen.Domain.Tests,FullyQualifiedName~Hisingen.Persistence.Tests'
        'p0_gate=executed after the three assemblies: Windows/scripts/parity-regression.ps1 -NoBuild'
        'minimum_expected_tests=App 599, Domain 1015, Persistence 1684 succeeded tests per assembly (skipped tests do not count)'
    ) | Set-Content -LiteralPath (Join-Path $artifacts 'windows-contract-test-selection.txt') `
        -Encoding ascii
    # --minimum-expected-tests counts succeeded tests only; skipped/inconclusive
    # tests do not count (Persistence: 1684 succeeded + 5 live-probe skipped = 1689 total).
    # Floors are the succeeded-test counts at the 2026-12-11 hardening baseline: raise
    # them when adding tests, never lower them to make a run pass silently.
    Invoke-WindowsLane @(
        'test', '--project', 'tests/Hisingen.App.Tests', '-c', 'Release', '-p:Platform=x64',
        '--no-build',
        '--', '--filter', 'FullyQualifiedName~Hisingen.App.Tests',
        '--minimum-expected-tests', '599'
    )
    Invoke-WindowsLane @(
        'test', '--project', 'tests/Hisingen.Domain.Tests', '-c', 'Release', '--no-build',
        '--', '--filter', 'FullyQualifiedName~Hisingen.Domain.Tests',
        '--minimum-expected-tests', '1015'
    )
    Invoke-WindowsLane @(
        'test', '--project', 'tests/Hisingen.Persistence.Tests', '-c', 'Release', '--no-build',
        '--', '--filter', 'FullyQualifiedName~Hisingen.Persistence.Tests',
        '--minimum-expected-tests', '1684'
    )

    & (Join-Path $PSScriptRoot 'parity-regression.ps1') -Dotnet $Dotnet -NoBuild
    if ($LASTEXITCODE -ne 0) {
        throw "P0 parity regression gate failed with exit code $LASTEXITCODE."
    }

    $publishArguments = @{
        Platform = 'x64'
        Dotnet = $Dotnet
        NoCheckpoint = $true
    }
    if ($Unsigned) {
        $publishArguments.Unsigned = $true
    } else {
        $publishArguments.SigningCertificateThumbprint = $SigningCertificateThumbprint
        $publishArguments.SigningPublisher = $SigningPublisher
        $publishArguments.TimestampUri = $TimestampUri
    }
    if ($Release) { $publishArguments.Release = $true }
    & (Join-Path $PSScriptRoot 'publish-release.ps1') @publishArguments
    if ($LASTEXITCODE -ne 0) {
        throw "x64 standalone publishing failed with exit code $LASTEXITCODE."
    }

    # ARM64 compile evidence covers the shipping app and its dependencies. The test
    # projects are x64-only (their lock files carry no win-arm64 RID), so restoring
    # the whole solution for ARM64 fails locked-mode with NU1004 before compiling.
    Invoke-WindowsLane @(
        'restore', 'src/Hisingen.App/Hisingen.App.csproj', '--locked-mode', '--disable-build-servers',
        '-p:Platform=ARM64', '-p:NuGetAuditMode=all'
    )
    Invoke-WindowsLane @(
        'build', 'src/Hisingen.App/Hisingen.App.csproj', '--no-restore', '-c', 'Release',
        '-p:Platform=ARM64', '--disable-build-servers'
    )

    $version = if ($Tag -match '^v(\d+\.\d+\.\d+)$') { $Matches[1] } else { 'development' }
    $sbom = Join-Path $artifacts "Hisingen-windows-$version-sbom.spdx.json"
    & $Python (Join-Path $PSScriptRoot 'generate-sbom.py') `
        --windows-root $windowsRoot --output $sbom --source-sha $sourceSha `
        --version $version
    if ($LASTEXITCODE -ne 0) {
        throw "Windows SBOM generation failed with exit code $LASTEXITCODE."
    }

    [pscustomobject] @{
        SourceSha = $sourceSha
        Executable = Join-Path $artifacts 'Hisingen-win-x64.exe'
        Sbom = $sbom
        Version = $version
    }
}
finally {
    Pop-Location
    $env:HISINGEN_BUILD_CONFIGURATION = $previousBuildConfiguration
    $env:EnableWinUIDesignTimeGeneratedXamlCompileItems = $previousDesignTime
    $env:MSBUILDDISABLENODEREUSE = $previousNodeReuse
}
