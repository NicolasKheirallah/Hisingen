# Hisingen Windows parity — implementation status

Updated: 2026-12-09 (main, P1 wave 1 checkpoint `0a465169`, wave 2 checkpoint `36f6290c`)

Plan: `WINDOWS-PARITY-IMPLEMENTATION-PLAN.md`
Audit evidence: `C:\Users\Nicol\AppData\Local\Temp\opencode\hisingen-windows-parity-audit-2026-12-09.md`

This file records what is implemented, what evidence exists, and what is still open. It is a
working checkpoint, not a release claim.

## Baseline

- Branch `main`; P0 checkpoint `2819e084`; P1 wave 1 `0a465169` (`feat(windows): complete first P1 parity wave`); wave 2 `36f6290c` (`feat(windows): complete second P1 parity wave and live account fixes`).
- P1 wave 2 is committed at `36f6290c`; review fixes and live-account probes are included.
- Build lane: `Windows/scripts/build-lane.ps1 -WaitSeconds 1800 -Command dotnet -CommandArguments @(...)`.
- Local SDK note: the system `dotnet` currently resolves an incomplete 11.0.100 while `Windows/global.json` pins it. Use `C:\Users\Nicol\.dotnet\dotnet.exe` (10.0.404) from a directory outside the repository, or temporarily point `global.json` at 10.0.404 with `"test": {"runner": "Microsoft.Testing.Platform"}`, then restore it. Do not commit the temporary pin.
- P0 gate: `Windows/scripts/parity-regression.ps1` (54 Domain + 188 Persistence vectors at the checkpoint).

## P0 — verified at the checkpoint

| Task | Evidence |
| --- | --- |
| P0-03 trip segmentation | `TripHistoryStore.ReadTrips` uses `TripSegmentation.Detect`, ascending keyset paging and reconciled gaps. Review PASS. 21/21 focused; Domain segmentation 8/8. |
| P0-04 charging energy | Pause polls no longer reuse stale power; idle completion uses the terminal poll and stale sessions close at the last poll; greatest SoC is kept; coverage/source/confidence/peak are stored; capacity fallback comes from the reading, configured specification or provider; tariff-boundary cost is weighted. Tests for paused, two-idle, partial, stale and capacity vectors. |
| P0-05 direct-charger merge | Exact key first, then ≥50%-of-shorter overlap (vehicle and wallbox windows); duplicates collapse to one canonical row; wallbox energy/cost/currency/end/intervals/source/confidence/coverage are enriched; malformed rows do not abort the pass. Re-review PASS. Focused 52/52. |
| P0-06 session cost context | Spot/tariff/currency/basis captured; `spotEstimatedCost` integrated from samples and a fully covering series; raw spot retailed once, Tibber/all-in left as-is; captured per-kWh rate marked and converted; manual flag preserved; backfill bounded to 400 and skips fixed/public/DC. Tariff-boundary test. |
| P0-07 currency | `CurrencyCode` normalization, mixed-total refusal, per-currency price filter, honest total/report formatting, foreign-charge exclusion, wallbox-only cost, fallback-currency correction. Focused Domain suite green. |
| P0-08 history caps | 10k read cap, 3k Log cap and truncation notice removed; full-range exports. Export remains in-memory rather than row-streamed (performance follow-up). |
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
| LOG-10/13 | Warning episodes (first/last/cleared/open, no duplicates, pre-period, macOS code aliases) and lifetime battery health (1 h/0.5 %/500 km milestones, no 2k cap, Theil-Sen + OLS, +10,000 km projection, plugged bands, parked-drain floor). Review fixes: unknown plugged state never counts as parked, unknown odometer is not stored as zero, `clearedAt`/`cleared_at` close an episode in both the timeline and retention, an imported closed interval absorbs a live open report, exterior-light warnings are recorded, open episodes say “Since/Still reported” instead of a false “Last reported”, and calculated SoH is labelled calculated. New retention/timeline parity test. 32/32 focused. Review pending re-check. |
| SHELL-02/03 | Seven palette remote commands through the shared router; typed deep links for car/refresh/settings/status/climate/locks/windows/tailgate/charging/timers/OTA/locations; packaged/unpackaged behavior explicit. Review PASS on source: every command resolves a visible VIN and reaches `RequestRemoteCommand`; parser validates ranges and rejects unknown/duplicate queries. Deep-link 46/46, App 29/29. |
| SHELL-05 | Platform equivalents decision record `docs/windows/SHELL-PLATFORM-EQUIVALENTS.md` maps Services, Window, Help, widgets, shortcuts/intents, Spotlight, Control Center, Focus, calendar writes and motion; unsupported surfaces are named instead of claimed. Review PASS. |
| PROV-10 | Discovery reconciles the provider's current fleet; sold/removed cars disappear and the selection falls back or clears; hidden/detached preferences stay separate. Review PASS on `ProviderRegistry.Reconcile` plus the removed-car and hidden-car tests. 10/10 registry tests. |
| NOW-02/03/04 | Unknown-state quick controls, complete climate parameters, capability-derived target/current bounds. Focused vectors passed. Review PASS earlier; wave-2 Now cards are still in progress. |
| NOW-05..10 | Charging card (all stat rows, schedule/curve/energy/cost), attention/exceptions, every opening, tyre schematic/iTPMS, location and full weather. Agent evidence: App 0/0, App 56/56, focused Now 6/6, Domain 68/68, Persistence 79/79. One documented platform gap: no “Add Reminder” action because Windows has no EventKit-equivalent path. |
| PLAN-01/02/03 | Live cards in composed tabs; Plan composition/order/portable cards; correct default Plan sections. Empty Planner/HomeCharger/Plan-control states now render an explicit unavailable card instead of a blank section. Source review pending re-check. |
| PLAN-04..07 | Climate controls, capability-driven charge controls/saved locations, routine editor and schedule authoring. Review found capability gating still used static provider support, location commands were absent from the profile set, routines refused sensitive steps and blocked the UI thread, and schedule kind could change on edit. Fix agent running. |
| CAR-03..07 | Composition/order/nav/filter/jump, hero/gallery, Copy VIN privacy, location consent, sleeping provenance. Unified card list (`CarCardOrder`, `CarCardTemplateSelector`) builds and its ordering test passes, but review still finds header/spec figures outside filter/composition, stale radio state, jump menu omitting command cards, and no real interior image. Fix agent running. |
| CAR-08..15 | Battery health, powertrain/fuel, warranty, air quality, battery diagnostics, connectivity, interior/trip and software cards. Review: CAR-08/15 PASS; CAR-09/10/11/12/13/14 need provider/host wiring (Volvo fuel type, full warranty, raw fields, empty diagnostic rows, usage mode, steering/main climate). Fix agent running. |
| SHELL-01/06/10/13 | Quick actions and multi-car daily summary; tray quick switches/animation; notification localization/12–24h; jump-list/shortcut/accessibility checks. Review: SHELL-01 PASS with follow-ups (tray outcome mute bypass fixed; per-car service only available for selected car), SHELL-13 PASS with manual UIA pending, SHELL-06/10 initially FAIL — tray hidden figures/preview and seven missing notification resources are being fixed. |
| SET-18/19 | Automation editor for all five rule kinds and local-data statistics/vacuum/checkpoint/per-dataset export/backup handling. Review: SET-19 PASS with notification-claims store and restore-validation follow-ups; SET-18 FAIL — production broadcast lacks per-vehicle capabilities, recurring reports have no producer, and run-now is not forced. Fix agent running. |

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

## Not started or blocked

- Remaining P1/P2 rows in the plan not listed above: PLAN-04..18, LOG-02..09/11/12/14..22,
  CAR-08..25, SET-06..10/17..20/22/23, PROV-03..09/11..19/21/22, SHELL-01/05..13, L10N-01/02/04..06,
  REL-01..10.
- Live Volvo (interactive OAuth) and Home Assistant (no endpoint/token in `.env.secrets`) remain
  pending. Signed MSIX/App Installer feed, ARM64 hardware and manual Narrator/DPI/keyboard checks
  are unavailable in this environment and stay blocked.
- The Windows literal-localization ratchet has pre-existing English literals from the earlier pass;
  L10N-01 needs a dedicated resource pass across 15 locales.

## Known non-blocking follow-ups

- History export is full-range but in-memory; SQLite row streaming is a performance follow-up.
- `kr` normalizes to SEK; old NOK/DKK sessions labelled `kr` cannot be distinguished.
- P0-03 reads full history before segmenting; caching or bounds is a performance follow-up.
- P0-05 `RecordCharging` does not reconcile a pre-existing direct row if no later import runs; the
  normal refresh path imports the charger report immediately after recording.
- P0-06 historical price fetch still uses the cached 7-day series; older days are not fetched.
- P1 notification body keys and some new Car/Settings strings fall back to English until L10N-01.
- The tray text styles are the four distinct Windows behaviors; legacy stored styles coerce to
  `battery`.
