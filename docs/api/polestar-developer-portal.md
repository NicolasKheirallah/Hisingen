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

Charge location presence comes from matching permitted vehicle location to the saved
charge locations. The app uses the consumer connection for software update status and
for supported remote actions. See [Polestar consumer integration](polestar.md) and
[authentication](authentication.md).
