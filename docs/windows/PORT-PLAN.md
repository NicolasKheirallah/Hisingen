# Windows port master plan

> **10 Dec 2026:** commits `597055c0` and `d05ca896` complete the current P1/P2 wave and the
> final live-review fixes. Use [WINDOWS-PARITY-STATUS.md](../../WINDOWS-PARITY-STATUS.md) for the
> current per-row state and evidence; the phase checklist below retains the execution history.

Full parity means every applicable macOS user-facing behavior and supported integration is available on Windows. A Windows equivalent must preserve the outcome, permissions, privacy and failure behavior. A platform difference needs a recorded reason and maintainer acceptance. The baseline is upstream [a228c8a](https://github.com/NicolasKheirallah/Hisingen/commit/a228c8aeb62f6f11df04d31aa4093c4edce816a6). Track baseline changes that affect features already ported.

This is the execution checklist. The [feature matrix](FEATURE-PARITY.md) owns the detailed behavior inventory, including cards, settings destinations, feature permissions and command cases. The [implementation status](IMPLEMENTATION-STATUS.md) records actual checks and their results. Keep these in the original Windows checkout on `feature/windows-foundation` so the existing work and each new increment stay together. Remote publication, live vehicle tests and production signing require the applicable authorization.

## How to work the list

- **P0** covers prerequisites, safety-critical controls and release gates. **P1** covers core parity. **P2** covers extensions and platform equivalents, which still count toward full parity when applicable.
- Work in dependency order. Within a phase, take the highest-priority ready task. Start independent work while a task waits for hardware, a provider registration or an explicit release authorization.
- **Ready** means dependencies for the stated acceptance check are available. **In progress** means part of the task exists. **Verified locally** scopes the result to the recorded environment. **Backlog** means prerequisites remain. **Blocked** names the missing input. Record automated and manual evidence separately.
- The lead owns the checklist. For each claimed task, record its owner and changed files here or in the linked status report. Close a task after code, applicable checks and independent review. Reopen affected rows when the baseline or a dependency changes.

**WIN-06D and WIN-06E are in progress.** A scoped SQLite history store provides durable records, retention, version upgrades and recoverable erasure; a retention policy adds per-kind horizons and location/session erase scopes. Domain contracts now cover statistics, limit stepping, countdown, charging completion, schedules, readiness, energy/cost attribution, health and cost split. Independent reviews found the generic payload store is not yet full behavioral parity: typed per-domain consumers, store-level retention wiring and a startup resume caller remain. Cross-platform shared vectors exist only for Wave 1, the planner algorithm is unported, and Swift vector execution is pending macOS/Xcode. A typed preferences store covers app-wide, account and per-VIN settings with a recorder consent bridge; individual controls and full source-key mapping belong to WIN-09B/WIN-10G.

**9 Dec 2026 — P1/P2/P3 parity pass implemented.** The 98 P1, 66 P2 and 48 P3 user-facing audit rows are implemented and locally verified; see [IMPLEMENTATION-STATUS.md](IMPLEMENTATION-STATUS.md). The WIN rows below remain the engineering and release ledger, including verification that needs approved vendor accounts, signed packaging and interactive Windows desktop hardware.

## 1. Baseline and local data

| ID | Priority | Depends on | Status | Acceptance |
| --- | --- | --- | --- | --- |
| WIN-01 | P0 | Baseline | In progress | Record baseline, reconcile source docs with product behavior, and assign every surface or platform equivalent to a work item. Keep design and threat model reviews current. |
| WIN-02 | P0 | WIN-01 | In progress | Trace each navigation destination, card and mode, setting control, localization key, asset and intentional design state to its source. Catalogs exist. Close individual control and string mappings. |
| WIN-03 | P0 | WIN-01 | In progress | Inventory every provider endpoint, grant, field, unit, capability, command and external service with a fixture or documented evidence gap. Open any vendor access and redirect questions early. |
| WIN-04 | P0 | WIN-01 | In progress | Inventory data classes, tables, migrations, expected aging and deletion, algorithms, export schemas, preferences and test vectors. The initial trip and backup review exists. |
| WIN-05 | P0 | WIN-01 | Verified locally | Build the native WinUI 3 solution with locked .NET dependencies for x64 and ARM64. Retain local Windows developer instructions and CI definitions. Hosted execution and ARM64 runtime are tracked under WIN-12. |
| WIN-06A | P0 | WIN-04, WIN-05 | Verified locally | Derive trips from durable SQLite rows scoped by provider, account and VIN. Verify recording cadence, retry deduplication, ordering, retention and location cleanup. |
| WIN-06B | P0 | WIN-06A | Verified locally | Gate recorder admission on scope and persisted privacy state. Reject queued pre-erase and pre-opt-out observations. Verify racing refreshes and cleanup failure recovery with synthetic samples. |
| WIN-06C | P0 | WIN-06A | Verified locally | Build typed global, provider/account and per-VIN preferences with defaults, validation, migrations and safe reset. Keep credentials separate. Map existing preferences to Windows. Foundation store and recorder consent bridge verified locally; the remaining individual source-key mappings are owned by WIN-09B/WIN-10G. |
| WIN-06D | P0 | WIN-06A, WIN-06B | In progress | Add complete history, cache and metadata persistence. Cover charging sessions and samples, consumption units, activity and warnings, diagnostics, health, fuels, maintenance, trip purposes and hidden trips. Verify integrity, scoped cleanup, retention, old schema upgrades and recovery. Resume pending erases for detached scopes and verify full local-data removal. A scoped store, v1 migration, pending-erase recovery, per-kind retention and location/session erase scopes exist; typed per-domain consumers and startup wiring remain. |
| WIN-06E | P1 | WIN-04, WIN-06A | In progress | Port shared domain contracts and calculations. Cover charging and completion, schedules, readiness, limit stepping, energy/cost attribution, health and statistics. Compare deterministic vectors on both platforms. All seven areas now have C# contracts; shared vectors cover only Wave 1 (statistics, limit stepping, countdown), while charging/readiness/health/cost have C#-only tests. Planner and Swift vector execution remain. |

## 2. Read-only vehicle experience

| ID | Priority | Depends on | Status | Acceptance |
| --- | --- | --- | --- | --- |
| WIN-07A | P0 | WIN-03, WIN-05 | In progress | Implement scoped protected storage and token lifecycle. Verify secure sign-out, independent read/write grants, renewal, rotation, concurrent refresh and rejection of stale account work. DPAPI store and token lifecycle library verified locally; native Hello and live provider refresh remain. |
| WIN-07B | P0 | WIN-03, WIN-07A | In progress | Implement trusted callback registration and one-time OAuth/PKCE state. Verify exact redirects, expiry, callback collisions, account binding and replay rejection. Validate the Polestar and Volvo browser flows on supported Windows installations. The callback authority and outbound Volvo/Polestar authorization URL builders are verified locally with fakes; live browser flows remain pending. |
| WIN-07C | P1 | WIN-03, WIN-07A | In progress | Implement fixture-driven Volvo discovery, vehicle details, read scopes and telemetry for BEV, PHEV and ICE. Preserve regional capability, rate-limit, partial response and error semantics. State mapping, drivetrain discovery and partial-response semantics are ported with tests; transports and provider fixtures remain. |
| WIN-07D | P1 | WIN-03, WIN-07A | In progress | Implement Polestar consumer discovery, GraphQL and gRPC telemetry, Data Portal, augmented/fallback modes, quotas and streaming recovery. Verify exact decoding, trailers, provenance and offline transitions. Provenance-aware decoding, bounded frame/trailer handling and quota preservation are ported with tests; transports and stream recovery remain. |
| WIN-07E | P0 | WIN-06B, WIN-06C, WIN-07B–D | In progress | Connect the provider registry, fleet and selected vehicle to refresh, arbitration, caching and recording. Invalidate queued refreshes and cached reads across account switches and privacy changes. Verify isolation, cancellation, partial values, stale indicators, suspend/resume and safe account or vehicle switches. A local refresh authority covers scope isolation, cancellation, partial values, stale reads, suspend/resume and privacy invalidation; provider adapters and app wiring remain. |
| WIN-09A | P0 | WIN-05, WIN-02 | In progress | Complete native tray interaction, compact/expanded modes, sizing, input, focus, shortcuts, overflow, Explorer recovery and mixed-DPI/multi-monitor behavior. Local startup and redirection passed. Desktop interaction remains open. |
| WIN-09B | P1 | WIN-02, WIN-06C | In progress | Implement shared Windows controls, nine shipped themes, custom theme contrast, per-car overrides, motion preferences, formats and reusable resource localization for all 15 locales. All 911 shell resource keys exist across the 15 locales. Theme IDs, source raw-value migration, WCAG contrast and override resolution are ported with tests; XAML controls, motion preferences and localization review remain. |
| WIN-10A | P1 | WIN-07B–E, WIN-09A–B | In progress | Build real onboarding, account setup, connect/disconnect, sign-in variants, explicit permissions, garage management and empty or failed states. |
| WIN-10B | P1 | WIN-07E, WIN-09B, WIN-10A | In progress | Ship native read-only Now and Car surfaces, artwork, primary readings, freshness, per-category specs, weather, parking and warning states. Verify source provenance, unavailable features and click-through navigation. |

## 3. Commands and energy

| ID | Priority | Depends on | Status | Acceptance |
| --- | --- | --- | --- | --- |
| WIN-07F | P0 | WIN-06C, WIN-07A–B, WIN-07E | In progress | Build a single command authority shared by UI, automation, shortcuts and CLI. Verify opt-in, capability, account/VIN and parameter checks, Windows Hello plus confirmation, cooldown, undo, timeout and observed completion with fake writes. A local authority with all 33 cases and fake transports is verified locally; native Hello and entry-point wiring remain. |
| WIN-07G | P0 | WIN-07C–F | In progress | Wire each of the 33 vehicle command cases and supported parameters to its provider. Verify read/write grant distinctions, unsupported variants, error and cancellation paths, receipt reconciliation and duplicate submission behavior. Run live checks only with authorization. A provider catalog and command router enforce grant/variant gates and receipt transitions with fake sinks; real provider sinks and live checks remain. |
| WIN-08A | P1 | WIN-06C, WIN-07A | In progress | Implement charger account/discovery and home pairing for NexBlue, Easee and Zaptec. Normalize measured sessions and phases without merging charger state into vehicle state. Normalized charger state, current limits, session dedup and receipt freshness are ported with tests; vendor account/discovery adapters remain. |
| WIN-08B | P1 | WIN-06C, WIN-07A | In progress (library only; no app entry point) | Port Home Assistant setup and integration for charge control, sockets, reconnects, sensors, receipt confirmation and schedule ownership. The setup/discovery host, HTTP and websocket transports and fail-closed wiring are implemented and tested; no app surface supplies an address/token, so no socket opens or charger is paired in the shipped app. |
| WIN-08C | P1 | WIN-06D–E, WIN-07F, WIN-08A–B | Backlog | Wire home charger actions and schedule ownership, session import/reconciliation, bounded refresh and duplicate prevention. Check delayed, stale, dropped and partial readings. |
| WIN-08D | P1 | WIN-06C–E, WIN-07A | In progress | Port Tibber and Perific, direct and Home Assistant prices, electricity markets, VAT, tariffs, solar, meter and pulse. Verify currency, zone, DST, negative prices, provenance and weighted session cost. VAT/markup policy and trip-cost attribution are ported with 17 tests; provider adapters and DST/negative-price cases remain. |
| WIN-10C | P1 | WIN-06E, WIN-07G, WIN-08C–D, WIN-10B | In progress | Add Now controls and Plan time ruler, charging/climate timers, target/current controls, seats, engine, saved locations, price planning, charger cards and native editors. Match source gating and receipts on each surface. |

## 4. History, configuration and desktop equivalents

| ID | Priority | Depends on | Status | Acceptance |
| --- | --- | --- | --- | --- |
| WIN-10D | P1 | WIN-06D–E, WIN-09B, WIN-10B | In progress | Implement Log periods, groups, comparisons, session editing, trips, classification, warnings, activity and history details. Use measurement/estimate and provenance labels, filters and useful empty states. |
| WIN-10E | P1 | WIN-09B, WIN-10C–D | In progress | Implement accessible timeline and analytical charts, including charging curves, prices, climate, health and statistics. Verify keyboard readouts, visual time boundaries, reduced motion and large histories. |
| WIN-10F | P1 | WIN-06C, WIN-09B, WIN-10B | In progress | Implement the five built-in tabs and custom tab/card composition. Preserve placement modes, persistent IDs, aliases, canonical ordering, feature opt-ins and supported/unsupported presentation. |
| WIN-10G | P1 | WIN-06B–D, WIN-09B, WIN-10A–F | In progress | Implement all 28 searchable Settings destinations with equivalent controls. Include account/garage, appearance, general, electricity, layout, permissions, automation, notifications, privacy/data and updates. Verify reset and keyboard search. |
| WIN-10H | P1 | WIN-06B–D, WIN-10D, WIN-10G | In progress | Port settings transfer, history backup/export, reports, clipboard and files. Cover CSV, GPX, XLSX, JSON, text, PDF and handover. Verify formats and location consent. Resolve macOS-to-Windows history migration with provenance rules and a reviewed compatibility decision. |
| WIN-11A | P1 | WIN-06C, WIN-07E–F, WIN-09A, WIN-10C | In progress | Implement notifications, charge mini panel, startup, system suspend/resume and typed app activation. Verify redaction, stale state, deep-link confirmation and taskbar interaction. The notification policy, redaction, quiet hours and activation gates are ported with tests; native posting, scheduling, startup/suspend and mini panel remain. |
| WIN-11B | P2 | WIN-07G, WIN-08C–D, WIN-11A | In progress | Port schedules, routines, geofences, calendar integration, reports, price alerts and fleet automation. Verify writes, duplicate prevention and recovery across device and app lifecycles. |
| WIN-11C | P2 | WIN-07F–G, WIN-11A | In progress | Port the CLI with all supported commands and arguments. Map App Intents, shortcuts, widgets and Control Center to verified Windows surfaces or accepted equivalents. Retain explicit authorization on every entry point. The 33-command table, camelCase aliases and parse-only parser are ported with tests; dispatch, App Intents/widget mapping and native authorization remain. |
| WIN-11D | P1 | WIN-02, WIN-09B, WIN-10A–H, WIN-11A–C | In progress | Finish localization and accessibility across real flows. Verify placeholder and plural parity, units, regional time, clipping, high contrast, text scaling, UI Automation and Narrator. |

## 5. Full parity and release gates

| ID | Priority | Depends on | Status | Acceptance |
| --- | --- | --- | --- | --- |
| WIN-12A | P0 | WIN-05 | In progress | Verify hosted Windows CI and macOS regression lanes. Run shared fixtures on Xcode and Windows, lock dependency audits, resource checks and source checks. Record skips and evidence separately. |
| WIN-12B | P0 | WIN-07B–G, WIN-08A–D | Blocked | Verify provider flows across supported accounts, regions and vehicle types and supported energy hardware. Keep live vehicle commands separate from automatic tests. |
| WIN-12C | P0 | WIN-09A–B, WIN-10A–H, WIN-11A–D | Blocked | Run manual design, Antislop, UI Automation and accessibility gates. Cover empty/loading/offline/partial/error states, multiple monitors and the supported DPI matrix. Produce screenshots and review against the source design. |
| WIN-12D | P0 | WIN-10A–H, WIN-11A–D | Blocked | Measure startup, tray responsiveness, idle CPU/network and memory, history queries, rendering/input and a 24-hour soak. Use the budgets and hardware conditions in the test strategy. |
| WIN-12E | P0 | WIN-05, WIN-07B, WIN-11A | Blocked | Build and verify signed MSIX packages and trusted update flow for both architectures. Verify installation, migration, upgrade, rollback, uninstall/retention, certificate and URI handling, package integrity and real ARM64 runtime. |
| WIN-12F | P0 | WIN-06B, WIN-07G, WIN-10H, WIN-11C, WIN-12A–E | In progress | Independently review account/vehicle isolation, credentials, authorization, source/CI scanning, privacy, retention and diagnostic redaction. Close blocking findings and rerun affected checks. |
| WIN-12G | P0 | All applicable rows | Blocked | Reconcile the feature matrix row by row and close each feature or approved Windows equivalent with evidence. Complete the quality scorecard, support and migration guides, release artifacts, and the maintainer-authorized release handoff. |

## Current decisions and verification gaps

- The SQLite store persists consent, fences delayed writes and can retry erasures after reopen. Vehicle refresh, Settings and the Log view still need to call it. The current shell writes no live vehicle data.
- The foundation launch smoke and development ZIP checks are local evidence. Interactive tray and visual inspection, hosted CI, physical ARM64 runtime and Swift/Xcode execution are separate outstanding checks.
- Antislop verification requires the specified skill files. Provider verification requires suitable registrations, accounts and approved live access. Signing and publication require the authorized publisher and release path.

See [architecture](ARCHITECTURE.md), [security design](SECURITY.md), [design adaptation](DESIGN-ADAPTATION.md), [platform mapping](PLATFORM-MAPPING.md) and [test strategy](TEST-STRATEGY.md).
