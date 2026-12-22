# Refresh system

`RefreshCoordinator` (`Services/Refresh/RefreshCoordinator.swift`, `@MainActor`) owns the polling lifecycle for one `VehicleProviding` instance. `VehicleSessionController` constructs a fresh coordinator when the active brand changes. Credential resolution and restoration live in `SessionManager`; the coordinator owns retry timing and cancellation.

## Cadence

`RefreshPolicy.interval` chooses the time to the next refresh:

| Vehicle | Interval |
|---|---|
| Charging, or climate running | 120 seconds |
| Otherwise | 600 seconds |
| Unavailable (asleep, power saving or in service) | At least 1,800 seconds |
| Neither charging nor climatising, and its last availability report is over 30 minutes old | At least 1,800 seconds |

A sleeping car answers each request with the same old reading, so faster polling only uses up the rate limit. Unknown availability keeps the normal interval.

A scheduled refresh adds up to 10% of the interval at random, 15 seconds at most, so that installations do not all call the provider at once. Command confirmation polls every 3 seconds without this addition.

## Retry / backoff

`RefreshPolicy.retryDelay(failureCount:retryAfter:)`:

- If the failure carried a server-supplied `Retry-After` value, use it, clamped to **30–3600 seconds**.
- Otherwise the delay doubles with each failure: 30, 60, 120, 240, 480 and then 900 seconds.
- If the session must be established again, the delay is doubled with a minimum of 120 seconds and a maximum of 30 minutes, because the request goes to the identity provider.

After a `.rateLimited` error, `rateLimitedUntil` blocks every refresh, manual ones included, until the time has passed.

## Coalescing

One `task: Task<Void, Never>?` plus a `generation: UInt64` counter. Every entry point (`refresh(trigger:)`, `selectCar`, `reloadVehicleMetadata`) does:

```swift
guard task == nil else { return }   // a refresh is already in flight
```

Callers that arrive while a refresh is running receive the in-flight refresh's result through the single typed `onEvent` channel. Every async completion additionally checks `requestGeneration == generation && !Task.isCancelled` before committing its result, so a result that belongs to an earlier car, account or session is discarded.

```mermaid
sequenceDiagram
    participant T as Timer
    participant M as Manual click
    participant W as Wake from sleep
    participant RC as RefreshCoordinator
    participant API as Provider actor

    T->>RC: refresh(.timer): task == nil, proceeds, generation = 7
    RC->>API: fetchVehicleState()
    M->>RC: refresh(.manual): task != nil, dropped
    W->>RC: refresh(.wake): task != nil, dropped
    API-->>RC: VehicleState
    RC->>RC: generation check passes (still 7) → apply(state)
    RC-->>T: onEvent(.state(state))
    RC-->>M: onEvent(.state(state))
    RC-->>W: onEvent(.state(state))
```

## Triggers

| Trigger | Source |
|---|---|
| `.timer` | One-shot `Timer` rescheduled after every fetch (success or failure) |
| `.manual` | The user, from the panel or the context menu |
| `.wake` | `NSWorkspace.didWakeNotification` |
| `.networkRestored` | `NWPathMonitor` flipping from unavailable to available |

`refreshIfStale()`, called from `applicationDidBecomeActive`, refreshes only if the last fetch is older than the current interval. Opening the app does not by itself cause a request. This is separate from [freshness](data-flow.md#freshness), which describes the age of the data.

## Vehicle switching

`selectCar(vin:)` no-ops when that VIN is already settled. Otherwise it cancels superseded work, records the requested VIN, and displays its cached snapshot while fetching `api.fetchVehicleState(vin:features:)`. The provider prepares that vehicle internally. Success applies the fetched state directly; a transient `notConfigured` preparation failure receives bounded retries. Selecting a vehicle does not schedule a full garage scan.

## Credential changes

The app calls `VehicleSessionController.credentialsDidChange(for:)` once. That operation adopts the brand, asks the shell to reconcile settings, and restarts the coordinator. The caller does not retain or pass a previous-brand flag.

`RefreshCoordinator.credentialsChanged(preferredVIN:)` cancels work and resets failure/backoff state. A changed account email clears the previous account's snapshots and in-memory fleet; durable history follows the existing erase-history preference. It resets the provider and invokes `SessionManager.restore` with the credential-change intent. After successful restoration, later retries use routine resume and re-read the stored token, including any token rotated by the provider.

## Sleep / wake and network loss / restoration

- **Sleep** (`NSWorkspace.willSleepNotification`): `cancelCurrentWork(preservingCommandConfirmation: true)` bumps the generation, cancels network work and timers, pauses any active confirmation deadline, and sets `sleeping = true`. No refresh attempts happen while asleep.
- **Wake** (`NSWorkspace.didWakeNotification`): clears `sleeping`, issues `refresh(trigger: .wake)` (or `beginSession` if the session isn't ready yet).
- **Network loss**: `NWPathMonitor.pathUpdateHandler` sets `networkAvailable = false`; `networkDidChange(false)` cancels current work while retaining the command receipt and remaining confirmation window.
- **Network restoration**: `networkDidChange(true)` issues `refresh(trigger: .networkRestored)` (or `beginSession` if not yet authenticated); but only if the app isn't currently `sleeping`.

## Cancellation

`cancelCurrentWork()` increments `generation`, cancels the `Task`, invalidates the pending `Timer`, and clears `nextRefresh`. Sleep and temporary network loss use its preservation mode, which retains the command receipt and pauses the confirmation deadline. Permanent resets, sign-out, and vehicle selection clear the receipt. Cancellation does **not** propagate into the provider actor's in-flight network call; the underlying `URLSession`/gRPC request is allowed to finish and its result is discarded by the generation check. See [Concurrency](concurrency.md#cancellation).

## Diagnostics

`RefreshCoordinatorEvent` is the sole outward lifecycle channel. It carries state, loading,
selection, session establishment, failures, clearing, and diagnostics as mutually explicit events;
session establishment carries the fleet and selected VIN together, while a paused switch carries
its rate-limit error in the same event. `VehicleSessionController` is the only consumer that maps
these events into shell updates.

`DiagnosticsSnapshot` is republished after nearly every state transition: `lastSuccess`, `lastError`, `latency`, `nextRefresh`, `sessionValid`, `networkAvailable`, `refreshInProgress` (`task != nil`). `VehicleSessionController` uses `diagnostics.sessionValid` (OR'd with `Preferences.hasResumableSession`) to decide whether the UI should be in the authenticated or sign-in state.

## Live streaming

Polestar exposes server-streaming gRPC endpoints for battery state (and exterior state for
lock/window confirmation). `RefreshCoordinator` owns exactly **one stream task per selected
vehicle**; the purpose (`VehicleLiveStreamPurpose`) selects which endpoint that task consumes.

### When it streams

`LiveStreamPolicy.shouldStream` allows a stream only for an available vehicle that is charging. The Polestar stream carries battery/charging state only; keeping it open
because climate is running would consume a connection without improving climate freshness, so
climate stays on the 120 s poll. A `.unavailable` (asleep) vehicle never streams: its frames
are stale on arrival.

### Streaming and polling

| Stream state | Polling |
| --- | --- |
| Connected | Routine polling disabled; only a 30-min integrity poll runs |
| Degraded (retrying) | Normal activity cadence returns; pending commands use a 3 s targeted poll |
| Disconnected (circuit open) | Fallback polling continues; reconnect waits out the circuit |
| Observable command pending | Confirmation stream when a suitable endpoint exists, plus a 2 s first fetch and 3 s targeted polls until confirmed |

### Reconnecting

The stream reconnects only when the server closes it, the network
changes, the user changes vehicle, or authentication actually expires, never on a timer.
The per-request idle timeout is 20 minutes, because a parked car sends no
frames. Backoff is exponential with jitter (5 s → 15 s → 30 s → 1 m → 2 m → 5 m cap) and
respects server `Retry-After` values (floored at 5 s, capped at 1 h). Failure counters
reset only after a connection has held for `stabilityInterval` (10 minutes); opening a
socket does not count.

### Circuit breakers

Authorization failures recover through the shared single-flight token
refresh exactly once; a repeat failure opens a 30-minute circuit instead of looping 401s.
Unsupported-method, permission-denied, and incompatible-schema failures open a 6-hour
circuit. Generic transient failures open a circuit after `maximumFailuresBeforeCircuit`
(6) consecutive failures. While a circuit is open, fallback polling covers the vehicle.

### Cleanup

The stream task carries a UUID. Cleanup code that stops the
stream nils the ID first, so an expired task's `defer` block can only reclaim coordinator
state when it is still the registered owner; an expired confirmation stream can never
overwrite the state of a newer stream.

### Tokens

Starting a stream never acquires a token; it reuses the shared access
token until its real renewal window. An authentication failure on the stream goes through
`refreshLiveStreamAuthorization` (single-flight, replacing only the token the server
rejected) and reconnects once.

### Metrics

`LiveStreamMetrics` (connection attempts, successful connections, disconnects,
messages, authorization refreshes, fallback polls, concurrent streams, connection
durations, disconnect reasons, circuit-open deadlines) is published through
`DiagnosticsSnapshot` and exported in support bundles. A credential-gated soak test
(`HISINGEN_SOAK_SECONDS`) asserts the invariants above against the real backend over
sustained time; simulated-failure behavior is covered by `StreamPolicyTests` and
`RefreshCoordinatorStreamTests`.

## Command confirmation

`RefreshCoordinator` exclusively owns command receipts after
`CommandCoordinator` atomically hands it the optimistic display state. Charging override uses
the battery stream; lock, window, and tailgate commands use the exterior stream. Charge target,
current limit, and air-cleaning commands use targeted polling because the available streams do
not carry those values. A fresh matching reading ends confirmation immediately. If a stream
drops, it reconnects while the command remains pending and a targeted poll runs every 3 seconds,
without the normal refresh jitter.
The first check is scheduled after 2 seconds. Commands such as honk and flash do not open a
stream because no returned reading can prove their effect.

Confirmation accepts a matching provider timestamp up to two seconds before the local command
start. This bounded allowance covers whole-second provider timestamps and minor clock skew while
still rejecting older matching state. The command coordinator and refresh coordinator use
injectable time sources, so issue times, optimistic-state expiry, confirmation deadlines,
suspension accounting, and freshness checks can be verified without relying on wall-clock timing.

The five-minute `commandConfirmationWindow` is an independent safety cap for each receipt, not
the normal close condition. One watchdog targets the earliest deadline and moves every due
receipt to `timedOut` even when the stream is quiet. Targeted polling requests the union of the
features needed by all awaiting receipts. One transport serves the newest stream-compatible
receipt and switches purpose when that receipt finishes; polling continues to cover the others.
All awaiting receipts plus up to five recent terminal receipts remain available across later
refreshes until individually dismissed or cleared with the vehicle/session. Dismissal hides one
receipt without stopping its active background confirmation. If confirmation ends while the
vehicle still qualifies for the same charging stream, the transport remains open and simply
returns to its normal purpose.

Provider telemetry is reconciled and persisted before the optimistic presentation is built.
Only that raw authoritative state may confirm a receipt, enter history, or drive notifications.
Providers that do not expose the relevant reading (currently Volvo climate status) finish as
`acknowledged` and do not open a polling window. Opposing commands share a conflict group, so a
new stop supersedes a pending start and vice versa. Confirmed climate receipts are hidden because
the climate activity itself is the durable UI confirmation.

### After a relaunch

Command receipts are stored as a per-VIN collection outside `VehicleState`, so cached telemetry
remains provider-only. Relaunch never resends a command. A receipt that was still awaiting
confirmation resumes targeted reads and any applicable stream only until its original deadline.
If that deadline passed while Hisingen was not running, the restored receipt is marked timed out.
Acknowledged, confirmed, and timed-out receipts are restored as-is. Dismissing a receipt removes
only its stored record. Switching vehicles preserves each VIN's collection; changing credentials
or signing out clears the affected collection.

## Home chargers have their own loop

Everything above is the vehicle loop. A paired home charger is polled by `HomeChargingModel`, not by
`RefreshCoordinator`: every 60 seconds, every 10 seconds while a charger command waits, and every
5 minutes for chargers that are not the live connection. Imported sessions sync at most every 30
minutes. See [home-charging.md](home-charging.md#polling-and-the-command-loop).
