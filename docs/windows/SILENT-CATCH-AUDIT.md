# Silent catch and unobserved task audit (Windows)

Scope: `Windows/src/Hisingen.App`, `Hisingen.Domain`, `Hisingen.Persistence`. The audit covers every `async void` method, every discarded task (`_ = XAsync(...)`), and every empty or comment-only `catch` block. Line numbers are as of the audit and drift; the file and member names are the stable reference.

## Rules

- An `async void` method has one whole-body `try`/`catch (Exception)`. The catch logs through `StartupLog.Write` or `AsyncFaults.Report`. Where the person started the action, the catch also shows the surface's existing notice (`ShowFailureNotice`, `Notice`, `ShowReportNotice`, `ShowStatus`, `ApplyCommandFeedback`).
- `AsyncFaults.Report` (`Windows/src/Hisingen.App/AsyncFaults.cs`) writes cancellation at info level with no notice and any other fault through `StartupLog.Write`, which sanitizes the line. Logs carry the exception type, sanitized message and stack only; request bodies, tokens and VINs are never passed in.
- A discarded task either goes through `AsyncFaults.FireAndForget(stage, () => ...)` or its callee ends in its own catch-all that logs.
- An empty catch is allowed only for the reasons in the third table. `AsyncFaultHandlingSourceTests` fails when a new one appears, when an `async void` lacks a reporting catch, or when a discarded call is neither wrapped nor self-catching.

## Totals

| Category | Count |
| --- | --- |
| `async void` methods | 37 |
| Discarded task sites | 73 |
| Empty or comment-only catch blocks kept | 98 |
| Empty catch fixed in this change | 1 (`VolvoProvider.RevocationTokens`: now a type-only `Debug.WriteLine`) |

## `async void` methods

| Site | Method | Disposition |
| --- | --- | --- |
| `Hisingen.App/App.Automation.cs:231` | `EvaluateStoredRules` | Already a whole-body try/catch that logs through `StartupLog.Write` (one gate check precedes the try; it cannot throw) |
| `Hisingen.App/App.xaml.cs:236` | `OnLaunched` | Already a whole-body try/catch that logs through `StartupLog.Write` |
| `Hisingen.App/MainWindow.Commands.cs:46` | `OnPlanChargingCommandRequested` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/MainWindow.Commands.cs:252` | `OnCommandRequested` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/MainWindow.Commands.cs:388` | `OnNowLimitEditRequested` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/MainWindow.Pages.cs:741` | `ShowCommandPalette` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/MainWindow.Presentation.cs:605` | `OnShellNoticeHelpRequested` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/MainWindow.Presentation.cs:774` | `OnCarCommandRequested` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/MainWindow.RemoteAuthorization.cs:44` | `OnRemoteAuthorizationRequested` | Already a whole-body try/catch that logs through `StartupLog.Write` |
| `Hisingen.App/MainWindow.SignIn.cs:100` | `OnConnectRequested` | Already a whole-body try/catch that logs through `StartupLog.Write` |
| `Hisingen.App/MainWindow.SignIn.cs:269` | `TryOpenEmbeddedSignIn` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/MainWindow.SignIn.cs:633` | `OnCallbackPasteRequested` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/MainWindow.Tray.cs:60` | `OnTrayCommandRequested` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/CarPage.xaml.cs:1994` | `HeroCopyImageClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/CarPage.xaml.cs:2007` | `HeroSaveImageClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/CarPage.xaml.cs:2020` | `HeroOpenImageClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/CarPage.xaml.cs:2309` | `SaveReportClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/CarPage.xaml.cs:2414` | `ExportHandoverClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/CarPage.xaml.cs:2543` | `SavePassportClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.Details.cs:805` | `OnSessionEditClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.Details.cs:945` | `OnAddSessionClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.Documents.cs:151` | `OnExportBackupClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.Export.cs:498` | `OnExportSaveClick` | Already a whole-body try/catch that logs through `StartupLog.Write` |
| `Hisingen.App/Views/LogPage.Export.cs:693` | `OnExportCopyClick` | Already a whole-body try/catch that logs through `StartupLog.Write` |
| `Hisingen.App/Views/LogPage.Export.cs:750` | `OnShareClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.FuelEditors.cs:12` | `OnAddFuelClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.FuelEditors.cs:85` | `OnEditFuelClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.FuelEditors.cs:205` | `OnAddMaintenanceClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.FuelEditors.cs:262` | `OnEditMaintenanceClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.Interactions.cs:193` | `OnTripMapClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/LogPage.Report.cs:74` | `OnReportCopyClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/PlanPage.Parity.cs:1047` | `RoutineRunClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/SettingsPage.xaml.cs:1573` | `OnResetClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/Settings/TabLayoutSection.xaml.cs:283` | `OnDeleteTabClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/Settings/TabLayoutSection.xaml.cs:363` | `OnRenameTabClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/Settings/TabLayoutSection.xaml.cs:476` | `OnCardOptionsClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); user-facing notice shown on failure |
| `Hisingen.App/Views/SetupPassPage.xaml.cs:92` | `RemoteClick` | Whole-body try/catch added; catch logs through `AsyncFaults.Report` (cancellation at info level); no notice (the action has no failure surface; inner handlers already report) |

## Discarded tasks and fire-and-forget sites

| Site | Callee | Disposition |
| --- | --- | --- |
| `Hisingen.App/App.Activation.cs:194` | `HandleProtocolActivationAsync` | Routed through `AsyncFaults.FireAndForget` (stage `handle-protocol-activation`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Activation.cs:198` | `HandleShellLinkAsync` | Routed through `AsyncFaults.FireAndForget` (stage `handle-shell-link`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Activation.cs:203` | `HandleShellLinkAsync` | Routed through `AsyncFaults.FireAndForget` (stage `handle-shell-link`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Activation.cs:207` | `HandleNavigationLinkAsync` | Routed through `AsyncFaults.FireAndForget` (stage `handle-navigation-link`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Activation.cs:230` | `HandleJumpActivationAsync` | Routed through `AsyncFaults.FireAndForget` (stage `handle-jump-activation`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Activation.cs:235` | `HandleLaunchActivationAsync` | Routed through `AsyncFaults.FireAndForget` (stage `handle-launch-activation`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Activation.cs:448` | `RouteNotificationActivationAsync` | Routed through `AsyncFaults.FireAndForget` (stage `route-notification-activation`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Activation.cs:720` | `HandleProtocolActivationWhenReadyAsync` | Routed through `AsyncFaults.FireAndForget` (stage `handle-protocol-activation-when-ready`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Activation.cs:372` | `startupReady.Task.ContinueWith` | Continuation body has its own try/catch with `StartupLog.Write("activation-deferred")` |
| `Hisingen.App/App.CarImages.cs:71` | `Task.Run(...)` | Delegate body is wrapped in its own try/catch that logs or reports |
| `Hisingen.App/App.CarImages.cs:148` | `Task.Run(...)` | Delegate body is wrapped in its own try/catch that logs or reports |
| `Hisingen.App/App.Composition.cs:603` | `CheckForUpdateInBackgroundAsync` | Routed through `AsyncFaults.FireAndForget` (stage `check-for-update-in-background`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Composition.cs:794` | `ConnectAccountAsync` | Routed through `AsyncFaults.FireAndForget` (stage `connect-account`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Composition.cs:779` | `Task.Run(...)` | Delegate body is wrapped in its own try/catch that logs or reports |
| `Hisingen.App/App.EnergyProviders.cs:83` | `RefreshEnergySettingsAsync` | Routed through `AsyncFaults.FireAndForget` (stage `refresh-energy-settings`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.EnergyProviders.cs:117` | `RefreshEnergySettingsAsync` | Routed through `AsyncFaults.FireAndForget` (stage `refresh-energy-settings`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.EnergyProviders.cs:201` | `RefreshEnergySettingsAsync` | Routed through `AsyncFaults.FireAndForget` (stage `refresh-energy-settings`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.NowHomeCharging.cs:393` | `LoadDirectChargerCatalogAsync` | Routed through `AsyncFaults.FireAndForget` (stage `load-direct-charger-catalog`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.PlanParity.cs:843` | `LoadPlanChargerScheduleAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/App.PlanParity.cs:920` | `LoadPlanChargerScheduleAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/App.Refresh.cs:824` | `RunManualRefreshAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/App.Tray.cs:119` | `CheckForTrayUpdateStateAsync` | Routed through `AsyncFaults.FireAndForget` (stage `check-for-tray-update-state`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Tray.cs:115` | `CheckForUpdateFromTrayAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/App.Tray.cs:117` | `CheckForUpdateFromTrayAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/App.TrayParity.cs:69` | `OpenParkingInMapsAsync` | Routed through `AsyncFaults.FireAndForget` (stage `open-parking-in-maps`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.Updates.cs:72` | `RunAutomaticUpdateTickAsync` | Routed through `AsyncFaults.FireAndForget` (stage `run-automatic-update-tick`): fault is logged, cancellation noted at info level |
| `Hisingen.App/App.xaml.cs:427` | `ObserveFirstSnapshotPolledAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/App.xaml.cs:447` | `ObserveFirstSnapshotPolledAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/MainWindow.Commands.cs:272` | `DispatchRemoteCommandAsync` | Routed through `AsyncFaults.FireAndForget` (stage `dispatch-remote-command`): fault is logged, cancellation noted at info level |
| `Hisingen.App/MainWindow.Pages.cs:1026` | `UndoReceiptAsync` | Routed through `AsyncFaults.FireAndForget` (stage `undo-receipt`): fault is logged, cancellation noted at info level |
| `Hisingen.App/MainWindow.Pages.cs:770` | `ShowAboutDialogAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/MainWindow.SettingsHost.cs:125` | `RefreshEnergySettingsAsync` | Routed through `AsyncFaults.FireAndForget` (stage `refresh-energy-settings`): fault is logged, cancellation noted at info level |
| `Hisingen.App/MainWindow.SignIn.cs:329` | `CompleteSignInAsync` | Routed through `AsyncFaults.FireAndForget` (stage `complete-sign-in`): fault is logged, cancellation noted at info level |
| `Hisingen.App/MainWindow.Tray.cs:409` | `ShowAboutDialogAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.App/Platform/CliEntryPoint.cs:790` | `DispatchAsync` | Routed through `AsyncFaults.FireAndForget` (stage `dispatch`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Platform/CliEntryPoint.cs:746` | `worker = Task.Run(RunAsync)` | Not discarded: the task is stored and awaited on shutdown; RunAsync catches and logs |
| `Hisingen.App/Views/CarPage.xaml.cs:1981` | `OpenHeroImageFullSizeAsync` | Routed through `AsyncFaults.FireAndForget` (stage `open-hero-image-full-size`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/CarPage.xaml.cs:1990` | `OpenHeroImageFullSizeAsync` | Routed through `AsyncFaults.FireAndForget` (stage `open-hero-image-full-size`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/ComposedTabPage.cs:868` | `RequestNowChargerActionAsync` | Routed through `AsyncFaults.FireAndForget` (stage `request-now-charger-action`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.Parity.cs:367` | `SyncPlanCalendarAsync` | Routed through `AsyncFaults.FireAndForget` (stage `sync-plan-calendar`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.Parity.cs:649` | `OpenRoutineEditorAsync` | Routed through `AsyncFaults.FireAndForget` (stage `open-routine-editor`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.Parity.cs:667` | `OpenRoutineEditorAsync` | Routed through `AsyncFaults.FireAndForget` (stage `open-routine-editor`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.Parity.cs:1126` | `RunPlanRoutineAsync` | Routed through `AsyncFaults.FireAndForget` (stage `run-plan-routine`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.xaml.cs:4021` | `OpenScheduleEditorAsync` | Routed through `AsyncFaults.FireAndForget` (stage `open-schedule-editor`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.xaml.cs:4413` | `OpenScheduleEditorAsync` | Routed through `AsyncFaults.FireAndForget` (stage `open-schedule-editor`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.xaml.cs:4440` | `OpenScheduleEditorAsync` | Routed through `AsyncFaults.FireAndForget` (stage `open-schedule-editor`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.xaml.cs:4444` | `ShowDetailsAsync` | Routed through `AsyncFaults.FireAndForget` (stage `show-details`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/PlanPage.xaml.cs:4558` | `DispatchAsync` | Routed through `AsyncFaults.FireAndForget` (stage `dispatch`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/AccountSection.cs:301` | `SendAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/AccountSection.cs:322` | `SendAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/AccountSection.cs:334` | `SendAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/AutomationSection.cs:146` | `LoadCalendarsAsync` | Routed through `AsyncFaults.FireAndForget` (stage `load-calendars`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/AutomationSection.cs:718` | `RunAsync` | Routed through `AsyncFaults.FireAndForget` (stage `run`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/ElectricityRateSection.cs:400` | `SendCarbonKeyAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-carbon-key`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/ElectricityRateSection.cs:401` | `SendCarbonKeyAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-carbon-key`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/ElectricityRateSection.cs:719` | `SendProviderAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-provider`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/ElectricityRateSection.cs:725` | `SendProviderAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-provider`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/ElectricityRateSection.cs:730` | `SendProviderAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-provider`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/ElectricityRateSection.cs:733` | `SendProviderAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-provider`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/HomeChargingSection.cs:120` | `SendConnectAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-connect`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/HomeChargingSection.cs:125` | `SendConnectAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-connect`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/HomeChargingSection.cs:130` | `SendHomeAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-home`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/LocalDataSection.cs:135` | `RunMaintenanceAsync` | Routed through `AsyncFaults.FireAndForget` (stage `run-maintenance`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/LocalDataSection.cs:137` | `RunMaintenanceAsync` | Routed through `AsyncFaults.FireAndForget` (stage `run-maintenance`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/LocalDataSection.cs:325` | `ExportAsync` | Routed through `AsyncFaults.FireAndForget` (stage `export`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/LocalDataSection.cs:326` | `ExportAsync` | Routed through `AsyncFaults.FireAndForget` (stage `export`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/Settings/NotificationSection.cs:87` | `SendTestAsync` | Routed through `AsyncFaults.FireAndForget` (stage `send-test`): fault is logged, cancellation noted at info level |
| `Hisingen.App/Views/SignInBrowserWindow.xaml.cs:116` | `LoadAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.Domain/ChargingPlannerController.cs:189` | `EvaluateAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.Domain/ChargingPlannerController.cs:219` | `EvaluateAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.Domain/ChargingPlannerController.cs:230` | `EvaluateAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |
| `Hisingen.Persistence/Providers/VolvoProvider.cs:1531` | `Task.Run(...)` | Delegate body is wrapped in its own try/catch that logs or reports |
| `Hisingen.Persistence/Refresh/RefreshScheduler.cs:587` | `FireAsync` | Callee owns a catch-all that logs (pinned by `AsyncFaultHandlingSourceTests`) |

## Empty and comment-only catch blocks

Categories: Best-effort cleanup (27); Diagnostics must not fail (10); Documented fallback (21); Expected cancellation (7); Theme brush fallback (8); Time-zone lookup chain (4); Tolerant parse (21).

| Site | Catch | Category | Disposition |
| --- | --- | --- | --- |
| `Hisingen.App/App.Automation.cs:534` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.App/App.CarDetails.cs:941` | `catch (Exception exception) when (exception is JsonException or IOException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.App/App.EnergyProviders.cs:463` | `catch (OperationCanceledException) when (timeout.IsCancellationRequested)` | Expected cancellation | Kept. Cancellation is the normal end of the operation (timeout, suspend or shutdown), so it is not a fault. |
| `Hisingen.App/App.EnergyProviders.cs:780` | `catch (OperationCanceledException) when (!token.IsCancellationRequested)` | Expected cancellation | Kept. Cancellation is the normal end of the operation (timeout, suspend or shutdown), so it is not a fault. |
| `Hisingen.App/App.Refresh.cs:220` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/App.RemoteCommands.cs:105` | `catch (OperationCanceledException) when (token.IsCancellationRequested)` | Expected cancellation | Kept. Cancellation is the normal end of the operation (timeout, suspend or shutdown), so it is not a fault. |
| `Hisingen.App/App.SettingsData.cs:162` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.App/App.SettingsData.cs:195` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.App/App.Updates.cs:160` | `catch (OperationCanceledException)` | Expected cancellation | Kept. Cancellation is the normal end of the operation (timeout, suspend or shutdown), so it is not a fault. |
| `Hisingen.App/MainWindow.Presentation.cs:104` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/MainWindow.Presentation.cs:493` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/MainWindow.SignIn.cs:701` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.App/Platform/AppEntryPoint.cs:47` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/Platform/ThemeService.cs:313` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/Platform/ThemeService.cs:322` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/Platform/ThemeService.cs:331` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/Platform/UnhandledExceptionHooks.cs:194` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/Platform/UnhandledExceptionHooks.cs:207` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/Views/CarPage.xaml.cs:1763` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.App/Views/Car/CarExportService.cs:142` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.App/Views/Car/CarHeroImageCache.cs:145` | `catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.App/Views/Car/CarHeroImageCache.cs:172` | `catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.App/Views/Car/CarHeroImageCache.cs:178` | `catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.App/Views/Car/CarHeroImageCache.cs:200` | `catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.App/Views/History/HistoryChartRendering.cs:570` | `catch (Exception)` | Theme brush fallback | Kept. The page can be built before theme brushes exist; a neutral fallback follows. Logging would repeat on every construction. |
| `Hisingen.App/Views/History/LogChartCard.cs:109` | `catch (Exception)` | Theme brush fallback | Kept. The page can be built before theme brushes exist; a neutral fallback follows. Logging would repeat on every construction. |
| `Hisingen.App/Views/History/LogObservationSection.cs:116` | `catch (Exception)` | Theme brush fallback | Kept. The page can be built before theme brushes exist; a neutral fallback follows. Logging would repeat on every construction. |
| `Hisingen.App/Views/History/LogSummaryCard.cs:105` | `catch (Exception)` | Theme brush fallback | Kept. The page can be built before theme brushes exist; a neutral fallback follows. Logging would repeat on every construction. |
| `Hisingen.App/Views/History/SessionPowerPriceChart.cs:827` | `catch (Exception)` | Theme brush fallback | Kept. The page can be built before theme brushes exist; a neutral fallback follows. Logging would repeat on every construction. |
| `Hisingen.App/Views/LogPage.Data.cs:303` | `catch (Exception)` | Diagnostics must not fail | Kept. Logging or timing code cannot report its own failure without recursing. |
| `Hisingen.App/Views/LogPage.Details.cs:107` | `catch (Exception)` | Theme brush fallback | Kept. The page can be built before theme brushes exist; a neutral fallback follows. Logging would repeat on every construction. |
| `Hisingen.App/Views/LogPage.Navigation.cs:165` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.App/Views/PlanPage.xaml.cs:881` | `catch (FormatException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.App/Views/PolestarSignInWindow.cs:65` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.App/Views/SignInBrowserWindow.xaml.cs:391` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.App/Views/SignInBrowserWindow.xaml.cs:406` | `catch (Exception)` | Theme brush fallback | Kept. The page can be built before theme brushes exist; a neutral fallback follows. Logging would repeat on every construction. |
| `Hisingen.Domain/ChargingPlannerController.cs:359` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Domain/GridTariff.cs:185` | `catch (TimeZoneNotFoundException)` | Time-zone lookup chain | Kept. The loop tries the next id or the documented fallback; the Domain layer has no logger and a missing zone id is not a fault. |
| `Hisingen.Domain/GridTariff.cs:188` | `catch (InvalidTimeZoneException)` | Time-zone lookup chain | Kept. The loop tries the next id or the documented fallback; the Domain layer has no logger and a missing zone id is not a fault. |
| `Hisingen.Domain/NowPresentation.cs:926` | `catch (TimeZoneNotFoundException)` | Time-zone lookup chain | Kept. The loop tries the next id or the documented fallback; the Domain layer has no logger and a missing zone id is not a fault. |
| `Hisingen.Domain/NowPresentation.cs:927` | `catch (InvalidTimeZoneException)` | Time-zone lookup chain | Kept. The loop tries the next id or the documented fallback; the Domain layer has no logger and a missing zone id is not a fault. |
| `Hisingen.Persistence/Auth/AccountSessions.cs:324` | `catch (ArgumentException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Commands/CommandAuthority.cs:1558` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Diagnostics/DiagnosticExporter.cs:183` | `catch (IOException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Diagnostics/DiagnosticExporter.cs:187` | `catch (UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Diagnostics/FileLog.cs:398` | `catch (ApplicationException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Diagnostics/FileLog.cs:402` | `catch (ObjectDisposedException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Energy/DirectChargerSession.cs:244` | `catch (System.Text.Json.JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Energy/EnergyPriceCache.cs:234` | `catch (IOException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Energy/EnergyPriceCache.cs:250` | `catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Energy/EntsoeDayAheadClient.cs:441` | `catch (Exception error) when (error is ArgumentException or NotSupportedException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Energy/HomeAssistantClient.cs:1023` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Energy/HomeAssistantClient.cs:1668` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Energy/HomeAssistantSessionHost.cs:290` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Energy/HomeAssistantWebSocket.cs:64` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Energy/HomeAssistantWebSocket.cs:101` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Energy/HomeAssistantWebSocket.cs:171` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Energy/HomeAssistantWebSocket.cs:197` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Energy/HomeAssistantWebSocket.cs:214` | `catch (Exception)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Energy/HomeAssistantWebSocket.cs:266` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Energy/PerificPriceClient.cs:814` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Energy/TibberPriceClient.cs:1320` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Export/LocalDataBackup.cs:148` | `catch (IOException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Export/LocalDataBackup.cs:275` | `catch (IOException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Export/SettingsTransfer.cs:1044` | `catch (JsonException)` | Theme brush fallback | Kept. The page can be built before theme brushes exist; a neutral fallback follows. Logging would repeat on every construction. |
| `Hisingen.Persistence/History/HistoryFamilyRecorder.cs:156` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/History/HistoryFamilyRecorder.cs:360` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/History/HistoryFamilyRecorder.cs:441` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/History/HistoryFamilyRecorder.cs:514` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/History/HistoryFamilyRecorder.cs:708` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Preferences/PreferenceModel.cs:473` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Providers/PolestarCommandClient.cs:1386` | `catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)` | Expected cancellation | Kept. Cancellation is the normal end of the operation (timeout, suspend or shutdown), so it is not a fault. |
| `Hisingen.Persistence/Providers/PolestarHttpTransport.cs:285` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Providers/PolestarHttpTransport.cs:680` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Providers/PolestarHttpTransport.cs:764` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Providers/PolestarHttpTransport.cs:871` | `catch (JsonException)` | Tolerant parse | Kept. The payload is optional or untrusted text; the row or value is skipped. Logging it would put vendor or stored data into a log. |
| `Hisingen.Persistence/Providers/PolestarImageClient.cs:112` | `catch (HttpRequestException)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Providers/PolestarNowClient.cs:183` | `catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)` | Expected cancellation | Kept. Cancellation is the normal end of the operation (timeout, suspend or shutdown), so it is not a fault. |
| `Hisingen.Persistence/Providers/PolestarNowClient.cs:283` | `catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException)` | Expected cancellation | Kept. Cancellation is the normal end of the operation (timeout, suspend or shutdown), so it is not a fault. |
| `Hisingen.Persistence/Providers/PolestarProvider.cs:1003` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Providers/PolestarProvider.cs:1019` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Providers/PolestarProvider.cs:1511` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Providers/VolvoProvider.cs:1580` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Providers/VolvoProvider.cs:1595` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Providers/VolvoProvider.cs:1749` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Providers/VolvoProvider.cs:1888` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Refresh/KeepAwakeController.cs:115` | `catch` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Refresh/RefreshScheduler.cs:505` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Refresh/VehicleRefreshCoordinator.cs:341` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Refresh/VehicleSessionHost.cs:156` | `catch (Exception exception) when (exception is IOException or InvalidDataException or SqliteException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Refresh/VolvoProviderAdapter.cs:105` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Security/OAuthCallbackAuthority.cs:276` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Security/ProtectedCredentialStore.cs:116` | `catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Security/ProtectedCredentialStore.cs:157` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Security/TokenLifecycle.cs:649` | `catch (Exception)` | Documented fallback | Kept. The comment at the site states the fallback; no failure surface exists for the person. |
| `Hisingen.Persistence/Security/TokenLifecycle.cs:746` | `catch (ApplicationException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Storage/DatabaseGuard.cs:532` | `catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |
| `Hisingen.Persistence/Storage/DatabaseGuard.cs:547` | `catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)` | Best-effort cleanup | Kept. Cleanup after the real outcome is decided; a cleanup failure must not mask it, and a later pass retries. |

## Related fixes in the same change

- `SettingsPage.OnResetClick`, `LogPage.OnExportSaveClick`, `LogPage.OnExportCopyClick` and `CarPage.Launch` had catch blocks that showed a notice but wrote no log line. They now log (`settings-reset`, `log-export-save`, `log-export-copy`, `car-maps-launch`).
- `RefreshScheduler.FireAsync` is a discarded timer task with no catch-all. It now reports a fault through the scheduler's `report` callback.
- `VolvoProvider.RevocationTokens` no longer hides an unreadable write grant. The log line names only the exception type, because the stored text is a credential.
