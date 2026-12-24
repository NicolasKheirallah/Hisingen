# Polestar

Hisingen's main Polestar connection uses the services behind Polestar's own app. Polestar does not publish a contract for them, so the integration follows observed behaviour and can stop working without notice. The documented, read-only [Developer Portal](polestar-developer-portal.md) is a separate connection.

[Field mappings](field-mappings.md) lists the hosts, calls and decoded fields. The code is `Services/API/Polestar*.swift`.

## Integration overview

| Area | What Hisingen reads or does |
|---|---|
| Vehicle | Model, model year, registration number and studio images |
| Energy | Battery level, range, charging status, power, target, current limit, schedules and saved locations |
| Exterior | Locks, doors, windows, hood, tailgate and alarm |
| Condition | Tyres, lights, fluids, service, odometer, trips and software |
| Cabin | Climate status, timers and air quality |
| Connection | Availability, usage mode and connectivity |
| Location | The last position the car reported |
| Commands | Climate, locks, windows, tailgate, horn and lights, charging, schedules, cabin cleaning and software installation |

What a car provides depends on model, year, market, software and account. A result on one car says nothing certain about another.

## Authentication

Sign-in uses Polestar ID with PKCE. Remote commands need a second authorization. See [Authentication](authentication.md#polestar).

## Vehicle discovery

Discovery uses the GraphQL query `getConsumerCarsV2` with the session grant. It returns the VIN, model, model year, registration number, PNO34 and structure week. The VIN is the key for everything stored about a car. A model that Hisingen does not recognise keeps its name and is handled as unknown.

A second source, VDMS, adds data when the user has authorized commands, because that backend rejects the session grant. It is optional. If it rejects the client, the schema or the authorization, Hisingen leaves it alone for 24 hours and includes the reason in diagnostic exports. Hisingen does not request exterior, interior, wheel or package options from VDMS, because production responses do not supply them reliably.

## Readings

An optional reading is requested only when its feature is on. If a reading comes from two services, the newer timestamp wins. Partial responses are merged with earlier values without hiding their age. See [Data flow](../architecture/data-flow.md#merging).

- **Climate:** Polestar 2 chooses its own cabin temperature, so Hisingen shows no temperature control for it. Newer models can accept a temperature and seat heating.
- **Location:** this is the last position the car reported, not live tracking.
- **Connectivity:** an online status does not mean that a command will succeed.
- **Software:** Polestar decides when a car is offered an update. Hisingen can install or schedule one that the car already has and cannot bypass Polestar's conditions.
- **Images:** there are six exterior angles. Images are cached in the database.
- **Developer Portal `metaEventId`:** kept in the response payload for support cases and not shown in the app.

Session history, energy and cost are Hisingen's own calculations. See [Charging](../domain/charging.md).

## Remote controls

A control is available when Hisingen implements the command, the car's own record and the capability profile allow it, the user has turned the feature on, and the account has authorized commands. Before sending, Hisingen may ask for confirmation or device-owner authentication. See [Remote controls](../remote-controls.md).

Commands are asynchronous. The service can accept a command that the car carries out later or not at all, so Hisingen waits for telemetry before it reports a result as confirmed. See [Command confirmation](../architecture/refresh-system.md#command-confirmation).

## Failures and limits

Requests share one refresh path, with cooldowns per reading. An optional reading that fails does not affect the others. See [Errors and rate limits](errors-and-rate-limits.md) and [Capabilities](../architecture/capabilities.md).

## Reporting a problem

Include the Hisingen and macOS versions, the model and year, the feature, and whether the problem is constant. Do not include passwords, tokens, a full VIN, coordinates or raw responses. Send security reports through the [security policy](../../SECURITY.md).

Hisingen is not affiliated with or endorsed by Polestar Performance AB.

## Findings without a supported path

### On-demand battery conditioning

Checked in December 2026. Hisingen reads `manualPreconditioning` status and the climate timers' `batteryPreconditioning` preset. Neither is a command: the repository holds no documented method that starts or stops battery conditioning, and the preset only says what a timer is set to do. A control needs a documented or authorised write method and a reading that changes independently of the request.

### 12 V battery level

Checked in December 2026. The sources Hisingen decodes report the 12 V battery only as a warning (`lowVoltageBatteryWarning` on the Developer Portal, field 38 on the health message). None reports a voltage or a percentage, so Hisingen shows the warning and no level. A percentage will not be inferred from a voltage.
