# Concurrency

Hisingen uses the Swift 6 language mode with complete concurrency checking, set in `Package.swift`. Every build checks it.

## Isolation

| Isolation | Used for | Reason |
|---|---|---|
| `@MainActor` | UI, `AppDelegate`, `VehicleSessionController`, `RefreshCoordinator`, `CommandCoordinator`, `Notifier`, `PreferencesStore`, `VehicleStateStore` | AppKit, LocalAuthentication and user notifications need the main thread, and these types share state with the UI |
| `actor` | `PolestarAPI`, `PolestarGRPC`, `PolestarDataPortalAPI`, `VolvoAPI`, `ReverseGeocoder`, sockets and network caches | Several requests run at once and share tokens and caches |
| Lock or serial queue | `SQLiteDatabase`, `CarImageCache`, `VehicleHistoryRecorder`'s writer, `InMemorySecretCache`, `TokenLifecycle` | Synchronous callers, or work that must stay off the main thread |
| Value types | `VehicleState`, `RemoteCommand`, `ChargingTransitionDetector` | No shared state |

Types in the third group are `@unchecked Sendable`. The compiler cannot verify them, so each must protect its own state with a lock, a queue or confinement to one actor. Delegates that Foundation calls on its own queue, such as `OAuthRedirectDelegate`, use the same approach. Add a new one only when an actor does not work, and state in the code what protects it.

`SQLiteDatabase` has a write connection and a read connection with separate locks, so a chart does not wait for a write.

## Overlapping work

| Situation | Result |
|---|---|
| A refresh is requested while one is running | The request is dropped and the running one supplies the result |
| The car, account or session changes during a fetch | The generation counter has moved on, so the old result is discarded |
| Several requests need a new token | They wait for one shared refresh |
| Two commands for the same car | The second is refused while the first is in flight |
| The Mac sleeps or loses its connection | Current work is cancelled. A pending command confirmation is paused and continues later. |

`NWPathMonitor` reports on its own queue and then moves to the main actor. The sleep and wake observers are registered on the main queue and use `MainActor.assumeIsolated`, which stops the app if that ever changes.

`fetchVehicleState` reads optional fields in parallel with `async let`.

## Cancellation

`RefreshCoordinator.cancelCurrentWork()` increases the generation, cancels the task and stops the timer. A request that a provider has already sent may still finish, and its result is then discarded. That is safe because the requests are reads. Commands are not cancelled this way. See [Refresh system](refresh-system.md#cancellation).
