# Windows: native integration and improvement plan (MoSCoW)

Reviewed 30 November 2026 on `feature/windows-foundation` (base `a228c8a`, Windows work uncommitted).
Other sessions were editing views and backend files during the review, so line numbers may drift.

This plan ranks work. [FEATURE-PARITY.md](FEATURE-PARITY.md) still owns the behavior inventory and
[PORT-PLAN.md](PORT-PLAN.md) the execution checklist.
[UI-PARITY-GAP-ANALYSIS.md](UI-PARITY-GAP-ANALYSIS.md) (29 November) is partly out of date: cards it
lists as unmounted are now in Now and Plan, Log has charts and calls the exporter, and several
Settings destinations have gained controls.

## 1. Verdict

The foundation is real. It is a C# WinUI 3 app with a UI-free domain library, a persistence library,
DPAPI credentials, Windows Hello, a single command authority and over 1,400 tests.

It does not yet feel or behave fully like a Windows app, for four reasons:

1. **Finished parts are not connected.** Automation, Plan schedule writes, and the floating panel are
   wired but runtime-unverified; several Settings actions still cannot complete from the running app.
2. **Windows integration is mostly hand-built Win32.** The tray menu, flyout chrome, power watcher and
   hotkey are custom interop, and the features that need package identity are absent.
3. **The UI is composed in large code-behind files.** `App`, `MainWindow` and `LogPage` are split into partial files by
   responsibility (see [ARCHITECTURE.md](ARCHITECTURE.md)); each file stays under about 900 lines, but they are
   still single classes.
4. **It cannot be shipped yet.** No signing, installer path, update path, protocol activation or
   hosted CI run.

Fix the defects and wiring first. New Windows surfaces built on the current composition root would
inherit its problems.

## 2. What was verified

Built and tested from a copy of the working tree in a scratch folder, with fixture configuration, so
the shared `bin` and `obj` folders were untouched.

| Check | Result |
| --- | --- |
| Release x64 build | Pass, 0 warnings, 0 errors |
| Domain tests | 620 of 620 pass at 30 Nov ~13:50 |
| Persistence tests | Green at 30 Nov ~13:55: 869 of 869. The review's D2 mismatch was resolved in the working tree, and a separate Polestar read-status regression was fixed. |
| `sync-shell-resources.py --check` | Pass |
| `changelog.py check` | Pass |

Not done: launching or driving the app, screenshots, Narrator, high contrast, DPI, ARM64, MSIX, any
live provider call or vehicle command, and Swift tests. UI statements below come from source. The
antislop skill files named in `AGENTS.md` are absent on this machine, so that gate is unverified.

## 3. Defects found

| ID | Defect | Evidence | Confidence |
| --- | --- | --- | --- |
| D1 | **Fixed 30 November.** The first reading after launch, a car switch or a stale cache was never recorded: the recorder token depended on an earlier fresh reading. It caused four failing `VehicleSessionHostTests`; a stale-cache regression test was added. | `Refresh/VehicleSessionHost.cs:170` | Tests fail without the fix and pass with it |
| D2 | **Test-verified after review.** The 429 path yields `Partial` with the surviving endpoint's readings; tests and changelog agree. Remaining gap: retry-after is not fed back into refresh backoff. | `Providers/VolvoProvider.cs:506`, `changelog.d/windows-provider-outage-cache.fixed.md` | Tests green |
| D3 | **Code- and build-verified after review; runtime pending.** Automation evaluation receives the selected car's live capability and grant snapshot instead of an empty context. | `App.Automation.cs` (`AutomationSnapshot`, `EvaluateStoredRules`) | Build + code review |
| D4 | **Code- and build-verified after review; runtime pending.** The host is rebound when the selected scope changes; rules are filtered to the selected car. | `App.Automation.cs` (`BindAutomation`, `SelectedAutomationSession`) | Build + code review |
| D5 | **Code- and build-verified after review; runtime pending.** The publisher takes a policy factory, so saved notification settings apply immediately. | `App.Composition.cs`, `Platform/NativeNotificationPublisher.cs` | Build + code review |
| D6 | **Code-complete; runtime pending.** All Settings actions now have host handlers; update-check is deliberately disabled with a stated reason because no updater exists. | `App.Composition.cs` (`AttachSettingsServices`), `MainWindow.SettingsHost.cs` (`WireSettingsActions`) | Code reading |
| D7 | **Code-verified after review; runtime pending.** Plan now receives a command dispatcher and edit/delete predicates from the host; saved schedules have a writer. | `MainWindow.Presentation.cs` (`PresentSession`), `App.DepartureSchedules.cs`, `Preferences/DepartureScheduleStore.cs` | Build + code review |
| D8 | **Code- and build-verified after review; runtime pending.** Refresh cadence derives charging, climate, availability and its age from the reading snapshot. | `App.Refresh.cs` (`RefreshCadence.ForReading`), `Refresh/RefreshScheduler.cs` | Build + code review |
| D9 | **Code-verified; runtime pending.** Only actual suspend wakes pause refresh; locking no longer does. | `App.PowerWatcher.cs`, `App.Lifecycle.cs` power watcher | Code reading, both sides |
| D10 | **Code-verified; runtime pending.** The recovery surface now offers retry and quit. | `App.Lifecycle.cs`, `changelog.d/windows-recovery-window.fixed.md` | Code review |
| D11 | **Code- and build-verified after review; runtime pending.** The browser profile is created under `%LOCALAPPDATA%\Hisingen\WebView2` and cleared on account sign-out. | `Views/SignInBrowserWindow.xaml.cs`, `Platform/WebView2Profile.cs`, `MainWindow.SettingsHost.cs` | Build + code review |
| D12 | **Code- and build-verified after review; runtime pending.** Navigation events are typed handlers, so a projection change fails the build instead of silently disabling the guard. | `Views/SignInBrowserWindow.xaml.cs` | Build + code review |
| D13 | **Manifest-verified; build/runtime pending.** All 15 shipped locales are declared in the MSIX manifest. | `Windows/packaging/AppxManifest.xml` | File review |
| D14 | **Partly fixed.** The stored low-battery threshold is now used by readiness and notices. Hard-coded Car reason strings remain. | `App.ShellSettings.cs` (`LowBatteryLimit`), `Views/Car/CarInfoBuilder.cs` | Build + code review |
| D15 | **Partly fixed.** The recurring contrast, title-bar and panel-hide errors are addressed. Hotkey conflicts are still logged only; no user-visible notice exists. | `Platform/AppearanceService.cs`, `MainWindow.Appearance.cs`, `MainWindow.Lifecycle.cs`, `Platform/GlobalHotkey.cs` | Build + code review |

## 4. Windows chrome decision (recorded)

`DESIGN.md` asks for square, flat surfaces with one visual grammar, and says the platform window owns
the corners. The Windows flyout and floating panel remove the system border and title bar, and the tray
menu is a classic Win32 menu forced dark through undocumented `uxtheme` ordinals.

**Decision recorded 30 November 2026:** Hisingen content goes inside Windows chrome. The system draws
window corners, shadow, backdrop, menus, dialogs, focus visuals and notifications; Hisingen draws
typography, figures, hairlines, the car and live colour inside them. See
[DESIGN-ADAPTATION.md](DESIGN-ADAPTATION.md). Items M12, S1 and S2 depend on it.

## 5. MoSCoW

Effort: **S** up to 2 days, **M** up to 2 weeks, **L** longer. Estimates are rough, for one developer.
"Needs identity" means the feature depends on MSIX or another package identity.

### Must: correct, connected and shippable

| ID | Item | Done when | Effort | Depends |
| --- | --- | --- | --- | --- |
| M1 | Commit the Windows work in reviewable slices and agree one writer per area. Everything is uncommitted and several sessions share the checkout. | Branch history exists; CI can run on it | S | |
| M2 | Resolve the D2 test mismatch and get the suite green (D1 is fixed); retry-after backoff is tracked separately. | 0 failures locally — met at 30 Nov ~13:55 (981/981 persistence, 639/639 domain) | S | |
| M3 | Run the Windows workflow hosted, plus the macOS shared vectors. | Both green on the PR | S | M1, M2 |
| M4 | Replace the composition root: .NET Generic Host or `Microsoft.Extensions.DependencyInjection`, one service per concern (refresh, commands, notifications, tray, energy, windows). Remove static mutable hooks such as `CarGallery.Source`. | `App.xaml.cs` only starts the host and shows windows; each service has tests | L | M1 |
| M5 | Define threading. Services run off the UI thread and publish immutable snapshots; only a view-model layer marshals to the dispatcher. Today `lastSnapshot` is written from several threads and SQLite work can start on the UI thread. | Documented rule, analyzer or tests, no direct UI access from services | M | M4 |
| M6 | Move pages to MVVM (CommunityToolkit.Mvvm) with `x:Bind` and `DataTemplate`s, starting with Log, Settings and Now. | No page code-behind builds repeated rows with `new TextBlock` | L | M4 |
| M7 | **Code-complete locally; runtime verification pending.** All Settings host actions now have handlers; update-check is disabled with a stated reason. D3–D5 wiring needs a driven Windows app to verify. | Every visible control completes its action against a fake provider in a test | L | M4 helps |
| M8 | Command completeness for Polestar: reach each supported case from Plan, Car, Now or tray through the one authority, including locks, climate with temperature and seats, charge target, current limit and timers. | Matrix row per command with entry point and test; live checks only with owner approval | L | M7 |
| M9 | **Volvo command transport wired; live verification pending.** The shipped sink binds the known lock, climate, engine, honk and flash endpoints to the Volvo transport, requires a write grant and the vehicle's advertised command, and leaves every unrouted case refused by the shared authority. The earlier read-only decision is superseded; a live Volvo account is still needed to verify the wire calls. | Matrix row per command with entry point and test; live checks only with owner approval | S to verify | vendor |
| M10 | **Locally complete; runtime pending.** A pure lifecycle policy plus scheduler tests cover suspend, network and rate-limit interactions; real Modern Standby, session-switch and locked notices need a Windows desktop. | Notices arrive while locked; cadence matches shared policy | S | |
| M11 | **Static half done; runtime pending.** A pure ExportAudit checks VIN, coordinates, tokens and JSON allowlists against real producer output; browser profile deletion and the Diagnostics export button need a driven app. | Browser profile under `%LOCALAPPDATA%`, deleted on sign-out; no VIN, location or token in exports | S | |
| M12 | Native windows: system rounded corners and shadow on flyout and mini panel, light dismiss, correct placement for all taskbar positions, auto-hide and mixed DPI; remember main window size and position. | Manual matrix passed at 100, 150 and 200 percent on two monitors | M | §4 |
| M13 | Accessibility pass on real hardware: keyboard order, Narrator names and live regions, High Contrast, 225 percent text, reduced motion, chart data as text. Add Accessibility Insights checks. | No serious findings; results recorded | M | M6 |
| M14 | Localization pass: D13, D14; apply language changes without a half-translated window (restart prompt is acceptable); move `.resw` source of truth out of the generator into data files; run pseudo-localization. | Windows C#/XAML literals are ratcheted by `Scripts/verify-windows-l10n.py` (1,140 baselined) | M | |
| M15 | **Packaging implementation added; release evidence blocked.** Conditional signed x64 MSIX validates identity, publisher, architecture, protocol/startup declarations, exact payload and trust. The certificate, x64 clean install/upgrade and physical ARM64 package evidence remain external. | Trusted clean install and upgrade pass on recorded x64 and ARM64 hardware | L | certificate |
| M16 | **App Installer generation added; operation unverified.** Release can emit a versioned x64 package and stable `Hisingen-win-x64.appinstaller` feed descriptor when signing infrastructure is configured. Choose/host the channel and show tested state in Settings and tray. | An older build updates itself and keeps data through the operated HTTPS channel | M | M15 |
| M17 | **Partly done.** Refresh, sign-in, restore and hotkey failures now surface in the window notice area, the refresh catch is narrowed, and hotkey conflicts are visible. Remaining broad catches and full failure coverage await M4 and runtime checks. | Appearance/layout noise gone; hotkey conflicts visible; failures actionable | M | M4 |

### Should: feels like Windows

| ID | Item | Why it matters | Effort | Depends |
| --- | --- | --- | --- | --- |
| S1 | Tray: stable icon identity (`NIF_GUID`, valid once signed and installed at a stable path), XAML or system-themed menu without undocumented ordinals, per-DPI icons, richer tooltip. Isolate all Shell interop behind one service, generated with CsWin32. | Keeps the user's pin choice and survives Windows updates | M | §4, M15 |
| S2 | Standard controls where the app hand-builds equivalents: `NavigationView` for Settings, `SettingsCard` and `SettingsExpander` (Community Toolkit), `InfoBar`, `ContentDialog`, `NumberBox`, `TeachingTip`, `MenuFlyout` context menus (copy VIN, open in Maps, export). | Free keyboard, touch and accessibility behavior | M | §4, M6 |
| S3 | **Implemented; runtime pending.** Mica on main window, Acrylic on the flyout, solid fallback for battery saver and High Contrast; the §4 chrome decision is recorded in `DESIGN-ADAPTATION.md`. | Matches Windows 11 flyouts | S | §4 |
| S4 | Actionable notifications: buttons (open, start climate with confirmation), deep link to the right tab and car, charging progress bar updated in place, settings per event, quiet hours that respect Focus. | Biggest daily value outside the window | M | M7 |
| S5 | Charts: one chart component or a maintained library, with hover and keyboard readout, zoom for long ranges, UI Automation values and a table view. | Log is the longest-visit page | L | M6 |
| S6 | Finish Settings parity: panel, tray presentation, Now controls, charging layout, vehicle data toggles, capabilities inspector; apply panel size, density and redaction. | Stored preferences should do something | L | M6, M7 |
| S7 | **Implemented; runtime pending.** The existing always-on-top panel is created by the host, remembers its frame and is fed from the live projection; `CompactOverlay` was not needed because the item allows either. | Code and controller already exist | S | M12 |
| S8 | Energy features for non-Swedish users: price zones beyond `elprisetjustnu`, Tibber setup, grid tariff, Perific, Home Assistant setup with discovery. State which service receives data. | Planner is Sweden-only today | L | M7 |
| S9 | Schedules, saved charge locations, engine and OTA editors in Plan and Car. | Core "when" workflows | L | M8 |
| S10 | Automation rule editor with a dry-run view. Run only while the app runs, and say so. | Engine and store already exist | M | M7 |
| S11 | Respect power and network: pause animation when hidden, EcoQoS for background polling, back off on metered networks and battery saver. | A tray app is judged on idle cost | M | M4 |
| S12 | Smaller, faster app: measure first, then ReadyToRun, trimming with `System.Text.Json` source generation, and evaluate Native AOT. The development folder is about 190 MB and starts with no recorded budget. Consider framework-dependent Windows App SDK inside MSIX. | Download size, startup, memory | M | M4, D12 |
| S13 | **Implemented with a documented deviation; runtime pending.** One in-repo typed factory replaces the eight separate client creations. `Microsoft.Extensions.Http` could not be added because NuGet is offline here; the local API makes a later migration mechanical. | Consistent rate-limit and proxy behavior | S | M4 |
| S14 | Test the app layer: view-model tests, UI automation smoke tests for onboarding, tray, tabs and settings, screenshot comparison per theme, 24-hour soak. | Every defect in §3 marked "code reading" sits above the tested libraries | L | M6 |
| S15 | Data portability: history backup and restore, macOS settings and history import, CSV, XLSX, GPX, report and print. | Switching users and long-term trust | M | M7 |
| S16 | **Implemented; runtime pending.** A 29th Settings destination shows provider status, last refresh and rate limit, and exports a redacted bundle off the UI thread. | Support without a debugger | S | M17 |

### Could: Windows-only value

| ID | Item | Notes | Effort | Depends |
| --- | --- | --- | --- | --- |
| C1 | Windows 11 widgets for battery, range, charging and freshness (Windows App SDK widget provider). | The counterpart to macOS widgets; read-only first | L | Needs identity |
| C2 | **Implemented; runtime pending.** Win32 jump list with token-only arguments; no provider, account or VIN reaches shell storage. | Navigation only, no vehicle commands | S | M15 |
| C3 | **Implemented; runtime pending.** `ITaskbarList3` progress and a coarse charging overlay on the main window only, cleared when hidden or idle. | Small, familiar | S | |
| C4 | Voice and system actions through supported Windows app actions, as the App Intents counterpart. | Check platform availability before committing; reuse the command authority | L | Needs identity |
| C5 | Command-line tool as a separate console executable with `winget`-friendly alias and completion. The GUI-subsystem app cannot make the shell wait for output. | Better scripting and Task Scheduler use | M | M4 |
| C6 | PowerToys Command Palette or Run extension for status and navigation. | Community surface | M | C5 |
| C7 | Calendar: departure suggestions and preconditioning from Microsoft Graph or ICS, opt-in. | Counterpart to the macOS calendar features; new data scope needs privacy review | L | S10 |
| C8 | **Implemented; runtime pending.** Editable navigation/refresh/panel shortcuts with a single manager, conflict messages and revert-on-failure. | Extends the existing hotkey | S | M17 |
| C9 | Touch, pen and gestures: pull to refresh, swipe tabs, drag to reorder cards. | Tablets and 2-in-1s | M | M6 |
| C10 | **Implemented; runtime pending.** Share sheet from Log with a per-request confirmation; the VIN is stripped and precise location is opt-in. | Native sharing | S | S15 |
| C11 | **Templates drafted; publication blocked by real release infrastructure.** winget and Store drafts still contain no invented identity, URL, hash or screenshots; conditional MSIX generation is not submission evidence. | Easier discovery | S | M15/M16 |
| C12 | Direct Easee, Zaptec and NexBlue transports. | Needs accounts and hardware | L | S8 |
| C13 | Tab and card composer UI with custom themes applied at runtime and per car. | Domain support exists | M | S6 |
| C14 | **Implemented; runtime pending.** A testable controller and `SetThreadExecutionState` adapter hold an assertion only for the displayed charge window when both planner consents are on; full fidelity awaits S10. | Only if the app itself must act at that time | S | S10 |

### Won't (this release cycle)

| Item | Reason | Revisit when |
| --- | --- | --- |
| Windows service or scheduled-task agent running automation while the app is closed | Unattended vehicle commands widen the security surface | Users ask and a threat model covers it |
| Hisingen cloud backend, push relay or settings sync | ADR 0002: no Hisingen backend | The ADR changes |
| Rewrite in MAUI, Electron or a web view shell | WinUI 3 is the native choice and already builds | Not planned |
| Pixel-for-pixel copy of macOS idioms (menu bar menus, popover arrow, haptics, Services menu) | Equivalent outcome through Windows idioms is the port plan's own rule | Not planned |
| Windows 10 support | Minimum is Windows 11 (`10.0.22000`) | User demand justifies it |
| Replacing system tray or notification behavior with custom always-on-top toasts | Breaks Focus and user control | Not planned |
| Vehicle commands from widgets, jump lists or notification buttons without confirmation | Safety | Not planned |
| Xbox, HoloLens or phone companion apps | Outside the product | Not planned |

## 6. Suggested order

| Milestone | Items | Exit check |
| --- | --- | --- |
| 1. Stable base | M1, M2, M3, M10, M11 | Green hosted CI, no known lifecycle or profile defects |
| 2. Structure | §4 decision, M4, M5, then M6 page by page | Services testable without a window |
| 3. Everything visible works | M7, M8, M9, M17, S6, S7 | Control-by-control matrix passes |
| 4. Native quality | M12, M13, M14, S1, S2, S3, S4, S14 | Manual matrix, accessibility and design review recorded |
| 5. Release | M15, M16, S12, S16 | Signed install and upgrade on x64 and ARM64 |
| 6. Expansion | Remaining Should, then Could by user demand | Per item |

Parallel-safe pairs: M10 with M11, M14 with M15 preparation, S8 with S5. M4 and M6 touch most files
and should have a single owner at a time.

## 7. Outside the code

These block "done" regardless of engineering effort: vendor client registrations and approved accounts
(Volvo sign-in currently fails), a code-signing identity, ARM64 and Windows Hello hardware, a car and
charger the owner approves for live tests, and macOS with Xcode for shared vectors.

## 8. How to measure "more native"

Set targets after one baseline measurement; none exists today.

- Cold start to tray icon, and tray click to flyout visible.
- Idle CPU, memory and network requests per hour with the window hidden.
- Download and installed size.
- Accessibility Insights findings per page.
- Share of visible controls that complete their action.
- Unhandled exceptions and startup warnings per week of use.
