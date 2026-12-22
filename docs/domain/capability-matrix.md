# Capability matrix

What Hisingen assumes about a model before the car or its provider has answered. The source is `VehicleCapabilityProfile.support(for:)` in `Sources/Hisingen/Domain/VehicleCapabilities.swift`. A recent answer for a specific car overrides this table. See [Capabilities](../architecture/capabilities.md) for the order of precedence, and [Vehicle features](../vehicle-features.md) for the user-facing summary.

| Value | Meaning | In code |
|---|---|---|
| Yes | Expected to work | `.supported` |
| Car | The car controls it, so there is nothing to select | `.vehicleManaged` |
| No | Not available, and the control is hidden | `.unavailable` |
| Ask | Unknown until the provider answers | `.backendDependent` |

These are defaults, not test results. "Yes" does not claim that a feature has been tried on every car of that model.

## Polestar

| Capability | Polestar 2 | Polestar 3 | Polestar 4 | Polestar 1, 5, 6 |
|---|---|---|---|---|
| Climate start and stop, climate timers | Yes | Yes | Yes | Ask |
| Climate temperature, seat heating, steering-wheel heating | Car | Yes | Yes | Ask |
| Cabin pre-cleaning | Yes | Ask | No | Ask |
| Charge target, charging schedule, schedule override | Yes | Yes | Yes | Ask |
| Charging current limit | Yes | Ask | No | Ask |
| Saved charge locations | Yes | Ask | Ask | Ask |
| Locks, trunk, windows, honk and flash | Yes | Yes | Yes | Ask |
| Exterior status, service warnings, trip meters | Yes | Yes | Yes | Ask |
| Tyre pressure as a number | Ask | Yes | Yes | Ask |
| Connectivity diagnostics | Yes | Ask | No | Ask |
| Software status | Yes | Yes | Ask | Ask |
| Software installation | Ask | Ask | No | Ask |
| Reduced-guard lock, engine start | No | No | No | No |

Reduced-guard lock and engine start are "No" for every Polestar because Hisingen has no Polestar command for them, even if the car advertises them.

For honk and flash, each Polestar also reports its own mode, and the command gate checks it for every command.

Some Polestar 2 cars return a tyre warning level without a pressure. Hisingen shows the warning level on every model and shows a pressure only when the car reports one.

## Volvo

| Capability | All recognised Volvo models |
|---|---|
| Locks, honk and flash, climate start and stop | Yes |
| Exterior status, service warnings | Yes |
| Climate temperature, seat heating, steering-wheel heating | No |
| Windows, trunk, cabin pre-cleaning | No |
| Charge target, charging current limit, schedule override, charging schedule, climate timers, saved charge locations | No |
| Software status and installation | No |
| Tyre pressure as a number | No |
| Everything else | Ask |

Volvo's public APIs have no endpoint for the items marked "No". Its tyre endpoint returns a warning level derived from wheel speed, so there is no pressure to show.

Volvo is the only provider that reports the energy capabilities of each car. Hisingen treats these as "Ask" for every model and brand until a response arrives: battery level, electric range, charger connection, charging status, charging type, charger power status, charging power and time to target.

Commands also need a permission on the Volvo application and an entry in the car's own command list. See [Remote controls](../remote-controls.md).

## Changing the table

Add "Yes" only with a report from a car of that model. When the evidence is incomplete, use `.backendDependent` and let the provider's answer decide.
