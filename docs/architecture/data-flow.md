# Data flow

One refresh from the provider's response to the screen, and the rules that decide which values are shown when a response is old or incomplete.

## DTO → domain → UI

```
Provider response (REST, GraphQL or gRPC)
  → VehicleState, assembled inside the provider
  → VehicleState.mergingLastKnown(from:features:)     fills gaps from the last good values
  → RefreshCoordinator.apply(_:latency:)              resets backoff, submits the snapshot
  → VehicleStateStore.save → VehicleHistoryRecorder   snapshot and history, in order
  → onEvent(.state) → VehicleSessionController.latest
  → StatusItemController.render → PanelModel → SwiftUI
```

Provider DTOs do not leave `Services/API/`. The mapping from each field to its source is in [Field mappings](../api/field-mappings.md).

Two other paths feed the same model:

- **Live updates:** while a Polestar car charges, `PolestarGRPC.liveUpdates` streams battery frames. Each frame is a partial update that `RefreshCoordinator` merges into the current state. See [Live streaming](refresh-system.md#live-streaming).
- **Other vehicles in the garage:** `GarageScanner` fetches vehicles that are not on screen and stores their snapshots. It does not replace the active display.

## Freshness

A reading has two timestamps:

- `fetchedAt` is when Hisingen's request completed.
- `vehicleReportedAt` is when the vehicle reported the value, if the API says.

`VehicleState.dataTimestamp` uses `vehicleReportedAt` when it exists and `fetchedAt` otherwise. A request that completes at 18:42 with a sample from 16:10 is therefore shown as data from 16:10.

`VehicleState.isStale(at:)` applies these rules:

```swift
if date.timeIntervalSince(fetchedAt) < 120 { return false }
let threshold: TimeInterval = isCharging ? 15 * 60 : 60 * 60
return date.timeIntervalSince(dataTimestamp) > threshold
```

The two-minute grace period stops a "stale" label from flashing right after a fetch.

## Merging

Optional endpoints can fail one at a time. `VehicleState.mergingLastKnown(from:features:)` runs on every fetch so that one failed call does not empty a card.

| Field | Rule |
|---|---|
| Optional values | The new value wins. If it is missing, the previous value is kept only when the feature is enabled and this fetch listed it in `unavailableFeatures`. |
| Values of a disabled feature | Not carried forward. |
| `chargingState`, `availability`, `chargingType`, `chargerConnection` | An unknown result keeps the previous known value. |
| `vin`, `fetchedAt`, `dataWarnings`, `unavailableFeatures` | Always from the new fetch, so a merge never hides that this fetch had problems. |
| `chargingSessions` | Always carried over. It is accumulated history. |

Categories that were carried forward are listed in `freshness.retainedDataCategories`. Each reading keeps the time it was reported, and a value older than seven days is not carried forward.

A missing number stays `nil` and is shown as "–", never as zero.

Charging samples have their own rule. While the car charges, a sample is added when at least 20 seconds have passed or the battery level moved by 0.2 percentage points. The buffer holds 50 samples and is cleared when charging stops.

## Two triggers at once

A refresh that arrives while another is running is dropped, and both callers receive the result of the one in flight. [Coalescing](refresh-system.md#coalescing) describes the mechanism.
