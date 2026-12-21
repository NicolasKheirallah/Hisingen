# Repository Layout

```
.
├── Sources/Hisingen/
│   ├── App/            AppDelegate.swift, main.swift
│   ├── Domain/          Shared vehicle model: no networking, no UI (SwiftPM target `HisingenDomain`)
│   ├── Services/
│   │   ├── API/          Both VehicleProviding implementations + shared protocol/errors
│   │   ├── Refresh/      RefreshCoordinator
│   │   ├── HomeCharging/ Home chargers (direct vendors, Home Assistant), Tibber, Perific house meter
│   │   ├── Market/       Swedish spot-price service and the planner's price provider
│   │   ├── Persistence/  Keychain, Preferences, VehicleStateStore
│   │   ├── Notifications/ Notifier, ChargingTransitionDetector
│   │   ├── Security/     RemoteActionAuthorizer, VolvoSignInPresenter
│   │   ├── Location/     ReverseGeocoder
│   │   ├── Updates/      UpdateService (Sparkle)
│   │   └── Widget/       Desktop-widget snapshot writer (App Group file)
│   ├── Support/          Format, L10n, units, CSV/XLSX, PKCE: small stateless helpers (SwiftPM target `HisingenSupport`)
│   ├── Resources/        Assets.xcassets, .lproj localization bundles
│   └── UI/               StatusItemController (AppKit) + SwiftUI views
├── Sources/HisingenIntents/  Shared AppIntent types, command router and widget snapshot wire format
├── Sources/HisingenWidget/  WidgetKit extension target: desktop widget + Control Center controls
├── Tests/HisingenTests/
│   ├── Unit/             Deterministic Swift Testing unit suites, no network
│   ├── Integration/      Real network suites, always credential-gated
│   └── Fixtures/         Sanitized JSON, protobuf, and text fixtures
├── Tests/HisingenWidgetTests/  Snapshot round-trip tests importing both the app and widget targets
├── Windows/              Native Windows 11 WinUI 3 app, Domain/Persistence libraries, and tests
├── custom_components/    Home Assistant component (`hisingen_home_charging`), at the root because HACS looks there
├── home-assistant/       Python tests for the component
├── Shared/               Cross-platform shared contract fixtures and specifications
├── site/                 Static documentation and Sparkle update feed fallback assets
├── changelog.d/          Per-change unreleased changelog fragments
├── docs/                 This documentation set (+ oauth-callback.html, the Volvo redirect bridge)
├── Scripts/              doctor.sh, test.sh, check-localization.py (translation coverage/duplicate-key check)
├── .github/
│   ├── workflows/         CI, security, dependency review, live integration, release, and Pages workflows
│   ├── dependabot.yml      Weekly updates for pinned GitHub Actions SHAs and (future) SwiftPM dependencies
│   ├── ISSUE_TEMPLATE/     bug_report.md, feature_request.md, vehicle_compatibility.md, config.yml
│   └── pull_request_template.md
├── Package.swift         SPM manifest: layer targets (Support, Domain), app, shared intents and widget targets, pinned Sparkle updater dependency
├── Makefile              build/test/package/release orchestration
├── README.md             User-facing project README
├── SECURITY.md           Vulnerability reporting policy: see security/overview.md
├── TERMS.md              Legal/liability terms
```

## Module layers

`Support/` and `Domain/` are separate SwiftPM library targets, so the compiler (not a code
review) rejects an upward reference. Their source directories stay inside `Sources/Hisingen/`
and the app target excludes them, which keeps every path in the scripts and docs valid.

```
HisingenSupport   Sources/Hisingen/Support    imports nothing from the app
      ↑
HisingenDomain    Sources/Hisingen/Domain     imports Support only
      ↑
Hisingen          App/, CLI/, Services/, UI/  imports Domain and Support (and HisingenIntents)
```

What follows from that:

- A file in `Domain/` cannot name a `Services/` type, a provider DTO (`VolvoAPI`, `PolestarAPI`,
  `VolvoModels`), `PreferencesStore`, or any UI type. If Domain logic needs a value that lives
  there, the value moves down (the history record types, unit enums and `PolestarConnectionMode`
  did) or the function that needs the dependency moves up as an extension in the app target
  (`CarSummary.displayTitle`, `Format.barTitle`, the PDF and save-panel halves of the exporters).
- `Support/` holds only helpers that need nothing from Domain. Exporters that read Domain types
  (`HandoverPackBuilder`, `HistoryCSVRows`, `GPXExport`, `WallboxCSV`, the text halves of the
  vehicle report and charging-history export) live in `Domain/Export/`.
- Two files in one module cannot share a basename under this build backend, so a new
  `Services/` file never reuses the name of a `Domain/` file.
- Declarations in the two layers are still `internal`. The app and the test targets read them
  through `@testable import`, and `Package.swift` builds both layers with `-enable-testing` so
  that works in release builds. This is a stage, not the end state: see
  [ADR 0014](../adr/0014-compiler-enforced-module-layers.md) for the follow-up.
- Tests import the layers they touch next to `@testable import Hisingen`.

## What belongs where

**`Domain/`**: value types only (`struct`/`enum`, `Codable`, `Sendable`) and the pure logic over them. No `import Foundation.URLSession`-style networking, no AppKit/SwiftUI, no Keychain, no `Services/` type: it is its own module, so the compiler enforces this. If a type represents *what a vehicle is/does* rather than *how to fetch or display it*, it belongs here. See [architecture/components.md](../architecture/components.md#domain-model-domainswift).

**`Services/API/`**: everything that talks to Polestar or Volvo, plus the `VehicleProviding` protocol they both implement. Provider-specific DTOs and wire-format code live here and nowhere else; no other directory should ever import a Polestar/Volvo-specific DTO type. See [architecture/providers.md](../architecture/providers.md).

**`Services/Refresh/`**: polling/coalescing/backoff logic only. Doesn't know about UI, doesn't know about Keychain directly (talks to `VehicleStateStore` and `Preferences`, not `Keychain` directly).

**`Services/Persistence/`**: the only directory that touches Keychain or `UserDefaults` directly for app state. If you're adding a new piece of state that needs to survive a relaunch, it goes through `Preferences` (non-secret), `Keychain` (secret), or `VehicleStateStore` (per-VIN snapshots, baselines, and command receipts), not a new ad-hoc `UserDefaults.standard.set` call elsewhere.

**`Services/Notifications/`**: the charging state machine (`ChargingTransitionDetector`, a pure function, keep it that way) and the actual notification-posting logic (`Notifier`, `@MainActor`). Don't add `UNUserNotificationCenter` calls outside this directory.

**`Services/Security/`**: local-authentication/authorization concerns (`RemoteActionAuthorizer`) and the Volvo OAuth browser-presentation glue (`VolvoSignInPresenter`). Not where Keychain storage itself lives; that's `Persistence/`.

**`Support/`**: small, stateless, dependency-free helpers (`Format`, `L10n`, the display-unit enums, `CSV`, `XLSX`, `PKCE`). Nothing in it may refer to a `Domain` type; the compiler checks that. If a helper is used by exactly one provider, it likely belongs next to that provider instead (see the `PolestarAPI` vs. `Support/PKCE.swift` duplication noted in [architecture/technical-debt.md](../architecture/technical-debt.md) as a cautionary example).

**`UI/`**: AppKit shell (`StatusItemController`) and every SwiftUI view. Should only ever import `Domain` types and call through `VehicleProviding`-adjacent closures, never a provider-specific DTO.

**`Tests/HisingenTests/Unit/`**: no network calls, ever. **`Integration/`**: real network calls, always credential-gated via a runtime `.disabled(if:)` trait, never a compile flag. **`Fixtures/`**: sanitized fixtures only (never live tokens, VINs, or personal data).
## Important entry points

| If you're... | Start here |
|---|---|
| Tracing app startup | `Sources/Hisingen/App/AppDelegate.swift`: `applicationDidFinishLaunching` |
| Adding a new telemetry field | `Domain/VehicleState.swift` (the field), then `PolestarAPI.swift`/`VolvoAPI.swift` (populate it); see [adding-a-feature.md](adding-a-feature.md) |
| Debugging a refresh/polling issue | `Services/Refresh/RefreshCoordinator.swift` |
| Debugging why a feature is greyed out | `Domain/VehicleCapabilities.swift` (`VehicleCapabilityProfile.support(for:)`) |
| Changing what's cached to disk | `Domain/VehicleState.swift` (`cacheableCopy`), `Services/Persistence/VehicleStateStore.swift` |
| Touching Polestar auth/telemetry | `Services/API/PolestarAPI.swift` + `PolestarGRPC*.swift` |
| Touching Volvo auth/telemetry | `Services/API/VolvoAPI.swift` + `VolvoModels.swift` |
| Touching a home charger, Tibber or the house meter | `Services/HomeCharging/HomeChargingModel.swift`, `Services/HomeCharging/Direct/`; see [adding-a-charger-source.md](adding-a-charger-source.md) |
| Touching the grid tariff or electricity prices | `Domain/GridTariff.swift`, `Domain/GridTariffRegion.swift`, `Domain/ElectricityRate.swift`, `Services/Market/` |
| Changing the popover/menu-bar UI | `UI/StatusItemController.swift` (AppKit shell), `UI/HisingenContentView.swift` (SwiftUI root) |
| Changing Settings | `UI/SettingsView.swift`, `UI/AccountCredentialsForm.swift` |
| Adding a build/release step | `Makefile`, `.github/workflows/` |
