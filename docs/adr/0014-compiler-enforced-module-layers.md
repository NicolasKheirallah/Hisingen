# ADR-0014: Support and Domain are separate modules; the compiler enforces the layering

Status: Accepted

## Context

The architecture rules said `Domain/` is value types with no networking or UI, and that no
directory outside `Services/API/` touches a provider DTO ([0003](0003-shared-vehicle-domain-provider-dtos.md)).
Nothing enforced either. `Hisingen` was one executable target, so any file could name any type.
A pre-change measurement found the rule already broken in both directions:

- 29 Domain files referenced a `Services/` type: the persisted history records
  (`HistoricalChargingSession`, `TripHistoryEntry` and the other records in `VehicleHistoryRecords.swift`), the unit enums that lived in
  `Preferences.swift`, `PreferencesStore`, `VolvoAPI` (for scope names), `ProviderCommandCatalog`,
  `ElectricityPriceService` (for a calendar constant), `HomeChargingModel.Link`,
  `VehicleDatabase.TyrePressureRecord`.
- `Support/Format.swift` named `VehicleState` and `MenuBarGlyph`, `Support/L10n.swift` named
  preference enums, and six exporters in `Support/` read Domain types while `Domain/` called them
  back, so the two directories formed a cycle.

## Decision

Split the two lowest layers out of the executable as SwiftPM library targets, in place:

```
HisingenSupport  <-  HisingenDomain  <-  Hisingen (App, CLI, Services, UI)
```

The directories stay under `Sources/Hisingen/` and the app target `exclude`s them, so no script,
coverage prefix or doc path changes. Removing the cycle and the upward references was done by
moving types, not by adding protocols:

- Persisted record types, unit enums, `PolestarConnectionMode`, `VehicleLabelFormat`,
  `NowQuickControl`, `VolvoCommandCatalog`, `ProviderCommandCatalog`, the Volvo scope rules and
  the Tibber/solar/live-update value types moved down into Domain or Support. Constants that
  Domain borrowed from a service (`MarketCalendar.stockholm`, `RemoteCommandAuditRecord.successStatuses`)
  moved with them and the service now reads them from Domain.
- Functions that need a store, AppKit or a provider moved up as extensions in the app target
  (`CarSummary.displayTitle`, `VehicleBrandResolver`, `Format.barTitle`, the PDF renderer, the
  save-panel half of `ChargingHistoryExport`, `FileExport`, `DiagnosticLogExporter`).
- The exporters that read Domain types moved into `Domain/Export/`.

## Alternatives considered

- **Protocols at each seam.** Most of the coupling was shared data, not behaviour. A protocol for
  `HistoricalChargingSession` would have been a second copy of the type. Only genuine behaviour
  crossing a layer would justify one, and none of the measured cases did.
- **Move the directories into `Sources/HisingenDomain/` and so on.** Cleaner on disk, but it renames
  hundreds of paths that scripts, coverage reporting and the other branches in flight reference.
  It can follow as its own mechanical change.
- **Extract Services and UI too.** Services and UI depend on the providers and on each other
  heavily (UI reaches `PreferencesStore` and provider-adjacent closures directly). That needs the
  design work listed under Consequences, not a move.

## Consequences

A Domain or Support file that imports `Services/`, a provider DTO or UI no longer compiles, which
is what the audit asked for (finding F-04).

**Interim access level.** Declarations in the two modules are still `internal`, which a separate
module cannot see. Making roughly 20,000 lines `package` or `public` also means writing an explicit
initializer for every struct whose memberwise one is used outside the module. That would have
turned a mechanical move into a rewrite, so the app and tests read the layers through
`@testable import`, and `Package.swift` passes `-enable-testing` to both targets so the import is
legal in release builds. The cost is that `internal` symbols stay exported from those two modules
and `@testable` appears in production sources. Follow-up: promote declarations to `package` one file
or subsystem at a time (the compiler lists what the app still uses), then drop `-enable-testing`
from a layer once nothing imports it with `@testable`.

**Still open.**

- UI and Services remain one target, so UI can still reach provider DTOs. Splitting them needs the
  settings/preferences read path (`PreferencesStore` is a `@MainActor` singleton read from views)
  put behind a narrow protocol first.
- `HisingenWidget` still carries its own copies of snapshot and formatting code; sharing them
  would mean a Domain-only module the extension can link, which these targets now make possible.
- `Domain/HomeCharging/HomeChargingPairing.swift` imports `Network` for address parsing. It is a
  system framework with no UI, but it is the one non-Foundation import left in Domain.
- Two files in the same module cannot share a basename with this build backend, which is why
  `Services/Coordination/ProviderCommandCatalog.swift` became `RemoteCommandExecuting.swift`.
- The App Intents metadata step (`Scripts/appintents-compile-consts.py`) used to walk
  `Sources/Hisingen` for the module's sources. It now reads them from the compile command's file
  list, because the directory also holds the two library targets' files.
