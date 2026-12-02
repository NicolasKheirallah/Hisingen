# Hisingen for Windows development

After setup, Hisingen starts in the notification area. If the icon is in the overflow, use the taskbar's hidden icons button to find it. Select the icon to open the compact window. The icon menu can open the expanded window or Settings, refresh the reading, and quit. With a selected vehicle, it also offers vehicle controls. Choosing an enabled control opens the expanded window so you can see the result. In **Settings → Tray**, choose and order up to six compact-panel cards; controls the selected car does not support stay hidden. Closing the expanded window returns the app to the notification area while the icon is available.

The Windows port is under development. See [the parity matrix](../docs/windows/FEATURE-PARITY.md).

For keyboard or screen reader access, press **Win+B** to reach the notification area and activate the Hisingen icon. If the icon is hidden, open the notification overflow first. In the compact panel, tab to **Quick Controls**. The menu exposes refresh, vehicle controls, schedules, software and charge location actions according to the selected vehicle. Unavailable actions include a reason that assistive technology can read. Saving a location opens a name field and does not send anything until you select **Save**.

## Polestar remote controls

With a Polestar signed in and selected, open **Settings → Features → Remote Controls**. Turn on **Allow remote commands**, confirm the change, then choose **Authorize account…** and sign in with the same Polestar account. The app refreshes the commands the selected car reports it supports. Windows Hello verifies owner confirmation where required. If a command may have reached the car, check the car before trying again.

When the car exposes a reading that can prove a command, Hisingen checks after a short delay and
polls until that reading shows the requested state or the five-minute confirmation window closes.
Commands without a proving reading stop at the car service's acknowledgement.

If controls are unavailable, check the status in **Remote Controls**. It distinguishes missing account authorization from a failed capability check. If the check failed, use **Refresh** in the app or tray to try again.

For Volvo, select the car and use the same Settings action. Finish authorization in your browser and paste the Volvo callback URL into Hisingen. Volvo must grant the scopes advertised for that car before Windows enables its commands. The app registration may need Volvo approval for restricted scopes such as locking and unlocking.

Open **Settings → Features → Vehicle Capability Matrix** to see the selected car’s reported readings, advertised support, and discovered commands. The CSV export includes every row and omits vehicle and account identifiers.

## Build and test

Use Windows 11, PowerShell, Git, Python and the .NET SDK pinned in [global.json](global.json) (11.0.100). The projects still target .NET 10. Run these commands from `Windows` in the Git checkout.

```powershell
python scripts/sync-shell-resources.py --check
./scripts/validate-ci.ps1 -Unsigned
```

That entry point is shared by Windows CI and Release. It runs the payload negative tests, a locked
restore and NuGet audit, formatting, the x64 Release build and contract suites, the x64 single-file
smoke checks, a locked ARM64 build and SPDX SBOM generation. It deliberately uses fixture
configuration, so ignored provider files and production credentials cannot enter release payloads.

The PowerShell build lane takes an exclusive lock in the Git common directory. It is shared by native Windows worktrees. Use `-WaitSeconds 1800` to queue a command. Run the existing `Scripts/build-lane.sh` for macOS builds.

The fixtures in `Shared/Fixtures` are sanitized cross-platform inputs, never application data. The test project copies them into its output. The macOS Swift Testing suite loads the same fixture from the checkout.

## Artifact status

```powershell
./scripts/publish-development.ps1 -Platform x64
```

The development script writes three explicitly unsigned development artifacts under
`Windows/artifacts`, each with a SHA-256 sidecar: a self-contained
`Hisingen-<rid>-development.zip`, a standalone `Hisingen-<rid>.exe` and an
`Hisingen-<rid>-<version>.msix`. The ZIP and MSIX payload checks reject PDBs, browser profile data,
secret-like files and unlisted content.

Every Windows publish resolves its version from `Resources/Info.plist`, the same
`CFBundleShortVersionString` used by macOS. A macOS version of `X.Y.Z` becomes the Windows assembly,
file and MSIX version `X.Y.Z.0`; an explicit stale `-Version` or release tag is rejected instead of
producing a mismatched artifact.

| Channel | Current implementation | Release claim |
| --- | --- | --- |
| x64 standalone EXE | Release artifact with exact-tag checkpoint and SBOM. | Required for the current release transaction; unsigned unless release signing is explicitly configured. |
| x64 MSIX + App Installer | Signed, versioned package and stable descriptor are implemented. | Conditional on a real certificate, publisher, timestamp service and stable HTTPS feed. No live feed is claimed here. |
| ARM64 | Locked x64-host cross-build; optional local package. | Compile-only. Publication is explicitly blocked until real-hardware evidence is recorded. |
| winget / Store | Placeholder documents. | Not submitted and not publishable with placeholder identity, URL or hash. |

The single-file publish uses isolated MSBuild intermediates, checks the PE machine type and embedded
WinUI activation manifest, runs `cli help` to a bounded clean exit and then keeps a normal launch
running for 15 seconds. Cross-architecture publication is never inferred from compilation.

## Standalone release EXE

```powershell
./scripts/publish-release.ps1 -NoCheckpoint -Platform x64 -Unsigned
```

The direct local command above is explicitly unsigned and uses the current macOS release version
without creating a release checkpoint. A tagged production release uses the shared validation entry
point, produces `Hisingen-win-x64.exe`, generates an SPDX dependency inventory and binds every byte
to the exact source SHA in `windows-checkpoint.json`. Publication cannot proceed unless the
`windows-required` check passed on that exact commit. A successful repeat of the release build does
not replace an absent or stale Windows CI result. Auto Release also waits on the combined macOS and
Windows proof and rechecks `main` before tagging.

The standalone file has no Start menu entry, updater or registered `hisingen://` protocol handler.
In the default release mode it is unsigned. In configured production signing mode, Authenticode
adds a trusted, timestamped signature, but the file remains a standalone executable rather than an
installed package.

## Signed MSIX and App Installer

For an unsigned development package:

```powershell
./scripts/package-msix.ps1 -Unsigned
```

For production-capable local packaging, provide a current-user certificate store thumbprint, the
certificate's exact publisher subject, an HTTPS timestamp service and the stable architecture-specific
descriptor URL:

```powershell
./scripts/package-msix.ps1 -Release `
    -Publisher 'CN=Your production publisher' `
    -SigningCertificateThumbprint <thumbprint> `
    -TimestampUri 'https://timestamp.example.invalid/sha256' `
    -AppInstallerUri 'https://updates.example.invalid/hisingen/x64/Hisingen-win-x64.appinstaller'
```

The package name remains immutable and versioned. The descriptor name remains
`Hisingen-win-x64.appinstaller`, while its MainPackage points to that versioned file. The packaging
step verifies the identity, publisher, version, architecture, `hisingen://` activation, startup task,
exact payload, signature and trust. The configured URL must use HTTPS port 443 and contain the
exact target segment (`/x64/` or `/arm64/`). The staged package embeds that absolute URL in
`app-installer-uri.txt` as exact UTF-8/no-BOM bytes, verified before and after packing. An unlisted
payload, PDB, secret-like file, WebView profile, BOM, custom port or wrong architecture is a failure.

Production signing is opt-in in Release through `WINDOWS_RELEASE_SIGNING=required`. It requires the
PFX base64 and password secrets, publisher/timestamp/App Installer repository variables and fails
closed on any missing value. Build/test/package preparation runs first without any PFX reference.
A separate signing-only job verifies the pre-sign checkpoint, imports the certificate, signs and
verifies the exact final EXE/MSIX bytes, checkpoints them and deletes both the store entry and CNG
private key in an always-run cleanup. The PFX is never accepted from `.env.secrets`. No live
signing or feed infrastructure is tested by this repository alone; see
[the Windows release runbook](../docs/windows/RELEASES.md).

To start Hisingen when you sign in, turn on **Settings → General → Launch at sign-in**.
The installed app uses Windows Startup Apps, where you can also turn it off. If you're
switching from the standalone EXE, turn off its launch-at-sign-in setting before enabling
the installed app's setting to avoid starting both copies.

## Distribution templates

Development-only drafts for the future `winget` manifest and Microsoft Store listing live in
[`packaging/winget/README.md`](packaging/winget/README.md) and
[`packaging/store/listing.md`](packaging/store/listing.md). They are planning templates, not
submissions: they depend on a real publisher, hosted signed package/channel and a finalized
distribution choice, and carry no real identity, URL, hash, logo or screenshot. `winget validate`
is expected to fail until real installer values exist.
