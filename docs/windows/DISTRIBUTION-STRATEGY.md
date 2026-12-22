# Windows distribution strategy

Hisingen for Windows is released as a standalone x64 executable. A signed MSIX package with App Installer is added when the production signing inputs are configured. Both are built from the same source.

| Artifact | Published | Notes |
| --- | --- | --- |
| `Hisingen-win-x64.exe` | Always | Unsigned, unless `WINDOWS_RELEASE_SIGNING=required` |
| x64 MSIX and `Hisingen-win-x64.appinstaller` | Only with `WINDOWS_RELEASE_SIGNING=required` | Not built in unsigned mode, so an incomplete signing run cannot publish an untrusted package |
| ARM64 | No | CI builds it. Publication needs evidence from physical hardware. |
| winget, Microsoft Store | No | Only planning templates exist |

## What depends on the package

Protocol activation, launch at sign-in, activation from notifications and App Installer updates need package identity, so they work only in the MSIX version. The standalone version reports notifications as unavailable and works without these.

## Not verified

The repository has no production certificate, timestamp service, feed host or Partner Center identity. A real signature, an installation or update on a clean PC, the functions that need package identity, and ARM64 at runtime are therefore untested. Record that evidence in [Hardware validation](HARDWARE-VALIDATION.md).

## Commands

| Task | Script |
| --- | --- |
| Validate | `Windows/scripts/validate-ci.ps1` |
| Build the MSIX | `Windows/scripts/package-msix.ps1` |
| Publish | See the [Windows release runbook](RELEASES.md) |
