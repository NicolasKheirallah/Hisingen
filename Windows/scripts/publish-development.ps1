param(
    [ValidateSet('x64', 'ARM64')]
    [string] $Platform = 'x64',
    [string] $Version = '',
    [string] $Publisher = 'CN=Hisingen Development',
    [string] $Dotnet = 'dotnet',
    [switch] $NoLaunchSmokeTest
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'publish-validation.ps1')

$releaseVersion = Resolve-HisingenReleaseVersion -WindowsPackageVersion $Version
$Version = $releaseVersion.PackageVersion
$windowsRoot = Split-Path -Parent $PSScriptRoot
$artifacts = [System.IO.Path]::GetFullPath((Join-Path $windowsRoot 'artifacts'))
$runtime = 'win-' + $Platform.ToLowerInvariant()
$workspace = Join-Path $artifacts ("publish-development-" + [guid]::NewGuid().ToString('N'))
$buildArtifacts = Join-Path $workspace 'build'
$staging = Join-Path $workspace 'publish'
$archive = Join-Path $artifacts "Hisingen-$runtime-development.zip"
$executable = Join-Path $artifacts "Hisingen-$runtime.exe"
$package = Join-Path $artifacts "Hisingen-$runtime-$Version.msix"
$canLaunch = Test-HisingenCanLaunchPlatform $Platform
$previousBuildConfiguration = $env:HISINGEN_BUILD_CONFIGURATION

# Several publishes share the same obj directory. A reused MSBuild node keeps a mapped
# section open on XAML compiler inputs and blocks the next publish, so nodes must exit.
$previousNodeReuse = $env:MSBUILDDISABLENODEREUSE
$env:MSBUILDDISABLENODEREUSE = '1'
New-Item -ItemType Directory -Path $workspace -Force | Out-Null

function Write-Checksum {
    param([string] $Path)
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$Path.sha256" -Value "$hash  $(Split-Path -Leaf $Path)" -Encoding ascii
}

Push-Location -LiteralPath $windowsRoot
try {
    $env:HISINGEN_BUILD_CONFIGURATION = 'fixture'
    & (Join-Path $PSScriptRoot 'build-lane.ps1') -Command $Dotnet -WaitSeconds 1800 -CommandArguments @(
        'publish', 'src/Hisingen.App/Hisingen.App.csproj', '-c', 'Release',
        '--self-contained', "-p:Platform=$Platform",
        "-p:Version=$($releaseVersion.MarketingVersion)",
        "-p:AssemblyVersion=$Version", "-p:FileVersion=$Version",
        '-p:DebugSymbols=false', '-p:DebugType=None',
        '-p:RestoreLockedMode=true', '-p:NuGetAuditMode=all', '--disable-build-servers',
        '--artifacts-path', $buildArtifacts, '--output', $staging
    )
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

    Get-ChildItem -LiteralPath $staging -Recurse -File -Filter '*.pdb' | Remove-Item -Force
    [void](Assert-HisingenPackagePayload -Root $staging -RuntimeOnly)

    if (-not $NoLaunchSmokeTest -and $canLaunch) {
        Invoke-HisingenCliExitSmokeTest -Path (Join-Path $staging 'Hisingen.App.exe') `
            -Workspace $workspace
        Invoke-HisingenLaunchSmokeTest -Path (Join-Path $staging 'Hisingen.App.exe') `
            -Workspace $workspace
    } elseif (-not $canLaunch) {
        Write-Warning "$Platform cannot be launched on $(Get-HisingenHostArchitecture); archive launch smoke test skipped."
    }

    [void](Assert-HisingenPackagePayload -Root $staging -RuntimeOnly)
    Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $archive -Force
    Write-Checksum $archive

    $skipSingleFileLaunch = $NoLaunchSmokeTest -or -not $canLaunch
    & (Join-Path $PSScriptRoot 'publish-release.ps1') -Platform $Platform -Dotnet $Dotnet `
        -NoCheckpoint -NoLaunchSmokeTest:$skipSingleFileLaunch -Unsigned
    if ($LASTEXITCODE -ne 0) { throw "Standalone executable generation failed with exit code $LASTEXITCODE." }
    Write-Checksum $executable

    # A development MSIX. It is unsigned and needs a trusted signature before it can be installed.
    & (Join-Path $PSScriptRoot 'package-msix.ps1') -Platform $Platform -Version $Version `
        -Publisher $Publisher -Dotnet $Dotnet -Unsigned
    if ($LASTEXITCODE -ne 0) { throw "Installer generation failed with exit code $LASTEXITCODE." }
    Write-Checksum $package

    Get-Item -LiteralPath $archive, "$archive.sha256", $executable, "$executable.sha256",
        $package, "$package.sha256"
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $workspace -PathType Container) {
        $resolved = (Resolve-Path -LiteralPath $workspace).Path
        if ((Split-Path -Parent $resolved) -eq $artifacts -and $resolved -eq $workspace) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
    if ($null -eq $previousNodeReuse) {
        Remove-Item Env:MSBUILDDISABLENODEREUSE -ErrorAction SilentlyContinue
    }
    else {
        $env:MSBUILDDISABLENODEREUSE = $previousNodeReuse
    }
    $env:HISINGEN_BUILD_CONFIGURATION = $previousBuildConfiguration
}
