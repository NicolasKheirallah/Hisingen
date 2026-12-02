# Windows release runbook

Windows release publication is part of the main Release transaction, but it has separate evidence
gates. A successful build of `Hisingen-win-x64.exe` is not a substitute for Windows CI.

## Shipped, conditional and blocked

| Surface | State in this branch |
| --- | --- |
| x64 standalone EXE | Implemented as an exact-source checkpoint and release dependency. It is unsigned when `WINDOWS_RELEASE_SIGNING` is absent or `unsigned`. |
| Windows CI proof | Required: the newest `windows-required` check on the tagged commit must be successful. Missing, failed, cancelled, skipped or stale results stop Release. |
| x64 SBOM | Generated from the locked NuGet restore, bound to the source SHA and included in the Windows checkpoint and release assets. |
| Signed Authenticode EXE | Conditional. `WINDOWS_RELEASE_SIGNING=required` selects a configured production certificate and timestamp service. |
| Signed x64 MSIX and App Installer | Conditional on the same signing control plus a real publisher and stable HTTPS descriptor URL. |
| Feed deployment and update-channel test | External infrastructure prerequisite. The workflow creates and validates the descriptor bytes; it does not claim a remote feed has been deployed or exercised. |
| ARM64 release artifact | Blocked. CI cross-builds ARM64, but release asset naming rejects it until the hardware evidence process is complete. |
| winget / Store | Planning templates only; no real submission is represented. |

## Required sequence

1. The tagged commit runs Windows CI through `Windows/scripts/validate-ci.ps1`. That path performs
   locked restores and NuGet audit for x64 and ARM64, formatting, deterministic x64 tests, x64 and
   ARM64 builds, PE/manifest/smoke checks and SBOM generation.
2. `windows-required` succeeds only when that complete job succeeds. Release queries the check runs
   API for the exact tagged SHA and fails if this aggregate is absent or its newest result is not
   green.
3. Auto Release first decides whether the commit needs release preparation or publication. A
   macOS-only commit can prepare the next release without waiting for a Windows workflow that the
   path filter correctly skipped. Tagging and release resume wait, for a bounded 40 minutes, for
   the same exact SHA to have complete macOS and Windows proof. The wait distinguishes an in-flight
   Windows workflow (`pending`) from a definitive failure or missing aggregate, and rechecks `main`
   afterward before tagging or dispatching Release.
4. Release checks out the SHA produced by `release-support.py validate`; it does not build the tag
   name or a later branch state.
5. `windows-build` repeats the shared validation entry point with no signing material. In
   `required` mode it prepares only an unsigned MSIX and descriptor, then checkpoints every
   pre-sign byte. The staged package carries `app-installer-uri.txt` containing the exact validated
   HTTPS descriptor URL, and unpack verification refuses a missing, insecure or mismatched value.
6. A separate short `windows-sign` job restores and verifies that checkpoint before importing the
   PFX. It signs the EXE/MSIX, verifies trust and timestamps, checkpoints the final exact bytes and
   removes the certificate and private key in an always-run cleanup. It runs no `dotnet` build,
   package build or application smoke.
7. In default `unsigned` mode, only the standalone x64 artifact is published as a downloadable
   binary. In `required` mode, the signed package and stable descriptor join it.
8. `stage-windows` first verifies the restored notarized `release-manifest.json`, its exact macOS
   asset/feed set, tag and two-line checksums. Only then does it regenerate `SHA256SUMS`, reject an
   ARM64 asset or one-sided MSIX/feed pair and extend the manifest.
9. `publication-ci-proof` runs after the final notarized and Windows checkpoints exist and requires
   the complete exact-SHA macOS and Windows check set. `publish` also repeats that proof immediately
   before any release API mutation, so Release-local tests can never substitute for hosted CI proof.
10. Publish uploads the exact manifest set, downloads it back and compares every hash before making
    the draft public.

## Production signing configuration

Set the release environment repository variable `WINDOWS_RELEASE_SIGNING` to exactly one of:

- `unsigned` or unset: explicit unsigned standalone x64 mode. No MSIX or App Installer asset is
  produced.
- `required`: fail closed unless every input below is present and valid.

Required mode uses these environment-scoped values:

| Value | Source | Purpose |
| --- | --- | --- |
| `WINDOWS_CODE_SIGNING_PFX_BASE64` | Secret | In-memory PFX import; never written to the checkout. |
| `WINDOWS_CODE_SIGNING_PASSWORD` | Secret | In-memory certificate unlock; never logged. |
| `WINDOWS_SIGNING_PUBLISHER` | Variable | Must match the certificate subject and package publisher exactly. |
| `WINDOWS_SIGNING_TIMESTAMP_URL` | Variable | Absolute HTTPS RFC 3161 timestamp endpoint. |
| `WINDOWS_APPINSTALLER_URL` | Variable | Stable HTTPS URL ending in `Hisingen-win-x64.appinstaller`. |

The package's certificate must already be trusted by the release verification environment and
clients. `signtool verify /pa /all /v` must pass, and Authenticode files must have a trusted
timestamp. The always-run cleanup removes the imported certificate and its CNG private key after
upload preparation. A failed private-key deletion fails the signing job rather than claiming a
completed cleanup.

## App Installer channel

Windows package versions come from the same `Resources/Info.plist`
`CFBundleShortVersionString` used by macOS. For version `X.Y.Z`, the release package is
`Hisingen-win-x64-X.Y.Z.0.msix`; stale explicit versions and mismatched tags fail before publishing.
The package name is immutable and must never be overwritten with different bytes. The descriptor
keeps the stable name and URL
`Hisingen-win-x64.appinstaller`; its MainPackage points to the immutable package URL beside it.
The descriptor URL must be HTTPS on the default port and contain the exact architecture segment
(`/x64/`, or `/arm64/` for an ARM64 target). The package embeds `app-installer-uri.txt` as exact
UTF-8 without a BOM; packaging compares the raw bytes before and after MakeAppx and refuses missing,
BOM, custom-port or wrong-architecture values.

Upload and verify the versioned package before replacing the descriptor. Do not move the package
after publishing the descriptor. The release code validates the XML in the artifact, but deployment
of the two files to the configured HTTPS host, TLS/content-type behavior and an install/update on a
clean Windows machine remain operator evidence, not a repository test claim.

Rollback is a forward operation. Keep every immutable MSIX available. Correct a bad channel by
publishing a greater package version built from known-good code and then updating the same stable
descriptor. Do not overwrite a published MSIX or try to make the descriptor advertise a lower
version. Record the bad and replacement source SHAs, package hashes, feed bytes and test result.

## Retry and incident handling

- If `windows-ci-proof` fails, complete or rerun Windows CI for the tagged commit. Do not bypass it
  by rerunning only `windows-build`.
- Re-run failed jobs so the successful macOS checkpoints remain in place. The Windows checkpoint
  rejects changed executable, SBOM, package or feed bytes.
- If signing fails, fix or replace the external certificate/timestamp configuration and rerun
  `windows-sign`; retain the verified pre-sign checkpoint instead of rebuilding app inputs during a
  key-bearing job. Do not remove the `required` guard to turn a failed production attempt into an
  unverified unsigned publish.
- If remote feed publication is incomplete, leave the previous stable descriptor in place. The
  versioned package may remain available, but it is not the active channel.
- If the final release draft contains an unexpected file, publication stops. Remove nothing by hand
  without regenerating and hash-verifying the complete transaction.

## External blockers and required evidence

No production certificate, trusted timestamp service, feed host, Partner Center identity or real
ARM64 device was supplied for repository validation. Therefore this branch does not claim a live
signature, install, update, rollback or ARM64 runtime result. Capture those results using
[HARDWARE-VALIDATION.md](HARDWARE-VALIDATION.md), plus independent operator evidence for the
configured HTTPS feed.
