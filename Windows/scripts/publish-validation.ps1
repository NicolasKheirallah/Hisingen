function Get-HisingenHostArchitecture {
    if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq
        [System.Runtime.InteropServices.Architecture]::Arm64) {
        return 'ARM64'
    }

    return 'x64'
}

function Resolve-HisingenReleaseVersion(
    [string] $Tag = '',
    [string] $WindowsPackageVersion = ''
) {
    $repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $infoPlist = Join-Path $repositoryRoot 'Resources/Info.plist'
    if (-not (Test-Path -LiteralPath $infoPlist -PathType Leaf)) {
        throw "The macOS version source is missing: $infoPlist"
    }

    [xml] $plist = Get-Content -LiteralPath $infoPlist -Raw
    $marketingNode = $plist.SelectSingleNode(
        "/plist/dict/key[.='CFBundleShortVersionString']/following-sibling::*[1]")
    $buildNode = $plist.SelectSingleNode(
        "/plist/dict/key[.='CFBundleVersion']/following-sibling::*[1]")
    if ($null -eq $marketingNode -or $marketingNode.Name -cne 'string' -or
        $null -eq $buildNode -or $buildNode.Name -cne 'string') {
        throw 'Resources/Info.plist must define string marketing and build versions.'
    }

    $marketingVersion = $marketingNode.InnerText.Trim()
    $buildVersion = $buildNode.InnerText.Trim()
    if ($marketingVersion -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
        throw 'CFBundleShortVersionString must be a stable MAJOR.MINOR.PATCH version.'
    }
    if ($buildVersion -notmatch '^[1-9][0-9]*$') {
        throw 'CFBundleVersion must be a positive integer.'
    }
    foreach ($part in $marketingVersion.Split('.')) {
        $number = 0
        if (-not [int]::TryParse($part, [ref] $number) -or $number -gt 65535) {
            throw 'The macOS marketing version exceeds the Windows package version range.'
        }
    }

    $packageVersion = "$marketingVersion.0"
    if (-not [string]::IsNullOrWhiteSpace($Tag) -and
        $Tag -cne "v$marketingVersion") {
        throw "Release tag '$Tag' does not match the current macOS release 'v$marketingVersion'."
    }
    if (-not [string]::IsNullOrWhiteSpace($WindowsPackageVersion) -and
        $WindowsPackageVersion -cne $packageVersion) {
        throw "Windows package version '$WindowsPackageVersion' does not match the current macOS release '$packageVersion'."
    }

    [pscustomobject] @{
        MarketingVersion = $marketingVersion
        BuildVersion = $buildVersion
        PackageVersion = $packageVersion
    }
}

function Assert-HisingenHttpsUri(
    [uri] $Uri,
    [string] $Name
) {
    if ($null -eq $Uri -or
        !$Uri.IsAbsoluteUri -or
        $Uri.Scheme -cne 'https' -or
        $Uri.UserInfo -or
        $Uri.Query -or
        $Uri.Fragment) {
        throw "$Name must be an absolute HTTPS URL without credentials, query or fragment."
    }
}

function Assert-HisingenAppInstallerUri(
    [uri] $Uri,
    [string] $Platform
) {
    Assert-HisingenHttpsUri $Uri 'App Installer URL'
    if (-not $Uri.IsDefaultPort -or $Uri.Port -ne 443) {
        throw 'App Installer URL must use the default HTTPS port 443.'
    }

    $architecture = $Platform.ToLowerInvariant()
    $segment = "/$architecture/"
    $otherArchitecture = if ($architecture -eq 'x64') { 'arm64' } else { 'x64' }
    $segments = @($Uri.AbsolutePath -split '/' | Where-Object {
            -not [string]::IsNullOrWhiteSpace($_)
        })
    $hasArchitecture = @($segments | Where-Object {
            [string]::Equals($_, $architecture,
                [System.StringComparison]::OrdinalIgnoreCase)
        }).Count -ne 0
    $hasOtherArchitecture = @($segments | Where-Object {
            [string]::Equals($_, $otherArchitecture,
                [System.StringComparison]::OrdinalIgnoreCase)
        }).Count -ne 0
    if (-not $hasArchitecture) {
        throw "App Installer URL must contain the '/$architecture/' architecture segment."
    }
    if ($hasOtherArchitecture) {
        throw "App Installer URL cannot contain the '/$otherArchitecture/' opposite architecture segment."
    }
}

function Test-HisingenCanLaunchPlatform([string] $Platform) {
    $hostArchitecture = Get-HisingenHostArchitecture
    return $Platform -eq $hostArchitecture -or ($hostArchitecture -eq 'ARM64' -and $Platform -eq 'x64')
}

function Resolve-HisingenWindowsSdkTool(
    [string] $Name,
    [string] $WindowsSdkVersion
) {
    $sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $hostArchitecture = (Get-HisingenHostArchitecture).ToLowerInvariant()
    $candidate = Join-Path $sdkRoot "$WindowsSdkVersion\$hostArchitecture\$Name.exe"
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        throw "Windows SDK $WindowsSdkVersion tool not found: $candidate"
    }

    return $candidate
}

function Get-HisingenSigningCertificate(
    [string] $Thumbprint,
    [string] $Publisher
) {
    $normalized = $Thumbprint -replace '\s', ''
    if ($normalized -notmatch '^[0-9a-fA-F]{40}$') {
        throw 'The signing certificate thumbprint must contain exactly 40 hexadecimal characters.'
    }

    $certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$normalized" -ErrorAction Stop
    if (-not $certificate.HasPrivateKey) {
        throw 'The selected signing certificate has no private key in the current-user certificate store.'
    }
    if ($certificate.Subject -cne $Publisher) {
        throw "The signing certificate subject must match '$Publisher'; found '$($certificate.Subject)'."
    }
    if ($certificate.NotAfter.ToUniversalTime() -le [DateTimeOffset]::UtcNow.UtcDateTime) {
        throw 'The selected signing certificate has expired.'
    }
    if ($certificate.NotBefore.ToUniversalTime() -gt [DateTimeOffset]::UtcNow.UtcDateTime) {
        throw 'The selected signing certificate is not valid yet.'
    }

    return $certificate
}

function Invoke-HisingenSignFile(
    [string] $Path,
    [string] $Thumbprint,
    [string] $Publisher,
    [uri] $TimestampUri,
    [string] $WindowsSdkVersion
) {
    Assert-HisingenHttpsUri $TimestampUri 'Signing timestamp URL'
    $certificate = Get-HisingenSigningCertificate $Thumbprint $Publisher
    $signTool = Resolve-HisingenWindowsSdkTool 'signtool' $WindowsSdkVersion
    $arguments = @(
        'sign', '/fd', 'SHA256', '/td', 'SHA256', '/tr', $TimestampUri.AbsoluteUri,
        '/sha1', $certificate.Thumbprint, '/s', 'My', $Path
    )
    & $signTool @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Signing failed with exit code $LASTEXITCODE : $Path"
    }

    Assert-HisingenSignedFile -Path $Path -Publisher $Publisher `
        -WindowsSdkVersion $WindowsSdkVersion
}

function Assert-HisingenSignedFile(
    [string] $Path,
    [string] $Publisher,
    [string] $WindowsSdkVersion
) {
    $signTool = Resolve-HisingenWindowsSdkTool 'signtool' $WindowsSdkVersion
    $arguments = @('verify', '/pa', '/all', '/v', $Path)
    & $signTool @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Signature or trust verification failed with exit code $LASTEXITCODE : $Path"
    }

    if ([System.IO.Path]::GetExtension($Path) -ieq '.msix') {
        $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
        try {
            if (@($archive.Entries | Where-Object {
                        $_.FullName -ieq 'AppxSignature.p7x'
                    }).Count -ne 1) {
                throw "Signed MSIX is missing its package signature block: $Path"
            }
        }
        finally {
            $archive.Dispose()
        }
    } else {
        $signature = Get-AuthenticodeSignature -LiteralPath $Path
        if ($signature.Status -ne 'Valid') {
            throw "Authenticode status is $($signature.Status), not Valid: $Path"
        }
        if ($null -eq $signature.SignerCertificate -or
            $signature.SignerCertificate.Subject -cne $Publisher) {
            throw "Signer subject does not match '$Publisher': $Path"
        }
        if ($null -eq $signature.TimeStamperCertificate) {
            throw "Signed file has no trusted timestamp: $Path"
        }
    }
}

function Assert-HisingenUnsignedFile(
    [string] $Path,
    [string] $WindowsSdkVersion = '10.0.26100.0'
) {
    if ([System.IO.Path]::GetExtension($Path) -ieq '.msix') {
        $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
        try {
            if (@($archive.Entries | Where-Object {
                        $_.FullName -ieq 'AppxSignature.p7x'
                    }).Count -ne 0) {
                throw "Expected an unsigned development MSIX, but it contains a signature: $Path"
            }
        }
        finally {
            $archive.Dispose()
        }
        $signTool = Resolve-HisingenWindowsSdkTool 'signtool' $WindowsSdkVersion
        $arguments = @('verify', '/pa', $Path)
        & $signTool @arguments *> $null
        if ($LASTEXITCODE -eq 0) {
            throw "Expected an unsigned development MSIX, but a valid signature was found: $Path"
        }
    } else {
        $signature = Get-AuthenticodeSignature -LiteralPath $Path
        if ($signature.Status -ne 'NotSigned') {
            throw "Expected an unsigned development artifact, but Authenticode status is $($signature.Status): $Path"
        }
    }
}

function Test-HisingenPeImage(
    [string] $Path,
    [string] $TargetPlatform,
    [long] $MinimumLength = 0
) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return $false
    }
    if ((Get-Item -LiteralPath $Path).Length -lt $MinimumLength) {
        return $false
    }

    $stream = [System.IO.File]::OpenRead($Path)
    try {
        $header = New-Object byte[] 4096
        $count = $stream.Read($header, 0, $header.Length)
        if ($count -lt 64 -or $header[0] -ne 0x4D -or $header[1] -ne 0x5A) {
            return $false
        }

        $pe = [System.BitConverter]::ToInt32($header, 0x3C)
        if ($pe -lt 0 -or $pe + 24 -gt $count) {
            return $false
        }
        if ($header[$pe] -ne 0x50 -or $header[$pe + 1] -ne 0x45 -or
            $header[$pe + 2] -ne 0x00 -or $header[$pe + 3] -ne 0x00) {
            return $false
        }

        $machine = [System.BitConverter]::ToUInt16($header, $pe + 4)
        $expected = if ($TargetPlatform -eq 'ARM64') { 0xAA64 } else { 0x8664 }
        return $machine -eq $expected
    }
    finally {
        $stream.Dispose()
    }
}

function Assert-HisingenPackagePayload(
    [string] $Root,
    [switch] $AllowPackageMetadata,
    [switch] $RuntimeOnly,
    [uri] $AppInstallerUri,
    [ValidateSet('x64', 'ARM64')]
    [string] $Platform = 'x64'
) {
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
        throw "Package payload directory is missing: $Root"
    }

    $rootPath = [System.IO.Path]::GetFullPath($Root)
    $required = @(
        'Hisingen.App.exe',
        'Hisingen.App.dll',
        'Hisingen.App.pri',
        'Microsoft.UI.Xaml.dll',
        'Microsoft.WindowsAppRuntime.dll'
    )
    if (-not $RuntimeOnly) {
        $required += @(
            'AppxManifest.xml',
            'Assets/StoreLogo.png',
            'Assets/Square44x44Logo.png',
            'Assets/Square150x150Logo.png'
        )
    }
    if ($null -ne $AppInstallerUri) {
        Assert-HisingenAppInstallerUri $AppInstallerUri $Platform
        $required += 'app-installer-uri.txt'
    }
    $seen = [System.Collections.Generic.HashSet[string]]::new(
        [System.StringComparer]::OrdinalIgnoreCase)
    $reparseDirectory = Get-ChildItem -LiteralPath $Root -Recurse -Directory -Force |
        Where-Object { ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0 } |
        Select-Object -First 1
    if ($null -ne $reparseDirectory) {
        throw "Package payload cannot contain a reparse directory: $($reparseDirectory.FullName)"
    }
    $files = Get-ChildItem -LiteralPath $Root -Recurse -File -Force
    foreach ($file in $files) {
        if (($file.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Package payload cannot contain a reparse point: $($file.FullName)"
        }

        $relative = $file.FullName.Substring($rootPath.Length).TrimStart(
            [System.IO.Path]::DirectorySeparatorChar,
            [System.IO.Path]::AltDirectorySeparatorChar).Replace('\', '/')
        if ($AllowPackageMetadata -and
            $relative -in @('AppxBlockMap.xml', 'AppxSignature.p7x', '[Content_Types].xml')) {
            continue
        }
        [void] $seen.Add($relative)
        $leaf = [System.IO.Path]::GetFileName($relative)
        $extension = [System.IO.Path]::GetExtension($leaf).ToLowerInvariant()
        $lower = $relative.ToLowerInvariant()

        if ($extension -in @('.pdb', '.pfx', '.p12', '.key', '.pem', '.crt', '.cer', '.snk',
                '.db', '.db-shm', '.db-wal', '.sqlite', '.sqlite3', '.log', '.journal',
                '.pma', '.baf', '.baj') -or
            $lower -match '(^|/)\.env(\.|$)' -or
            $lower -match '(^|/)(ebwebview|webview2)(/|$)|\.webview2/' -or
            $lower -match '(^|/)(secrets?|credentials?|tokens?|privatekeys?)(/|\.|$)' -or
            $leaf.ToLowerInvariant() -match '(^|[.-])(secrets?|credentials?|tokens?|privatekeys?)([.-]|$)') {
            throw "Forbidden diagnostic, browser or secret payload found: $relative"
        }

        $allowed = $false
        if (-not $relative.Contains('/')) {
            $allowed =
                $relative -ieq 'AppxManifest.xml' -or
                $relative -iin @('App.xbf', 'MainWindow.xbf') -or
                $relative -ieq 'Hisingen.App.exe' -or
                ($null -ne $AppInstallerUri -and
                    $relative -ieq 'app-installer-uri.txt') -or
                $relative -ieq 'createdump.exe' -or
                $relative -ieq 'RestartAgent.exe' -or
                $relative -ieq 'Hisingen.App.deps.json' -or
                $relative -ieq 'Hisingen.App.runtimeconfig.json' -or
                $relative -iin @(
                    'Hisingen.App.pri',
                    'Microsoft.UI.pri',
                    'Microsoft.UI.Xaml.Controls.pri',
                    'Microsoft.WindowsAppRuntime.pri'
                ) -or
                ($extension -in @('.dll', '.winmd') -and (
                    $relative -match '^(?:Hisingen|Microsoft|System)\..*\.(?:dll|winmd)$' -or
                    $relative -match '^(?:SQLitePCLRaw)\..*\.dll$' -or
                    $relative -iin @(
                        'clretwrc.dll',
                        'clrgc.dll',
                        'clrgcexp.dll',
                        'clrcompression.dll',
                        'clrjit.dll',
                        'coreclr.dll',
                        'CoreMessagingXP.dll',
                        'dcompi.dll',
                        'dwmcorei.dll',
                        'DwmSceneI.dll',
                        'dbgshim.dll',
                        'e_sqlite3.dll',
                        'hostfxr.dll',
                        'hostpolicy.dll',
                        'marshal.dll',
                        'MRM.dll',
                        'mscordaccore.dll',
                        'mscordbi.dll',
                        'mscorlib.dll',
                        'mscorrc.dll',
                        'msquic.dll',
                        'netstandard.dll',
                        'PushNotificationsLongRunningTask.ProxyStub.dll',
                        'System.dll',
                        'ucrtbase.dll',
                        'vcruntime140.dll',
                        'vcruntime140_1.dll',
                        'WebView2Loader.dll',
                        'WindowsBase.dll',
                        'WinRT.Runtime.dll',
                        'WinUIEdit.dll',
                        'wuceffectsi.dll'
                    ) -or
                    $relative -match '^mscordaccore_.+\.dll$'
                ))
        } elseif (
            $relative -iin @(
                'Assets/Hisingen.ico',
                'Assets/StoreLogo.png',
                'Assets/Square44x44Logo.png',
                'Assets/Square150x150Logo.png',
                'Assets/Cars/polestar_outline.svg',
                'Assets/Cars/Polestar3silhouette.svg',
                'Assets/Cars/Polestar4silhouette.svg',
                'Assets/Tray/charging.ico',
                'Assets/Tray/climate-active.ico',
                'Assets/Tray/fully-charged.ico',
                'Assets/Tray/normal.ico',
                'Assets/Tray/offline.ico',
                'Assets/Tray/plugged-in.ico',
                'Assets/Tray/remote-operation.ico',
                'Assets/Tray/warning.ico',
                'Assets/Tray/Light/charging.ico',
                'Assets/Tray/Light/climate-active.ico',
                'Assets/Tray/Light/fully-charged.ico',
                'Assets/Tray/Light/normal.ico',
                'Assets/Tray/Light/offline.ico',
                'Assets/Tray/Light/plugged-in.ico',
                'Assets/Tray/Light/remote-operation.ico',
                'Assets/Tray/Light/warning.ico',
                'Microsoft.UI.Xaml/Assets/map.html',
                'Microsoft.UI.Xaml/Assets/NoiseAsset_256x256_PNG.png'
            ) -or
            (($relative.StartsWith('Themes/', [StringComparison]::OrdinalIgnoreCase) -or
                $relative.StartsWith('Views/', [StringComparison]::OrdinalIgnoreCase)) -and
                $extension -ceq '.xbf') -or
            $relative -match '^[A-Za-z]{2,3}(?:-[A-Za-z0-9]+)*/[^/]+\.dll\.mui$') {
            $allowed = $true
        }

        if (-not $allowed) {
            throw "Unexpected package payload file: $relative"
        }
    }

    $missing = @($required | Where-Object { -not $seen.Contains($_) })
    if ($missing.Count -ne 0) {
        throw "Package payload is missing required files: $($missing -join ', ')"
    }
    if ($null -ne $AppInstallerUri) {
        $uriFile = Join-Path $Root 'app-installer-uri.txt'
        $actualBytes = [System.IO.File]::ReadAllBytes($uriFile)
        $expectedBytes = [System.Text.UTF8Encoding]::new(
            $false, $true).GetBytes($AppInstallerUri.AbsoluteUri)
        $matches = $actualBytes.Length -eq $expectedBytes.Length
        if ($matches) {
            for ($index = 0; $index -lt $actualBytes.Length; $index++) {
                if ($actualBytes[$index] -ne $expectedBytes[$index]) {
                    $matches = $false
                    break
                }
            }
        }
        if (-not $matches) {
            throw 'The packaged app-installer-uri.txt does not exactly match the validated update channel UTF-8 no-BOM bytes.'
        }
    }

    return @($seen | Sort-Object)
}

function Assert-HisingenPayloadMatch(
    [string] $ExpectedRoot,
    [string] $ActualRoot
) {
    $expected = [System.Collections.Generic.Dictionary[string,string]]::new(
        [System.StringComparer]::OrdinalIgnoreCase)
    $actual = [System.Collections.Generic.Dictionary[string,string]]::new(
        [System.StringComparer]::OrdinalIgnoreCase)

    foreach ($file in Get-ChildItem -LiteralPath $ExpectedRoot -Recurse -File) {
        $relative = $file.FullName.Substring(
            [System.IO.Path]::GetFullPath($ExpectedRoot).Length).TrimStart('\', '/').Replace('\', '/')
        $expected[$relative] = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash
    }
    foreach ($file in Get-ChildItem -LiteralPath $ActualRoot -Recurse -File) {
        $relative = $file.FullName.Substring(
            [System.IO.Path]::GetFullPath($ActualRoot).Length).TrimStart('\', '/').Replace('\', '/')
        if ($relative -in @('AppxBlockMap.xml', 'AppxSignature.p7x', '[Content_Types].xml')) {
            continue
        }
        $actual[$relative] = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash
    }

    $unexpected = @($actual.Keys | Where-Object { -not $expected.ContainsKey($_) })
    $missing = @($expected.Keys | Where-Object { -not $actual.ContainsKey($_) })
    $changed = @($expected.Keys | Where-Object {
            $actual.ContainsKey($_) -and $expected[$_] -cne $actual[$_]
        })
    if ($unexpected.Count + $missing.Count + $changed.Count -ne 0) {
        throw ("Unpacked package differs from the accepted payload. Unexpected: {0}; missing: {1}; changed: {2}" -f
            ($unexpected -join ', '), ($missing -join ', '), ($changed -join ', '))
    }
}

function Assert-HisingenPackageManifest(
    [string] $Path,
    [string] $SourceManifest,
    [string] $Version,
    [string] $Publisher,
    [string] $Platform
) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Package manifest is missing: $Path"
    }
    if (-not (Test-Path -LiteralPath $SourceManifest -PathType Leaf)) {
        throw "Source package manifest is missing: $SourceManifest"
    }

    [xml] $manifest = Get-Content -LiteralPath $Path -Raw
    [xml] $source = Get-Content -LiteralPath $SourceManifest -Raw
    $identity = $manifest.SelectSingleNode("//*[local-name()='Identity']")
    $sourceIdentity = $source.SelectSingleNode("//*[local-name()='Identity']")
    if ($null -eq $identity -or $null -eq $sourceIdentity) {
        throw 'The source or packaged manifest has no Identity declaration.'
    }
    if ($identity.GetAttribute('Name') -cne $sourceIdentity.GetAttribute('Name') -or
        [string]::IsNullOrWhiteSpace($identity.GetAttribute('Name'))) {
        throw 'The packaged identity changed from the source manifest.'
    }
    if ($identity.GetAttribute('Version') -cne $Version) {
        throw "The package version must be '$Version'."
    }
    if ($identity.GetAttribute('Publisher') -cne $Publisher) {
        throw "The package publisher must be '$Publisher'."
    }
    $expectedArchitecture = $Platform.ToLowerInvariant()
    if ($identity.GetAttribute('ProcessorArchitecture').ToLowerInvariant() -cne $expectedArchitecture) {
        throw "The package architecture must be '$expectedArchitecture'."
    }

    $applications = @($manifest.SelectNodes("//*[local-name()='Application']"))
    if ($applications.Count -ne 1 -or
        $applications[0].GetAttribute('Id') -cne 'App' -or
        $applications[0].GetAttribute('Executable') -cne 'Hisingen.App.exe') {
        throw 'The package must contain the single expected Hisingen.App executable.'
    }

    $protocols = @($manifest.SelectNodes("//*[local-name()='Protocol']"))
    $sourceProtocols = @($source.SelectNodes("//*[local-name()='Protocol']"))
    if ($sourceProtocols.Count -ne 1 -or $sourceProtocols[0].GetAttribute('Name') -cne 'hisingen' -or
        $protocols.Count -ne 1 -or $protocols[0].GetAttribute('Name') -cne 'hisingen') {
        throw "The package must declare exactly one 'hisingen' protocol."
    }
    $protocolExecutable = $protocols[0].ParentNode.GetAttribute('Executable')
    if ($protocols[0].ParentNode -eq $null -or
        $protocols[0].ParentNode.GetAttribute('Category') -cne 'windows.protocol' -or
        (-not [string]::IsNullOrWhiteSpace($protocolExecutable) -and
            $protocolExecutable -cne 'Hisingen.App.exe')) {
        throw 'The hisingen protocol declaration is not bound to the package application.'
    }

    $startup = @($manifest.SelectNodes("//*[local-name()='StartupTask']"))
    $sourceStartup = @($source.SelectNodes("//*[local-name()='StartupTask']"))
    if ($sourceStartup.Count -ne 1 -or $startup.Count -ne 1) {
        throw 'The source and packaged manifests must each contain one startup declaration.'
    }
    if ($startup[0].GetAttribute('TaskId') -cne
        $sourceStartup[0].GetAttribute('TaskId') -or
        $startup[0].GetAttribute('Enabled') -cne
            $sourceStartup[0].GetAttribute('Enabled') -or
        $startup[0].GetAttribute('DisplayName') -cne
            $sourceStartup[0].GetAttribute('DisplayName') -or
        $startup[0].ParentNode.GetAttribute('Category') -cne 'windows.startupTask' -or
        $startup[0].ParentNode.GetAttribute('Executable') -cne 'Hisingen.App.exe' -or
        $startup[0].ParentNode.GetAttribute('EntryPoint') -cne
            $sourceStartup[0].ParentNode.GetAttribute('EntryPoint')) {
        throw 'The packaged startup task changed or is not bound to Hisingen.App.exe.'
    }
}

function Assert-HisingenAppInstaller(
    [string] $Path,
    [uri] $AppInstallerUri,
    [string] $PackageName,
    [string] $Identity,
    [string] $Publisher,
    [string] $Version,
    [string] $Platform
) {
    Assert-HisingenAppInstallerUri $AppInstallerUri $Platform
    [xml] $feed = Get-Content -LiteralPath $Path -Raw
    if ($feed.DocumentElement.LocalName -cne 'AppInstaller') {
        throw 'The update descriptor is not an App Installer document.'
    }
    if ($feed.DocumentElement.GetAttribute('Uri') -cne $AppInstallerUri.AbsoluteUri -or
        $feed.DocumentElement.GetAttribute('Version') -cne $Version) {
        throw 'The App Installer descriptor does not use the expected stable URL and version.'
    }

    $main = @($feed.SelectNodes("//*[local-name()='MainPackage']"))
    if ($main.Count -ne 1) {
        throw 'The App Installer descriptor must contain exactly one MainPackage.'
    }
    $expectedPackageUri = [uri]::new($AppInstallerUri, $PackageName).AbsoluteUri
    if ($main[0].GetAttribute('Name') -cne $Identity -or
        $main[0].GetAttribute('Publisher') -cne $Publisher -or
        $main[0].GetAttribute('Version') -cne $Version -or
        $main[0].GetAttribute('ProcessorArchitecture').ToLowerInvariant() -cne
            $Platform.ToLowerInvariant() -or
        $main[0].GetAttribute('Uri') -cne $expectedPackageUri) {
        throw 'The App Installer MainPackage does not bind the immutable package and identity.'
    }
    $checks = @($feed.SelectNodes("//*[local-name()='OnLaunch']"))
    if ($checks.Count -ne 1 -or [int]$checks[0].GetAttribute('HoursBetweenUpdateChecks') -le 0) {
        throw 'The App Installer descriptor has no positive on-launch update interval.'
    }
}

function Assert-HisingenSingleFileManifest(
    [string] $Path,
    [string] $Workspace,
    [string] $WindowsSdkVersion
) {
    $manifestTool = Resolve-HisingenWindowsSdkTool 'mt' $WindowsSdkVersion
    $manifestPath = Join-Path $Workspace 'embedded.manifest'
    & $manifestTool -nologo "-inputresource:$Path" "-out:$manifestPath"
    if ($LASTEXITCODE -ne 0) {
        throw "Could not inspect the embedded Windows manifest in $Path."
    }

    [xml] $manifest = Get-Content -LiteralPath $manifestPath -Raw
    $fileNodes = @($manifest.SelectNodes("//*[local-name()='file']"))
    $redirectDirectory = '%MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY%'
    foreach ($required in @(
            'CoreMessagingXP.dll',
            'Microsoft.WindowsAppRuntime.dll',
            'Microsoft.ui.xaml.dll')) {
        $entry = @($fileNodes | Where-Object {
                [string]::Equals($_.GetAttribute('name'), $required,
                    [System.StringComparison]::OrdinalIgnoreCase)
            }) | Select-Object -First 1
        $expected = $redirectDirectory + $required
        if ($null -eq $entry -or -not [string]::Equals(
                $entry.GetAttribute('loadFrom'), $expected,
                [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "$Path has no single-file WinUI redirect for $required."
        }
    }
}

function Invoke-HisingenLaunchSmokeTest(
    [string] $Path,
    [string] $Workspace,
    [int] $DurationSeconds = 15
) {
    $process = $null
    $previousLocalAppData = $env:LOCALAPPDATA
    try {
        $env:LOCALAPPDATA = Join-Path $Workspace 'smoke-localappdata'
        New-Item -ItemType Directory -Path $env:LOCALAPPDATA -Force | Out-Null
        $process = Start-Process -FilePath $Path -PassThru
        if ($process.WaitForExit($DurationSeconds * 1000)) {
            throw "$(Split-Path -Leaf $Path) exited during the launch smoke test with code $($process.ExitCode)."
        }

        $log = Join-Path $env:LOCALAPPDATA 'Hisingen\Logs\hisingen.log'
        if (Test-Path -LiteralPath $log -PathType Leaf) {
            $startupLog = Get-Content -LiteralPath $log -Raw
            if ($startupLog -match '(?m)^.*Hisingen startup: (?:resources|window|window-fallback|recovery-window): .*' -or
                $startupLog -match 'XamlParseException') {
                throw "$(Split-Path -Leaf $Path) entered the startup recovery path during the launch smoke test."
            }
        }

        Write-Host "Launch smoke test passed; $(Split-Path -Leaf $Path) stayed running."
    }
    finally {
        $env:LOCALAPPDATA = $previousLocalAppData
        if ($null -ne $process) {
            $process.Refresh()
            if (-not $process.HasExited) {
                Stop-Process -Id $process.Id -Force
                [void] $process.WaitForExit(5000)
            }
            $process.Dispose()
        }
    }
}

function Invoke-HisingenCliExitSmokeTest(
    [string] $Path,
    [string] $Workspace,
    [int] $TimeoutSeconds = 30
) {
    $process = $null
    $previousLocalAppData = $env:LOCALAPPDATA
    $stdout = Join-Path $Workspace 'smoke-help.stdout.txt'
    $stderr = Join-Path $Workspace 'smoke-help.stderr.txt'
    try {
        $env:LOCALAPPDATA = Join-Path $Workspace 'smoke-cli-localappdata'
        New-Item -ItemType Directory -Path $env:LOCALAPPDATA -Force | Out-Null
        $process = Start-Process -FilePath $Path -ArgumentList @('cli', 'help') `
            -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            throw "$(Split-Path -Leaf $Path) did not exit after the help smoke test."
        }
        if ($process.ExitCode -notin @(0, 5)) {
            throw "The help smoke test exited with unexpected code $($process.ExitCode)."
        }
        $stdoutText = if (Test-Path -LiteralPath $stdout -PathType Leaf) {
            Get-Content -LiteralPath $stdout -Raw
        } else {
            ''
        }
        $stderrText = if (Test-Path -LiteralPath $stderr -PathType Leaf) {
            Get-Content -LiteralPath $stderr -Raw
        } else {
            ''
        }
        if ($process.ExitCode -eq 0 -and $stdoutText -notmatch 'Usage:\s+hisingen\s+cli') {
            throw 'The successful help smoke test did not return the CLI usage text.'
        }
        if ($process.ExitCode -eq 5 -and $stderrText -notmatch 'No vehicle is selected\.') {
            throw 'The no-vehicle help smoke test did not return its clean refusal.'
        }
        Write-Host "Help smoke test passed with clean exit code $($process.ExitCode)."
    }
    finally {
        $env:LOCALAPPDATA = $previousLocalAppData
        if ($null -ne $process) {
            $process.Refresh()
            if (-not $process.HasExited) {
                Stop-Process -Id $process.Id -Force
                [void] $process.WaitForExit(5000)
            }
            $process.Dispose()
        }
    }
}
