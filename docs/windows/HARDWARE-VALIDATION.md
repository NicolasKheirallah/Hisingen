# Windows hardware validation

Hosted compilation is not hardware acceptance. In particular, an ARM64 cross-build on
`windows-2025` must never be described as ARM64 runtime support.

## Release policy

The release allowlist accepts x64 only. `Scripts/release-support.py` rejects every ARM64 executable,
MSIX or descriptor. Removing that block requires all of the following:

1. A reviewable policy change that names the ARM64 artifact and update channel.
2. A successful Windows CI aggregate on the exact source SHA.
3. Fresh real-hardware evidence for the same executable or package hash.
4. Signed-package install, upgrade, downgrade refusal, launch and uninstall checks.
5. A final review that updates the public architecture claims and the winget/Store inputs.

## Evidence record

Record one row per target and architecture. Do not include tokens, VINs, account data or certificate
material.

| Field | Required value |
| --- | --- |
| Source SHA and tag | Exact commit and release version. |
| Artifact | Filename and SHA-256 from the final release checkpoint. |
| PE/package architecture | `x64` or `ARM64`, obtained from static validation and OS/package inspection. |
| Device | Physical machine model, CPU, Windows version/build and patch level. |
| Signing | Publisher, `signtool`/trust result and timestamp status, or explicitly unsigned development artifact. |
| Install | Clean install result, Start menu entry, package identity and installed architecture. |
| Launch | First ready result, normal tray/compact behavior and clean quit; include Explorer recovery. |
| Protocol/startup | `hisingen://` activation and the packaged startup task, including denial/unavailable states. |
| Accessibility | Narrator, keyboard-only paths, 100/125/150/200 percent scaling and mixed monitors. |
| Upgrade | Install the previous release, upgrade to this package, preserve local app data and verify the new version. |
| Rollback | Confirm downgrade refusal for App Installer and exercise the documented greater-version known-good replacement. |
| Uninstall | Remove the package, stop startup/activation behavior and report any retained user data policy. |
| Logs | Date, operator, command transcript and bounded diagnostic files with no credentials. |

At least one result must come from a physical ARM64 device before an ARM64 release asset is enabled.
For x64, record production install and update results from physical or managed Windows 11 hardware;
the hosted smoke result alone proves only CI execution.
