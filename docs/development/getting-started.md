# Getting started

## Requirements

- macOS 15 or later
- The full Xcode with Swift 6. CI uses the version in `.github/ci-toolchain.json`. The Command Line Tools alone cannot build the widget or the App Intents metadata.

Package versions are pinned in `Package.swift` and `Package.resolved`. You do not need a server, a database or API keys to build the app and run its tests.

## Clone, build, test, run

```bash
git clone https://github.com/NicolasKheirallah/Hisingen.git
```

```bash
cd Hisingen
```

| Command | Result |
|---|---|
| `make doctor` | Checks that the compiler, SDK and SwiftPM match |
| `make test` | Runs the deterministic tests |
| `make run` | Builds and starts a debug version |
| `make app` | Builds and signs `releases/Hisingen.app` |

[Building and validating](../operations/build.md) lists all commands.

## Choosing `make run` or `make app`

`make run` is faster and is enough for most work. It runs without an app bundle, so notifications, launch at login and the widget do not work. Use `make app` to test those:

```bash
make app IDENTITY=- NOTARIZE=never
```

```bash
open releases/Hisingen.app
```

## Signing

Both commands use the identity found by `Scripts/signing-identity.sh`. Run `make setup-cert` once to create a local one. Without a stable identity the app is signed ad hoc, and macOS asks for Keychain and Accessibility access again after each build. Plain `swift run` has the same effect.

## Tests

`make test` skips the live tests. Pass a filter to run one suite:

```bash
make test ARGS="--filter VehicleCapabilityTests"
```

See [Testing strategy](../testing/strategy.md).

## Using a real account

Sign in with your own Polestar ID or Volvo ID in the development app. To use your own Volvo application, follow [Volvo setup](../install.md#volvo-setup). Never commit credentials, a VIN, coordinates or raw responses.

## Next

Read the [architecture overview](../architecture/overview.md), the [repository layout](repository-layout.md) and the [development workflow](development-workflow.md).
