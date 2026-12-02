# Windows verification

Port deterministic Swift behavior cases before enabling corresponding Windows features. Share sanitized payloads and calculation vectors across platform test harnesses. Classify whether evidence is source review, compilation, automated contract result, live fixture integration, manual runtime or production verification.

| Surface | Gate |
| --- | --- |
| Domain | Cover missing or stale data, precision, time-zone and DST boundaries, provenance, provider limits and command state transitions. Compare identical input and output on both platforms. |
| SQLite | Test historical migrations with canonical schema and old database fixtures, concurrent writes, rollback, corrupted and future database handling, retention, erase barriers and per-vehicle isolation. |
| Providers | Use fake transports and source fixtures for Polestar HTTP, GraphQL, gRPC trailers, streaming recovery and the Data Portal, Volvo scope/auth and BEV/PHEV/ICE data, charger sessions, Tibber/Perific and Home Assistant. Write operations use fakes in normal validation. |
| Authorization | Validate one-time callbacks, account switches, token rotation, concurrent refresh, untrusted activation, no replay, no sensitive logging and no unauthorized command dispatch. |
| Native UI | Exercise the real binary with Windows UI Automation and Narrator. Cover onboarding, layout, interaction, error/empty/loading/offline/partial states, Explorer restart and resume. Verify 100%, 125%, 150% and 200%, mixed monitors, text scaling, high contrast, reduced motion and all locales. |
| Packaging | Compare an unpacked MSIX byte-for-byte with the accepted allowlisted payload. Verify identity, version, publisher, x64/ARM64 PE machine type, protocol/startup declarations, signature and trust. Reject PDBs, browser state and secret-like files. |
| Release | Require a newest green `windows-required` check on the tagged SHA, then run the same locked validation entry point again. Verify checkpoint hashes, the SPDX SBOM, optional MSIX/feed pairing and the final downloaded GitHub release set. |
| Smoke | Check the PE architecture and embedded WinUI redirects, run the help/CLI path to a bounded clean exit, and keep a normal launch alive for 15 seconds. These checks do not replace install, accessibility or update-channel tests. |
| Hardware | Exercise install, launch, upgrade, downgrade refusal, data retention and uninstall with trusted artifacts. Run ARM64 on physical ARM64 hardware before changing the publication allowlist. |
| Performance | Measure first ready frame, warm panel opening, idle CPU/network and memory, history queries, UI responsiveness and a 24-hour soak using documented hardware and dataset. Targets are 2 s cold, 150 ms warm, 0.5% CPU, 100 MB idle, 200 MB active and 100 ms common history query. |

Use the Windows build lane for compiler-driven commands. Use the existing POSIX build lane and Xcode pin for Swift regression and cross-platform test execution. Keep Windows CI independent of the existing macOS required checks. Test credentials, live provider validation and production signing are release-gated.

Negative structural coverage runs `Windows/scripts/test-publish-validation.ps1`: PDBs, browser
profiles, unexpected files, wrong PE architecture, manifest drift, changed unpacked bytes and a
non-immutable App Installer URL are all refusal cases. The release regression suite additionally
rejects missing/stale Windows CI proof, missing SBOMs, one-sided package/feed assets and ARM64
release artifacts.

See [RELEASES.md](RELEASES.md) for signing/feed prerequisites and
[HARDWARE-VALIDATION.md](HARDWARE-VALIDATION.md) for real-hardware evidence.
