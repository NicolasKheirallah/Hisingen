# Volvo

Hisingen uses Volvo's documented Connected Vehicle API v2, Energy API v2 and Location API v1. A release build includes Hisingen's own Volvo application, and a user can enter the client ID, client secret and API key of their own instead. Hisingen does not use the older Volvo On Call API.

Source: `Services/API/VolvoAPI.swift`, `VolvoModels.swift`, `VolvoServiceError.swift`.

## Host and gateway

Everything goes through one host, `api.volvocars.com`, behind Volvo's API gateway (`vcc-api-key` header) plus an OAuth2 bearer token. Every call belongs to a product that Volvo documents: `connected-vehicle`, `energy` or `location`.

## Authentication

See [authentication.md](authentication.md#volvo) for the flow and the callback page. The normal sign-in requests `openid` plus the Connected Vehicle and Energy read scopes. Volvo's approval-gated `conve:lock`, `conve:unlock`, `conve:engine_start_stop`, `conve:honk_flash`, and `location:read` scopes are requested only after the user enables **Approved Volvo permissions** in Settings and signs in again.

## Vehicle discovery

`GET /connected-vehicle/v2/vehicles` returns only a VIN list (`[{"vin": "..."}]`). For each VIN, Hisingen separately calls vehicle details (below) to build a display title (`"<model> · <model year>"`), falling back to the bare VIN if that call fails.

## Supported endpoints

| Category | Endpoint | Data | Hisingen field(s) |
|---|---|---|---|
| Vehicle identity | `GET /connected-vehicle/v2/vehicles/{vin}` | Model, model year, colour (flat `externalColour` string or `externalColours` array), gearbox, battery capacity (kWh), fuel type, exterior/interior image URLs | `modelName`, `modelYear`, `externalColour`, `gearbox`, `powertrain` (see below), image |
| Energy state | `GET /energy/v2/vehicles/{vin}/state` | Battery SOC, range, charging status/type, charger connection/power state, current limit, power in watts, target SOC, time to target | `batteryPercentage`, `rangeKm`, `chargingState`, `chargingType`, `chargingPowerWatts`, etc. |
| Energy capabilities | `GET /energy/v2/vehicles/{vin}/capabilities` | Per-field hardware support flags | Every decoded flag probes its matching `VehicleCapability` (battery level, range, connection, charging status, charging type, charger power status, charging power, estimated time to target, current limit, charge target), which gates the charging card's rows and the Info capabilities sheet; see [architecture/capabilities.md](../architecture/capabilities.md) |
| Doors | `GET /connected-vehicle/v2/vehicles/{vin}/doors` | Central lock, door/hood/tailgate/charge-lid state | `exteriorStatus` |
| Windows | `GET /connected-vehicle/v2/vehicles/{vin}/windows` | Window/sunroof state | `exteriorStatus` |
| Tyres | `GET /connected-vehicle/v2/vehicles/{vin}/tyres` | Per-wheel warning enum (no numeric pressure); `NO_SENSOR` / `SYSTEM_FAULT` map to a distinct `.sensorFault` state | `healthDetails.tyres` (warning only, `kilopascals` always `nil`) |
| Diagnostics | `GET /connected-vehicle/v2/vehicles/{vin}/diagnostics` | Service warning, fluid warnings, days/distance to service | `daysToService`, `distanceToServiceKm`, `fluidWarnings` |
| Engine diagnostics | `GET /connected-vehicle/v2/vehicles/{vin}/engine` | Coolant and oil warning enums (not measured levels) | `healthDetails.warnings` / `reportedWarnings` |
| Brakes | `GET /connected-vehicle/v2/vehicles/{vin}/brakes` | Brake-fluid warning, front and rear pad status, and parking-brake state when reported | `healthDetails`, `frontBrakePadStatus`, `rearBrakePadStatus`, `parkingBrakeEngaged` |
| Fuel | `GET /connected-vehicle/v2/vehicles/{vin}/fuel` | Tank fuel amount or level on combustion and hybrid vehicles, when reported | `fuelSystem.amountLiters`, `fuelSystem.levelPercent` |
| Bulb/light warnings | `GET /connected-vehicle/v2/vehicles/{vin}/warnings` | 16+ individual light sensors | Synthesized into a single `.exteriorLight` warning if any are active |
| Odometer | `GET /connected-vehicle/v2/vehicles/{vin}/odometer` | Total mileage | `odometerKm` |
| Statistics | `GET /connected-vehicle/v2/vehicles/{vin}/statistics` | Trip meters, avg consumption (lifetime / since-charge / automatic-trip) / speed, distance-to-empty | `tripMeterManualKm`, `tripMeterAutomaticKm`, `averageSpeedKmH`, `fuelRangeKm`, `batteryDiagnostics.averageConsumption*` |
| Location | `GET /location/v1/vehicles/{vin}/location` | GeoJSON coordinates, optional altitude, and heading | `location` (requires subscribing to the Location API product and enabling approved permissions) |
| Engine status | `GET /connected-vehicle/v2/vehicles/{vin}/engine-status` | Running state | `fuelSystem.isEngineRunning` |
| Command accessibility | `GET /connected-vehicle/v2/vehicles/{vin}/command-accessibility` | Whether commands are currently deliverable and why not (`NO_INTERNET`, `POWER_SAVING_MODE`, `CAR_IN_USE`) | `availability`, including the provider reason |
| Command list | `GET /connected-vehicle/v2/vehicles/{vin}/commands` | Exact commands exposed for this VIN | Runtime probes for locks, reduced guard, climate, honk/flash, and engine start |
| Climate commands | `POST .../commands/climatization-start|stop` | Command result only; no live activity, cabin temperature or setpoint resource | Remote commands only; `climateStatus` remains unavailable |
| Remote commands | `POST /connected-vehicle/v2/vehicles/{vin}/commands/{action}` | Command result | See [Remote commands](#remote-commands) |

The fuel endpoint is fetched for combustion and hybrid vehicles. The test suite includes sanitized
fixtures for fuel, brakes, light warnings, engine status, and the command list. The command list is fetched
when any remote feature is enabled so controls are based on exact VIN support rather than a
model-wide assumption.

A sweep in August 2026 against one production vehicle checked the resources above. On that vehicle, `/environment`, `/climatization-status`, `/status`, `/battery`, `/position`,
`/software`, `/ota` returned 404; Energy API v1 (`/energy/v1/...`) and the
Extended Vehicle API return HTTP 410 Gone; and `/location/v1` returns 403 because this
application is not entitled to the Location API product (requesting `location:read` also makes
the whole authorization fail `invalid_scope`).

## Model identification and powertrain

`VolvoPowertrain.classify(fuelType:)` reads the vehicle-details `fuelType` string: contains `"ELECTRIC"` and not `"PETROL"`/`"DIESEL"` → `.bev`; both electric and fuel present → `.phev` (or `.mildHybrid` if the string contains `"MHEV"` or `"HYBRID"` without `"PLUG"`); fuel only → `.ice`; neither → `.unknown`.

Model name → `VehicleModelFamily` is substring matching in `VehicleCapabilities.swift`'s `volvoModel(from:)`: order-sensitive (`"xc40"` is checked before the generic `"c40"` substring so an `XC40` isn't misidentified as a `C40`, confirmed by `VolvoModelIdentificationTests`).

## Vehicle images

Both fields live inside the single vehicle-details response (`GET /connected-vehicle/v2/vehicles/{vin}` → `images: { exteriorImageUrl, interiorImageUrl }`), unlike Polestar which needs a second, separately-authenticated call. Each is one fixed studio photo without other angles.

- **`exteriorImageUrl`**: one exterior render. Fetched by `VolvoAPI.fetchCarImage(vin:imageUrlString:)`, cached by VIN without an angle. Since there's only ever one URL, Settings' angle picker (`CarRenderAngle`, Polestar-only concept) has nothing to switch between for Volvo, so the UI hides it for Volvo.
- **`interiorImageUrl`**: one cabin render, fetched by the analogous `fetchInteriorImage(vin:imageUrlString:)`, cached under a separate `"<VIN>_interior"` key so it doesn't collide with the exterior entry.
- **Two names for the interior field.** The Connected Vehicle API v2 [endpoint reference page](https://developer.volvocars.com/apis/connected-vehicle/v2/endpoints/vehicle/) uses `"interiorImageUrl"` in its example response. The [OpenAPI/Specification page](https://developer.volvocars.com/apis/connected-vehicle/v2/specification/) defines the `Images` schema with `"internalImageUrl"` (both pages as archived on 2025-12-17). `VolvoModels.swift` accepts either and prefers `interiorImageUrl`.

## Capabilities

`GET /energy/v2/vehicles/{vin}/capabilities` returns a nested `getEnergyState` capability whose
children describe individual energy fields. Hisingen decodes that documented nested shape (and
the older flat shape defensively), caches it for one hour, and probes every decoded flag into the
per-VIN capability record: a `false` flag reads as "this car does not report that", so the
charging card hides a row the car cannot report instead of showing whatever happened to decode,
and the Info capabilities sheet shows each flag's support with "Recent service response" as its
source. The Connected Vehicle command list supplies the equivalent per-VIN probes for remote
controls. See [architecture/capabilities.md](../architecture/capabilities.md) and [domain/capability-matrix.md](../domain/capability-matrix.md).

The token response's `scope` member is the one place Volvo states what an authorization actually
granted. `VolvoScopeCatalog` records the requested scopes when a sign-in starts and the granted
list on every token grant, persists both, and turns them into a per-domain grant
(`granted`/`partly granted`/`not granted`/`not requested`/`unknown`). Wrapped fields keep their
`status` and `unavailableReason`; every field that did not answer with a value is carried into
the provider report, so the Info inspector shows Volvo's own reason (`ERROR ·
PROPERTY_NOT_FOUND`) instead of a generic unavailable. A reported degradation also survives the
snapshot encoder, so a restored offline copy keeps the explanation. The evidence is diagnostic:
it never widens a control the capability profile or command catalog refuses.

## Remote commands

`VolvoAPI.dispatchCommand` implements the public Connected Vehicle v2 command cases below:

| `RemoteCommand` case | Volvo command name |
|---|---|
| `.lock` | `lock` |
| `.lockReducedGuard` | `lock-reduced-guard` |
| `.unlock` | `unlock` |
| `.startClimate` | `climatization-start` |
| `.stopClimate` | `climatization-stop` |
| `.honkAndFlash` | `honk-flash` |
| `.flashLights` | `flash` |
| `.honkHorn` | `honk` |
| `.startEngine(runtimeMinutes:)` | `engine-start` (body contains a clamped 1–15 minute runtime) |
| `.stopEngine` | `engine-stop` |

Everything else (`unlockTrunk`, window control, charge-target/amp-limit, schedules, pre-cleaning, OTA) throws `RemoteCommandError.unsupported`. Commands without documented parameters send an empty JSON body; engine start sends only `runtimeMinutes`. Climate temperature and seat-heating values are not sent because Volvo's public climatization endpoint accepts no such body.

The `/commands` list labels honk+flash `HONK_AND_FLASH`, but its `href` (the real invocation
path, verified live) is `honk-flash`, which is what `dispatchCommand` POSTs. `VolvoCommandDTO.normalizedName`
derives capability probes from the `href` segment for the same reason.

Response parsing uses `VolvoCommandResponseDTO`. Every documented `invokeStatus` failure value
(`REJECTED`, `TIMEOUT`, `CONNECTION_FAILURE`, `VEHICLE_IN_SLEEP`, `CAR_ERROR`,
`NOT_ALLOWED_PRIVACY_ENABLED`, `NOT_ALLOWED_WRONG_USAGE_MODE`, plus the older
`UNLOCK_TIME_FRAME_PASSED` / `UNABLE_TO_LOCK_DOOR_OPEN`) maps to a specific user-facing
message via `failureReason`; `VEHICLE_IN_SLEEP` is phrased as retryable and `UNKNOWN` is *not*
a failure. Accepted/delivered/completed outcomes are preserved, and Volvo's staged unlock
response (`readyToUnlock` plus `readyToUnlockUntil`) is handled without falsely changing the
visible lock state. Successful and failed provider attempts are written to the local command
audit with duration. Connected Vehicle API v2 commands are synchronous, so there is no status
endpoint to poll.

Command POSTs are throttled locally (`throttleCommandDispatch`, one per 6 s) to stay inside
Volvo's documented 10-requests-per-minute limit on the invocation endpoints.

`remoteCommandsInFlight` allows one command per VIN at a time.

## Defensive decoding

Volvo's response envelope varies between endpoints. Some return `{"data": {...}}`, others return the object at the root; some fields are wrapped (`{"value": ..., "timestamp"/"updatedAt": ...}`), others are bare scalars. `VolvoEnvelope<Payload>` and `VolvoField<Value>` decode either shape, validated against `volvo-vehicle-details-partial.json` (a bare-root fixture) and a dedicated "wrapped vs. bare scalar" decode test. Volvo does not document this variation.

## Relevant tests

`Tests/HisingenTests/Unit/VolvoDecodingTests.swift` (the largest Volvo test file), `VolvoEndpointFixtureTests.swift` (one sanitized fixture per called GET resource, plus the explicit no-fixture exemptions), `VolvoCapabilityInspectorTests.swift` (scope grants and degraded-field reasons, including a full refresh against a sanitized transport), `VolvoModelIdentificationTests.swift`, `VolvoKeychainIsolationTests.swift`; live (credential-gated, opt-in) coverage in `Tests/HisingenTests/Integration/LiveVolvoIntegrationTests.swift`'s `LiveVolvoReadOnlyIntegrationTests`, including `testLiveSweepExercisesEveryFixturedEndpoint`, which walks the same `VolvoFixturedEndpoint` inventory as the fixture tests through the production adapter; run on demand via `live-integration.yml`; see [operations/ci.md](../operations/ci.md).
