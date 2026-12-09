# Windows ↔ macOS UI parity gap analysis

> **Historical audit.** This 29 Nov 2026 report records the gaps that motivated the parity pass.
> The P1/P2/P3 findings have since been implemented on `windows-parity-p0`; see
> [IMPLEMENTATION-STATUS.md](IMPLEMENTATION-STATUS.md) for the verified result and
> [SHELL-PLATFORM-EQUIVALENTS.md](SHELL-PLATFORM-EQUIVALENTS.md) for the recorded platform
> equivalents.

Read-only deep dive of every user-visible surface, performed 29 Nov 2026 on `feature/windows-foundation`.
Six independent reviewers compared the SwiftUI sources in `Sources/Hisingen/UI/` with the WinUI sources in
`Windows/src/Hisingen.App/Views/`. No builds, live calls, commits or secret access were involved.

**Status legend:** **PRESENT** = equivalent reachable in the app; **PARTIAL** = nearest equivalent exists but
with materially fewer fields, states or actions; **MISSING** = no UI, including where domain/service code exists;
**UNWIRED** = implemented in Windows code but never instantiated, subscribed or fed.

## Executive summary

The Windows shell has the right five-tab frame (Now / Plan / Log / Car / Settings) and a tray flyout, but most
of the macOS application is not reachable. Four causes account for the majority of the gap:

1. **Three finished controls are never mounted.** `ChargingPlannerCard`, `HomeChargerCard` and
   `CommandReceiptCard` have complete XAML + view models but zero instantiations anywhere in `Windows/src`.
2. **The shell projection feeds only a fraction of the view models.** `App.xaml.cs:1249-1292` sets model name,
   battery/range, target, charging state, temperature and error. `FreshnessText`, `ReadinessText`,
   `AttentionText`, `WeatherConditionText`, `ControlDetails`, `EnabledFeatures`, `ChosenControls` and
   `Capabilities` are never set. Consequence: 6 of 9 quick controls are hidden, the attention banner is always
   collapsed, and all capability-gated cards are absent.
3. **No command dispatch or schedule data reaches Plan.** `App.xaml.cs:1410` returns null schedules,
   `PlanPage.SetCommandDispatcher` and `ConfigureScheduleActions` are never called, so every schedule row is
   empty and every write action is hidden. Only 4 of 33 command cases have any UI entry point
   (`MainWindow.xaml.cs:1395-1401`).
4. **Most Settings destinations are placeholders and most preferences are inert.** 15 of 28 destinations render
   only "Not available on Windows yet"; of the 13 with controls, none has full parity. Language, privacy
   redaction, quiet hours, automation rules, panel size/density and interface-language preferences are stored
   but never applied.

Everything that needs vendor accounts or a signed identity is separately listed under **Externally blocked**.

---

## 1. Shell, navigation, tray and onboarding

| macOS feature | Windows | Gap |
|---|---|---|
| Composition-driven tab bar (hide/reorder/custom tabs) | PARTIAL | Fixed four tabs + gear (`MainWindow.xaml.cs:1091-1170`); no user tabs, no saved composition in the bar. |
| Narrow-width icon-only tab strip | MISSING | `MainWindow.xaml:43-50` only collapses the wordmark. |
| Shared scroll container, scroll-to-top on tab change, auto-scroll to failed command | MISSING | Each page owns its scroll position. |
| Pull-to-refresh gesture and horizontal tab swipe | MISSING | Refresh is button / Ctrl+R / F5 only. |
| Tab indicator slide + haptics | PARTIAL | Ctrl+1–9 exists; no animation or haptics. |
| Footer: garage switcher, relative update age, live-stream badge, update button | MISSING | Expanded shell has no footer. |
| Dismissible notice banners (icon, title, details, footnote, help, dismiss) | MISSING | `MainWindow.xaml:88-111` are plain non-dismissible text blocks. No retained-data, stale-reading or sign-in-expired banner. |
| Post-sign-in setup pass with presets and remote-authorization card | PARTIAL / UNWIRED | Onboarding completes at launch; preset handlers exist but `WelcomePage.xaml` has no preset controls; `AuthorizeRequested` has no subscriber. |
| Upgrade path: existing installs skip the pass | MISSING | `OnboardingComplete` defaults false; restored accounts still see onboarding. |
| Expired session reopens the panel at launch | MISSING | Only a Now-page message; tray stays resident. |
| Floating always-on-top charging mini panel | UNWIRED | Preference key + strings exist; no window, no controller, no close control. |
| Tray icon breathing/shimmer, display-sleep pause, battery tint | MISSING | Static ICOs only. |
| Fleet-wide tooltip, inline lock/battery title, per-car battery in Switch Vehicle | PARTIAL | Tooltip is selected car only; no lock/fuel, no per-car battery, no shortcuts. |
| Tray UIA accessibility actions (refresh, lock, climate, timers, OTA, save location) | IMPLEMENTED | Open Quick Controls in the compact tray panel. WinUI exposes the menu items through UI Automation. Vehicle actions use the host's scope, capability and confirmation checks. OTA and save location still require a provider that advertises and implements those commands. |
| Tray quick controls (12+ commands) | PARTIAL | Four commands: air cleaning, windows, locate, tailgate. Lock, climate, flash, honk, trunk, charge-now, timers, OTA and locations missing. |
| Maps / Copy VIN context rows, dormant-brand switch | MISSING | Refresh is the only extra row. |
| Check-for-updates menu item | UNWIRED | Event and menu code exist but host deliberately never subscribes (`App.xaml.cs:779-780`). |
| 200 ms refresh coalescing | MISSING | Every projection re-applies directly to both surfaces. |
| Global car cycling / indexed car selection | MISSING | Only one global hotkey. |
| Native popover arrow + autosaved panel frame, configurable close behavior | PARTIAL | Borderless `AppWindow` recomputed from tray rect; click-away/Escape only. |
| Panel size / density presets and live resize | MISSING | Fixed Standard preset; no UI for stored keys. |
| Main menu with Services / Window / Help | MISSING | No menu bar. |

**Present:** menu-bar residency, left/right click behavior, status priority ladder, tray theme awareness, CLI mode,
single-instance handoff, settings/quit items, global panel toggle.

---

## 2. Now tab

| macOS feature | Windows | Gap |
|---|---|---|
| Car studio render, angle strip, roll-in/crossover animation, interior view | MISSING | Now is text-only. |
| Per-reading freshness line ("Checked X · Reported Y"), report-lag threshold | MISSING | `FreshnessText` never projected; only cached/offline word. |
| Needs-Attention card (alarm, connectivity, service, openings, tyres, climate faults, timer sync, software) | MISSING | Whole card absent; `HasExceptions` never set. |
| Weather readings: outside/feels-like/humidity/wind/gusts/precipitation/AQI | MISSING | Single text line with condition + observed. |
| Departure advice and trip-derived range forecast | MISSING | No calendar lookup or range forecast. |
| Charging card: ready-at, cost-to-target, ~25 detail rows, curve | MISSING / UNWIRED | `ChargingPlannerCard` never mounted; only a charging-state word on a tile. |
| Charging history + CSV/JSON export | MISSING | — |
| Smart Charging Planner: window, prices, savings, attribution | UNWIRED | Control exists with three status cases but no host and no provider. |
| 48 h spot-price chart, solar forecast line, grid-carbon line | MISSING | No charting stack anywhere. |
| Home charger section: session energy, house-meter split, current-limit stepper | UNWIRED | `HomeChargerCard` never mounted. |
| Doors/openings card with silhouette and per-panel hotspots | MISSING | `SupportsOpenings` never set. |
| Tyre status card (iTPMS vs measured, wheel rings) | MISSING | `SupportsTyres` never set. |
| Location card: resolving address, maps links, speed/heading/accuracy, privacy | MISSING | `SupportsLocation` never set. |
| Departure-check disclosure | MISSING | `VehicleReadiness.AssessDeparture` exists with no UI. |
| Vehicle software card and dismissed-event handling | MISSING | — |
| Fuel level / distance-to-empty row | MISSING | Not in Now or Car specs. |
| Garage chip strip for multiple cars | MISSING | Compact panel has chips; Now does not. |
| Charge limit / current limit tiles with pencil editors | MISSING | Tiles hidden; `CanEditLimit` false because `ControlDetails` is null. |
| Air cleaning, windows, honk & flash, tailgate quick tiles | MISSING | Hidden; `EnabledFeatures`/`ChosenControls` never supplied. |
| Locks, climate, charging tiles with verbs, countdowns and send | PARTIAL | Tiles draw state text but tapping says "Choose the setting in Car first"; no commands sent. |
| Receipt chip with dismiss / verify / undo | UNWIRED | `CommandReceiptCard` never placed; receipts are plain shell text. |
| Numeric roll, staggered entrance, active-card breathing | PARTIAL | 120 ms crossfade only. |
| Chart accessibility descriptors, adjustable actions, header traits | PARTIAL | Basic names/help set; no adjustable semantics. |
| Dynamic type / RTL / `ViewThatFits` reflow | MISSING | Fixed 3/2/1 column grid. |
| Brand-specific empty-state copy, Swedish plate flag, per-brand silhouettes | MISSING | — |

**Present:** loading/empty/error panels, model name, battery/range figures, charge line with target tick,
three quick-control tiles, weather button/flyout, reduce-motion breath.

---

## 3. Plan and Controls tab

| macOS feature | Windows | Gap |
|---|---|---|
| Schedules list and 24 h ruler | PARTIAL | Rows and ruler exist but `SchedulesOf` always returns null; ruler uses clock-day not rolling 24 h; no legend. |
| Add / edit schedule sheet (climate vs charging, weekdays, validation, availability) | MISSING | Only enums; no dialog. |
| Schedule delete confirmation, context menu, timer-sync attention row | PARTIAL | Dialog implemented but unreachable because no delete action is ever enabled. |
| Calendar write-back from a schedule | MISSING | — |
| Charger schedule rows (HA plan, NexBlue timer) | MISSING | — |
| Home Assistant plan editor (target, deadline, preview, hold/resume/cancel) | MISSING | No client methods, no sheet; `EditPlanRequested` has no subscriber. |
| NexBlue overnight timer sheet | MISSING | No direct adapter. |
| Cheapest-window figures, savings, price source, attribution | PARTIAL | Inline figures show muted dashes; reusable card never mounted. |
| 48 h price curve, solar forecast, grid carbon | MISSING | — |
| Planner notices (tomorrow after 14:15, longer than outlook, own schedules) | PARTIAL | Status enum exists; no producer sets `Notice`. |
| Charge target slider + presets + projection | MISSING | No `setChargeTarget` UI. |
| Current limit slider + presets | MISSING | No `setAmpLimit` UI. |
| Charge Now / Resume Schedule | MISSING UI | Authority cases exist; no buttons. |
| Saved charge locations list + editor + delete | MISSING UI | All six authority/CLI cases exist; no UI. |
| Climate card: temperature, seats, steering, start/stop, Max Heat | MISSING UI | Only pre-cleaning is sendable. |
| Engine start/stop with runtime picker | MISSING UI | Authority + CLI only. |
| Locks / reduced guard / trunk / tailgate open | PARTIAL | Only CloseTailgate is wired. |
| Windows close/vent, flash, honk, honk+flash | PARTIAL | Only CloseWindows and HonkAndFlash wired. |
| OTA status, install now, 2/8/12 h schedule, cancel | MISSING UI | Authority + CLI only. |
| Banners: success/failure retry/undo/authorize, 45 s clock, VIN check | UNWIRED | `CommandReceiptCard` has buttons but no host. |
| Vehicle-offline banner, remote-controls footnote, re-probe capabilities | MISSING | — |
| Routines: create/name/order/delete steps, run + report | MISSING UI | `AutomationEngine` has `Routine`/`RoutineReport`; no editor. |
| Calendar preconditioning + planner auto-start controls | MISSING | — |
| Plan → Settings / Charging Alerts links | MISSING | `SettingsRequested` is documented as never raised. |
| Per-card enable/reorder, "no controls enabled" state | MISSING | Fixed XAML stack. |
| Sending overlays, per-command disable reasons, accessibility values | PARTIAL | Generic tile exists; no busy state or gate reason. |

**Present:** departure override UI shell, Open in Log link, schedule row skeleton, delete dialog (unreachable),
queued-timer toggle (never set true).

---

## 4. Log tab (macOS History)

| macOS feature | Windows | Gap |
|---|---|---|
| All charts: distance, energy, SoC/power/price/current/voltage curves, monthly bars, histograms, scatter, odometer, tyre, air quality, cabin temp, battery health, fuel price/economy | MISSING | No charting stack; log is a list + one numeric slope. |
| Session drill-down, scrub cursor, callouts, shared axes, legends, AX chart descriptors | MISSING | — |
| Period Report card (weekly/monthly, ownership, depreciation, maintenance, copy/export) | MISSING UI | Full report model + text/CSV writer exist uncalled. |
| Charging sessions: peak power, % added, note, overstay fee, anomaly flag, edit/add sheet, selection | PARTIAL | Rows show date, location, energy, attributed cost only. |
| Charging by month, locations + cost table, trends, wallbox split, day/night tariff, cheapest-slot shading | MISSING | Some domain helpers exist uncalled. |
| House-load rows, recording coverage, data-confidence notes | MISSING | — |
| Trips: duration, speed, temperature, drill-down, purpose buttons, map links, hide/restore, sort | PARTIAL | Rows show date, distance, estimated energy only. |
| Driving patterns, monthly mileage report, distance over time, temperature/consumption scatter | MISSING | `MonthlyMileage` domain helper exists, unused. |
| Fuel fill-up sheet, fuel economy/price charts | MISSING | `HistoryKind.Fuel` stored, never read. |
| Observations section: warnings, air cleaning, activity, battery level/plugged bands, parked drain, tyres, air quality, cabin temp | MISSING | Kinds stored, never shown. |
| Automation/command audit card (success rate, latency, failures) | MISSING | `CommandReceiptStore` has no Log UI. |
| Exports: CSV/XLSX/GPX/JSON for 8 datasets, session samples/prices, full backup, print/PDF, copy summary, monthly CSV | MISSING UI | `HistoryExporter` fully implemented and tested but has no production call site. |
| Search, filter chips, activity-type filter, jump menu, deep links | MISSING | Period + group only. |
| Truncation warning (3000 rows), stale/offline strip, empty-in-range detail | PARTIAL | Three terminal states exist; truncation and stale notices absent. |
| Per-card composition and empty states | MISSING | — |
| Reduce-motion / differentiate-without-color chart handling | MISSING | — |

**Present:** period presets, custom dates (no bounds), group filter, never-recorded / unreadable / empty-in-range
states, append-only paging, trips-inferred note.

---

## 5. Car / Info tab

| macOS feature | Windows | Gap |
|---|---|---|
| 25 Info sections grouped into Specifications / Access / Service / Battery | PARTIAL | Flat 5-category spec list; 10 categories have no values. |
| Hero: studio render, angle/interior strip, context menu, colour/upholstery pills | MISSING | — |
| Award vehicle passport + factory passport CSV export | MISSING | — |
| Powertrain specs: capacity reference, WLTP notes, connector, fuel, content codes | PARTIAL | Only drive type, kW, gearbox, gross weight. |
| Exterior/interior: steering, full climate state, thermal matrix, raw disclosures | PARTIAL | Only colour, upholstery, seats. |
| Service forecast + warranty/protection with coverage math | MISSING UI | Domain `EstimateForecast`, `Warranty` exist, never rendered. |
| Battery health (SoH, degradation, capacity, methodology) | MISSING | — |
| Battery diagnostics (~15 rows + raw fields) | MISSING | — |
| Capabilities + provider access/scope inspector | MISSING | Gate only. |
| Software & updates: state, schedule, release notes, failure explanation | PARTIAL | Build version row only. |
| Trip computer, odometer, regen, precise distance | MISSING | — |
| Connectivity & wake: signal bars, wake reasons, history chart | MISSING | Category gated but never rendered. |
| Fluids & lighting diagnostics | MISSING | — |
| Parking location, saved charge locations, activity history | MISSING | — |
| CleanZone air quality (AQI, PM2.5/10, HEPA life) | MISSING | — |
| Vehicle report copy/share/export, handover pack | MISSING | — |
| VIN copy button, privacy-sensitive flag, source/portal-ingest age detail | PARTIAL | VIN selectable; no copy or privacy marker. |
| Category segments (All/Specs/Battery/Status) | MISSING | Jump menu exists; no filtering. |

**Present:** provenance notice (asleep/offline/stale), availability codes + reading ages, jump scroll with
reduce motion, registration/internal ID/build rows.

---

## 6. Settings — 28 destinations

**Only 13 destinations have any controls:** `appearance`, `general`, `electricity`, `notifications`, `privacy`,
`localData`, `automation`, `tabLayout` (`SettingsPanelBuilder.cs:30-34`); `account`, `backup`,
`remoteAuthorization`, `remoteFeatures`, `updates` (`SettingsPage.xaml.cs:147-173`). The remaining **15 render
only "Not available on Windows yet"**. No destination reaches full parity.

| Destination | Status | Missing |
|---|---|---|
| `account` | PARTIAL | All credential controls: brand picker, health banner, Set Active, Re-sign In, Edit Credentials, Test Connection, Polestar ID/developer fields + VIN validation + quota, Volvo client keys + VIN, account list/switch, demo toggle, scope-aware sign-out dialogs. |
| `remoteAuthorization` | PARTIAL | Re-authorize / different-account menu, Volvo restricted scopes + per-scope summary, re-auth/force-login actions. |
| `garage` | MISSING | Fleet rows, reorder, detach/restore, nickname and per-car theme pickers, sign-out/reconnect. Per-VIN keys exist unbound. |
| `vehicleReferences` | MISSING | In-service date, capacity, WLTP range fields with validation. Keys exist unbound. |
| `appearance` | PARTIAL | Three-button mode tiles, theme scope/category grid, swatches, **custom theme editor** (name, three colour pickers, previews, delete), and selection of stored custom themes (combo uses shipped palettes only). |
| `vehicleAppearance` | MISSING | Studio preview, render-angle grid, badge/plate position, label format, readings-position controls. |
| `menuBar` | MISSING | Display style picker with preview, Dock toggle, dynamic tint toggle. |
| `panel` | MISSING | Floating panel toggle, auto-close, size presets, custom width/height sliders, preview, reset, content density. |
| `general` | PARTIAL | Real time-format enum; temperature, tyre pressure, fuel volume/economy and energy-consumption pickers with cascade; immediate apply. |
| `electricity` | PARTIAL | Country/zone, contract/provider, markup/tax/grid-fee, VAT, live price + source, wider validation range, night tariff, fallback rate. Grid carbon + API key, idle/overstay fees are entirely missing; all values labelled "not read yet". |
| `plannerSettings` | MISSING | Feature toggle, charger power, solar size/tilt/azimuth, auto-start confirmation, keep-awake. |
| `homeCharging` | MISSING | HA address/token, discovery, charger picker, 9-field entity mapping, pairing, network fee, import/reconnect/erase, direct Easee/Zaptec/NexBlue/Tibber sign-in. Clients exist with no UI. |
| `electricitySupplier` | MISSING | Tibber connect, home picker, status rows, energy/price charts. |
| `gridTariff` | MISSING | Region/tariff pickers, fuses, fee fields, high-load hours, fixed fee, live fee row, tariff advisor. |
| `houseMeter` | MISSING | Perific login, meter picker, live power, disconnect. |
| `tabLayout` | PARTIAL | Card layout picker, drag reorder, tab rename/duplicate/symbol, New Tab sheet, card search, rows-per-page, availability deep links, full Add Cards sheet. |
| `nowControls` | MISSING | Quick-control tile grid with order badges and blocker reasons, limit-step picker. |
| `chargingLayout` | MISSING | Charging stat order editor. |
| `vehicleData` | MISSING | 32 per-feature toggles with capability badges, subsection headers, three bulk actions. |
| `remoteFeatures` | PARTIAL | Eight per-command toggles with capability/scope badges and permission deep link. |
| `vehicleCapabilities` | MISSING | Capability filter, support pills, CSV export, degraded notices, reported-commands list. |
| `automation` | PARTIAL | Only one master toggle. Scheduled actions, arrival/departure triggers, broadcast, recurring report, calendar preconditioning, planner auto-start — engine/store exist with no editor. |
| `notifications` | PARTIAL | Master switch, ~25 per-event toggles, thresholds, planner alerts, test notification, reminders permission. Only four rows rendered. |
| `plannerAlerts` | MISSING | Dedicated destination: cheap-window, tomorrow's prices, price-threshold alerts. |
| `privacy` | PARTIAL | "Require owner authentication" is filed under remote permissions; no Keychain/SQLite copy; redaction toggle has no visual effect. |
| `localData` | PARTIAL | DB stats, schema notice, erase-on-sign-out, charging-history toggle, vacuum/prune, CSV exports, full JSON backup, live API diagnostic inspector, three-way/fleet location clear and scoped wipes. |
| `backup` | PARTIAL | plist vs JSON format, 1 MB cap, pre-import confirmation, subsystem refresh notification. |
| `updates` | PARTIAL | Everything except one auto-check toggle: signed feed copy, channel label, Check Now, frequency, auto-download, version/build/GitHub footer. |
| Shell/navigation | PARTIAL | Ten-section sidebar filter, animated indicator, last-tab restoration, in-settings deep links, source availability gating. |

Also: ~40 transferable preference keys have no visible control that sets them, and most `Settings.*` resource keys
used by the panel builder are absent from `en-US/Resources.resw`, so English fallbacks appear in all 15 locales.

---

## 7. Cross-cutting behaviors

| Behavior | Windows | Gap |
|---|---|---|
| Interface-language override | INERT | Preference stored; no culture/`ResourceLoader` override. |
| Locale-driven dates/decimals/clock | PARTIAL | Domain rules exist; pages use `CurrentCulture`; time format applied only to tray. |
| Privacy screenshot mode | INERT | Preference stored; no view blurs VIN/plate/coordinates. |
| Notification quiet hours | INERT | Policy implemented; controls exist; policy built with only `PrivateDetails`. |
| Per-alert switches / sound / badge / daily summary | PARTIAL | Authority has all flags; publisher emits only offline/alarm + a few readings. |
| Notification deep links / quick actions | MISSING | Authority supports them; app publishes empty payloads and toast has no buttons. |
| OS permission banner + Open Settings link | MISSING | Registration failure swallowed. |
| Automation rule authoring | MISSING | Engine, store, host all exist; no UI can write a rule. |
| Home Assistant setup/discovery UI | MISSING | Client + session host exist; no address/token entry. |
| Direct charger providers (Easee/Zaptec/NexBlue) | MISSING | No transports. |
| `hisingen://` scheme registration and command routing | PARTIAL | OAuth fields parsed only; manifest registers no protocol; activation accepts Launch only. |
| CLI read-only listing (`vehicles/list`, `status`) | PARTIAL | Command names exist; dispatcher returns a summary; no CLI without a selected car. |
| Update checks / updater / tray badge | INERT | Preference toggle only; event unsubscribed; `LocalReleaseAudit` uncalled. |
| Rich redacted diagnostics export | PARTIAL | ZIP of text logs only; no API-log partitions, DB stats, command audits, or export from sign-in failure. |
| Custom themes | DOMAIN ONLY | Contrast math exists; no store, editor or runtime application. |
| Per-car theme overrides | DOMAIN ONLY | Resolver + keys exist; no Garage control or VIN-aware runtime selection. |
| Dynamic type / typography ramp | MISSING | Fixed font sizes; text scale used only for column count. |
| Motion token system, press feedback, occlusion-based ambience | PARTIAL | On/off honoured; no token library or cross-fade. |
| Adjustable/announced accessibility actions | PARTIAL | Names/help widely set; no adjustable pattern or dynamic announcements. |
| App Intents / Shortcuts / Spotlight / widgets | MISSING | Platform-specific, not implemented. |

---

## 8. Externally blocked (not fixable in this checkout)

- **Vendor authorization.** Volvo's legacy authorize endpoint returns HTTP 400 for both scope tiers; Polestar's
  Keycloak login is a JS SPA. No approved accounts, clients, vehicles or chargers were provided. This blocks
  end-to-end verification of sign-in, telemetry, commands, automation dispatch and live Home Assistant sessions.
- **Signed/packaged identity.** Protocol activation, notification COM registration and any future updater need a
  packaged/signed app; the current build is `WindowsPackageType=None`.
- **Hosted CI / macOS-Xcode vectors / hardware.** Windows workflow not yet executed hosted; Swift tests unrun;
  Windows Hello needs real hardware; physical DPI/Narrator and Antislop Delivery Gate remain unverified
  (required skill files absent on this machine).

---

## 9. Recommended order

**P0 — wire what already exists (largest parity gain per change)**
1. Mount `ChargingPlannerCard`, `HomeChargerCard`, `CommandReceiptCard` and feed them.
2. Complete the shell projection: capabilities, chosen/enabled controls, freshness, readiness, attention, weather
   and control details. This unblocks six quick controls and several Now cards.
3. Wire `PlanPage.SetCommandDispatcher` and real schedules; expose the 29 command cases lacking UI.
4. Apply stored preferences: language, privacy redaction, quiet hours, panel size/density.
5. Add automation rule editor and Home Assistant setup UI.
6. Add the post-sign-in setup pass and fix the upgrade/expired-session paths.

**P1 — new user-visible surfaces**
- Account credential forms and sign-out dialogs; custom theme editor; Garage/vehicle-references;
  full Notifications + Planner Alerts; electricity pricing, grid tariff, house meter, Tibber;
  schedule/location/HA-plan/NexBlue editors; History charts and exports; Car detail cards;
  update checks and rich diagnostics; tray quick-control breadth and accessibility actions.

**P2 — parity polish**
- Gestures (pull-to-refresh, swipe, drag reorder), haptics, motion tokens, dynamic type, tab composition UI,
  narrow tab strip, dismissible banners, footer, deep links, localized shortcuts and platform integrations.
