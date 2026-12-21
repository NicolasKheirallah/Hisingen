# Polestar Data Portal

Hisingen supports the owner-authorized, read-only EU Data Act M2M API in addition to
the consumer vehicle-cloud integration. Data access depends on permission for the selected
vehicle. Remote commands use the separate consumer connection. [Polestar Data Notice](https://www.polestar.com/global/legal/data-compliance/data-notice/)

## Data used by Hisingen

The paths below follow `/v1/vehicles/{vin}`. Hisingen requests optional domains according
to the enabled features and the available daily request budget.

| Domain | GET paths |
| --- | --- |
| State and maintenance | `/telemetry/battery`, `/telemetry/availability`, `/telemetry/exterior`, `/telemetry/health`, `/telemetry/odometer` |
| Location and cabin | `/telemetry/location`, `/telemetry/parking-climatization`, `/telemetry/pre-cleaning` |
| Charging settings and timers | `/charging/target-soc`, `/charging/amp-limit`, `/charging/charge-locations`, `/charging/global-charge-timer`, `/charging/parking-climate-timer`, `/charging/charge-now` |

Not every model serves every charging path. Polestar documents `amp-limit` for Polestar 2,
`global-charge-timer` for Polestar 2 and 4, and `charge-locations` for Polestar 3. A vehicle
without data for a path answers 404 with the code `DATA_NOT_AVAILABLE`, and Hisingen leaves that
path alone for an hour.

## Client and limits

- `x-client-id` is the **account ID**, not the app client ID. The client ID gets a 403.
- A client lasts 90 days. In December 2026 an old client still received tokens while every read
  answered 401, and a new client fixed it. Hisingen reports this as a client that may have expired
  and pauses reads for an hour. A manual refresh, a connection test or new credentials end the
  pause. A replacement client has a new client ID as well as a new secret.
- Polestar allows 10,000 calls per client per day.

## Reading the payloads

- Zero-valued fields are left out: 07:00 arrives as `{"hour": 7}`.
- `timeZone.offsetMinutes` wins over `utc0`. Climate timers carry both, and a timer sent as 05:30
  with offset 60 and `utc0: true` shows as 05:30 in the car.
- `updatedAt` on the charge target and current limit is epoch milliseconds in a string.
- With nothing queued, `pendingGlobalChargeTimer` is still present and holds only empty metadata.
- After a failed cleaning cycle (`lastCycleValid: false`) the air quality figures are zero because
  nothing was measured.

Charge location presence comes from matching permitted vehicle location to the saved
charge locations. The app uses the consumer connection for software update status and
for supported remote actions. See [Polestar consumer integration](polestar.md) and
[authentication](authentication.md).
