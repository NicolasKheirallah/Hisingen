# Windows shell regression matrix

Automated where a real Windows runtime is not required; manual matrix otherwise.

## Automated

- `Hisingen.Persistence.Tests.ProviderRegistryTests` covers discovery, reconciliation, selection
  fallback and cancellation.
- `Hisingen.Persistence.Tests.DemoVehicleTests` covers demo VIN persistence blocking.
- `Hisingen.Persistence.Tests.NativeNotificationPublisherTests` covers quiet-hours, private
  details, permission/registration behaviour at the policy layer.

## Manual (recorded sign-offs)

| Scenario | DPI | Monitors | Light/Dark | Reduced motion | Expected |
| --- | --- | --- | --- | --- | --- |
| Restart from notification activation | 100% | 1 | Both | Off | App relaunches, selects the notified car, no duplicate notification |
| Restart during a long refresh | 100% | 1 | Both | Off | Startup resumes without crash; cache marked stale once |
| Explorer shell restart (taskbar crash) | 100% | 1 | Both | Off | Jump list and tray icon reappear after Explorer restart |
| DPI change while running | 125/150/200% | 1 | Both | Off | Menu and panel text remain readable; no clipped controls |
| Multi-monitor move | 100% | 2 | Both | Off | Floating/compact panel stays on the monitor it opened on |
| High contrast | 100% | 1 | High contrast | Off | Focus rings and mute badge visible |
| Keyboard-only shell | 100% | 1 | Both | On | Tab order reaches tray, compact panel and command palette |

Record results in `HARDWARE-VALIDATION.md` with screenshots and the commit SHA.
