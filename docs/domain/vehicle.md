# Vehicle domain model

The types that both providers produce and the rest of the app reads. They are in `Sources/Hisingen/Domain/`, and most are `Codable`, `Sendable` value types.

## `VehicleState`

`VehicleState` is one snapshot of a car. It groups energy and charging, identity, maintenance and freshness, and has separate values for exterior, software, climate, trips, connectivity, air quality, weather, location, fuel and observed capabilities. The decoder also accepts the flat format that older versions stored.

A value the provider did not return is `nil`. It is never replaced with zero or an empty string.

| Member | Meaning |
|---|---|
| `isCharging` | The state is charging or smart charging |
| `isComplete` | The provider says complete, or the level is within 0.5 points of the target, or at 99.5% without a target |
| `isStale(at:)`, `dataTimestamp` | See [Freshness](../architecture/data-flow.md#freshness) |
| `stateSummary` | The most important message about the car, with an alarm first and a low battery second |
| `capabilityProfile` | Built from the model, the VIN and observed capabilities |
| `cacheableCopy` | The reduced version that is stored. See [Persistence](../architecture/persistence.md#vehiclestatecacheablecopy). |
| `mergingLastKnown(from:features:)` | See [Merging](../architecture/data-flow.md#merging) |

## Model identification

`VehicleModelFamily` has a case for each known model, and two for unknown ones that keep the original name so the app can still show it. It is chosen from the VIN prefix where that identifies the model, and otherwise from the model name.

The family supplies reference values such as capacity, WLTP range and connector. These describe the model, not the individual car. Combustion and hybrid Volvo models have no reference range in this table.

`PowertrainType` is battery electric, plug-in hybrid, mild hybrid, combustion or unknown. It decides whether range and fuel fields appear.

## Features and capabilities

An `AppFeature` is something the user can turn on or off. The provider checks it before each optional request, so turning a feature off also stops the request. `FeatureSelection.default` contains the read features that are on for a new installation. No remote command is in it.

A `VehicleCapability` is something a car can or cannot do. See [Capabilities](../architecture/capabilities.md) and the [capability matrix](capability-matrix.md).

## Remote commands

Each `RemoteCommand` case (`Domain/RemoteCommand.swift`) defines:

- `feature`: the setting that allows it.
- `requiredCapability`: what the car must support.
- `risk`: which confirmation it needs.
- `adapted(to:)`: the same command without parameters that the car does not accept. A Polestar 2 climate start, for example, is sent without a temperature.

| Risk | Commands |
|---|---|
| `securitySensitive` | Unlock, unlock the trunk, open the tailgate, open windows, start the engine, honk, honk and flash |
| `destructive` | Install software now, delete a climate timer, delete a saved charge location |
| `routine` | All others |

[Remote controls](../remote-controls.md#confirmation) describes what the user sees for each. Command code is in every build ([ADR 0009](../adr/0009-remote-commands-compiled-into-all-builds.md)). See [Polestar](../api/polestar.md#remote-controls) and [Volvo](../api/volvo.md#remote-commands) for the provider side.

### Remote command optimistic updates

After a provider accepts a command, `CommandCoordinator` creates a display-only state with the expected result and gives it to `RefreshCoordinator` together with a receipt. The refresh coordinator owns the receipt until it is `acknowledged`, `confirmed` or `timedOut`.

Only fresh telemetry that matches the command confirms it. If the provider has no reading that could, the receipt ends as acknowledged. Expected values are never written to storage. See [Command confirmation](../architecture/refresh-system.md#command-confirmation).

## Battery health

Every value is an estimate made by Hisingen. Neither provider reports battery health, and the app says so wherever it shows the number. `BatteryHealthEstimator` has two methods:

| Method | Calculation | Requirements |
|---|---|---|
| Range at full charge | Reported range divided by the WLTP range | The battery level is 100%, and a reference range and capacity are known |
| Charging session | Session energy, less assumed losses, divided by the change in battery level and compared with the reference capacity | A completed session of at least 30 percentage points, with integrated power and medium or high confidence |

The charging method assumes that 89% of the energy reaches the battery, or 95% above 22 kW. It rejects results outside 50 to 110%. Neither method shows more than 100%.

The median of recent values from a method limits the effect of one odd reading. When both methods have a value, Hisingen combines them by median. If they differ by more than 5 points it shows no combined value.

The reference capacity is the figure the user entered for the car, then the one the provider reports, then the model table. A range the user entered also takes precedence over the model table. A plug-in hybrid uses only its own electric range and never the figure for the electric model with the same name.

Range depends on temperature, driving, tyres and terrain, so the full-charge method follows those as well as battery ageing.

## Where to look

| Type | File |
|---|---|
| `VehicleState` | `VehicleState.swift` and its extensions |
| Readings by area | `EnergyAndChargingSnapshot.swift`, `Vehicle*Readings.swift`, `VehicleCabinAndConnectivity.swift` |
| `VehicleModelFamily`, `VehicleCapabilityProfile` | `VehicleCapabilities.swift` |
| `VehicleBrand`, `PowertrainType` | `VehicleBrand.swift` |
| `AppFeature`, `FeatureSelection` | `AppFeature.swift` |
| `RemoteCommand`, `CommandReceipt` | `RemoteCommand.swift`, `CommandReceipt.swift` |
| `CapabilityGate`, `ProviderCommandCatalog` | Files of the same name |
