# Repository layout

| Path | Content |
|---|---|
| `Sources/Hisingen/App/` | App entry point, `AppDelegate`, App Intents |
| `Sources/Hisingen/CLI/` | `hisingen cli` |
| `Sources/Hisingen/Domain/` | Vehicle model and logic (target `HisingenDomain`) |
| `Sources/Hisingen/Support/` | Formatting, localization, units, PKCE and file writers (target `HisingenSupport`) |
| `Sources/Hisingen/Services/` | Everything that reaches the network, disk or system. See below. |
| `Sources/Hisingen/UI/` | AppKit shell and SwiftUI views, grouped as `Shell`, `Vehicle`, `Controls`, `History`, `Info`, `Settings`, `Components` and `Theme` |
| `Sources/Hisingen/Resources/` | Assets and translations |
| `Sources/HisingenGlyphs/` | The icon family, as Core Graphics outlines shared by the app and the widget |
| `Sources/HisingenIntents/` | Intents and the snapshot format shared with the widget |
| `Sources/HisingenWidget/` | Widget and Control Center extension |
| `Tests/` | Swift tests and sanitized fixtures |
| `Windows/` | Windows app in WinUI 3, with its own tests and scripts |
| `Shared/` | Fixtures and contracts used by both platforms |
| `custom_components/` | Home Assistant component, at the root because HACS requires it |
| `home-assistant/` | Tests for the component |
| `Resources/` | `Info.plist` files, entitlements and packaging resources |
| `site/` | GitHub Pages: update feed and Volvo sign-in callback |
| `Scripts/`, `Makefile` | Build, checks and releases |
| `.github/` | Workflows, issue templates and CI configuration |
| `changelog.d/` | Changelog fragments for the next release |
| `docs/` | This documentation |

| Service directory | Content |
|---|---|
| `API` | Polestar and Volvo providers and public data clients |
| `Refresh` | Polling, streaming and provider selection |
| `Coordination` | Vehicle session, remote commands and receipts |
| `HomeCharging`, `Market` | Chargers, Tibber, house meter and electricity prices |
| `Persistence` | SQLite, Keychain and preferences |
| `Notifications`, `Widget`, `Integration`, `Location` | System features |
| `Security` | Command authorization and sign-in |
| `Diagnostics`, `Export`, `Demo`, `Updates` | Reports, exports, sample vehicles and Sparkle |

## Module layers

`Support/` and `Domain/` are separate SwiftPM library targets, so the compiler (not a code
review) rejects an upward reference. Their source directories stay inside `Sources/Hisingen/`
and the app target excludes them, which keeps every path in the scripts and docs valid.

```
HisingenSupport   Sources/Hisingen/Support    imports nothing from the app
      ↑
HisingenDomain    Sources/Hisingen/Domain     imports Support only
      ↑
Hisingen          App/, CLI/, Services/, UI/  imports Domain and Support (and HisingenGlyphs, HisingenIntents)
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
  that works in release builds. [ADR 0014](../adr/0014-compiler-enforced-module-layers.md) describes the
  next step.
- Tests import the layers they touch next to `@testable import Hisingen`.

## What belongs where

- **`Domain/`** describes what a car is and does. It has no networking, no UI and no Keychain access.
- **`Support/`** holds small helpers without state that do not know any domain type. A helper used by one provider belongs with that provider.
- **`Services/API/`** is the only place for provider DTOs and wire formats.
- **`Services/Persistence/`** is the only place that reads or writes Keychain and `UserDefaults` for app state. Put settings in `PreferencesStore`, secrets in `KeychainStore` and vehicle data in SQLite.
- **`Services/Notifications/`** is the only place that posts vehicle notifications.
- **`UI/`** shows domain types. It must not use a provider DTO.
- **`Tests/HisingenTests/Unit/`** never uses the network. **`Integration/`** is opt-in.

## Where to start

| Task | Start here |
|---|---|
| Tracing app startup | `Sources/Hisingen/App/AppDelegate.swift`: `applicationDidFinishLaunching` |
| Adding a new telemetry field | [Adding a vehicle feature](adding-a-feature.md) |
| Debugging a refresh/polling issue | `Services/Refresh/RefreshCoordinator.swift` |
| Debugging an unavailable feature | `Domain/VehicleCapabilities.swift` (`VehicleCapabilityProfile.support(for:)`) |
| Changing what's cached to disk | `Domain/VehicleState.swift` (`cacheableCopy`), `Services/Persistence/VehicleStateStore.swift` |
| Touching Polestar auth/telemetry | `Services/API/PolestarAPI.swift` + `PolestarGRPC*.swift` |
| Touching Volvo auth/telemetry | `Services/API/VolvoAPI.swift` + `VolvoModels.swift` |
| Touching a home charger, Tibber or the house meter | `Services/HomeCharging/HomeChargingModel.swift`, `Services/HomeCharging/Direct/`; see [adding-a-charger-source.md](adding-a-charger-source.md) |
| Touching the grid tariff or electricity prices | `Domain/GridTariff.swift`, `Domain/GridTariffRegion.swift`, `Domain/ElectricityRate.swift`, `Services/Market/` |
| Changing the popover/menu-bar UI | `UI/Shell/StatusItemController.swift`, then `HisingenContentView.swift` |
| Changing Settings | `UI/Settings/` |
| Adding a build/release step | `Makefile`, `.github/workflows/` |
