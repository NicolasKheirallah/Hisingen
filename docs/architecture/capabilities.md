# Capabilities

A capability says whether a car supports a feature. Hisingen uses it to decide which readings and controls to show.

A failed request does not prove that a car lacks a feature. The car may be asleep, the service may be down, or the account may lack permission. Hisingen therefore reports "not supported" only when the provider says so or the model table does.

## Values

`VehicleCapabilitySupport` has four values: `.supported`, `.vehicleManaged` (the car controls it, so there is nothing to select), `.unavailable`, and `.backendDependent` (unknown until the provider answers). A request is permitted for all except `.unavailable`.

## Order of precedence

`VehicleCapabilityProfile.support(for:)` returns the first answer that applies:

1. A Polestar capability that Hisingen has no command for (engine start and reduced-guard lock) is unavailable.
2. If the car's own record says that it lacks the capability, it is unavailable.
3. An observation from the last six hours is used.
4. If the car's own record says that it has the capability, it is supported.
5. The energy capabilities that only Volvo reports are backend-dependent.
6. Otherwise the [model table](../domain/capability-matrix.md) decides.

The car's record is `GetMyCars` for Polestar. Volvo supplies a list of energy capabilities and a list of commands for each car.

## Caching and backoff

A successful reading is cached so that a refresh does not repeat it. A failed optional reading waits before it is tried again.

| Polestar reading | Cached for |
|---|---|
| Climate status | 15 s |
| Exterior, air quality, location, trip meters, connectivity, charging current limit | 30 s |
| Climate timers, charging schedule, saved charge locations | 60 s |
| Charge target | 90 s |
| Health, tyres, warnings, weather | 5 min |
| Everything else | 60 min |

| Failure | Polestar | Volvo |
|---|---|---|
| Permission denied | 6 h | 1 h |
| Method or schema not supported | 6 h | 1 h for 404 and 410 |
| Region restricted | – | 1 h |
| Invalid response | 1 h | 5 min |
| Other | 5 min | 5 min |

Authentication errors and rate limits concern the whole session, so they stop the refresh and do not start a cooldown for one reading. Volvo's energy capabilities are cached for one hour.

Volvo's cooldowns, and those for some Polestar services, are stored in the `provider_backoff` table and survive a restart. Cooldowns for individual Polestar readings are in memory, in `PolestarCapabilityAuthority`.

## Evidence in the inspector

The Car tab can show why a reading is missing. `ProviderCapabilityReport` holds the permissions the account was granted and the reason the provider gave for each degraded field. It is information only. It does not change `support(for:)` or permit a command.

The report also contains `ProviderDomainSupportMap`, which lists the domains a connection cannot serve. The Developer Portal has no software, connectivity or command data, so `PortalFallbackProvider` reads software and connectivity from the consumer session. If the portal cannot be used because a grant was revoked, the quota is spent or a credential is missing, the consumer session serves the reading and `freshness.servedByFallback` is set. Portal mode is always read-only.

## Commands

`CapabilityGate` checks a command before `CommandCoordinator` sends it. `RemoteCommand.adapted(to:)` first removes parameters the car does not accept. On a Polestar 2, for example, a climate start is sent without temperature or seat heating, because the car chooses those itself.
