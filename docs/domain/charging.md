# Charging

Where charging values come from, how a session is recorded, and what is estimated. For the user guide, see [Vehicle features](../vehicle-features.md) and [Home charging](../home-charging.md).

## Values and their sources

| Value | Source | Kind |
|---|---|---|
| Battery level, electric range | Polestar: GraphQL and gRPC, newest timestamp wins. Volvo: Energy API. | Reported by the car |
| Charging status, type and connection | Both providers | Reported by the car |
| Power, current, voltage | Polestar: gRPC. Volvo: Energy API, converted from kW to W. | Reported by the car |
| Charge target | Polestar: PCCS. Volvo: Energy API. | Reported by the car |
| Time remaining | Both providers | Calculated by the provider |
| Charging speed (km/h or mph) | Power divided by the model's reference consumption | Calculated |
| Finish time | Reading time plus time remaining, hidden when the data is stale | Calculated |
| Cost | Session energy and the user's electricity price | Calculated |
| Session history | Hisingen's own observations, or a paired home charger | Calculated, or measured by the charger |

Neither provider reports a State of Health. See [Battery health](vehicle.md#battery-health).

## Charging transitions

`ChargingTransitionDetector` compares each `VehicleState` with the `ChargingBaseline` stored for the same VIN.

```mermaid
stateDiagram-v2
    [*] --> Disconnected
    Disconnected --> Charging: actively charging
    Charging --> Completed: complete, or target reached
    Charging --> Interrupted: two readings idle or disconnected
    Charging --> Fault: fault reported
    Completed --> Charging: charging starts again
    Interrupted --> Charging: charging starts again
    Fault --> Charging: charging starts again
```

- **Started** fires once per session.
- **Completed** needs an active session, and either a complete status or a battery level within 0.5 points of the target. Without a target, 99.5% counts as complete.
- **Interrupted** needs two readings in a row, because one can be a brief loss of contact with the charger. Paused, scheduled and smart-charging states do not count.
- **Fault** fires on the first reading.

A reading whose vehicle timestamp is not newer than the baseline is ignored. Events from readings older than 20 minutes are discarded, so opening the Mac later does not announce something that happened hours ago.

### Low battery

This is separate from the transitions. It fires once at or below the threshold (5 to 50%, default 20%) when the car is not charging. It can fire again after the level rises more than 5 points above the threshold, or after charging starts.

## Session history

`ChargingSessionLedger` records sessions when `store_charging_history` is on. It is off by default. A session is `active`, `paused`, `pending_completion`, `completed`, `interrupted` or `abandoned`.

- Paused and scheduled states stay in the same session.
- One idle or disconnected reading moves it to `pending_completion`, and a second one ends it. A fault ends it at once.
- A session that ends at the target is completed. One that ends below it is interrupted.
- A session left open for more than 48 hours is abandoned. Abandoned sessions are kept for diagnosis and not shown.

Log shows sessions with a measurable gain in battery level or energy.

### Energy

Hisingen integrates the observed power over time when no gap is longer than 15 minutes and the readings cover at least 70% of the session. Coverage of 90% or more gives high confidence, and less gives medium. Otherwise it uses the change in battery level multiplied by the usable capacity, with medium or low confidence.

The two methods can differ. Battery level is rounded and can arrive late, so complete power readings may show more energy than the change in percent suggests.

The final battery level is the highest reliable value from the end reading and the samples, because the reading taken at the stop can lag behind.

A session from a paired home charger uses the energy that the charger measured. The grid tariff is added to its cost, and an idle or overstay fee is listed separately. See [Grid tariff](../home-charging.md#grid-tariff) and [Idle and overstay fees](../home-charging.md#idle-and-overstay-fees).

### What is stored with a session

Each summary keeps its source, confidence, coverage, reference capacity, completion reason, target, and the tariff and currency that applied when it started. Changing a price later does not rewrite old costs. Costs in different currencies are not added together.

A day and night tariff is split by the power readings, then scaled to the total energy of the session. Missing readings therefore do not lower the price.

### Charts

Battery level is drawn in steps, because providers report rounded values. Power uses only samples that contain it. Lines break at gaps longer than 15 minutes and the gap is shaded, so the chart does not suggest readings that were never made.

## Live samples

While the car charges, the current state holds up to 50 samples for the small chart. [Merging](../architecture/data-flow.md#merging) describes when one is added.

## Saved charge locations

Polestar's `ChargeLocationService` lets Hisingen create a location at the car, rename and delete it, and change its current limit, minimum charge and optimised-charging setting. The section appears only after the service returns locations. Timers and departure times that belong to a location are read-only.

## Slow-session check

When a session ends, Hisingen compares its peak power with earlier sessions at the same named place. If there are at least three and the new peak is below 60% of their median, it posts one "unusually slow charging" notification for that session. The cause can be a damaged cable or a charger with reduced output. Sessions without a place name are not checked.

## Fuel fill-ups (hybrid / combustion)

`fuel_entries` stores the volume, price and optional odometer reading of fill-ups entered by hand, so that the cost per distance of a hybrid or combustion car includes fuel. See [`fuel_entries`](../architecture/persistence.md#fuel_entries).
