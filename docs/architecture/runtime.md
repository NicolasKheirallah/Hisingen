# Runtime flow

## Launch

`main.swift` creates `NSApplication`, assigns `AppDelegate`, sets the `.accessory` activation policy so no Dock icon appears, and starts the run loop. `applicationDidFinishLaunching(_:)` then works in this order:

1. `VehicleStateStore.activate()` removes expired cache rows.
2. The main menu and the Services provider are installed.
3. Preference migrations run. They come before the appearance is applied, so a migrated appearance takes effect on the same launch.
4. The retention and backup timers start.
5. `StatusItemController`, the notifier callbacks, `CommandCoordinator` and the automation controllers are created and connected.
6. `VehicleSessionController` is created. It shows the stored snapshot and resumes the session.

```mermaid
sequenceDiagram
    participant AD as AppDelegate
    participant VS as VehicleSessionController
    participant RC as RefreshCoordinator
    participant SM as SessionManager
    participant API as Active provider
    participant UI as StatusItemController

    AD->>VS: create and start
    VS->>UI: render the stored snapshot
    VS->>RC: start(preferredVIN)
    RC->>SM: restore the session
    SM->>API: restoreSession, or password sign-in for Polestar
    API-->>RC: vehicles, then vehicle state or an error
    RC-->>VS: sessionEstablished, state, diagnostics
    VS->>UI: render the live state
```

The stored snapshot is drawn first so the menu bar has content before the network answers. `SessionManager.restore` prefers the stored token and falls back to a stored Polestar password only after an authentication failure. Volvo needs its developer credentials and a session token, and uses the built-in developer keys when the user has not entered their own.

## Conditions that change the flow

| Condition | Result |
|---|---|
| No session can be resumed | The panel shows the sign-in view instead of the tabs. |
| The account has several vehicles | The vehicle switcher appears, and `RefreshCoordinator.selectCar(vin:)` handles the change. See [Vehicle switching](refresh-system.md#vehicle-switching). |
| The vehicle is asleep | The provider returns its last data. `VehicleState.isStale(at:)` compares the vehicle's own timestamp, and the UI marks the reading as old. See [Freshness](data-flow.md#freshness). |
| One optional endpoint fails | Only that field is affected. The snapshot lists it in `unavailableFeatures`. See [Capabilities](capabilities.md). |
| A stored snapshot exists | It is shown before the first response, and later fetches fill their gaps from the last good value. See [Merging](data-flow.md#merging). |

## UI bridge

`StatusItemController` connects AppKit to SwiftUI through one observed model:

```
StatusItemController.render(...)
  → builds one PanelDisplay value
  → PanelModel.update(_:)
  → SwiftUI re-evaluates the views that depend on it
```

The panel's `NSHostingController` holds a `PopoverRootView`, which observes the `PanelModel`. A refresh updates the model and leaves the hosting controller in place. Settings is a mode of the same panel, not a window. The detached dashboard window has a `PanelModel` of its own.

`PanelActions` carries the user's actions back to the shell. It is fixed when the model is created and is never part of a display update.
