# State management

Which component owns each kind of state, where it is stored and who may change it.

## Ownership

| State | Owner | Storage | Scope |
|---|---|---|---|
| Displayed vehicle, error and session status | `VehicleSessionController` | Memory | Process |
| Polling, backoff, generation counter | `RefreshCoordinator` | Memory | One coordinator per active brand |
| Vehicle snapshots for the garage | `FleetStore` in memory, `VehicleStateStore` on disk | SQLite | Per VIN |
| Charging baseline | `VehicleStateStore` | SQLite | Per VIN |
| Command receipts | `RefreshCoordinator`, through `VehicleStateStore` | SQLite, separate from telemetry | Per VIN |
| Observed capabilities | Part of `VehicleState` | SQLite, inside the snapshot | Per VIN, trusted for six hours |
| Access tokens | The provider actor | Memory | Per brand |
| Refresh tokens and other secrets | `KeychainStore` | Keychain | Per brand or service |
| Settings | `PreferencesStore` | `UserDefaults` | Global, per brand or per VIN |
| Panel content | `PanelModel` | Memory | Panel lifetime |
| Selected tab, open sections | SwiftUI `@State` | Memory | View lifetime |
| Resolved addresses | `ReverseGeocoder` | Memory | Process |
| Update schedule and skipped version | Sparkle | `UserDefaults` | Global |

[Persistence](persistence.md) describes the stored formats and how long they are kept.

## Who may change what

- **Tokens:** only the provider actor that owns them writes them. Sign-out removes them.
- **Settings:** any code on the main actor can read and write `PreferencesStore`. There is no access control per feature.
- **Snapshots:** `RefreshCoordinator` saves one after each successful fetch, and `GarageScanner` saves those of cars that are not on screen. `VehicleHistoryRecorder` writes them in order for each VIN, off the main thread.
- **Charging baseline:** `Notifier` saves it after each evaluation, even if it posts nothing.
- **Displayed state:** `VehicleSessionController.latest` changes only in response to a `RefreshCoordinatorEvent`.

## Displayed state and stored state

After a command, `latest` can hold an expected result that the car has not confirmed. It exists only for display. It is not stored, does not enter history and does not trigger notifications. See [Command confirmation](refresh-system.md#command-confirmation).

Receipts are stored separately from telemetry for the same reason. After a relaunch Hisingen restores them and continues to check for the result, but does not send the command again.

`InMemorySecretCache` in `Keychain.swift` is shared by all `KeychainStore` instances. Its keys contain both service and account, so test stores and production stores do not mix.

```mermaid
flowchart LR
    P["Provider actor"] -->|VehicleState| RC["RefreshCoordinator"]
    RC -->|snapshot, receipts| DB[("SQLite")]
    RC -->|event| VS["VehicleSessionController.latest"]
    VS --> SC["StatusItemController"]
    SC -->|PanelModel| UI["SwiftUI views"]
    P -->|refresh token| KC[("Keychain")]
    PS[("PreferencesStore")] --> RC
    PS --> UI
```
