$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'publish-validation.ps1')

$windowsRoot = Split-Path -Parent $PSScriptRoot
$testRoot = Join-Path (Join-Path $windowsRoot 'artifacts') (
    'validation-tests-' + [guid]::NewGuid().ToString('N'))

function Assert-Throws([scriptblock] $Action, [string] $Expected) {
    try {
        & $Action
    }
    catch {
        if ($_.Exception.Message -notmatch [regex]::Escape($Expected)) {
            throw "Expected error '$Expected', got '$($_.Exception.Message)'."
        }
        return
    }
    throw "Expected an error containing '$Expected'."
}

function New-PeImage([string] $Path, [uint16] $Machine) {
    $bytes = New-Object byte[] 4096
    $bytes[0] = 0x4D
    $bytes[1] = 0x5A
    [System.BitConverter]::GetBytes([int]0x80).CopyTo($bytes, 0x3C)
    $bytes[0x80] = 0x50
    $bytes[0x81] = 0x45
    [System.BitConverter]::GetBytes($Machine).CopyTo($bytes, 0x84)
    [System.IO.File]::WriteAllBytes($Path, $bytes)
}

function New-MinimumPayload([string] $Root) {
    New-Item -ItemType Directory -Path $Root -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $Root 'Assets') -Force | Out-Null
    foreach ($name in @(
            'Hisingen.App.exe', 'Hisingen.App.dll', 'Hisingen.App.pri',
            'Microsoft.UI.Xaml.dll', 'Microsoft.WindowsAppRuntime.dll')) {
        Set-Content -LiteralPath (Join-Path $Root $name) -Value $name -NoNewline
    }
}

try {
    New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
    if (-not (Get-Command Invoke-HisingenCliExitSmokeTest -ErrorAction SilentlyContinue) -or
        -not (Get-Command Invoke-HisingenLaunchSmokeTest -ErrorAction SilentlyContinue)) {
        throw 'Release smoke functions are not available at script scope.'
    }

    $releaseVersion = Resolve-HisingenReleaseVersion `
        -Tag ("v" + (Resolve-HisingenReleaseVersion).MarketingVersion)
    if ($releaseVersion.PackageVersion -cne
        "$($releaseVersion.MarketingVersion).0") {
        throw 'Windows package version does not preserve the macOS marketing version.'
    }
    Assert-Throws {
        Resolve-HisingenReleaseVersion -WindowsPackageVersion '999.0.0.0'
    } 'current macOS release'
    Assert-Throws {
        Resolve-HisingenReleaseVersion -Tag 'v999.0.0'
    } 'current macOS release'

    $runtime = Join-Path $testRoot 'runtime'
    New-MinimumPayload $runtime
    [void](Assert-HisingenPackagePayload -Root $runtime -RuntimeOnly)
    Set-Content -LiteralPath (Join-Path $runtime 'Hisingen.App.pdb') -Value debug
    Assert-Throws { Assert-HisingenPackagePayload -Root $runtime -RuntimeOnly } 'Forbidden'
    Remove-Item -LiteralPath (Join-Path $runtime 'Hisingen.App.pdb')
    Set-Content -LiteralPath (Join-Path $runtime 'unexpected.txt') -Value data
    Assert-Throws { Assert-HisingenPackagePayload -Root $runtime -RuntimeOnly } 'Unexpected'
    Remove-Item -LiteralPath (Join-Path $runtime 'unexpected.txt')
    Set-Content -LiteralPath (Join-Path $runtime 'unexpected.dll') -Value binary
    Assert-Throws { Assert-HisingenPackagePayload -Root $runtime -RuntimeOnly } 'Unexpected'
    Remove-Item -LiteralPath (Join-Path $runtime 'unexpected.dll')
    New-Item -ItemType Directory -Path (Join-Path $runtime 'Hisingen.App.exe.WebView2/EBWebView') `
        -Force | Out-Null
    Set-Content -LiteralPath (
        Join-Path $runtime 'Hisingen.App.exe.WebView2/EBWebView/History.db') -Value data
    Assert-Throws { Assert-HisingenPackagePayload -Root $runtime -RuntimeOnly } 'Forbidden'
    Remove-Item -LiteralPath (Join-Path $runtime 'Hisingen.App.exe.WebView2') `
        -Recurse -Force

    $x64Pe = Join-Path $testRoot 'x64.exe'
    $arm64Pe = Join-Path $testRoot 'arm64.exe'
    New-PeImage $x64Pe 0x8664
    New-PeImage $arm64Pe 0xAA64
    if (-not (Test-HisingenPeImage -Path $x64Pe -TargetPlatform x64 -MinimumLength 4096) -or
        (Test-HisingenPeImage -Path $x64Pe -TargetPlatform ARM64) -or
        -not (Test-HisingenPeImage -Path $arm64Pe -TargetPlatform ARM64)) {
        throw 'PE architecture validation accepted the wrong machine type.'
    }

    $packageInput = Join-Path $testRoot 'msix-input'
    New-Item -ItemType Directory -Path $packageInput -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $packageInput 'payload.txt') -Value payload
    $unsignedPackage = Join-Path $testRoot 'unsigned.msix'
    Compress-Archive -Path (Join-Path $packageInput '*') -DestinationPath $unsignedPackage
    Assert-HisingenUnsignedFile -Path $unsignedPackage
    Set-Content -LiteralPath (Join-Path $packageInput 'AppxSignature.p7x') -Value signature
    $signedPackage = Join-Path $testRoot 'signed.msix'
    Compress-Archive -Path (Join-Path $packageInput '*') -DestinationPath $signedPackage
    Assert-Throws {
        Assert-HisingenUnsignedFile -Path $signedPackage
    } 'contains a signature'

    $sourceManifest = Join-Path $testRoot 'Source.AppxManifest.xml'
    $packageManifest = Join-Path $runtime 'AppxManifest.xml'
    $manifestText = @'
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
 xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
 xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10">
 <Identity Name="Hisingen.Windows" Publisher="CN=Hisingen Development" Version="1.0.0.0" ProcessorArchitecture="x64"/>
 <Applications><Application Id="App" Executable="Hisingen.App.exe">
  <Extensions>
   <uap:Extension Category="windows.protocol" Executable="Hisingen.App.exe">
    <uap:Protocol Name="hisingen"/>
   </uap:Extension>
   <desktop:Extension Category="windows.startupTask" Executable="Hisingen.App.exe">
    <desktop:StartupTask TaskId="HisingenLaunchAtSignIn" Enabled="false" DisplayName="Hisingen"/>
   </desktop:Extension>
  </Extensions>
 </Application></Applications>
</Package>
'@
    Set-Content -LiteralPath $sourceManifest -Value $manifestText -Encoding utf8NoBOM
    $packedText = $manifestText.Replace('Version="1.0.0.0"', 'Version="2.3.4.0"').
        Replace('Publisher="CN=Hisingen Development"', 'Publisher="CN=Hisingen Release"')
    Set-Content -LiteralPath $packageManifest -Value $packedText -Encoding utf8NoBOM
    Assert-HisingenPackageManifest -Path $packageManifest -SourceManifest $sourceManifest `
        -Version '2.3.4.0' -Publisher 'CN=Hisingen Release' -Platform x64
    $badManifest = $packedText.Replace('Protocol Name="hisingen"', 'Protocol Name="other"')
    Set-Content -LiteralPath $packageManifest -Value $badManifest -Encoding utf8NoBOM
    Assert-Throws {
        Assert-HisingenPackageManifest -Path $packageManifest -SourceManifest $sourceManifest `
            -Version '2.3.4.0' -Publisher 'CN=Hisingen Release' -Platform x64
    } 'hisingen'
    Set-Content -LiteralPath $packageManifest -Value $packedText -Encoding utf8NoBOM

    foreach ($name in @('StoreLogo.png', 'Square44x44Logo.png', 'Square150x150Logo.png')) {
        Set-Content -LiteralPath (Join-Path (Join-Path $runtime 'Assets') $name) `
            -Value $name -NoNewline
    }
    [void](Assert-HisingenPackagePayload -Root $runtime)
    $updateUri = [uri]'https://updates.example.invalid/hisingen/x64/Hisingen-win-x64.appinstaller'
    Assert-Throws {
        Assert-HisingenPackagePayload -Root $runtime -AppInstallerUri $updateUri
    } 'missing required files'
    $updateFile = Join-Path $runtime 'app-installer-uri.txt'
    Set-Content -LiteralPath $updateFile -Value 'https://wrong.example.invalid/feed.appinstaller' `
        -NoNewline -Encoding utf8NoBOM
    Assert-Throws {
        Assert-HisingenPackagePayload -Root $runtime
    } 'Unexpected'
    Assert-Throws {
        Assert-HisingenPackagePayload -Root $runtime -AppInstallerUri $updateUri
    } 'does not exactly match'
    Assert-Throws {
        Assert-HisingenPackagePayload -Root $runtime `
            -AppInstallerUri 'https://updates.example.invalid:8443/hisingen/x64/Hisingen-win-x64.appinstaller'
    } 'default HTTPS port 443'
    Assert-Throws {
        Assert-HisingenPackagePayload -Root $runtime `
            -AppInstallerUri 'https://updates.example.invalid/hisingen/arm64/Hisingen-win-x64.appinstaller'
    } "'/x64/' architecture segment"
    Assert-Throws {
        Assert-HisingenPackagePayload -Root $runtime `
            -AppInstallerUri 'https://updates.example.invalid/hisingen/x64/arm64/Hisingen-win-x64.appinstaller'
    } "'/arm64/' opposite architecture segment"

    $expectedBytes = [System.Text.UTF8Encoding]::new(
        $false, $true).GetBytes($updateUri.AbsoluteUri)
    $bytesWithBom = New-Object byte[] ($expectedBytes.Length + 3)
    $bytesWithBom[0] = 0xEF
    $bytesWithBom[1] = 0xBB
    $bytesWithBom[2] = 0xBF
    [Array]::Copy($expectedBytes, 0, $bytesWithBom, 3, $expectedBytes.Length)
    [System.IO.File]::WriteAllBytes($updateFile, $bytesWithBom)
    Assert-Throws {
        Assert-HisingenPackagePayload -Root $runtime -AppInstallerUri $updateUri
    } 'UTF-8 no-BOM bytes'

    Set-Content -LiteralPath $updateFile -Value $updateUri.AbsoluteUri `
        -NoNewline -Encoding utf8NoBOM
    [void](Assert-HisingenPackagePayload -Root $runtime -AppInstallerUri $updateUri)
    $arm64Uri = [uri]'https://updates.example.invalid/hisingen/arm64/Hisingen-win-arm64.appinstaller'
    [System.IO.File]::WriteAllBytes(
        $updateFile,
        [System.Text.UTF8Encoding]::new($false, $true).GetBytes($arm64Uri.AbsoluteUri))
    [void](Assert-HisingenPackagePayload -Root $runtime `
        -AppInstallerUri $arm64Uri -Platform ARM64)
    Set-Content -LiteralPath $updateFile -Value $updateUri.AbsoluteUri `
        -NoNewline -Encoding utf8NoBOM
    Assert-Throws {
        Assert-HisingenPackagePayload -Root $runtime `
            -AppInstallerUri 'http://updates.example.invalid/hisingen/x64/Hisingen-win-x64.appinstaller'
    } 'HTTPS'
    Remove-Item -LiteralPath $updateFile

    $unpacked = Join-Path $testRoot 'unpacked'
    Copy-Item -LiteralPath $runtime -Destination $unpacked -Recurse
    Set-Content -LiteralPath (Join-Path $unpacked 'AppxBlockMap.xml') -Value blockmap
    Assert-HisingenPayloadMatch -ExpectedRoot $runtime -ActualRoot $unpacked
    Set-Content -LiteralPath (Join-Path $unpacked 'Hisingen.App.dll') -Value changed
    Assert-Throws {
        Assert-HisingenPayloadMatch -ExpectedRoot $runtime -ActualRoot $unpacked
    } 'changed'

    $appInstallerPath = Join-Path $testRoot 'Hisingen-win-x64.appinstaller'
    $feedUri = [uri]'https://updates.example.invalid/hisingen/x64/Hisingen-win-x64.appinstaller'
    @'
<AppInstaller xmlns="http://schemas.microsoft.com/appx/appinstaller/2021"
 Uri="https://updates.example.invalid/hisingen/x64/Hisingen-win-x64.appinstaller"
 Version="2.3.4.0">
 <MainPackage Name="Hisingen.Windows" Publisher="CN=Hisingen Release"
  Version="2.3.4.0" ProcessorArchitecture="x64"
  Uri="https://updates.example.invalid/hisingen/x64/Hisingen-win-x64-2.3.4.0.msix"/>
 <UpdateSettings><OnLaunch HoursBetweenUpdateChecks="24"/></UpdateSettings>
</AppInstaller>
'@ | Set-Content -LiteralPath $appInstallerPath -Encoding utf8NoBOM
    Assert-HisingenAppInstaller -Path $appInstallerPath -AppInstallerUri $feedUri `
        -PackageName 'Hisingen-win-x64-2.3.4.0.msix' -Identity 'Hisingen.Windows' `
        -Publisher 'CN=Hisingen Release' -Version '2.3.4.0' -Platform x64
    $badFeed = (Get-Content -LiteralPath $appInstallerPath -Raw).Replace(
        'Hisingen-win-x64-2.3.4.0.msix', 'Hisingen-win-x64-latest.msix')
    Set-Content -LiteralPath $appInstallerPath -Value $badFeed -Encoding utf8NoBOM
    Assert-Throws {
        Assert-HisingenAppInstaller -Path $appInstallerPath -AppInstallerUri $feedUri `
            -PackageName 'Hisingen-win-x64-2.3.4.0.msix' -Identity 'Hisingen.Windows' `
            -Publisher 'CN=Hisingen Release' -Version '2.3.4.0' -Platform x64
    } 'immutable'
}
finally {
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'Windows package validation negative tests passed.'
$global:LASTEXITCODE = 0
