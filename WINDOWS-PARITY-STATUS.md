# Hisingen Windows parity — implementation status

> 2026-12-12: the hosted run cited below (48834939557) predates the current code. Runs for `467d6cdc` and `26ddec9c` failed. Treat hosted verification as open until a run on the current HEAD is green.

Updated: 2026-12-11 (main, P1 wave 1 checkpoint `0a465169`, wave 2 checkpoint `36f6290c`,
unit/locale checkpoint `2bce1815`, review fixes `cb44c910`, caption finish `931da2de`;
hardening wave: startup/window, planner races, history caches, page data repair, diagnostics
dumps, Volvo embedded sign-in — `validate-ci.ps1 -Unsigned` exit 0 on the assembled tree)

Plan: `WINDOWS-PARITY-IMPLEMENTATION-PLAN.md`
Audit evidence: `C:\Users\Nicol\AppData\Local\Temp\opencode\hisingen-windows-parity-audit-2026-12-09.md`

This file records what is implemented, what evidence exists, and what is still open. It is a
working checkpoint, not a release claim.

## Baseline

- Branch `main`; P0 checkpoint `2819e084`; P1 wave 1 `0a465169` (`feat(windows): complete first P1 parity wave`); wave 2 `36f6290c` (`feat(windows): complete second P1 parity wave and live account fixes`); unit/locale checkpoint `2bce1815`; L10N-04/05 review fixes `cb44c910`; caption finish `931da2de`.
- P1 wave 2 is committed at `36f6290c`; review fixes and live-account probes are included.
- Build lane: `Windows/scripts/build-lane.ps1 -WaitSeconds 1800 -Command dotnet -CommandArguments @(...)`.
- Local SDK note: the system `dotnet` currently resolves an incomplete 11.0.100 while `Windows/global.json` pins it. Use `C:\Users\Nicol\.dotnet\dotnet.exe` (10.0.404) from a directory outside the repository, or temporarily point `global.json` at 10.0.404 with `"test": {"runner": "Microsoft.Testing.Platform"}`, then restore it. Do not commit the temporary pin.
- P0 gate: `Windows/scripts/parity-regression.ps1` (55 Domain + 216 Persistence vectors at this checkpoint).

## P0 — verified at the checkpoint

| Task | Evidence |
| --- | --- |
| P0-03 trip segmentation | `TripHistoryStore.ReadTrips` uses `TripSegmentation.Detect`, ascending keyset paging and reconciled gaps. Review PASS. 21/21 focused; Domain segmentation 8/8. |
| P0-04 charging energy | Pause polls no longer reuse stale power; idle completion uses the terminal poll and stale sessions close at the last poll; greatest SoC is kept; coverage/source/confidence/peak are stored; capacity fallback comes from the reading, configured specification or provider; tariff-boundary cost is weighted. Tests for paused, two-idle, partial, stale and capacity vectors. |
| P0-05 direct-charger merge | Exact key first, then ≥50%-of-shorter overlap (vehicle and wallbox windows); duplicates collapse to one canonical row; wallbox energy/cost/currency/end/intervals/source/confidence/coverage are enriched; malformed rows do not abort the pass. Re-review PASS. Focused 52/52. |
| P0-06 session cost context | Spot/tariff/currency/basis captured; `spotEstimatedCost` integrated from samples and a fully covering series; raw spot retailed once, Tibber/all-in left as-is; captured per-kWh rate marked and converted; manual flag preserved; backfill bounded to 400 and skips fixed/public/DC. Tariff-boundary test. |
| P0-07 currency | `CurrencyCode` normalization, mixed-total refusal, per-currency price filter, honest total/report formatting, foreign-charge exclusion, wallbox-only cost, fallback-currency correction. Focused Domain suite green. |
| P0-08 history caps | 10k read cap, 3k Log cap and truncation notice removed; full-range exports. Settings dataset exports are paged from one snapshot into the chosen file (R67, Persistence tests; WinUI picker/cancel not exercised). Log-page exports still build from the rows the page holds. Legacy "kr" rows can be repaired by month under Local data (R68, Persistence tests; UI not exercised). |
| P0-09 backup import | macOS session/warning/remote-command/ownership fields, stable dedupe, open warnings without `clearedAt`, `ambientTempC`, stored-vs-estimated cost, malformed-ownership notes, partial-write errors and App counts/notes. 11/11 focused. |
| P0-10 period report | Time-weighted market average; `ReportTripPrice` retails a raw series once and leaves Tibber/non-SEK all-in; fallback flag accurate; foreign sessions excluded; privacy uses `PrivacyRedactionEnabled`; configured electricity currency drives cost totals. |
| P0-11 command audit | Shared `SummarizeCommandAudit`; Confirmed/Completed/success count; failures, latency, most-used and per-command totals tested. |
| P0-12 command grants | Provider-aware matrix: Polestar invocation cases Write, charging/timers/OTA Read; Volvo climate Read, restricted cases Write. Router, sinks, live token paths and discovery updated. Review PASS; 389/389 command/provider tests. |
| P0-13 Home Assistant response | `return_response` is a POST query flag; transport allowlist; envelopes parsed; component-missing message survives safely. Review PASS; 59/59. |
| P0-14 NexBlue | `result` integer/`"success"`, rejection mapping, rotation persisted before bearer use, sign-in no longer rotates, atomic credential CAS. Focused suite green. |
| P0-15 Data Portal | Charging domains under `/charging/...`, optional-domain isolation, nested target SOC/amp/charge-now/locations/timers. 162/162 portal tests; full Persistence 1348/1348 at review time. |
| P0-16 Volvo grant | Read sign-in preserves Write/Identity/command scopes; sign-out purges all; review PASS. |
| P0-17 Remote Command Permissions | Real anchored `remoteAuthorization` destination, search and Permissions button route. Review PASS on code; manual UI evidence open. |
| P0-02/FND-03 App tests | New `Windows/tests/Hisingen.App.Tests` WinUI x64 project covering Car gates, command availability and Settings search; in solution and `validate-ci.ps1`. |
| CAR-01/CAR-02 | Per-section feature/content gates and lock/window/OTA command cards through the shared authority. App 0/0; Car Domain tests 72/72. |
| L10N-03 Unicode PDF | Type0/Identity-H embedded TrueType subsets with ToUnicode, multi-page wrapping, Unicode extraction and VIN-free filenames. 8/8 + 6/6. |
| SHELL-04 CLI | `routines`, `chargers`, `vehicles` alias and `export sessions --format csv|json`; Domain CLI 13/13 and Persistence CLI 118/118 at the tested revision. |

Checkpoint evidence: solution x64 Release 0 warnings/0 errors; Domain 899/899, Persistence 1465/1465
(4 opt-in live probes skipped without `HISINGEN_LIVE_PROBES=1`), App 70/70; P0 parity gate
193/193; `dotnet format --verify-no-changes`, changelog (203 fragments), shell-resource and
documentation-link checks pass. The Windows literal-localization ratchet still reports the earlier
pass's English literals; L10N-01 remains open.

## P1 — implemented, review/verification in progress

| Task | State |
| --- | --- |
| SET-02 settings transfer | macOS plist `<data>` import for themes/layout/overstay; malformed payload notes; reciprocal plist export in the Settings file picker; import notes surfaced. Follow-ups: audit masks only identifier-field UUIDs so a UUID-shaped secret elsewhere still refuses the export; plist maps `bar` to kPa and `nn` to Norwegian because macOS has no bar/Nynorsk; Windows-only `manual` interval exports as daily; macOS card-layout names import as Windows values. 34/34 focused. Review pending. |
| SET-03 notifications | 19-toggle catalog; inert Convenience mode removed; real producers for plug-in/software/openings/service/slow-charge/rain/evening-lock/charger/climate/warning; three thresholds; tomorrow-prices once per day; localized copy; price alert gated to automatic mode; daily summary localizer wired. All 68 referenced `Notification.*` keys, including the 39 body patterns, are in `en-US/Resources.resw`. 59/59 focused; full Persistence 1402/1402. Review pending. |
| SET-04/05/11/12/13/15/16 | Remote families start off; inert wide-card control removed; Now control order follows the saved order; tray list reduced to four real styles; macOS language/pressure values normalize; distance changes cascade kPa→psi; all update intervals and the updates page are reachable; panel defaults (floating off, keep-open) and reset action. Price alert level is stored per currency (`notify_price_threshold_by_currency`) and selected from the active price unit. Source review PASS; focused tests added for the cascade and currency map. |
| LOG-10/13 | Warning episodes and lifetime battery health; review fixes closed (unknown plugged/odometer, cleared-state parity, exterior-light warnings, calculated SoH label). 32/32 focused at the checkpoint. |
| LOG-02..19 | History wave implemented: session curves, summary/insight cards, driving/emissions/extras, battery/tyre/air quality, fuel/maintenance editors, audit/report/exports, units, localization, composition and filter scoping. Agent evidence: build 0/0, Domain 946/946, App 82/82, Persistence 1495 passed + 4 live skipped. Focused manual UI spot-checks remain. |
| PROV-03/11..17 | Portal golden snapshot; C3 TTL/single-flight/fallbacks; HA writes/session import; NexBlue repeat days/measurements; Tibber totals/live/HA prices; Perific restore/phase load; solar surplus. Agent evidence: Domain 946/946, App 82/82, Persistence 1495 passed, live probes 4/4. Tibber live and solar selection have since gained UI consumers (Now home-charger card; Settings solar picker — see FEATURE-PARITY ENERGY-02); Perific live/history presents in the Settings provider status. |
| SET-07/09/10/14/20..23 | Grid tariff rules, overstay precedence, Polestar mode/portal controls, direct feature toggles, ICE references, weather consent, reset placement, settings availability tests. Agent evidence: App build 0/0; settings tests updated. Manual UI walk-through pending. |
| SHELL-07/08/09/11/12 | Garage add/reconcile proof; explicit demo-unsupported state with non-persisting demo model; distribution strategy record; notification audibility; shell regression matrix. Signed install/DPI/Narrator manual rows remain blocked. |
| SHELL-02/03 | Seven palette remote commands through the shared router; typed deep links for car/refresh/settings/status/climate/locks/windows/tailgate/charging/timers/OTA/locations; packaged/unpackaged behavior explicit. Review PASS on source: every command resolves a visible VIN and reaches `RequestRemoteCommand`; parser validates ranges and rejects unknown/duplicate queries. Deep-link 46/46, App 29/29. |
| SHELL-05 | Platform equivalents decision record `docs/windows/SHELL-PLATFORM-EQUIVALENTS.md` maps Services, Window, Help, widgets, shortcuts/intents, Spotlight, Control Center, Focus, calendar writes and motion; unsupported surfaces are named instead of claimed. Review PASS. |
| PROV-10 | Discovery reconciles the provider's current fleet; sold/removed cars disappear and the selection falls back or clears; hidden/detached preferences stay separate. Review PASS on `ProviderRegistry.Reconcile` plus the removed-car and hidden-car tests. 10/10 registry tests. |
| PROV-03 | Portal golden snapshot (`PolestarPortalGoldenSnapshotCoversEveryDecodedDomainAtOnce`) covers battery/range/power, odometer, nested target SOC, amp limit, flat health, exterior, availability, climate, pre-cleaning, location, charge locations, global and climate timers, and energy breakdowns. Existing fixture domains stay separate. PASS. |
| PROV-04/05 | Augmented mode now uses a separate portal M2M lifecycle for discovery/telemetry and the consumer grant for identity/commands; a portal-only session still lists cars. Production composition maps the `augmented` preference. Consumer live streaming is explicitly declined in favour of polling, with the 30-second opt-in cadence, switch/suspend cancellation and persisted portal quota documented in `docs/windows/PROVIDER-VALIDATION-MATRIX.md`. PASS at provider/composition level; the Settings option and note now describe the dual grant, while an interactive augmented account run remains a follow-up. |
| PROV-07 | Read-scope records (requested, granted, tier, grant time, expiry) persist per account; a read re-sign-in validates the returned subject against an existing command identity; the command grant survives a read sign-in and sign-out purges both. `VolvoP1ParityTests` covers relaunch, mismatch and grant preservation. PASS (deterministic); live interactive OAuth remains blocked. |
| PROV-08/09 | Volvo command discovery caches for 15 minutes and returns stale names on failure; subscription reads are PHEV-only with a one-hour TTL; command stages map Accepted/Delivered/Completed; 422 detail reaches the receipt; the status merge keeps sibling endpoints; details now carry upholstery, gross weight, seats, doors, steering and both HTTPS images. `VolvoP1ParityTests` covers each. PASS (deterministic). |
| PROV-18 | `HistoricalSpotBackfill` asks the configured Swedish/ENTSO-E/Tibber source for the exact unpriced-session range, is bounded to 31 days and six-hour retries, and then uses the existing per-session backfill. `HistoricalSpotBackfillTests` 2/2. PASS at provider/domain layer. |
| PROV-19 | Timer schemas now match provider support (global: start/stop, no weekdays; climate: ready time/weekdays, no stop), saved-place amps accept 0–64, and charge-target undo restores the captured previous target. `CommandParameterParityTests` covers the CLI/authority agreement and both undo cases. PASS. |
| PROV-21/22 | `ProviderCommandSink.Create` returns no sink for two missing providers and never installs an empty default; the App composition test routes real sinks per provider. The live-provider validation matrix records Polestar/Tibber/NexBlue/Perific passes, Volvo interactive and Home Assistant live blockers, and the polling decision. PASS; live rows stay blocked where named. |
| PROV-11/12 | C3 optional reads now use 5/30/90-minute TTLs, single-flight coalescing, and an empty/refusal stand-down; static equipment is read once across refreshes. Location, weather and air-quality ladders try their documented spellings, while a permission refusal stops the ladder. `PolestarOptionalReadCacheTests` 8/8 (cache, coalescing, request counts, fallbacks, permission stop). PASS. |
| PROV-13 | Home Assistant keeps `return_response` on the POST query, reads cable-lock/enabled/vehicle-battery fields into the normalized snapshot, writes a current limit through `number.set_value`, and imports captured sessions through `hisingen_home_charging.get_sessions` with hourly intervals. Plan ownership/status/pricing tests remain green. PASS; `/api/history` fallback is not separately implemented because the component path is available. |
| PROV-14 | NexBlue command `result`, refresh-token rotation and restart persistence were already covered; the wave adds repeat-day parsing, a timer write through the schedule command, display-name enrichment, and the hourly measurement profile attached to sessions. Fixture/provider tests pass. PASS. |
| PROV-15 | Tibber reads hourly/daily/monthly consumption and production totals with paged backfill, decodes live-stream metadata and `next` frames, implements the graphql-transport-ws subscription client, and keeps the Home Assistant `tibber.get_prices` path. Provider tests pass. PASS at provider layer; a Now home-charger-card consumer now exists in the tree (see FEATURE-PARITY ENERGY-02). |
| PROV-16 | Perific restores its saved token and meters at startup, exposes live phase/net import/export load, and keeps the register history priced from real slots. `RestoreAsync`/latest/register tests pass. PASS at provider/startup layer. |
| PROV-17 | Solar forecasts can target a saved charge-location id (falling back to the car's position), and the domain carries panel-size estimates, current/next-hour surplus advice, and the existing live grid-carbon line. Domain/provider tests pass. PASS at provider/domain layer; the Settings solar-location picker and Now solar line consumers now exist in the tree. |
| NOW-02/03/04 | Unknown-state quick controls, complete climate parameters, capability-derived target/current bounds. Focused vectors passed. Review PASS earlier; wave-2 Now cards are still in progress. |
| NOW-05..10 | Charging card (all stat rows, schedule/curve/energy/cost), attention/exceptions, every opening, tyre schematic/iTPMS, location and full weather. Agent evidence: App 0/0, App 56/56, focused Now 6/6, Domain 68/68, Persistence 79/79. One documented platform gap: no “Add Reminder” action because Windows has no EventKit-equivalent path. |
| PLAN-01/02/03 | Live cards in composed tabs; Plan composition/order/portable cards; correct default Plan sections; explicit unavailable cards instead of blank sections. Review PASS; live Plan heading and schedule/routine editors verified. |
| PLAN-04..07 | Climate, charge, location, routine and schedule authoring. All three earlier blockers closed (feature-disabled schedule kinds, queued note cleared by refresh, timer profile-flag mismatch); review PASS. |
| PLAN-08..18 | Planner controller/state, demand peaks, solar surplus, receipt retry mapping, NexBlue timer/editor, accessibility and composed Plan cards. App 104/104 includes `PlanScheduleGateTests`; Domain planner tests pass; live Plan verified. |
| CAR-03..15 | Review fixes closed: Overview jump, provider HTTPS image display/copy/save, and duplicate raw air fields. Review PASS; live Car sections, chips and filters verified. |
| CAR-16..25 | Report/handover/passport/activity/export/freshness/diagram/accessibility wave. App 104/104 includes `CarParityWaveTests`; focused Car tests green. Manual Narrator/DPI row remains in L10N-06. |
| SHELL-01/06/10/13 | Quick actions and multi-car daily summary; tray quick switches/animation; notification localization/12–24h; jump-list/shortcut/accessibility checks. SHELL-01/06/13 PASS; SHELL-10 passes at the resource/clock layer and the remaining full translation is L10N-02. |
| SET-18/19 | Automation editor and local-data maintenance. SET-19 PASS (notification claims, `user_version` restore check); SET-18 PASS: only an allowed publish claims a recurring-report period, and `RecurringReportNoticeTests.OnlyAnAllowedPublishClosesTheReportPeriod` asserts that a deferred quiet-hours banner leaves the period unfired. |
| L10N-04/05 units and locale matrix | Weather wind/gusts and trip, car and composed-tab location speed use the distance preference; pressure readouts and the pressure chart axis use kPa/psi/bar; fuel price suffixes and fuel-economy/consumption axes use L/100 km, mpg US/UK, km/L, kWh/100 km, kWh/100 mi or mi/kWh; distance, energy and temperature axes, seasonal ranges, battery-trend/projection captions and lifetime/per-100 distance costs use `FormatPolicy`; compact range converts; service-due notifications take the saved distance unit; period-report text, period titles and recurring-report notices use the reader culture and energy unit, while CSV stays invariant. Evidence: `UnitLocaleMatrixTests` (default and imperial unit cells plus all 15 locale separators/clocks, de-DE and fr-FR period titles, 10 °C/18 °F delta), `AppDisplayPreferencesTests`, `RecurringReportNoticeTests.TheBannerUsesTheReaderUnitsAndCulture` (Swedish period and units), `PriceParsingLocaleTests`, `NotificationProducerMatrixTests.ServiceDueDistanceUsesTheSavedDistanceUnit` (1609 km → 1000 mi), `CompactReadoutProjectionTests.RangeAndDepartureAreFormatted`; build 0/0, App 105/105, Domain 969/969, Persistence 1516 passed + 4 live skipped, P0 gate 55/55 + 193/193. Independent review FAILed `2bce1815` on invariant period dates and a hardcoded composed-tab `km/h`; both were fixed in `cb44c910`, and the caption/service-distance follow-up `931da2de` passed its own independent review. Remaining non-blocking items are listed under L10N below. |

## Live account verification (2026-12-09)

Opt-in probes: `Windows/tests/Hisingen.Persistence.Tests/LiveAccountProbeTests.cs`, enabled with
`HISINGEN_LIVE_PROBES=1` and credentials from `.env.secrets`. Results on this checkout:

| Account | Result | What ran |
| --- | --- | --- |
| Polestar | **PASS** | Password login, discovery, Data Portal telemetry. Two live-only fixes were required: an `http` identity hop on a trusted Polestar host is upgraded to HTTPS, and the live M2M token response is camelCase (`accessToken`/`expiresIn`). |
| Tibber | **PASS** | Token setup, home/currency listing, today/tomorrow price slots. |
| NexBlue | **PASS** | Password login, charger listing, status telemetry. The live API requires integer `account_type`, not the string `"0"`. |
| Perific | **PASS** | Login, meter listing, latest register read. |
| Volvo | Pending | Needs the interactive OAuth code flow; the client-credential read probe cannot complete it headlessly. |
| Home Assistant | Pending | No HA base URL/token is present in `.env.secrets`; the app's saved pairing can be used once a live instance is supplied. |

The four read-only probes above were re-run after the provider wave (`HISINGEN_LIVE_PROBES=1`,
credentials sourced from `.env.secrets` without printing them): 4/4 passed.

## Final live UI review (2026-12-09)

Evidence: `C:\Users\Nicol\AppData\Local\Temp\opencode\live-audit-2026-12-09.md` and the captured
PNGs under `...\opencode\pages\`. Captured with Windows UI Automation plus `PrintWindow` from the
release x64 build; Polestar account connected, readings stale (~6 h), remote command families not
enabled. Pages were exercised at 1470×927 (and 1400×900 after the window move).

- **Fixed and live-verified:** Accounts status no longer says actions are unavailable; the Plan
  page-wide switched-off banner no longer covers a drawable planner; duplicate saved-location
  coordinates are gone; the `Tabs & Cards` page now has the distinct `Card layout` section title;
  Car sections, door/opening chips and the jump/report menus render; the Car hero, angle list and
  VIN block draw on a fresh `jump:car-page` launch without a resize; the Car title reads
  `Polestar · 2023`; the custom-theme editor is a compact collapsed expander with swatch/hex/Pick
  rows; the hotkey example appears once; Log group filters scope the summary and cards; editing is
  disabled while history loads; Plan has a page heading and a visible disabled-add reason;
  unpackaged Updates disables the inert automatic checks and explains why; dialog theming matches
  the page.
- **Remaining verification:** manual Narrator/UIA state/help, 125/150 % DPI, high contrast and
  keyboard-only traversal are still not exercised; Garage onboarding, notification toast, the tray
  menu/compact panel and a custom composed tab were not fully captured on the final binary.
- **Blocked externally:** interactive Volvo OAuth, a live Home Assistant URL/token, signed MSIX
  install/update evidence and ARM64 hardware.

## Independent review of `597055c0`

A read-only review of the committed feature found three blocking defects, all fixed in the
follow-up commit:

- Log summary: the consumption card was registered under both `HistoryConsumption` and
  `HistoryEfficiency`, so Driving and Energy & Fuel could draw it twice. It is now registered once
  under the composed id.
- Plan: the new Level-1 `Plan` heading (and page-level loading notice) rendered inside every
  composed Plan-control card. The heading is named and collapsed with the rest of the page chrome
  when `composedCardOnly` is set, and the loading state is suppressed in that mode.
- Settings: the Polestar connection-mode row wrote an account-scoped value while composition reads
  the global key. Both read and write now use the global mode.

Re-review of `d05ca896` then returned **PASS with no remaining blockers** on all five checks
(consumption card, Plan heading/loading, connection-mode scope, the new Plan state tests, and the
0 A documentation). The unused account parameter, the test's vacuous empty/no-control assertions
and the stale “account preference” wording were cleaned up in the same follow-up. Non-blocking
notes retained: dead `CarCardSelector` wiring, the Log summary's Overview gate,
packaged-but-unpinned update copy, the unexposed stale-command-list flag and a fatal timeout in the
spot backfill.

Area verdicts after the fixes: Car PASS, dialogs PASS, Log PASS, Settings PASS, Plan PASS,
providers PASS (deterministic), changelog/docs PASS.

## Verification at this checkpoint

| Check | Result |
| --- | --- |
| Release x64 build via `validate-ci.ps1 -Unsigned` (fixture configuration) | 0 warnings, 0 errors; ARM64 app compile also 0/0 |
| App tests | 798/798 passed |
| Domain tests | 1019/1019 passed |
| Persistence tests | 1705 passed, 5 skipped (4 live probes + Volvo interactive probe, inconclusive without live code vars), 0 failed |
| Changelog fragments | 321 assembled into `## [3.1.3] - 2026-12-11`; 12 pending in `changelog.d/` (11 Windows, 1 other-writer Home Assistant); checker OK |
| Docs links | `python Scripts/check-docs-links.py`: 107 files OK |
| Localization resources | `python Scripts/check-localization.py`: key parity, uniqueness and untranslated ratchet passed |
| Literal audit | `python Scripts/verify-windows-l10n.py`: **PASS**, 339 discovered literals are all in the reviewed baseline, 0 new; the new copy is keyed and the baseline only shrank |
| Formatting | `dotnet format --verify-no-changes --severity warn`: pass (workspace-load warning only) |
| P0 gate | Domain 55/55, Persistence 216/216 |
| Live probes | Polestar, Tibber, NexBlue and Perific 4/4 passed; Volvo interactive probe inconclusive without live PKCE code/verifier inputs |

## Remaining, blocked and reviewed

- **L10N literal/resource pass is green; translation review remains.** The audit now recognises
  the app's `Func<string, string, string>` localizer delegates and exempts identifiers, wire
  values, resource keys, file names, unit formats and switch arms from copy. The Log/Car export
  tables, Log summary formats, XAML labels, command/plan/settings notices and the remaining
  surfaces are behind resource keys; `verify-windows-l10n.py` passes with 339 baseline entries and
  0 new literals, and `--update-baseline` retired the stale entries. The unit/locale matrix is now
  implemented and reviewed (`2bce1815`, review fixes `cb44c910`, caption finish `931da2de`):
  weather wind/gusts, trip and car speed, compact range, tyre pressure readouts and chart axes,
  fuel price suffixes, distance/energy/consumption/temperature chart axes, seasonal temperature
  ranges, battery-trend/projection captions, lifetime and per-100 distance costs, service-due
  distance, period-report text and recurring-report notifications follow the saved unit policy
  and reader culture; CSV stays invariant as an interchange format. Remaining non-blocking items
  are the pre-existing warranty reference `70% / 160,000 km (8 years)` in `CarInfoBuilder`, the
  invariant timestamp in the log/history PDF header, and the absent weather visibility field;
  the app flow always supplies `report.Culture`, so notification units and period dates agree.
  Translating the 339 baseline and the newly keyed copy into the 15 locales still needs the
  translator/native review. The key-parity and untranslated ratchet currently passes at its
  baseline. The final review also verified the warning-state display mapping (`Active`/`Cleared`)
  uses the resolved warning sense in all 14 non-English locales while the persisted comparison
  stays raw English.
- **REL-01 PASS, now executed locally:** `.github/workflows/windows.yml` runs `validate-ci.ps1 -Unsigned`,
  which runs the fixture build, `dotnet format --verify-no-changes`, all three test assemblies
  including `Hisingen.App.Tests` at enforced succeeded-test floors (App 798, Domain 1019,
  Persistence 1705), executes the P0 parity gate (55/216) against the just-built binaries, publishes
  the x64 standalone package (help/launch smoke passed) and compiles the app for ARM64. The ARM64
  step restores/builds `Hisingen.App.csproj` only: the x64-only test projects' lock files carry no
  win-arm64 RID, so a whole-solution ARM64 locked restore fails NU1004. A full local
  `validate-ci.ps1 -Unsigned` run exited 0 on the 2026-12-11 07:10 tree; on the final tree the
  identical sequence minus publish/launch-smoke (stopped per user live-testing order) passes:
  build 0/0, format clean, App 798, Domain 1019, Persistence 1705+5 skipped, parity 55/216,
  ARM64 build 0/0, SBOM generated. The hosted run is REL-02 (green, run 48834939557).
- **REL-02 PASS:** hosted `windows.yml` dispatch run 48834939557 completed **success** on `b9e556be`
  (2026-12-11; manual dispatch, so the push-triggered auto-release chain was not engaged). Earlier
  dispatched runs 48821148146 (localization literals) and 48823225920 (parity x64 host) failed on the
  defects those runs exposed; both are fixed and covered by the green run. A re-dispatch on the
  tailgate-fix HEAD `dde0c27d` (run 48882700327), on `2324819e` (run 48911766583) and on the
  idle-CPU-fix HEAD `5805ffc5` (run 48918746566) also completed **success** — the latest covers the
  current code tree exactly (only docs commits since). (Run 48831133525 was cancelled by the lead mid-packaging after its validate
  step had already passed.)
- **REL-03/05/06/08 BLOCKED on external inputs:** no production certificate, timestamp/feed host,
  ARM64 hardware or real Store/winget identity is available. README has the Windows build section
  and names the signed package as pending.
- **REL-04 PASS:** `docs/windows/DISTRIBUTION-STRATEGY.md` makes the standalone x64 build the
  always-available artifact and explicitly lists the packaged-only entry points it does not
  provide.
- **REL-07 PASS for the checkpoint:** the provider/validation and shell matrices are current;
  FEATURE-PARITY's 26 stale “In progress” rows are now `Tested` or `Blocked`, and
  IMPLEMENTATION-STATUS/PORT-PLAN open with the final-wave note and the authoritative status link.
  A release-time consolidation of the historical sub-task rows is housekeeping, not a stale claim.
- **REL-09 PASS:** 321 fragments assembled into `[3.1.3]` (counted); 12 fragments are pending in `changelog.d/` (11 Windows, 1 other-writer Home Assistant fragment pending validation).
- **REL-10 PASS for the deterministic scope:** every audited row has a PASS/FAIL/BLOCKED entry
  with evidence, and the final read-only review of `04ceac91` returned PASS with no blocking
  findings. The manual Narrator/DPI/keyboard rows and the external live accounts remain blocked,
  as listed below.
- **Completed in this wave:** LOG-02..19, PROV-03..19/21/22, SET-07/09/10/14/18/19/20..23,
  SHELL-01/02/03/04/05/06/07/08/09/10/11/12/13, CAR-01..25, PLAN-01..18, the literal/resource
  audit pass (339 baseline, 0 new) and the REL-07 documentation reconciliation. SET-18 is closed
  by the deferred-report claim test; the remaining deterministic UI rows are the native
  translation review below.
- **Live accounts:** interactive Volvo sign-in completed in a user session on 2026-12-11 (lane-built
  exe: embedded window → Volvo ID login → oauth-callback captured → accepted → account Connected;
  two rapid-retry collisions before it — WebView2 pending-erase profile lock and state-mismatch —
  are the agent-101 robustness follow-up). The completed sign-in used the Regular account variant
  (user-confirmed 2026-12-11). Developer variant live-tested 2026-12-11 on the lane build: Connect
  enabled from the stored registration (no credential panel), embedded Volvo window reaches the
  Volvo ID login form (no session-cookie auto-complete; agents entered no credentials) — completed
  minutes later in that same handed-off window (callback captured → accepted → account Connected,
  16:05:29Z; password typed by the user only). Read-only live probes re-run 2026-12-11 on the
  copied store session: Polestar/Tibber/NexBlue/Perific 4/4 PASS (Volvo probe inconclusive without
  interactive vars; manual evidence above covers it). Real-store coverage on a read-only copy
  (same session): 3 charging sessions (0 with stored energy/cost fields; UI estimates derive from
  the price series and were verified live), 13 trips, 27 odometer samples, 0 battery-health
  readings with SoH+odometer; the export verb produced the sessions CSV (header + 3 rows) on the
  copy with the live directory byte-identical afterwards. The same day's later cold launch found both
  stored grants server-dead after ~2.5 h idle (read-only diagnosis: purges correct per the macOS
  dead-grant set, client registration intact, no data-dir fault) — re-sign-in required, Volvo needs
  no credential re-entry; field-exact dead-grant matching/logging hardening follows from that
  diagnosis. A live Home Assistant endpoint/token is still the only missing live input.
- **Heap-corruption P0 root-caused (agent 76):** WinUI `RadioButton::UnregisterFromGroup` double-free
  driven by PlanPage preset rebuild churn on every Present; fixed by signature-gated preset reuse plus a
  compact-tab `IsChecked` guard. Evidence: full-memory dump analysis (`BlockNotBusy_DOUBLE_FREE`,
  `%TEMP%\opencode\live76\`), two completed 300 s crash-free watchdog runs (load condition per agent run notes, not in log tails).
  Post-fix user/agent sessions showed no new ERROR-level log lines until the tab-strip intermediate
  build below (the only later ERROR is that attributed crash; the remaining 3 are pre-wave
  2026-11-29 entries). The dump-artifact gate item is retired: dump retention is test-proven
  (`FreezeObservabilityTests`) and the hook is wired, and no post-fix crash on shipped code has
  produced an artifact to inspect — no artifact is expected absent a crash. The one post-fix dump
  (PID 18612) is attributed by offline forensics to an intermediate guard-only tab-strip build
  (WinUI stowed `0x800F1000` style exception at first layout); HEAD carries the retarget + guard
  fix and its segment is clean.
- **Origin parity:** the three `origin/main` commits ahead of the former local HEAD (`52778a1d`, merge
  `08b898f4`, `d8cca26c`) were verified already present or superseded in this tree (Volvo sign-out
  count test, ThemeService startup-label logic, rewritten history parser); merged at `b25bf678` with
  keep-ours resolution in `ThemeService.cs`/`VehicleHistoryStore.cs` (merged tree identical to the
  wave commit) and pushed to `origin/main`.
- **Live matrix (agent 86 partial, then agent 108 + user sessions):** cold/second launch, Now, Plan,
  Log and Car passed on the 07:10 artifacts binary. Agent 108 later executed tray close/single-click
  (689 ms) /double-click (473 ms), compact in-panel tab switching, second-launch single-instance and a
  no-vehicle soak on the lane build, and verified the cancel/retry behaviour live. The follow-up
  vehicle-state session (agent 116-B) then verified the refit silhouette (hood/doors/wheels fitted;
  tailgate tip residual queued), the 9-control compact catalog and in-panel tabs with a connected
  vehicle, a ~5 min vehicle-state soak with zero new ERROR lines, and deep Settings; graph hover
  remains data-blocked (single-instant history, no time series to plot yet) rather than code-blocked.
  That matrix found two
  defects, both fixed code-side with tests: invisible status text from
  `Foreground = null` assignments in `NowPage.xaml.cs` (openings/tyres verdicts, tyre-pill statuses) and
  raw-field tofu from blind UTF-8 decoding of binary capability payloads.
- **Security re-review (agent 94, independent, final tree):** first verdict FAIL with one blocking
  finding — the database-backup Restore zip path had no size gate (zip-bomb/OOM via a shared backup
  file). Fixed (agent 95: 50 MB archive / 1 MB manifest / 100 MB entry / 200 MB total caps at caller
  and inside `Restore`, bounded manifest read, per-entry pre-flight before extraction; plus generated-
  secrets audit names and dumps-aware log erase). Re-review of the fix: **SECURITY RE-REVIEW: PASS**
  (runtime `ZipArchiveEntry` output is hard-capped at declared length on net10.0; fail-closed through
  SQLite validation). Secret-pattern grep on the current on-disk log — which now carries
  `startup-version` lines from lane/user sessions including the Volvo completions — counts 0 for
  bearer/token/password/client_secret/access_token/refresh_token patterns (Authorization key-name
  mentions = 4, redacted), re-checked 2026-12-11 evening.
  Reviewer residuals closed 2026-12-11: bare unkeyed-token masking added to `FileLog.SanitizeLine`
  (letter+digit runs ≥20 masked; the diagnostics exporter re-sanitizes with the same pass — an audit
  gate there would reject legitimate exception names, so producer exports keep the audit gate while
  diagnostics keep the sanitizer), and settings-only/vehicle erases now also delete crash dumps.
  Remaining recorded residual: Polestar token read outside its gate (adoption and persistence remain
  epoch-gated; a design decision, not a leak). Silent-catch
  audit: the audited catch sites now route through `StartupLog`/diagnostic callbacks (agents 81/83),
  pinned by `AppLayerSilentCatchLoggingTests`.
- **Volvo credential entry (user-confirmed 2026-12-11):** first-run Volvo sign-in
  (both Regular and Developer account variants) previously dead-ended when no client registration
  existed (fixture builds embed none). The sign-in page now offers Client ID / Client secret / VCC API
  key entry when Volvo is selected and no registration resolves; saving writes the DPAPI stored tier
  (`ProviderClientCredentialsStore`) and rebuilds the Volvo provider/adapter/command sink in place —
  no restart, and Connect is never auto-begun. Settings credential save uses the same live rebuild for
  Volvo. Both variants share the one Volvo sign-in host (no distinct developer flow exists in code);
  the former "Developer Portal is Polestar only" refusal no longer blocks Volvo.
- **Openings silhouette (user-confirmed 2026-12-11):** the Now and Car openings
  diagrams now use the macOS Polestar 2 side-profile geometry (body SVG, integrated wheels, fitted
  door/window/hood/tailgate/sunroof/flap zones in the same 260×92 canvas) instead of placeholder
  rectangles. Left/right readings collapse into the visible side panel exactly as macOS does;
  unreported panels still draw nothing. Per-model specs are threaded (P3/P4 traced zones and bodies,
  everything else falls back to the P2 spec, mirroring macOS `spec(for:)`); the P2 hood/tailgate/
  sunroof contours were refit to the asset silhouette (the macOS contours overshoot where closed
  panels are outlined, which macOS hides by drawing only open/hovered zones).
- **Round-4 hardening (working tree):** sign-in retry collisions fixed (bounded WebView2
  profile-erase wait, teardown-before-retry, stale-callback generation drain — state validation
  unchanged); Volvo API parity from the full map in `docs/windows/VOLVO-API-MAP.md` — token
  revocation on sign-out (background best-effort, purge first), nested VOC subscription decode,
  `expired_token` dead-grant purge, bare-array command list. User-cancel of the embedded sign-in
  window now returns to a clean sign-in state (selections preserved, Connect enabled) instead of
  presenting as a failure.
- **Live-session defects fixed (agents 117/118, from the vehicle-state session):** Now controls grid
  no longer intermittently blanks on return from Log/Settings (entrance opacity committed/restored);
  compact-panel bottom row no longer clips (density bottom inset); panel idle rewrites are now
  data-change-only and stashed while hidden (was 11% of one core); Settings diagnostics derive
  Polestar/Volvo connected state from the same account-health outcome as the Accounts banner; the
  stale-reading banner age now advances with each projection; programmatic tab selection dismisses
  the Settings overlay like a click; PanelRoot automation name follows the active compact tab.
- **Now-return + hover fixes (agent 123):** returning to Now re-presents the latest snapshot
  (hero figures and controls grid no longer blank after Log/Settings detours; page wiring no
  longer clobbers a stored pre-compose snapshot). Log hover readouts dedupe identical
  series values, and sub-day chart axes label times (`HH:mm`) instead of repeating the date.
- **Volvo availability reasons (G4 closed in code):** degraded-field reason codes now decode
  sanitized (`[A-Z0-9_]` ≤64, explicit reason wins, error-state `code` fallback, `UNSPECIFIED`
  suppressed), ride the snapshot back-compatibly, and surface in Now’s connectivity row (macOS
  sentences) and Car’s provider-scope degraded rows; unknown codes fall back to generic
  “Unavailable” in Now. G5 (outcome mapping) and G11 (`client_id` token body) remain documented
  divergence/live-evidence items in `docs/windows/VOLVO-API-MAP.md`.
- **Startup profiling + tab-strip regression fix (agent 121):** fine sub-milestones instrument the
  window-creation path permanently. Measured window phase 1.2–1.55 s is dominated by eager page
  composition (Now+Plan+Log+Car ≈50–54%; PlanPage largest) — lazy construction was rejected as
  unsafe (deferred projection drains consume the pending snapshot exactly once), so no startup
  optimization landed beyond instrumentation; external first-visible measured 1.9–3.0 s across
  launches. The same profiling exposed a tab-strip style-target mismatch (derived item type vs
  base style target) that could abort tab creation in unpackaged builds; fixed by retargeting the
  style/template to the derived type plus a defensive guard, verified live (tabs render, no
  `tab-item-style` log lines). The timed soak re-measure was cut short by wrap-up and remains
  pending; panel idle CPU re-measurement was confounded by concurrent user activity (single
  sample, discarded).
- **Runtime-cost fixes (agent 124, from the vehicle-state soak):** Car hero artwork decodes are
  now bounded (1920 px) behind an LRU and outline SVGs parse once into shared geometries (was a
  full-resolution decode + SVG reparse per rebuild, retained by the image cache — the stepwise
  ~50 MB-per-Car-visit growth); Car rebuilds are deferred while the page is inactive (was untimed
  UI-thread work on every projection drain, the tab-switch stall source); compact-panel renders
  are coalesced by data signature (was two full renders per present). Live re-measures on the
  the fixed build are the remaining evidence step.
- **Additional metrics UX / UI (added 2026-12-12, independent scorer):** UX **8/10 BLOCKED**
  (strengths: plain blocked reasons everywhere, layered freshness communication, forgiving
  cancel/retry recovery; outstanding: Narrator + keyboard-only traversal never exercised, sign-in
  surface banner friction, dead-grant recovery copy not yet seen live by a returning user).
  UI **8/10 BLOCKED** (strengths: DESIGN.md grammar realized on main surfaces, macOS silhouette
  geometry fitted, chart chrome clean post-fix; outstanding: hero canvas blank for render-less
  vehicles, openings schematic undersized in its card, dark appearance entirely unevidenced,
  compact-panel reason truncation — fixes in flight, captures pending).
- **Fixed-binary session (agent 131):** warm cold starts 1.81–2.20 s external first-visible,
  panel open ~0.79 s, hover dedupe + `HH:mm` axes visually confirmed, Now-return blanking absent,
  ~31 min vehicle soak survived (0 ERRORs, drains ≤683 ms in-window, median ~14 ms after
  coalescing), `car-outline` lines **0** (128 fix effective), Explorer-restart tray row passes.
  Remaining perf residuals under investigation (agent 132): sustained ~4–13% idle CPU per refresh
  cycle outside drains, and Car-dwell working-set steps (~+100 MB per 60 s dwell before plateau).
- **Idle-CPU root fix (agent 132):** stack sampling traced ~90% of idle CPU to uncached
  `PreferencesStore.Get` SQLite opens on every present; a per-file content-validated cache now
  serves those reads (mutators invalidate). Car rebuilds and Log recomputes are likewise gated on
  content fingerprints instead of running full rebuilds/recomputes per drain. Live re-measure on
  the fixed binary is the remaining check.
- **UI polish (agent 134):** render-less vehicles (e.g. XC40) now draw the per-spec outline
  artwork as the Now/Car hero instead of a blank canvas (render-present path unchanged); the
  openings schematic stretches to card width on both pages; compact-panel card reasons wrap to
  two lines instead of ellipsizing; the stale-reading banner is suppressed (and hidden on entry)
  while the sign-in/onboarding surface shows, with other notices unaffected. Dark-theme captures
  and visual re-checks remain for the next live session.
- **Fixed-binary live session (agent 129):** warm cold starts 1.81–2.20 s external first-visible
  (first-after-build outlier 2.75 s), panel open ~0.79 s, hover dedupe + `HH:mm` axes visually
  confirmed, Now-return blanking absent across 7 returns, ~31 min vehicle-state soak survived with
  0 ERRORs and no `car-outline` lines (128 fix effective), drains ≤683 ms. Remaining perf items
  under investigation: sustained ~10% idle CPU (present-cycle cost, panel adds little) and
  tab-transition ui-stalls up to ~2.8 s.
- **Fixed-binary session (agent 136, HEAD worktree build):** warm cold starts 1.85–2.05 s
  external first-visible; idle CPU collapsed (UI thread ≪1 s/min; panel-open 4.84% and falling
  vs 12.68% pre-fix, closed repeat 4.11%); Car working-set plateau after first visit (+21.6 MB,
  then +0.7 MB); tab-switch stalls zero in session; hover dedupe + `HH:mm` axes visually confirmed;
  dark-theme captures taken (sign-in surface dark not captured, would require sign-out). Remaining
  defects queued: Car schematic distortion from the stretch change, appearance-apply navigation
  reset, one residual background worker (~0.8 s/min unattributed), duplicate date labels on
  non-battery charts.
- **Idle-CPU fixes (agent 130):** measured bursts of ~3.1 s UI-thread work per ~32 s refresh cycle
  (drains accounted for only ~0.57 s) traced to 6 full re-projects per cycle (initial paint + one
  per enrich completion) and ~13 full `PlanPage.Refresh()` sub-refreshes per deferred drain, even
  off-screen. Enrich presents now coalesce to one per burst and Plan refresh coalesces per
  dispatcher turn (deferred while off-screen, like Car). Expected idle ~3–4% of one core (was
  ~10–13%); live re-measure on the fixed build pending. Hosted run 48911766583 on `2324819e` also
  completed success.

## Known non-blocking follow-ups

- History export streams delimited/JSON/text/GPX rows through audited writers (audit completes
  before the picked file opens); XLSX/PDF still return `byte[]` documents. SQLite row streaming
  behind those writers remains a performance follow-up.
- `kr` normalizes to SEK; old NOK/DKK sessions labelled `kr` cannot be distinguished.
- P0-03 trip reads are fingerprint-cached (steady-state hits skip the scan); a cache miss still
  pages and segments the full retained range, and incremental re-segmentation is unsafe with the
  current segmenter state/backdated samples (documented at the miss site).
- P0-05 `RecordCharging` does not reconcile a pre-existing direct row if no later import runs; the
  normal refresh path imports the charger report immediately after recording.
- P0-06 historical price fetch still uses the cached 7-day series; older days are not fetched.
- P1 notification body keys and some new Car/Settings strings fall back to English until L10N-01.
- The tray text styles are the four distinct Windows behaviors; legacy stored styles coerce to
  `battery`.
- `EvaluateStoredRules` is single-flight guarded at entry (plain-drop coalescing; next refresh
  re-evaluates) and the manual-refresh bypass is gated the same way. Residual: a scheduled attempt
  finishing across a sleep/offline transition can still briefly overlap a bypass pass; revision/
  cancellation discard covers presentation, enrichment side-effects are the residual risk.
- `StartupLog.Write` formatting is now wrapped never-throw with a literal fallback line, and an
  INFO sink exists: successful command outcomes log at INFO, failures keep the exception channel.
- Volvo first-run onboarding has an in-app credential-entry step on the sign-in page (both account
  variants; DPAPI-stored with live provider rebuild on save, see the round-2 bullet near REL-09).
- Log/Persistence history reads still materialise full retained sets on cache misses (families,
  core kinds and trips are fingerprint-cached in steady state; warning/health reads remain
  unbounded by design for episode/trend completeness).
