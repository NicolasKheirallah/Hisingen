# Windows distribution strategy

Windows ships through **one strategy**: the **standalone unsigned x64 build** is the default and
always-available artifact. **Signed MSIX with App Installer** is an additional, conditional
strategy that is enabled only when production signing inputs are complete.

This decision is deliberate so local builds, CI and unsigned releases all share one source and
one testable channel. No client code distinguishes between the two at runtime beyond package
identity.

## Chosen strategy

1. **Always:** `Hisingen-win-x64-<version>.exe`, an unsigned (or Authenticode-signed in required
   mode) standalone x64 PE. This is the asset `publish-distribution.ps1` uploads in every mode.
2. **Conditionally, in `WINDOWS_RELEASE_SIGNING=required` mode only:** a signed x64 MSIX plus its
   `Hisingen-win-x64.appinstaller` descriptor. The MSIX is not produced in unsigned mode, so a
   failed or partial signing attempt cannot accidentally create an untrusted channel package.

## What this build is and is not

- Packaged identity is only available for the MSIX install. Protocol activation, Start-on-login
  StartupTask, notification activation and App Installer update checks require the packaged identity.
- The standalone build still reports notification registration as unavailable and stays usable
  without those entry points.
- ARM64 builds cross-compile in CI but are not release assets until hardware evidence exists.
- winget and Microsoft Store submissions are planning templates only; no real submission is
  represented anywhere in this branch.

## Not signed or tested in this branch

- No production certificate, trusted timestamp service, HTTPS feed host or Partner Center
  identity was supplied for repository validation.
- Therefore this branch does **not** claim a live Authenticode signature, an install or update
  on a clean Windows machine, a protocol activation through the MSIX, a Start-task round trip,
  notification activation from a packaged build, or an ARM64 runtime result.
- Those remain operator evidence and are tracked in `HARDWARE-VALIDATION.md` and the release
  runbook (`RELEASES.md`).

## Entry points

- Build: `make build` (x64), see `docs/operations/build.md`.
- Validate: `Windows/scripts/validate-ci.ps1`.
- Package (MSIX, when signed): `Windows/scripts/package-msix.ps1`.
- Release detail: `docs/windows/RELEASES.md`.
