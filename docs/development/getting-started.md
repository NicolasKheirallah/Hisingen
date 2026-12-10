# Getting Started

## Requirements

macOS 15 Sequoia or later, and full Xcode with Swift 6.0+ (CI pins the version in `.github/ci-toolchain.json`; Command Line Tools alone cannot build the widget or App Intents metadata) (`Package.swift` declares `swift-tools-version:6.0`, `.macOS(.v15)`, and builds in the Swift 6 language mode). Every package dependency in `Package.swift` is pinned to an exact version: Sparkle for updates, grpc-swift for the Polestar stream, and the SwiftNIO packages beneath it. Everything else is a system framework or hand-written.

## Clone, build, test, run

```bash
git clone https://github.com/NicolasKheirallah/hisingen.git
cd hisingen
make doctor   # verifies your toolchain is internally consistent
make test     # runs the deterministic fixture suite (Live suites excluded)
make app      # builds releases/Hisingen.app with your signing identity
open releases/Hisingen.app
```

`make doctor` runs `Scripts/doctor.sh`: resolves the active `xcode-select` developer directory, prints `swiftc --version`/SDK path, and does a `swift package dump-package` smoke test in an isolated module-cache directory to catch a mismatched compiler/SDK/SwiftPM combination early, with a clear error message if that fails.

`make app` signs with the identity `Scripts/signing-identity.sh` finds: a stable local developer certificate when one is installed (provisioned by `make setup-cert`), so Keychain and Accessibility permission survive rebuilds. Without an identity it falls back to an **ad-hoc-signed local build**, whose identity changes on every rebuild and can cause macOS to re-prompt for Keychain access or Accessibility permission (needed for the global hotkey); that is expected for local development, not a bug. Release builds sign with Developer ID and notarize; see [operations/releases.md](../operations/releases.md).

## Faster iteration: `swift run`

```bash
make run     # builds, signs the debug binary with your signing identity, and runs it
```

Runs unbundled: no `.app` wrapper and no launch-at-login registration. `Scripts/run-signed.sh` signs the binary with the identifier `io.kheirallah.hisingen` and the identity from `Scripts/signing-identity.sh`, so it has the same designated requirement as the shipped app and macOS does not ask for the Keychain password after each rebuild; with no identity installed it runs ad-hoc and says so. Plain `swift run` skips the signing step and brings those prompts back. Good for quick iteration on logic that doesn't depend on being a proper bundle (note: `Notifier` disables itself entirely when `Bundle.main.bundleURL.pathExtension != "app"`; see [architecture/technical-debt.md](../architecture/technical-debt.md) and [domain/notifications.md](../domain/notifications.md), so notification behavior can't be exercised via `swift run`, only via `make app`).

## Running a subset of tests

```bash
swift test --disable-xctest --enable-swift-testing --filter VehicleCapabilityTests
```

`Scripts/test.sh` forwards any extra arguments transparently, including `--filter`, so run it directly for filtered runs, or forward through `make test ARGS="--filter <Suite>"` (`make test` wraps it with the fixed deterministic selection). It additionally handles a Command-Line-Tools-only toolchain quirk (Swift Testing ships outside the normal SDK search path under standalone CLT, so the script adds an extra `-F` framework search path in that case, mirrored by equivalent logic in `Package.swift`'s `testSwiftSettings`). See [testing/strategy.md](../testing/strategy.md).

## Signing into a real account for manual testing

Use your own Polestar ID or Volvo ID for live testing. For Volvo custom credentials, follow the
[Volvo setup guide](../install.md#volvo-setup) for the required products, credentials and callback URL.

## What you don't need

- No database to run, no backend to stand up; Hisingen has neither.
- No SwiftLint/SwiftFormat config: there isn't one in this repo; code style is enforced by convention and the Swift 6 language mode / complete concurrency checking (declared in `Package.swift`), not a linter (see [operations/ci.md](../operations/ci.md)).
- No API keys of Hisingen's own: Open-Meteo needs no authentication, while production update signing keys are maintainer-only CI secrets and are never used by development builds.

## Next steps

[architecture/overview.md](../architecture/overview.md) → [repository-layout.md](repository-layout.md) → [architecture/runtime.md](../architecture/runtime.md) → [testing/strategy.md](../testing/strategy.md).
