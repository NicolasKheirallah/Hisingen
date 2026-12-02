[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')]
    [string] $Platform = 'x64',
    [string] $Version = '',
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $SigningCertificateThumbprint,
    [string] $Publisher = 'CN=Hisingen Development',
    [uri] $AppInstallerUri,
    [uri] $TimestampUri,
    [string] $Dotnet = 'dotnet',
    [string] $WindowsSdkVersion = '10.0.26100.0',
    [switch] $Unsigned,
    [switch] $Release,
    [switch] $PrepareForSigning
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'publish-validation.ps1')

$releaseVersion = Resolve-HisingenReleaseVersion -WindowsPackageVersion $Version
$Version = $releaseVersion.PackageVersion
$hasSigningCertificate = -not [string]::IsNullOrWhiteSpace($SigningCertificateThumbprint)
if ($Unsigned -and $PrepareForSigning) {
    throw 'Select either -Unsigned or -PrepareForSigning, not both.'
}
if ($hasSigningCertificate -and ($Unsigned -or $PrepareForSigning)) {
    throw 'A certificate cannot be combined with unsigned preparation modes.'
}
if (-not $hasSigningCertificate -and -not $Unsigned -and -not $PrepareForSigning) {
    throw 'Select -Unsigned, -PrepareForSigning or a signing-certificate thumbprint.'
}
if ($hasSigningCertificate -and $null -eq $TimestampUri) {
    throw 'Signed MSIX packaging requires an HTTPS timestamp URL.'
}
if ($Unsigned -and $null -ne $AppInstallerUri) {
    throw 'An App Installer update channel requires a signed MSIX.'
}
if ($PrepareForSigning -and (
        $Publisher -ceq 'CN=Hisingen Development' -or
        $null -eq $AppInstallerUri)) {
    throw 'Signing preparation requires a production publisher and stable App Installer URL.'
}
if ($Release -and (-not $hasSigningCertificate -or $Publisher -ceq 'CN=Hisingen Development' -or
        $null -eq $AppInstallerUri)) {
    throw 'Release MSIX packaging requires a production publisher, signing certificate and stable App Installer URL.'
}
if ($hasSigningCertificate) {
    Get-HisingenSigningCertificate $SigningCertificateThumbprint $Publisher | Out-Null
    Assert-HisingenHttpsUri $TimestampUri 'Signing timestamp URL'
}
if ($null -ne $AppInstallerUri) {
    Assert-HisingenAppInstallerUri $AppInstallerUri $Platform
    $expectedFeedName = "Hisingen-win-$($Platform.ToLowerInvariant()).appinstaller"
    if ([System.IO.Path]::GetFileName($AppInstallerUri.LocalPath) -cne $expectedFeedName) {
        throw "The stable update descriptor name must be '$expectedFeedName'."
    }
}

function Invoke-CheckedTool([string] $Tool, [string[]] $Arguments) {
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Tool failed with exit code $LASTEXITCODE : $Tool"
    }
}

function New-PackageLogo([string] $IconPath, [string] $Destination, [int] $Size) {
    $icon = $null
    $source = $null
    $bitmap = $null
    $graphics = $null
    try {
        $icon = [System.Drawing.Icon]::ExtractAssociatedIcon($IconPath)
        if ($null -eq $icon) { throw "Could not read package icon: $IconPath" }
        $source = $icon.ToBitmap()
        $bitmap = [System.Drawing.Bitmap]::new($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $graphics.DrawImage($source, 0, 0, $Size, $Size)
        $bitmap.Save($Destination, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        if ($null -ne $graphics) { $graphics.Dispose() }
        if ($null -ne $bitmap) { $bitmap.Dispose() }
        if ($null -ne $source) { $source.Dispose() }
        if ($null -ne $icon) { $icon.Dispose() }
    }
}

$windowsRoot = [System.IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$artifacts = [System.IO.Path]::GetFullPath((Join-Path $windowsRoot 'artifacts'))
$packageSourceManifest = Join-Path $windowsRoot 'packaging/AppxManifest.xml'
$iconPath = Join-Path $windowsRoot 'src/Hisingen.App/Assets/Hisingen.ico'
$runtime = 'win-' + $Platform.ToLowerInvariant()
$nonce = [guid]::NewGuid().ToString('N')
$packageName = "Hisingen-$runtime-$Version.msix"
$package = Join-Path $artifacts $packageName
$workspace = Join-Path $artifacts "msix-$nonce"
$packageCandidate = Join-Path $workspace $packageName
$buildArtifacts = Join-Path $workspace 'build'
$stage = Join-Path $workspace 'stage'
$verify = Join-Path $workspace 'verify'
$makeAppx = Resolve-HisingenWindowsSdkTool 'makeappx' $WindowsSdkVersion
$previousBuildConfiguration = $env:HISINGEN_BUILD_CONFIGURATION

if (-not (Test-Path -LiteralPath $packageSourceManifest -PathType Leaf)) {
    throw "Package manifest is missing: $packageSourceManifest"
}
if (-not (Test-Path -LiteralPath $iconPath -PathType Leaf)) {
    throw "Application icon is missing: $iconPath"
}

New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
New-Item -ItemType Directory -Path $workspace -Force | Out-Null
New-Item -ItemType Directory -Path $stage -Force | Out-Null
New-Item -ItemType Directory -Path $verify -Force | Out-Null

try {
    $env:HISINGEN_BUILD_CONFIGURATION = 'fixture'
    Push-Location -LiteralPath $windowsRoot
    try {
        & (Join-Path $PSScriptRoot 'build-lane.ps1') -Command $Dotnet -WaitSeconds 1800 -CommandArguments @(
            'publish', 'src/Hisingen.App/Hisingen.App.csproj', '-c', 'Release',
            '--self-contained', 'true', "-p:Platform=$Platform",
            "-p:Version=$($releaseVersion.MarketingVersion)",
            "-p:AssemblyVersion=$Version", "-p:FileVersion=$Version",
            '-p:DebugSymbols=false', '-p:DebugType=None',
            '-p:RestoreLockedMode=true', '-p:NuGetAuditMode=all', '--disable-build-servers',
            '--artifacts-path', $buildArtifacts, '--output', $stage
        )
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed with exit code $LASTEXITCODE."
        }
    }
    finally {
        Pop-Location
    }

    $appExecutable = Join-Path $stage 'Hisingen.App.exe'
    if (-not (Test-Path -LiteralPath $appExecutable -PathType Leaf)) {
        throw "Published app executable is missing: $appExecutable"
    }

    Add-Type -AssemblyName System.Drawing
    $assetDirectory = Join-Path $stage 'Assets'
    New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null
    New-PackageLogo $iconPath (Join-Path $assetDirectory 'StoreLogo.png') 50
    New-PackageLogo $iconPath (Join-Path $assetDirectory 'Square44x44Logo.png') 44
    New-PackageLogo $iconPath (Join-Path $assetDirectory 'Square150x150Logo.png') 150

    [xml] $manifest = Get-Content -LiteralPath $packageSourceManifest -Raw
    $manifest.Package.Identity.Version = $Version
    $manifest.Package.Identity.Publisher = $Publisher
    $manifest.Package.Identity.ProcessorArchitecture = $Platform.ToLowerInvariant()
    if ($null -ne $AppInstallerUri) {
        $existing = @($manifest.SelectNodes(
                "//*[local-name()='Capability' and @Name='packageManagement']"))
        if ($existing.Count -eq 0) {
            $capability = $manifest.CreateElement('rescap', 'Capability',
                'http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities')
            $capability.SetAttribute('Name', 'packageManagement')
            [void] $manifest.Package.Capabilities.AppendChild($capability)
        }
        [System.IO.File]::WriteAllText(
            (Join-Path $stage 'app-installer-uri.txt'),
            $AppInstallerUri.AbsoluteUri,
            [System.Text.UTF8Encoding]::new($false, $true))
    }
    $manifestPath = Join-Path $stage 'AppxManifest.xml'
    [System.IO.File]::WriteAllText($manifestPath, $manifest.OuterXml, [System.Text.UTF8Encoding]::new($false))

    Get-ChildItem -LiteralPath $stage -Recurse -File -Filter '*.pdb' | Remove-Item -Force
    [void](Assert-HisingenPackagePayload -Root $stage `
        -AppInstallerUri $AppInstallerUri -Platform $Platform)
    Assert-HisingenPackageManifest -Path (Join-Path $stage 'AppxManifest.xml') `
        -SourceManifest $packageSourceManifest -Version $Version -Publisher $Publisher `
        -Platform $Platform
    if ($null -ne $AppInstallerUri) {
        [xml] $stagedManifest = Get-Content -LiteralPath (Join-Path $stage 'AppxManifest.xml') -Raw
        $management = @($stagedManifest.SelectNodes(
                "//*[local-name()='Capability' and @Name='packageManagement']"))
        if ($management.Count -ne 1) {
            throw 'An App Installer package must declare packageManagement exactly once.'
        }
    }

    Invoke-CheckedTool $makeAppx @('pack', '/o', '/d', $stage, '/p', $packageCandidate)

    if ($hasSigningCertificate) {
        Invoke-HisingenSignFile -Path $packageCandidate -Thumbprint $SigningCertificateThumbprint `
            -Publisher $Publisher -TimestampUri $TimestampUri -WindowsSdkVersion $WindowsSdkVersion
    } else {
        Assert-HisingenUnsignedFile -Path $packageCandidate -WindowsSdkVersion $WindowsSdkVersion
    }

    Invoke-CheckedTool $makeAppx @('unpack', '/p', $packageCandidate, '/d', $verify)
    [void](Assert-HisingenPackagePayload -Root $verify -AllowPackageMetadata `
        -AppInstallerUri $AppInstallerUri -Platform $Platform)
    Assert-HisingenPayloadMatch -ExpectedRoot $stage -ActualRoot $verify
    Assert-HisingenPackageManifest -Path (Join-Path $verify 'AppxManifest.xml') `
        -SourceManifest $packageSourceManifest -Version $Version -Publisher $Publisher `
        -Platform $Platform
    if (-not (Test-HisingenPeImage -Path (Join-Path $verify 'Hisingen.App.exe') `
            -TargetPlatform $Platform)) {
        throw "Packed package executable is not a $Platform PE image."
    }

    $appInstaller = $null
    if ($null -ne $AppInstallerUri) {
        [xml] $feed = '<AppInstaller xmlns="http://schemas.microsoft.com/appx/appinstaller/2021"><MainPackage/><UpdateSettings><OnLaunch HoursBetweenUpdateChecks="24"/></UpdateSettings></AppInstaller>'
        $feed.DocumentElement.SetAttribute('Uri', $AppInstallerUri.AbsoluteUri)
        $feed.DocumentElement.SetAttribute('Version', $Version)
        $mainPackage = $feed.DocumentElement.FirstChild
        $mainPackage.SetAttribute('Name', $manifest.Package.Identity.Name)
        $mainPackage.SetAttribute('Publisher', $Publisher)
        $mainPackage.SetAttribute('Version', $Version)
        $mainPackage.SetAttribute('ProcessorArchitecture', $Platform.ToLowerInvariant())
        $mainPackage.SetAttribute('Uri', [uri]::new($AppInstallerUri, $packageName).AbsoluteUri)
        $appInstaller = Join-Path $artifacts $expectedFeedName
        $feedCandidate = Join-Path $workspace $expectedFeedName
        [System.IO.File]::WriteAllText($feedCandidate, $feed.OuterXml, [System.Text.UTF8Encoding]::new($false))
        Assert-HisingenAppInstaller -Path $feedCandidate -AppInstallerUri $AppInstallerUri `
            -PackageName $packageName -Identity $manifest.Package.Identity.Name `
            -Publisher $Publisher -Version $Version -Platform $Platform
    }
    Copy-Item -LiteralPath $packageCandidate -Destination $package -Force
    if ($null -ne $appInstaller) {
        Copy-Item -LiteralPath $feedCandidate -Destination $appInstaller -Force
    }

    $digest = (Get-FileHash -Algorithm SHA256 -LiteralPath $package).Hash.ToLowerInvariant()
    [pscustomobject] @{
        Package = $package
        AppInstaller = $appInstaller
        Architecture = $Platform
        Version = $Version
        Signature = if ($PrepareForSigning) {
            'Unsigned signing input; project execution completed without a private key.'
        } elseif ($Unsigned) {
            'Unsigned; development only and not installable.'
        } else {
            'Signed, trusted and timestamp verified.'
        }
        SHA256 = $digest
    }
}
finally {
    if (Test-Path -LiteralPath $workspace -PathType Container) {
        $resolved = [System.IO.Path]::GetFullPath((Resolve-Path -LiteralPath $workspace).Path)
        if (([System.IO.Path]::GetDirectoryName($resolved) -eq $artifacts) -and
            ($resolved -eq [System.IO.Path]::GetFullPath($workspace)) -and
            ((Split-Path -Leaf $resolved) -match '^msix-[0-9a-f]{32}$')) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
    $env:HISINGEN_BUILD_CONFIGURATION = $previousBuildConfiguration
}
