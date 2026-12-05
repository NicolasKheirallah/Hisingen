# Windows architecture

The target is a native WinUI 3 desktop app and local modular monolith. The baseline macOS package remains a Swift package. Its ADRs for local processing, normalized vehicle models, scoped credentials, read-only defaults, runtime capabilities, VIN scoping and centralized command dispatch govern the port's behavior. [macOS ADRs](../adr/README.md)

Use .NET 10 LTS, C# 14 and the stable Windows App SDK 2.7.0. Pin SDK 11.0.100 for the current build while keeping the .NET 10 target framework. Use the WinUI component and its required dependencies to keep the desktop dependency set small. The initial Windows 11 floor is build 22000 because desktop Hello verification uses the HWND interop contract introduced there. Reassess the release floor against supported Windows versions and package validation. [Microsoft .NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) · [Windows App SDK servicing](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels) · [Windows Hello desktop interop](https://learn.microsoft.com/en-us/windows/win32/api/userconsentverifierinterop/nf-userconsentverifierinterop-iuserconsentverifierinterop-requestverificationforwindowasync)

| Boundary | Responsibility |
| --- | --- |
| Domain | Pure telemetry interpretation, capability evidence, trip and charging calculations, command states |
| Application | Account and vehicle-scoped use cases, refresh, execution, receipts, history and workflows |
| Provider and energy adapters | HTTP, GraphQL, gRPC, streams, vendor DTOs and lossless mapping to domain values |
| Persistence | SQLite, transactions and migrations, preferences, retention, archive validation and exports |
| Windows integration | HWND, tray and activation, per-user secrets and owner verification, system notifications and lifetime |
| Presentation | Native XAML and view models, theme tokens, commands, keyboard and UI Automation |

Add project boundaries as implementations acquire independent dependencies. Keep the app as the composition root. Connect the view model to application use cases and test those before the transport. Scope local state by provider, account and vehicle while retaining the source VIN semantics for historical records and exports. Distinguish observed, cached, unavailable and estimated readings. Credential lifetimes, cancellation and partial results are separate from the UI lifecycle.

Log uses a UI-free period projection for range filtering, visible history, the efficiency trend and the empty or unreadable state. The page consumes that result and keeps XAML bindings, navigation and group-specific controls at the view boundary.

The shell publishes each snapshot from the UI dispatcher in `App.ShellPresentation.cs`. Background work can read the last published snapshot, then queue a presentation update. The history reader receives its stores at construction and supplies Log data from a worker on vehicle refresh or history reload. Settings changes reuse the published history. A Log reload checks that its refresh result is still current before applying new history. Settings keeps navigation and selection state in `SettingsViewModel`. Now delegates its reading status decision to `NowStatusPresentation` and uses a XAML template for detail lines.

## Shell code layout

`App`, `MainWindow` and `LogPage` are single classes that keep their names, namespaces and accessibility. Each is split into partial files by responsibility, so a reader can find sign-in, command handling or chart code without scrolling a 3,000-line file. The split is a pure move: member bodies are unchanged, and the files are not a service boundary. M4 in [NATIVE-MOSCOW.md](NATIVE-MOSCOW.md) is still the way to replace the composition root. State declarations (fields, constants, events) stay in the core file because initializer order across partial files is unspecified. Add a member to the file whose responsibility it matches, and add a new `Class.Responsibility.cs` file before a file passes about 900 lines.

| Class | Core file | Partial files |
| --- | --- | --- |
| `App` (`Hisingen.App`) | `App.xaml.cs`: state, events, constructor, `OnLaunched`, safe-run and localization helpers | `Composition` (subsystem wiring, window creation), `Activation` (single instance, notification, protocol and jump-list activation), `Cli`, `Accounts` (sign-in state, setup pass, session expiry), `RemoteCommands` (command capability and consent sync), `Lifecycle` (expanded surface, quit, recovery, suspend and resume), `PowerWatcher`, `Tray`, `SystemIntegration` (reduced motion, hotkeys), `ShellSettings`, `Refresh` (schedule, refresh and notices), `Automation`, `CarImages`, `CarDetails`, `Projection` (refresh result to `ShellSnapshot`), `Readiness`, `PlannerProjection`, `ReadingValues`; the existing `Now*`, `Settings*`, `Garage`, `CarData`, `PageData`, `EnergyProviders`, `DepartureSchedules`, `HistoryReader`, `CapabilityMatrix`, `ShellPresentation` and `TrayAccessibility` partials are unchanged; `ShellSnapshot.cs` holds the snapshot records |
| `MainWindow` | `MainWindow.xaml.cs`: state, events, constructor, `Start` | `Appearance` (theme, title bar, initial size), `SettingsHost`, `RemoteAuthorization`, `SignIn`, `Onboarding`, `Pages` (composition, tabs, shortcuts, page wiring), `Commands`, `Tray`, `Presentation` (`PresentSession`), `Lifecycle` (show, hide, close), `Native` (Win32 interop); the existing `Updates` and `TrayAccessibility` partials are unchanged |
| `LogPage` (`Hisingen.App.Views`) | `LogPage.xaml.cs`: state, constructor, public surface | `Data`, `Summary`, `Navigation` (period, group, filters), `Details`, `Charts`, `Observations`, `Export` (export and share), `Interactions`; `LogRowModels.cs` holds `LogChoice`, `LogValueRow` and `LogSessionRow` |

`AppBugFixTests` reads `MainWindow.RemoteAuthorization.cs` and `MainWindow.SignIn.cs` as text to check the Volvo authorization ordering, so move those members only together with the test.

Reuse existing fixtures from `Tests/HisingenTests/Fixtures` directly where practical. No authoritative Polestar protobuf schemas are tracked, so preserve the bounded codecs and verified wire fixtures while using appropriate gRPC byte marshalling. Core behavioral vectors belong under `Shared/Fixtures`.

Treat the SQLite schema and user transfer formats as separate contracts. The source uses WAL, integrity checks, forward-version refusal and pre-migration backups through schema v13. Its full-history `hisingen-backup-v1` JSON is export-only in macOS. It exposes 13 history collections, excluding such data as trip tags, cached snapshots, activity and settings. The separate allowlisted settings plist has a 1 MB import ceiling and filters remote features. Windows history migration requires provenance rules and review before enabling it. [Persistence architecture](../architecture/persistence.md)

The Windows trip store uses its own SQLite file format at version 2, with a distinct application ID and UTC ticks. Scope is provider, account and normalized VIN. The order for equal timestamps is insertion ID, which is monotonic across erasures. The store keeps the Swift movement and 24-hour heartbeat rules and collapses repeated timestamps with identical counters so retries cannot split a trip. A bounded query feeds the existing Windows segmenter. [SQLite package](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.15)

Capture a refresh token before starting provider work and submit the sample with that token on the same store instance. Recording validates the scope's revision and checks persisted location consent in the same immediate transaction as the insert. Location history defaults off. Version 1 migration hides legacy coordinates and records pending cleanup, while retaining trip readings.

Erase commits opt-out and replaces the revision before changing sampled data. An unfinished location erase hides coordinates, and an unfinished full erase hides the scope's trips. Recording and re-enabling location history stay closed for that scope until cleanup succeeds. Cleanup uses secure deletion, compaction and a truncating WAL checkpoint for the samples. A scoped retry can resume after restart. A successful full trip erase removes the live privacy row, and a later refresh creates a fresh revision. The final privacy-row deletion can remain in the WAL until checkpointed. This operation covers trip history, with account-wide and forensic cleanup tracked separately. [SQLite checkpoint behavior](https://www.sqlite.org/pragma.html#pragma_wal_checkpoint)

Provider wiring still needs to resume pending cleanup across known and detached scopes, invalidate old read results and clear cached coordinates. Raw consumption units and trip purpose tags remain pending.

## Release boundary

The Windows build boundary is fixture-configured and does not read ignored provider credentials.
`Windows/scripts/validate-ci.ps1` is the one implementation used by CI and Release for locked
restore/audit, format, x64 tests/build, ARM64 build, executable smoke checks and the locked-dependency
SPDX document. Release additionally requires an exact-SHA `windows-required` aggregate before the
repeat can start.

Standalone publication is an allowlisted single file; MSIX publication is conditional on production
certificate, publisher, timestamp and App Installer configuration. Package staging accepts only an
allowlisted payload, compares packed and unpacked bytes and validates package identity and activation.
ARM64 remains a compile-only architecture until the release policy is deliberately changed with
physical-device evidence. See [RELEASES.md](RELEASES.md) and
[HARDWARE-VALIDATION.md](HARDWARE-VALIDATION.md).
