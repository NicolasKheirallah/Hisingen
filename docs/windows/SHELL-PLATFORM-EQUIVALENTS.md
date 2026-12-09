# Windows shell and platform equivalents

This record covers the shell groups that have no literal Windows counterpart. It is the
implementation note for P1-14, P3-04, P3-35 and P3-36; the code entry points are named so the
mapping can be checked against the running app.

## Application menu

The header's in-app menu (`MainWindow.Pages.cs`, `OnAppMenuClick`) keeps the macOS groups in this
order: Refresh, Settings, Check for Updates, About Hisingen, Quit Hisingen.

The closest native Windows equivalent is the window system menu, opened with `Alt+Space` or by
clicking the title-bar icon. `MainWindow.Tray.cs` (`InstallSystemMenu`) appends the same commands
to it, and the window subclass handles `WM_SYSCOMMAND` through `HandleSystemMenuCommand`. WinUI 3
does not expose a per-window native menu bar without replacing the non-client area, so no menu bar
is invented.

| macOS group | Windows decision |
| --- | --- |
| App menu | Header menu plus the native window system menu described above. |
| Services | No direct equivalent. Windows exposes the system share/clipboard/context-menu surfaces per control; the app does not create an empty Services menu. |
| Window | Native title-bar buttons and the system menu provide Minimize, Maximize/Restore, Move, Size and Close. The tab strip is the app's own surface navigation. An app-wide Window menu would require a custom Win32 menu bar, so it is not duplicated. |
| Help | About stays in the header menu and system menu; context help remains on the control that owns it. |

## Platform mapping for P3-36

macOS surfaces map to shipped Windows surfaces rather than to new, unsigned shell extensions:

| macOS surface | Windows equivalent |
| --- | --- |
| Widgets | No Windows widget provider is shipped. The tray icon, compact panel and jump list are the at-a-glance surfaces. A packaged Win32 widget provider would be a separate signed extension and is not claimed here. |
| Shortcuts / Intents | Jump-list tasks (`JumpListTokens`: Refresh, Now, Plan, Log, Car, Settings and indexed cars) and the gated `hisingen://command/<verb>` links in `App.ShellLinks.cs`. |
| Spotlight | The command palette (`Ctrl+K`, `MainWindow.Pages.cs`) plus the Settings search field. |
| Control Center | Tray quick controls, the tray menu's Timers/Software/Charge Locations groups and the floating charging panel. |
| Focus | Notification quiet hours are honoured by `App.NotifyTrayCommandOutcome`; there is no system Focus integration. |
| Calendar writes | `WindowsCalendarWriteBack` implements `IPlanCalendarWriter` and is driven by the Plan calendar work (`App.PlanParity.cs`, `SetPlanCalendarWriteBack`). The shell does not add a second calendar writer. |

## Motion and navigation equivalents (P3-35)

- Haptics are not applicable to Windows desktop hardware; the app does not simulate them.
- Tab swiping maps to `Ctrl+PageUp` / `Ctrl+PageDown` and the command palette. The tab strip
  collapses to icon-only below 620 effective pixels while keeping each item's accessible name.
- Pull-to-refresh has no desktop gesture: `Ctrl+R`/`F5`, the tray Refresh row and the command
  palette raise the same `RefreshRequested` path the shell uses.
- Reduced Motion continues to come from the Windows animation setting; no app-specific motion
  preference is invented.

## Appearance equivalents (P1-69)

- `vehicle_label_format`, `vehicle_model_badge_position`, `registration_badge_position`,
  `now_readings_position` and `now_first_reading` are consumed by the Now hero. The title and
  badge text come from `VehiclePresentation`; the page only places the supplied values.
- History page sizes are consumed by `HistoryPageSizePolicy` and `LogPage.HostSignals`.
- `tint_menu_bar_icon` recolours the notification-area glyph with the Windows accent. Windows has
  no template-image tint for shell icons, so `TrayIcon.SetTint` paints the shipped white glyph and
  falls back to the plain asset if GDI cannot produce a tinted icon.
