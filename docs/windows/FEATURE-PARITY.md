# Windows feature parity

> **10 Dec 2026 final wave.** Commits `597055c0` and `d05ca896` complete the P1/P2 provider,
> Plan, Car, Log, Settings and shell rows and the final live-audit fixes. The current per-row
> evidence and remaining blockers are in
> [WINDOWS-PARITY-STATUS.md](../../WINDOWS-PARITY-STATUS.md); this matrix's status column is the
> earlier pass and a row marked In progress is only current when the status file says so.
> Verification: x64 Release build 0 warnings/0 errors; App 798/798, Domain 1019/1019,
> Persistence 1705 passed + 5 skipped; format, changelog, docs links and shell
> resources pass. L10N-01/02/04..06, live Volvo/Home Assistant, signed MSIX and ARM64 hardware
> remain open or blocked.
>
> **9 Dec 2026.** The release-blocking P0 close-out is commit `2819e084`: trip distance,
> charging energy/cost, direct-charger merge, currency/fallback honesty, history caps, backup
> import, report pricing, command audit, Home Assistant and Data Portal transports,
> command-grant matrix, NexBlue/Volvo tokens, Remote Command Permissions, Car gates/controls,
> Unicode PDF and the App test harness. Rows below marked Not started from the earlier pass
> still need individual verification; see [IMPLEMENTATION-STATUS.md](IMPLEMENTATION-STATUS.md).

Scope is upstream `a228c8aeb62f6f11df04d31aa4093c4edce816a6`. Paths in the Source column are relative to `Sources/Hisingen` unless prefixed with another repository directory. This matrix tracks implementation groups. The source catalogs linked below are the enumerations for individual cards, settings, commands, readings and tests. Expand these groups into individual acceptance rows before claiming complete parity.

Statuses are Not started, In progress, Implemented, Tested, Verified, Platform equivalent, Blocked and Not applicable. Tested means an automated result exists. Verified requires all applicable source compatibility and runtime checks.

| ID | Source and behavior | Settings, capabilities and data | Windows equivalent and verification | Status |
| --- | --- | --- | --- | --- |
| SHELL-01 | `UI/Shell/StatusItemController.swift`, `MenuBarPresentation.swift`, `PanelModel.swift`: status and charging precedence, tooltip, open/close, refresh, switch, context actions, settings, quit | Appearance, status contents, garage, command eligibility and telemetry freshness | `Windows/src/Hisingen.App/MainWindow.xaml.cs`, `Platform/TrayIcon.cs` implement icon, compact and expanded modes, Quit and empty state. x64 launch/redirect smoke passed. Verify interaction, Explorer recovery and mixed DPI. Dynamic telemetry, vehicles and settings are wired through the app shell; Explorer recovery and mixed DPI remain manual. | Tested |
| SHELL-02 | `UI/Shell/ChargingMiniPanel.swift`, `HisingenContentView+Gestures.swift`: compact panel, navigation, gestures and hotkeys | Running charge, size and presentation preferences | Native compact window and keyboard shortcuts. Test suspend/resume, focus, visibility and reduced motion. | Tested |
| START-01 | `UI/Shell/WelcomeSignInView.swift`, `SetupPassView.swift`, account credential forms, `App/AppDelegate+SignIn.swift` | Brand, accounts, sign-in variant, recommended/safe/remote presets, separately granted Polestar writes | Native account onboarding with approved provider sign-in. Test reauth, empty garage, failures and explicit controls consent. | Tested |
| LAYOUT-01 | `Domain/TabItemCatalog.swift`, `TabItemAvailability.swift`, `TabComposition.swift`, `AppFeature.swift`: five built-ins, custom tabs, 80 persistent identifiers (68 cards, four headers, eight retired/aliases), per-placement modes and visibility | Drawable, switched off, not reported, unsupported, not signed in. Feature permissions independent of composition | Native tab/card editor. Import and verify canonical IDs, upgrades, default order and layout states. `TabCompositionTests`. | Tested |
| NOW-01 | `UI/Vehicle/VehicleTabView.swift`, `NowInstrument.swift`, `NowWeatherReadout.swift`: artwork, identity, charge, fuel, range, freshness, warnings, weather and subordinate cards | Selected vehicle, placement, enabled telemetry, units, source provenance | Now view and detail navigation. Exercise no car, partial fields, last known, warnings and live charge. `PanelInspectionTests`. | Tested |
| NOW-02 | `Domain/NowQuickControls.swift`, `LimitStepping.swift`: locks, climate, charging, target/current, cleaning, windows, locate and tailgate | Individual capability, remote opt-in, allowed ranges, queued vs observed, countdown | Native square cards and stepped values. Verify each gated command, confirmation/timeout and numeric editing. `LimitSteppingTests`. | Tested |
| PLAN-01 | `UI/Controls/ControlsTabView.swift`, `PlanTimeline.swift`, schedule and location editors: local departure check, onboard timers, charge Now/resume, limits, seats, climate, engine, saved locations, routines | Vehicle capabilities, thermostat/seat choices, charge timetable and command receipts | Native time ruler and editors. Test provider constraints, manual times, time zones and correct command routing. | Tested |
| PLAN-02 | `UI/Vehicle/ChargingPlannerCard.swift`, `Services/Integration/ChargingPlannerController.swift`, `ElectricityPrices.swift`: lowest-cost windows and readiness | Price source, charge duration, grid tariff, as-of time, forecast and target | Plan section and Now placement. Test behavior against `ChargingPlannerTests` and `ChargingPlannerControllerTests`. | Tested |
| LOG-01 | `UI/History/HistoryDashboardView.swift` and extensions: periods 7/30/90/365/all/custom. Groups All, Charging, Driving, Energy & Fuel, Cabin, Activity, Status | Vehicle scope, retention, units and local filters | Native period, group and detail navigation. Test layout, custom dates, no history and missing measurements. `HistoryPresentationTests`. | Tested |
| LOG-02 | History views, `Domain/HistoryInsights*.swift`, `Services/Persistence/ChargingSessionLedger*.swift`: charging, prices, curves, comparisons, battery/tyre/cabin/air quality, fuel, warnings, costs, energy and activity | Charger/vehicle provenance, user edits, location/vehicle filters and actual vs estimated amounts | Interactive chart/value tables and session editor. Test large histories, estimated labels, negative prices, cost attribution and overlap deduplication. | Tested |
| LOG-03 | `Domain/TripSegmentation.swift`, `Services/Persistence/VehicleHistoryLedger.swift`: derive trips from adjacent telemetry, classify business/private, sort/hide, report and export | Ordered readings, retention, VIN, odometer and fallback trip meters | `TripHistoryStore` passes scoped SQLite readings to the segmenter. Seven Windows domain cases use shared fixtures. Swift execution, recorder wiring, classifications and UI are implemented and covered by the history wave tests; live history review remains. | Tested |
| LOG-20 | `UI/History/LogTimeline.swift`, `LogDerived.swift`, `HistoryDashboardView+Timeline.swift`: Timeline, Trends and Reports pages, day list with totals, change from the period before, findings, routes, year review, budget, lease, petrol and charging plans, trip rules, receipts, Spotlight trips | Vehicle scope, the reader's own settings per VIN, retention and redaction | None yet. macOS tests: `LogTimelineTests`, `LogFeaturesTests`, `LogFiguresTests`, `LogFilesTests`. | Not started |
| CAR-01 | `UI/Info/InfoTabView.swift` and extensions: categories, section jump, identity, VIN/register, factory, parking, openings, tyres, fluids, lighting, powertrain, interior/exterior, connectivity, service, warranty, OTA, capabilities and timestamp details | Source-specific availability, privacy, enabled features, raw/cached observations | Native specifications, action entry points and localized readouts. Verify BEV, PHEV, ICE and failed/unsupported responses. | Tested |
| SETTINGS-01 | `UI/Settings/SettingsNavigation.swift` 28 searchable targets and `Services/Persistence/Preferences.swift`: account/authorization, garage, references, appearance, panel, general, electricity/tariff/planner/charger/supplier/meter, layout, vehicle/remote features, automation, notifications, privacy, local data, backup and updates | Per-app, brand, account, VIN and placement scope | A typed scoped preference store now supplies defaults, coercion, v1 migration, transfer/reset and a consent bridge to the recorder. Native settings pages, search and individual controls are implemented; the source-key mappings are covered by the settings catalog tests. `PreferencesStoreTests`, `SettingsPreferenceTests`, `SettingsDataManagementTests`. | Tested |
| DESIGN-01 | `UI/Theme/Palette.swift`, `Palette+Custom.swift`, `CustomThemeEditor.swift`, `Support/L10n.swift` | Nine shipped themes, reader themes, system appearance, locale and time settings, 15 locales | Initial shell uses native resources with 15 locales via `Windows/scripts/sync-shell-resources.py`. Themes, override/migration, localization review and native fidelity inspection are pending (Blocked: pending native/live fidelity inspection; user live-testing stopped 2026-12-11). | Blocked |
| PS-01 | `Services/API/PolestarAuthorizationFlow.swift`, `PolestarAPI+Authentication.swift`, `TokenLifecycle.swift`: read/write clients, user interaction, one-time callback and account binding | PKCE, consent, immutable account subject, separate grants | Native approved auth interaction and protected stores. Verify read redirect, browser isolation, force login and refresh cancellation using fakes. | Tested |
| PS-02 | `Services/API/PolestarGraphQLClient.swift`, `PolestarVehicleDiscovery.swift`, `PolestarGRPC*.swift`, `PolestarHTTP2Transport.swift`, portal fetch/assembler, `Services/Refresh/ProviderRegistry.swift` and stream/fallback siblings | Consumer, portal and augmented mode; quota, reconnects, origin, partial reads and commands | Transport/client adapters with sanitized JSON and binary fixtures. `PolestarHTTP2TrailerTests`, `PolestarStreamingReadTests`, `PortalFallbackTests`, `DataPortalQuotaGovernorTests`. | Tested |
| VOLVO-01 | `Services/API/VolvoAPI+Authentication.swift`, `VolvoIdentityProvider.swift`, `VolvoCallback.swift`, `VolvoScopeCatalog.swift`: Volvo ID, hosted redirect and scope fallback | Granted/unknown scopes, location opt-in, account and regional availability | Native protocol handler and browser sign-in. `VolvoCallbackValidationTests`, refresh/scope/isolation tests. | Tested |
| VOLVO-02 | `Services/API/VolvoAPI+Telemetry.swift`, `VolvoModels.swift`, command catalog and transport | BEV/PHEV/ICE, capabilities, fuel, battery, lock/engine/climate, partial statuses and rate limits | Adapters plus existing `volvo-*.json`; port `VolvoEndpointFixtureTests` and command-list freshness tests. | Tested |
| CMD-01 | `Services/Coordination/CommandCoordinator.swift`, authorization and receipt ledgers, `Domain/RemoteCommand.swift`, command and capability policies | Opt-in, account/VIN, scopes, capabilities, sensitive/local consent, cooldown, undo, timeout, real verified result | Shared security pipeline and Windows Hello adapter. `CommandCoordinatorHardeningTests`, `RemoteActionAuthorizerTests`, `URLCommandRouterHardeningTests`. | Tested |
| ENERGY-01 | `Services/HomeCharging/Direct`, `HomeAssistantClient.swift`, `HomeAssistantSocket.swift`, `HomeChargerDiscovery.swift`, `HomeSessionSync.swift` | NexBlue, Easee, Zaptec, Home Assistant, pairing, measured phases/limits, session imports and commands | Shared normalized charger model with distinct vehicle state, fresh receipts and external schedule ownership. Source provider and session tests plus HA fixtures. | Tested |
| ENERGY-02 | `Services/HomeCharging/Tibber`, `Perific`, `Services/Market`, `Domain/GridTariff*.swift`, `ElectricityRate.swift`: direct/HA prices, spot, meter, live pulse, solar and other forecast adapters | Tibber, Perific, SE/NO presets, zone, currency, VAT, DST, power and provenance | Provider adapters and contract tests for timing, cost and weighted average parity. Each live piece now has a UI consumer: the Tibber live pulse presents as home power on the Now home-charger card (paired and Tibber-only models; `TibberLiveHomePowerTests`), the solar saved-location selection is the Settings electricity picker feeding the Now solar line, and Perific live/history load presents in the Settings electricity provider status (priced day summary, otherwise the live import/export suffix; `EnergyProvidersLiveReadingTests`). Perific has no Now-card consumer. | Tested |
| STORE-01 | `Services/Persistence/VehicleDatabase*.swift`, state store, ledgers, account store, recorder, retention and local data eraser | SQLite schema v13, preferences, per-car state, WAL, integrity, history exits and erase barriers | SQLite trip store implements scoped recording, persisted location consent, stale refresh rejection, retention and recoverable erasure. A separate typed preferences database now covers global, account and per-VIN settings with its own migration, transfer/reset and recorder consent bridge. App and startup wiring plus the ledgers are implemented and tested; cross-platform migration remains a follow-up. | Tested |
| EXPORT-01 | `Services/Persistence/VehicleDatabase+Backup.swift`, settings transfer, `Support/HistoryWorkbook.swift`, `GPXExport.swift`, diagnostics, handover and report builders | Read-only history JSON, allowlisted plist, CSV, XLSX, GPX, JSON, text, PDF and handover pack. Optional precise location | Native file/clipboard export. Cross-platform comparison and separate history migration provenance review. | Tested |
| AUTO-01 | `App/AppDelegate.swift`, `Services/Integration`, `Services/Notifications`, `CLI/CommandLineInvocation.swift` and command table, `Sources/HisingenIntents`, `Sources/HisingenWidget` | Schedules, geofences, calendar, reports, price alerts, routines, fleet, activation, 33 CLI specs, widgets, shortcuts and Control Center | Typed activation, CLI, Windows notifications, startup and supported calendar/widget equivalents. Validate signed packaging, all auth paths and power lifecycle. | Tested |
| RELEASE-01 | `.github/workflows/windows.yml`, `.github/workflows/release.yml`, `Scripts/release-support.py` | Exact-SHA validation, immutable assets, dependency gating and all-architecture evidence | Windows CI and Release share locked restore/audit, format, x64 tests/build, ARM64 build, PE/manifest/help/launch checks and an SPDX checkpoint. Release refuses absent/stale `windows-required` proof and publishes x64 standalone bytes only when the whole transaction verifies. Hosted/tagged evidence is still pending. | Blocked |
| RELEASE-02 | `Windows/scripts/package-msix.ps1`, `publish-validation.ps1` | Payload integrity, identity, publisher, architecture, activation, startup and trust | An allowlisted unsigned development package and conditional signed release package are implemented. Signed mode requires a production publisher, HTTPS timestamp and App Installer URL; packed/unpacked bytes and declarations are compared. No live certificate or feed test is recorded. | Blocked |
| RELEASE-03 | `Windows/scripts/validate-ci.ps1`, `docs/windows/HARDWARE-VALIDATION.md` | x64 and ARM64 release evidence | x64 is the only allowed release architecture. ARM64 compiles in CI but has no artifact or advertised runtime support until physical-hardware evidence for the exact package hash exists. | Blocked |

Documentation drift observed in the widget guide (current widgets and controls are present) and the threat model (dependencies and authorization details). The trip segmentation comment describes a stable distance source across a trip, while the code selects a source per interval. Preserve the tested code behavior and review source changes independently.

## Card and header inventory

The identities, labels, rules and source descriptions below come from [TabItemCatalog.swift](../../Sources/Hisingen/Domain/TabItemCatalog.swift). Every row has a native Windows placement behind the same availability checks and persisted composition. The P0 wave added the Car control cards and per-section gates; the PLAN wave is wiring every portable card into composed tabs. Manual UI verification of normal and unavailable states remains open. The feature column names the primary permission when the catalog declares one. Capability and sign-in checks can apply in addition.

| Stable ID | Intended tab | Surface | Source behavior | Primary feature | Summary destination |
| --- | --- | --- | --- | --- | --- |
| `vehicle-hero` | Now | Vehicle hero | Render, model badge, plate, and the at-a-glance state line. | `vehicleImage` | Full only |
| `vehicle-receipts` | Now | Command receipts | Outcome of remote commands still awaiting confirmation. | See availability rules | Full only |
| `vehicle-attention` | Now | Attention | Refresh errors and provider data warnings. | See availability rules | Full only |
| `vehicle-exceptions` | Now | Needs Attention | Alarm, open panel, tyre, fluid and software exceptions. | See availability rules | Full only |
| `vehicle-weather` | Now | Ambient Conditions | Weather at the vehicle's reported position. | `vehicleWeather` | Full only |
| `vehicle-charging` | Now | Charging | Charge level, power, connector state and completion time. | `chargingDetails` | Full only |
| `vehicle-home-charger` | Now | Home charger | What the home charger reports: wall power, session energy and its plan. Needs a saved charger login. | See availability rules | Plan |
| `vehicle-fuel-engine` | Now | Fuel & Engine | Fuel level, range and combustion engine state. | See availability rules | Full only |
| `vehicle-readiness` | Now | Vehicle readiness | Whether the car is ready to drive, and what is not. | See availability rules | Plan |
| `vehicle-openings` | Now | Doors & Openings | Door, window, frunk and tailgate state. | `exteriorStatus` | Car |
| `vehicle-tyres` | Now | Tyre Status | Per-wheel pressure schematic and iTPMS state. | `tyreAndWarnings` | Full only |
| `vehicle-location` | Now | Vehicle Location | Parking position, address and Apple Maps link. | `vehicleLocation` | Car |
| `info-overview` | Car | Overview | Studio render with exterior angle and interior switcher. | `vehicleImage` | Full only |
| `info-freshness` | Car | Reading Freshness | What the vehicle reported, and what it left out. | See availability rules | Full only |
| `info-doors` | Car | Doors & Openings | Every opening with per-panel lock state. | `exteriorStatus` | Full only |
| `info-tyres` | Car | Tyres | Pressure schematic with recommended ranges. | `tyreAndWarnings` | Full only |
| `info-fluids` | Car | Fluids & Lighting | Fluid levels and lamp warning flags. | `vehicleHealth` | Full only |
| `info-software` | Car | Software & Updates | Full software state including release notes. | `softwareUpdates` | Full only |
| `info-location` | Car | Parking Location | Address, coordinates, altitude and a map. | `vehicleLocation` | Full only |
| `info-weather` | Car | Ambient Conditions | Weather at the vehicle's reported position. | `vehicleWeather` | Full only |
| `info-trip` | Car | Trip Computer | Manual and automatic trip meters. | `tripMeters` | Full only |
| `info-powertrain` | Car | Powertrain & Specs | Architecture, performance and capacity figures. | `vehicleIdentity` | Full only |
| `info-battery-health` | Car | Battery Health | State of health, degradation and usable capacity. | `batteryDiagnostics` | Full only |
| `info-battery-diagnostics` | Car | Battery Diagnostics | Raw battery state, module health and energy use. | `batteryDiagnostics` | Full only |
| `info-air-quality` | Car | Air Quality | Cabin AQI, particulate matter and clean-zone state. | `airQuality` | Full only |
| `info-connectivity` | Car | Connectivity & Wake | Modem state, signal strength and wake reason. | `connectivityDiagnostics` | Full only |
| `info-service` | Car | Service Schedule | Distance and time to the next service. | `vehicleHealth` | Full only |
| `info-warranty` | Car | Warranty & Protection | Factory warranty and corrosion coverage. | See availability rules | Full only |
| `info-exterior` | Car | Exterior & Styling | Paint, wheels and exterior equipment. | `vehicleIdentity` | Full only |
| `info-interior` | Car | Interior & Cabin | Upholstery, steering orientation and cabin equipment. | `vehicleIdentity` | Full only |
| `info-charge-locations` | Car | Saved Charge Locations | Saved charging locations and their aliases. | `chargeLocations` | Full only |
| `info-factory-build` | Car | Factory Build & Identity | Build week, factory specification and market data. | `vehicleIdentity` | Full only |
| `info-capabilities` | Car | Vehicle Capabilities | Which provider capabilities this exact car reports. | See availability rules | Full only |
| `info-activity` | Car | Vehicle Activity History | Local log of telemetry changes and commands. | See availability rules | Full only |
| `history-overview` | Log | Overview | Period totals for distance, energy and cost. | See availability rules | Full only |
| `history-activity` | Log | Observed Changes | Observed changes recorded in this period. | See availability rules | Full only |
| `history-warnings` | Log | Warning Timeline | Vehicle warnings recorded in this period. | See availability rules | Full only |
| `history-month` | Log | Month Comparison | This month against the previous one. | See availability rules | Full only |
| `history-air-cleaning` | Log | Air Cleaning | Cabin cleaning cycles and their runtime. | See availability rules | Full only |
| `history-emissions` | Log | Emissions | Avoided and actual tailpipe emissions. | See availability rules | Full only |
| `history-driving-patterns` | Log | Driving Patterns | When and how the car is driven. | See availability rules | Full only |
| `history-distance` | Log | Distance | Distance over time for the selected period. | See availability rules | Full only |
| `history-monthly-mileage` | Log | Monthly Mileage | Distance per month across the whole record. | See availability rules | Full only |
| `history-reports` | Log | Period Report | Distance, energy, cost, maintenance and depreciation for a week or month. | See availability rules | Full only |
| `history-trips` | Log | Trips | Segment list with search, sort and hiding. | See availability rules | Full only |
| `history-charging-sessions` | Log | Charging Sessions | Session list with energy, cost and location. | See availability rules | Full only |
| `history-charging-curve` | Log | Charging Curve | Power curve of the selected session. | See availability rules | Full only |
| `history-monthly-charging` | Log | Charging by Month | Energy and cost per month. | See availability rules | Full only |
| `history-charge-locations` | Log | Charge Locations | Where charging happened, and how much. | See availability rules | Full only |
| `history-charging-history` | Log | Charging Summary | Charging totals, power, timing and cost for the selected period. | See availability rules | Full only |
| `history-fuel-economy` | Log | Fuel Economy | Measured consumption between fill-ups. | See availability rules | Full only |
| `history-recent-fills` | Log | Recent Fill-ups | Logged fill-ups with price and odometer. | See availability rules | Full only |
| `history-efficiency` | Log | Efficiency | Consumption per distance over time. | See availability rules | Full only |
| `history-consumption` | Log | Consumption | Combustion consumption over time. | See availability rules | Full only |
| `history-odometer` | Log | Odometer | Mileage progression across the record. | See availability rules | Full only |
| `history-battery-health` | Log | Battery Health | State of health over time. | See availability rules | Full only |
| `history-tyre-pressure` | Log | Tyre Pressure | Tyre pressure readings over time. | See availability rules | Full only |
| `history-air-quality` | Log | Air Quality | Cabin and outside particulate matter over time. | See availability rules | Full only |
| `history-cabin-climate` | Log | Cabin Climate | Cabin temperature and climate runtime. | See availability rules | Full only |
| `history-automations` | Log | Automations | Audit trail of every remote command sent. | See availability rules | Full only |
| `controls-banners` | Plan | Command status banners (header) | Sent, failed and offline notices, above the controls. | See availability rules | Full only |
| `controls-climate` | Plan | Climate controls | Cabin temperature, seat heating and air cleaning, where the car offers them. | `remoteClimate` | Full only |
| `controls-engine` | Plan | Engine controls | Remote start and stop for combustion vehicles. | `remoteClimate` | Full only |
| `controls-charging` | Plan | Charging controls | Charge target, current limit and charging override. | `remoteCharging` | Full only |
| `controls-charging-planner` | Plan | Smart Charging Planner | The departure-aware charging plan for this vehicle. | `smartChargingPlanner` | Plan |
| `controls-access` | Car | Lock controls | Lock, unlock and tailgate control. | `remoteLocks` | Full only |
| `controls-windows-locate` | Car | Windows, honk & flash | Window closing, honk and flash to locate. | `remoteWindows` | Full only |
| `controls-ota` | Car | Vehicle software controls | Install an available software update now. | `remoteOTA` | Full only |
| `controls-routines` | Plan | Routines | Save a sequence of commands to send in order, such as starting climate, setting a charge target and locking. | See availability rules | Full only |
| `vehicle-switcher` | Now | Vehicle switcher (header) | Chips for moving between the vehicles on this account. | `multipleVehicles` | Full only |
| `info-nav-bar` | Car | Section jump bar (header) | Freshness line, jump menu and the vehicle report menu. | See availability rules | Full only |
| `history-period-picker` | Log | Period picker (header) | 7 / 30 / 90 day, year, all and custom range controls. | See availability rules | Full only |

Retired IDs are `vehicle-more`, `vehicle-identity-detail`, `vehicle-lighting`, `vehicle-climate`, `vehicle-software` and `vehicle-diagnostics`. Older layouts also contain `vehicle-charging-planner` and `controls-receipts`, now aliases for `controls-charging-planner` and `vehicle-receipts`. Windows layout migration and all five summary routes remain pending. [CardView.swift](../../Sources/Hisingen/Domain/CardView.swift) · [TabItemAvailability.swift](../../Sources/Hisingen/Domain/TabItemAvailability.swift)

## Searchable Settings destinations

Every destination is implemented through `SettingsPanelBuilder`/`SettingsNavigation`, and search resolves each ID. The P0 close-out made `remoteAuthorization` a real anchored destination. Per-control parity and the "no inert preference" test remain tracked in the parity audit and [IMPLEMENTATION-STATUS.md](IMPLEMENTATION-STATUS.md). [SettingsNavigation.swift](../../Sources/Hisingen/UI/Settings/SettingsNavigation.swift)

| Setting ID | Source label |
| --- | --- |
| `account` | Account |
| `remoteAuthorization` | Remote Command Permissions |
| `garage` | Garage & Fleet |
| `vehicleReferences` | Vehicle References |
| `appearance` | Appearance & Themes |
| `vehicleAppearance` | Vehicle Presentation |
| `menuBar` | Menu Bar |
| `panel` | Panel |
| `general` | Language & Units |
| `electricity` | Electricity Rate |
| `plannerSettings` | Charging Planner |
| `homeCharging` | Home Charging |
| `electricitySupplier` | Electricity Supplier |
| `gridTariff` | Grid Tariff |
| `houseMeter` | House Meter |
| `tabLayout` | Tabs & Cards |
| `nowControls` | Controls on Now |
| `chargingLayout` | Charging Stat Order |
| `vehicleData` | Vehicle Data |
| `remoteFeatures` | Remote Controls |
| `vehicleCapabilities` | Vehicle Capability Matrix |
| `automation` | Automations |
| `notifications` | Notifications |
| `plannerAlerts` | Charging Planner Alerts |
| `privacy` | Privacy |
| `localData` | SQLite Storage & Data |
| `backup` | Settings Backup |
| `updates` | Hisingen Updates |

## Feature permissions and command cases

A typed preferences store and command authority now supply global, account and per-VIN defaults, scoped resets and per-vehicle capability checks; the individual feature controls and native settings pages are implemented and automated-tested (`SettingsDestinationSweepTests`: every catalog destination resolves and has a build case, and every feature permission has a consumer outside the Settings writer, with no documented consumer gaps) — **Tested**. Manual native walk-through remains open (see WINDOWS-PARITY-STATUS.md). [AppFeature.swift](../../Sources/Hisingen/Domain/AppFeature.swift)

`vehicle-identity`, `owner-greeting`, `vehicle-image`, `charging-details`, `vehicle-availability`, `vehicle-health`, `exterior-status`, `tyre-and-warnings`, `software-updates`, `charging-schedule`, `charge-locations`, `climate-status`, `trip-meters`, `connectivity-diagnostics`, `air-quality`, `battery-diagnostics`, `vehicle-weather`, `vehicle-location`, `multiple-vehicles`, `notifications`, `update-checks`, `remote-climate`, `remote-precleaning`, `remote-charging`, `remote-schedules`, `remote-locks`, `remote-windows`, `remote-honk-flash`, `remote-ota`, `real-time-updates`, `smart-charging-planner`.

All 33 command cases are cataloged in the Windows command authority and CLI table with opt-in, capability, scope, parameter, confirmation, cooldown, duplicate and undo gates, and the provider adapters and Windows Hello owner verifier are implemented and deterministic-tested (`CommandDispatchTests.AllThirtyThreeCasesAreMappedValidatedAndFailClosed`, `CommandAuthorityTests`, `CommandParameterParityTests`); live command delivery is not yet verified — the opt-in live probes are read-only and interactive Volvo OAuth remains pending, and live testing stopped 2026-12-11. Windows command support is **Blocked** (pending live delivery verification). Preserve provider representation and delivery/confirmation distinctions, and test capability, explicit opt-in, consent, parameters, duplicates and receipts for each case. [RemoteCommand.swift](../../Sources/Hisingen/Domain/RemoteCommand.swift)

`startClimate`, `stopClimate`, `startPreCleaning`, `stopPreCleaning`, `lock`, `lockReducedGuard`, `unlock`, `unlockTrunk`, `openTailgate`, `closeTailgate`, `openWindows`, `closeWindows`, `flashLights`, `honkAndFlash`, `honkHorn`, `setChargeTarget`, `setAmpLimit`, `startChargingOverride`, `stopChargingOverride`, `setGlobalChargeTimer`, `setClimateTimer`, `deleteClimateTimer`, `scheduleOTA`, `installOTANow`, `cancelOTA`, `createChargeLocationAtCar`, `updateChargeLocationAlias`, `updateChargeLocationAmpLimit`, `updateChargeLocationMinimumSoc`, `setChargeLocationOptimisedCharging`, `deleteChargeLocation`, `startEngine`, `stopEngine`.
