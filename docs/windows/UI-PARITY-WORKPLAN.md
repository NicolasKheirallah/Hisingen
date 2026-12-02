# UI parity workplan

Driven by `docs/windows/UI-PARITY-GAP-ANALYSIS.md`. Lead owns integration, the shared build lane,
reviewer dispatch and the final gate. Implementers own disjoint files, never build, never stage, never
run live calls. Each slice gets three independent reviewers; any FAIL is sent back to the implementer
with the exact findings and re-reviewed until all three approve.

## Wave 1 — wire what already exists (P0)

| Slice | Owner | Files | Status |
|---|---|---|---|
| W1-A Shell projection, card mounting, command dispatch, preference application, setup-pass hook | agent | `App.xaml.cs`, `MainWindow.xaml/.cs`, `NowPage.xaml/.cs`, `NowPage.xaml`, `PlanPage.xaml/.cs`, `PlanPage.xaml` | Ready |
| W1-B Settings destinations (credential forms, custom themes, garage, HA setup, automation editor, notifications, electricity, updates, local data) | agent | `Views/SettingsPage.xaml/.cs`, `Views/Settings/*`, new `Views/Settings/*` | Ready |
| W1-C History charts, exports, filters, missing sections | agent | `Views/LogPage.xaml/.cs`, new `Views/History/*` | Ready |
| W1-D Car/Info detail sections | agent | `Views/CarPage.xaml/.cs`, new `Views/Car/*` | Ready |
| W1-E Tray breadth, dismissible banners, floating charging panel, setup pass | agent | `Platform/TrayIcon.cs`, `Platform/CompactPanelController.cs`, `Views/SignInBrowserWindow.xaml/.cs` (no — lead owns), new `Views/NoticeBanner.xaml/.cs`, new `Views/SetupPassPage.xaml/.cs`, `Platform/TrayMenuModel.cs` | Ready |

| W1-F Command authority activation (all 33 cases, reasons, capabilities, confirmation) | agent | `Persistence/Commands/{CommandAuthority,CommandRouter,DeviceOwnerVerifier}.cs`, new `CommandAuthorityActivationTests.cs` | Ready |
| W1-G Automation rules and routines activation | agent | `Persistence/Automation/{AutomationEngine,AutomationHost,AutomationRuleStore}.cs`, new `AutomationActivationTests.cs` | Ready |
| W1-H Provider sink, receipts, CLI, owner verification | agent | `App/Platform/{ProviderCommandSink,ProviderCommandTransport,WindowsHelloOwnerVerifier,CliEntryPoint}.cs`, `Persistence/Commands/CommandReceiptStore.cs`, `Persistence/CLI/CliDispatcher.cs`, new `CommandDispatchTests.cs` | Ready |

Reviewers: 3 per slice, dispatched when the implementer reports. Any FAIL is returned to that slice's implementer with the exact findings and re-reviewed until all three approve.

**Wave 1 result: all eight slices PASS with three reviewers each.** Every blocking finding was
fixed and re-reviewed. Integration performed by the lead: `MainWindow` hosts the setup pass,
feeds Plan/Car/Log projections, dispatches Now command intents and persists Log trip edits;
`App` applies `NotificationPreferences.Snapshot`. Resource keys for the setup pass and Now/Plan
runtime lookups were added to the generator and regenerated in all 15 locales.

Verification: Release x64 build 0 errors, Domain 602/602, Persistence 707/707,
`dotnet format --verify-no-changes` clean, resource/changelog/localization/docs-link checks clean,
development ZIP published and launched without a crash.

Still unwired (honest partial parity): the fleet tooltip, floating charging panel, Settings
service-context events, custom/per-car theme application, notification deep links and update checks.
Wave 2 will close those seams. External blockers (vendor accounts, signed identity, hosted CI,
macOS/Xcode, hardware, Antislop gate) are unchanged.

## Worktree branch merge (Nov 29)

The separate `C:\Users\Nicol\Downloads\Hisingen-parity` worktree farm held 30 `codex/windows-*`
branches cut from snapshot `5c7c48d`. Merged into the working tree: `LocalClock`,
`DiagnosticRedaction`, `VehicleRefreshInterval`, `VehicleReadouts`, `PolestarBrowserFlow`,
`VehicleAccountConnection`, `HistoryEraseCoordinator`, `OAuthProtocolRegistration`,
`PolestarSignInWindow`, `AppLanguage`, `AppDisplayPreferences`, MSIX manifest + packaging script,
`test-build-lane.py`, their tests and 25 changelog fragments. Adapted to current APIs; the two
dead partial `App` files were confirmed superseded by `RefreshScheduler` and `AccountSessions`.

Verification after merge: Release x64 build 0 errors; Domain 602/602; Persistence 755/755;
format, resource, changelog (130 fragments), localization, docs-link and diff checks clean.

All 30 `codex/windows-*` branches and their worktree folders were removed after three reviewers
per group approved the merges. Content ports after the inventory included Polestar VIN entry and
account-VIN matching, scoped Windows Hello confirmation with a 120 s deadline and localized prompts,
CLI positional validation and `soc→percent` normalization, `LocalReleaseAudit.CheckWindowsSharedPaths`,
diagnostic path/OAuth-code redaction, `DiagnosticFileLog`, and three energy-correctness fixes.
Four detached verification worktrees (`live-app`, `live-polestar`, `runtime-current`, `runtime-vin`)
remain in the parity folder; they are not branches and were left untouched.

Verification after the final merge: Release x64 build 0 errors; Domain 608/608; Persistence 784/784;
`test-build-lane.py` 2/2; format, resource, changelog (134 fragments), localization, docs-link and
diff checks clean.

## Wave 2 — P1 new surfaces

Custom theme persistence, per-car themes, notification deep links, Home Assistant direct providers,
`hisingen://` routing, updater, rich diagnostics, dynamic type and motion tokens, full accessibility
adjustables. Slice owners and file lists are assigned after Wave 1 integration.

## Wave 3 — P2 polish

Gestures, haptics, tab composition UI, narrow tab strip, footer, localized shortcuts, platform integrations.

## Verification per wave

1. Lane-serialized Release x64 build, 0 errors.
2. Domain + Persistence suites pass.
3. `dotnet format --verify-no-changes`, resource sync check, changelog, docs links, `git diff --check`.
4. Republish development ZIP and launch smoke test.
5. Final feature review against the gap analysis; record PASS / FAIL / BLOCKED per slice.

## External blockers (unchanged)

Vendor accounts/clients, signed packaged identity, hosted CI, macOS/Xcode execution, Windows Hello hardware,
Antislop Delivery Gate.
