# Notifications

How Hisingen decides to post a local notification. The user guide is [Using Hisingen](../using-hisingen.md). The code is `Services/Notifications/Notifier*.swift` (`@MainActor`) and `ChargingTransitionDetector.swift`, a pure function described in [Charging](charging.md#charging-transitions).

## Pipeline

`Notifier.vehicleStateDidUpdate(_:)` runs for each new `VehicleState`:

1. If a command is waiting for confirmation, it stops. The state then contains assumed values, which are not evidence.
2. It evaluates charging transitions and saves the new baseline, whether or not notifications are on.
3. It checks that the Notifications feature is on, the app runs from a bundle, macOS has granted permission, and the vehicle is not muted. If any of these fails, nothing is posted. The baseline has moved on, so unmuting a car does not replay old events.
4. It posts each charging event whose setting is on, then runs the checks below.

A check that depends on a reading requires that reading to be fresh.

## Conditions

An edge check fires when a condition becomes true, not on every refresh while it stays true. A sustained check fires once after the condition has held for the stated time and resets when it clears. A one-minute timer re-evaluates the sustained checks, so they work even if polling stalls.

| Notification | Condition | Type |
|---|---|---|
| Charging started, complete, interrupted, fault | See [Charging](charging.md#charging-transitions) | Event |
| Low battery | At or below the threshold and not charging | Event, with hysteresis |
| Cable connected or disconnected | The connection changes between the two known states | Edge |
| Climate started or stopped | The activity changes. A stop needs a second reading 6 to 30 seconds after the first. | Edge |
| Climate warning | The car reports that run time is nearly used up or the battery is low | Once per climate session |
| Rain with a window open | The weather is rain, drizzle, showers or snow, and a window is open | Edge |
| Rain expected | Rain is forecast soon and a window is open | Edge |
| Unlocked in the evening | Unlocked from the chosen hour (18 to 23, default 21) until 06:00 | Edge |
| Convenience mode | The car has reported this usage mode for 30 minutes. Polestar only. | Sustained |
| Plug-in reminder | At or below the threshold (default 40%), unplugged and not charging | Edge |
| Vehicle software | The update state changes to a state worth reporting | Edge |
| Vehicle warnings | A warning appears that was not in the previous snapshot | Edge |
| Alarm | The alarm becomes triggered | Edge |
| Service due | A service warning, 30 days or less, or 1,000 km or less | Edge, remembered across restarts |
| Slow charging | Charging below 2 kW for 15 minutes | Sustained |
| Stale data | `VehicleState.isStale()` | Sustained |
| Left open | An opening needs attention and the engine is off, for the chosen time (5 to 60 minutes, default 15) | Sustained |
| Sign-in needed | A provider rejects the session. Once per brand until sign-in succeeds. | Event |
| Unusually slow charging | See [Slow-session check](charging.md#slow-session-check) | Once per session |

Price alerts, recurring reports, charging-planner results and command results use the same posting path from their own controllers.

## Daily summary

One optional notification a day covers all cars that are not muted, at the chosen hour (default 08:00). The one-minute timer sends it on the first tick at or after that hour, so a Mac that was asleep sends it after waking. Quiet hours hold it until they end. If the user turns the summary on after its hour has passed, it starts the next day.

For each car it gives battery, range, charging completed since the last summary, warnings, service due, and commands that failed in the last 24 hours. A reading that is not fresh is shown as not reported. Charging is marked as an estimate unless every session was observed.

## Duplicates

- Each notification has a stable identifier, such as `hisingen.<vin>.software`, so a repeat replaces the banner on screen.
- Charging events carry a fingerprint of VIN, event type and reading time. A fingerprint is posted once.
- State is kept per VIN, so switching cars does not mix histories.

## Urgency and quiet hours

| Urgency | Sound | During quiet hours |
|---|---|---|
| Urgent | Yes | Delivered |
| Attention | Yes | Held until quiet hours end |
| Info | No | Held |
| Background | No | Held |

Sounds can be turned off. The sign-in notification ignores quiet hours. When phone alerts are on, the same title and body are also sent through the chosen service. See the [privacy policy](../../PRIVACY.md).

## Private details

`privateNotificationDetails` is on by default. It replaces the body of vehicle notifications with general text, such as "Open Hisingen for details". Titles are not changed.

## Buttons

| Banner | Buttons |
|---|---|
| Unlocked in the evening, left open | Lock, Unlock, Start Climate, View Details, Mute This Vehicle |
| Warnings, alarm, service, software, stale data, rain, convenience mode | View Details, Mute This Vehicle |
| Charging interrupted | Resume Schedule (Polestar), View Details |

The vehicle commands require device-owner authentication, act on the car that the notification is about, and pass the same checks in `CommandCoordinator` as any other command. Mute This Vehicle changes a local setting and sends nothing to the car.

## Permission

Hisingen asks macOS for alert and sound permission only when the Notifications feature is on and at least one alert is enabled. It checks the permission again when the app becomes active. Turning the Notifications feature off removes delivered and pending notifications.
