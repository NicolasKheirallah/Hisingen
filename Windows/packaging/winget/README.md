# winget manifest (development template only)

This directory holds a **development template** for a future `winget` manifest. It is not a
publishable manifest and must not be submitted to `winget-pkgs`. Conditional signed x64 MSIX
generation now exists, but a real publisher identity, trusted certificate, hosted feed or stable
download, clean install/update evidence and the final distribution decision are still external
prerequisites. ARM64 is explicitly blocked from release until physical-hardware evidence exists.

Nothing here is a real identity or a real download. `Publisher`, `PackageIdentifier`, all URLs and
`InstallerSha256` are placeholders, and `PackageVersion` uses the permitted `0.0.0` placeholder.
Do not invent or copy a hash. `winget validate` **is expected to fail** until the real installer
values below exist, and that failure is the point of the template.

## Files

| File | Purpose |
| --- | --- |
| `Hisingen.development.installer.yaml` | Shape-only installer manifest, clearly labelled as development. Rename it to `<Publisher>.<Product>.installer.yaml` when the identity is known. |
| `README.md` | This field checklist and the steps that unblock publication. |

## Fields that can be drafted today

| Field | Value | Source |
| --- | --- | --- |
| `PackageName` | `Hisingen` | `DisplayName` in [../AppxManifest.xml](../AppxManifest.xml). |
| `ShortDescription` | `Hisingen vehicle companion for Windows` | `Description` in [../AppxManifest.xml](../AppxManifest.xml). |
| `License` | `MIT` | Root [LICENSE](../../../LICENSE). |
| `PackageLocale` | `en-US` | One of the 15 resources declared in the app manifest. |
| `InstallerType` | `msix` | Conditional signed package format. The default release executable is not an MSIX. |
| `ManifestType` / `ManifestVersion` | `installer` / `1.10.0` | Manifest format. Confirm the current schema with `winget-pkgs` at submission time. |

## Fields that cannot be drafted yet

| Field | Placeholder | What unblocks it |
| --- | --- | --- |
| `PackageIdentifier` | `TBD` | The reserved `<Publisher>.<Product>` identity from the selected channel. |
| `Publisher` | `TBD` | The subject of the real signing certificate, not the `CN=Hisingen Development` development value. |
| `PackageVersion` | `0.0.0` | The version of the signed installer actually published. |
| `PublisherUrl`, `PackageUrl`, `LicenseUrl` | `TBD` | Public URLs that exist and are stable at submission time. |
| `InstallerUrl` | `TBD` | The hosted HTTPS location of the immutable signed MSIX, after identity and distribution approval. |
| `InstallerSha256` | `TBD` | Compute `Get-FileHash -Algorithm SHA256` on the published file; never hand-write it. |

The template lists only x64. Add ARM64 only after the release allowlist is deliberately changed and
the signed ARM64 package has passed install, upgrade and uninstall checks on physical ARM64
hardware. Record that evidence with the package SHA and source commit.

## When the release infrastructure is real

1. Choose the distribution path. A Store listing is submitted only after Microsoft Store is
   selected; the [Store listing checklist](../store/listing.md) then applies. For an App Installer
   channel, keep the stable descriptor separate from the immutable versioned package URL.
2. Publish the signed MSIX at a stable URL and record its real SHA-256 with `Get-FileHash`.
3. Replace every `TBD` and the `0.0.0` version, keeping the identifier and publisher exactly as
   they appear in the signed package.
4. Run `winget validate` on the manifest and install it on a clean machine with `winget
   install`, then check upgrade, rollback/downgrade refusal and uninstall. A failing validate with
   placeholder values is expected; a failing validate after replacement is not.
5. Open the pull request against `winget-pkgs` with the renamed manifest and the repository's
   verification evidence.

See the [Windows development README](../../README.md) for how the development build and release
executable differ from a signed MSIX.
