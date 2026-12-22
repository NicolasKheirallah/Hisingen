# Home charging hardware checks

The automated tests answer from captured Home Assistant responses and from mocks built from each vendor's documentation. No test commands a physical charger. The behaviour below depends on hardware or a live account and has to be confirmed by hand.

Record the charger model, firmware and date with each result. Leave out account names, tokens and serial numbers.

## Polestar Charge Now with and without a timer

Use an owner-approved test session. Record the vehicle model and software version, the charger’s reporting interval and the original timer settings. Keep the car below its target and use the same charger for both runs. Avoid a competing charger schedule, Home Assistant plan or Mac automation.

1. With the car timer off, select **Charge Now**. Check for fresh wall power showing sustained charging. If the car was already drawing power, note that the start command may have had no effect.
2. Select **Resume charging schedule**. Record the command result separately from wall power. Wait for at least two fresh charger samples and record the time of each relative to the command.
3. Repeat with the car timer enabled and the current time outside its charging hours. Restore the original settings after the test.

| Car timer | Power before (kW) | Command result | First sample (elapsed, kW) | Second sample (elapsed, kW) | Outcome |
|---|---|---|---|---|---|
| Off | | | | | Pending |
| On, outside hours | | | | | Pending |

Classify each run as stopped, still drawing power or inconclusive. Use inconclusive if readings are stale, the car reached its target, another controller intervened or the override could not be exercised. A successful response alone only records that the provider accepted the command. Do not generalize a result beyond the tested configuration.

## Easee and Zaptec, paired directly

| Check | How | Expected |
|---|---|---|
| Easee observation ids | Sign in and open the charging card | Readings appear. The poll sends `ids` as one comma-separated string, so start there if the card stays empty |
| Easee pause | Press **Pause** and note the operating mode and reason | "Awaiting start" with a dynamic current of 0, or "completed" |
| Easee phase readings | Compare a charge with the wiring | Easee reports terminals (`IN VOLT T1T2`, `INT CURRENT T2` to `T5`), and its documentation does not map them to phases |
| Easee circuit maximum | Read observations 22 to 24 | A configured maximum per phase, which is a setting and not the fuse rating, so **Circuit Fuse** stays hidden |
| Zaptec "requesting" | Plug in a car that waits to charge | Shown as plugged in. Note whether a load balancer causes the same state |
| Zaptec schedule event | Read state 763 with and without a schedule | A time, or nothing |
| Zaptec phase states | Read states 501 to 503 and 507 to 509 | Voltage and current that match the phases in use. Go and Pro may differ |
| Zaptec network mode | Read state 150 | Wi-Fi or LTE. PLC has no wording in the app yet |
| Command refusals | Send a command the state does not allow | Easee answers 202 and reports later. Zaptec may return an HTTP error or a `Code` inside a 200. Both are handled |
| Guest or installer account | Sign in with one | An empty charger list, or a refusal with a clear message |
| Session import | Compare **Import sessions now** with the vendor's app | The same recent charge. Easee allows ten session requests an hour |
| Zaptec energy details | Import a session | Readings of 15 minutes or finer are priced per interval; otherwise the cost is an estimate for the whole session |

Neither vendor documents a start or stop reason on a session record. Zaptec's constants define flags such as `StoppedByRFID` and `Aborted`, but no documented field of the archived-session answer carries them, so **Started** and **Ended** stay hidden for both.

## Home Assistant

1. **Start and stop under load balancing.** Press **Charge now** and **Pause** several times while the Perific or Enegic operator is active. The charger should confirm within two and a half minutes. Note whether a stop reports `finished` or `connected`; the component treats `finished` after its own stop as a pause.
2. **Session boundaries.** Start, pause and resume within one plug-in. Note whether the session-energy counter resets at the pause or only when the cable comes out. This decides whether one evening is one history row or several.
3. **History range.** Import a charge from more than ten days ago, which reconstruction cannot see, and one made while the Mac was off after the component was installed, which it can.
4. **Reporting cadence.** `last_reported` on the charger sensors should advance at every poll. It does not on Home Assistant older than 2024.3, where a steady reading looks stale.
5. **Battery sensor.** Watch how often it updates while the car is parked and charging. A percentage plan refuses a sensor older than 30 minutes.
6. **Prices.** Run `tibber.get_prices` for today and tomorrow. Confirm the interval, the currency, that `price` is the full price, and when tomorrow appears.
7. **Competing schedules.** Plan with the car's schedule and optimised charging on, then off. The editor should list both, and the car should follow the charger when its own schedule is off.
8. **Restart during a window.** Restart Home Assistant while a plan charges. The component should read the charger's state, send nothing and continue.
9. **Solar charging.** `start_solar_charging` has not been run against a physical charger. Confirm the start, the current changes, the pause after `stop_after_s`, and the limit left behind when Home Assistant stops.

`lb_waiting` reports what the charger says. On the installation used for development, load balancing was off in both the Perific and the NexBlue account, so check both before you attribute a limit to either.

## Tibber and Perific

1. The home list shows the right home, and a recent session's cost matches the Tibber app within the network fee.
2. The first import after connecting prices sessions older than a day.
3. With a Pulse, the house load follows the Tibber app within a few seconds and Settings says **Reading live**. Without one, it says **No Pulse paired**. The live stream has not been checked against a physical Pulse.
4. With a production meter, **House Production** matches the Tibber app for the same days.

## Automated coverage

| Area | Tests |
|---|---|
| Home Assistant requests, errors and decoding | `HomeAssistantClientTests`, with captured responses in `Tests/HisingenTests/Fixtures/` |
| Discovery, telemetry, plans, sessions and sync | `HomeChargerTelemetryTests`, `HomeChargingPlanTests`, `HomeChargingModelTests` |
| Direct vendors | `DirectChargerModelTests`, `EaseeSignalRTests`, `NexBlueProviderTests`, `NexBlueTokenRotationTests` |
| House meter and Tibber stream | `PerificHouseMeterTests`, `TibberLiveTests` |
| The Home Assistant component | `home-assistant/tests/`, run with `sh Scripts/test-home-assistant-component.sh`. They need no Home Assistant install |
