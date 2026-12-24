# Chargers and prices

The services Hisingen's home-charging subsystem calls. They are separate from the vehicle providers
in [Polestar](polestar.md) and [Volvo](volvo.md). The setup for users and the limits of each
service are in [Home charging](../home-charging.md). The code is in
`Services/HomeCharging/` and `Services/Market/`, described in
[Home charging architecture](../architecture/home-charging.md).

All of these are HTTPS, and Tibber's live stream is `wss`. The one exception is a Home Assistant
address the user entered as `http`. See [Security overview](../security/overview.md#network-transport).

## Services

| Service | Host | Sign-in | What Hisingen uses |
|---|---|---|---|
| Easee | `api.easee.com` | `POST /api/accounts/login` with the account and password, then `POST /api/accounts/refresh_token` | `GET /api/chargers`, `GET /state/{id}/observations`, `POST /api/chargers/{id}/commands/{pause_charging, resume_charging, start_charging, override_schedule}`, `GET /api/sessions/charger/{id}/sessions/{from}/{to}` |
| Zaptec | `api.zaptec.com` | `POST /oauth/token` with the account and password; a one-hour token and no refresh token | `GET /api/chargers`, `GET /api/chargers/{id}/state`, `POST /api/chargers/{id}/sendCommand/{command}`, `GET /api/sessions/archived` |
| NexBlue | `api.nexblue.com` | A `login` grant under `/third_party/openapi/account/` with the account and password, then a `refresh_token` grant with the rotating refresh token | `GET /third_party/openapi/chargers`, then per-charger `status`, `schedule` and command paths under `/third_party/openapi` |
| Tibber | `api.tibber.com` | A personal access token | GraphQL: `priceInfoRange`, `priceInfo`, `consumption` and `production`. A websocket at `wss://api.tibber.com/v1-beta/gql/subscriptions` carries live house power when a Pulse is paired. |
| Perific (Enegic) | `api.enegic.com` | `PUT /createtoken` with the account and password; a token that lasts a year, sent in `X-Authorization` | `GET /getaccountoverview`, `PUT /getlatestpackets`, `PUT /getphasedata` |
| Elpriset just nu.se | `www.elprisetjustnu.se` | None | `GET /api/v1/prices/{YYYY}/{MM-DD}_{ZONE}.json`, one file per zone and day |
| Electricity Maps | `api.electricitymap.org` | An `auth-token` header with the reader's key | `GET /v3/carbon-intensity/latest?zone={ZONE}`, for example `SE-SE3` or `NO-NO1` |
| ENTSO-E Transparency Platform | `web-api.tp.entsoe.eu` | The reader's own security token | Day-ahead prices (document type A44) for one bidding zone. See [ENTSO-E](#entso-e-transparency-platform). |
| Easee live updates | `streams.easee.com` | The Easee access token | A SignalR stream for the primary charger |
| Home Assistant | The reader's own address | A long-lived token in an `Authorization: Bearer` header | The REST API, a websocket for live state, and the device registry template for discovery. See [Home charging](../home-charging.md#connect-through-home-assistant). |

## What is vendor-documented

Easee, Zaptec, NexBlue and Tibber publish developer documentation, and the provider code follows
it. The tests answer from a mock built from that documentation, and none of them touched a real
account or charger. [Home charging hardware checks](../testing/home-charging-checks.md) lists what
still has to be confirmed on hardware.

**Perific has no public API and no local interface.** Hisingen reads the same cloud the Perific app
reads. The endpoints are not vendor-documented, the integration was checked against one live
account, and Enegic can change them without notice. If it stops working, Hisingen shows the meter
as unreachable and the rest of the app carries on.

## Limits to respect

- Easee limits session requests to 10 an hour, so repeated manual imports can be throttled.
- Easee refreshes its access token in memory. Zaptec signs in again when its token expires.
- Zaptec reports the permanent cable lock setting. The physical latch state remains unknown.
  Owners in manual mode can review the installation name and confirm a shared current
  budget of 6–32 A per phase, capped at the installation maximum. Hisingen posts only
  `availableCurrent` to `/api/installation/{id}/update` and reads the setting back.
  This changes the budget for every charger at the site. Leave automatic or phase-specific
  management with the existing controller.
- NexBlue's schedule reads and writes are owner-only. The vendor's role for an account is
  -1 installer, 0 owner, 1 user and 2 admin. Owners can edit times and enablement
  or delete a timer in Controls. Hisingen checks for concurrent schedule changes
  before sending a PUT or DELETE and verifies the resulting list.
- Spot prices for tomorrow are published in the afternoon. `ElectricityPriceService` fetches once a
  day after 14:15 Stockholm time, and a request before publication returns a 404 that is expected
  and not a failure.
- Electricity Maps covers Swedish and supported European bidding zones.

## Errors

A direct charger's failures map to `DirectChargerError`: `unauthorized`, `forbidden`, `notFound`,
`rateLimited` (with the vendor's retry delay when it gives one), `rejected`, `unreachable`,
`chargerOffline` and `malformedResponse`. The messages never carry an account, a password, a token
or a request header.

## ENTSO-E Transparency Platform

Outside Sweden, households without Tibber can configure a personal ENTSO-E token under
Settings → Electricity → Other country. The optional planner source covers NO1–NO5,
DK1–DK2, FI, DE-LU, FR, NL, BE, AT, EE, LV, LT, PL, CZ, SK, HU, SI, HR, RO, BG,
GR, CH, ES and PT. The area codes come from ENTSO-E's
[Market Areas v2.1](https://eepublicdownloads.entsoe.eu/clean-documents/EDI/Library/Market_Areas_v2.1.pdf)
(20 October 2020, read 2026-12-23). The currency is read from each answer. Day-ahead coverage for
the zones added after AT has not been checked against the live service, which needs a token.
[Request a Transparency Platform token.](https://transparencyplatform.zendesk.com/hc/en-us/articles/12845911031188-How-to-get-security-token)

The app requests A44 day-ahead prices directly, using local delivery-day boundaries
and the selected bidding zone. It converts the quoted currency per MWh to the same
currency per kWh, preserving negative prices. The planner displays indicative market
prices before taxes and grid fees. To use these prices for automatic charging, enable
the planner and confirm auto-start in Plan Automations. Changing the bidding zone
requires confirmation again. If prices are unavailable, the planner skips new windows.
Stored electricity rates stay separate. The Keychain holds the token.

## Octopus Agile

`GET https://api.octopus.energy/v1/products/AGILE-24-10-01/electricity-tariffs/E-1R-AGILE-24-10-01-{A..P}/standard-unit-rates/`
with `period_from`, `period_to` and `page_size`. No authentication. Each result carries
`value_inc_vat` in pence per kWh and `valid_from` and `valid_to` as UTC instants, so the London day
on which the clocks change holds 46 or 50 half hours. The shape and the region letters were read
from the public endpoint on 2026-12-23. Octopus Energy's developer pages could not be loaded that
day and its [policy page](https://octopus.energy/policies/) listed no separate API terms, so the
licence for these rates is unconfirmed. Hisingen asks only for the reader's own region, after the
reader turns it on, and republishes nothing. A new Agile product code needs an app change.

## evcc

`GET /api/state` on the local address the reader enters. Only the first entry of `loadpoints` is
read: `title`, `connected`, `charging`, `chargePower` (W), `chargedEnergy` (Wh), `vehicleSoc` and
`mode`, as described in the [state reference](https://docs.evcc.io/en/reference/state/) (read
2026-12-23). That page wraps the state in `result`, while the public demo on 0.321.1 did not, so
both are accepted. evcc states that it gives no compatibility promise. Hisingen sends no commands,
so evcc stays the only controller. An evcc that requires a sign-in for reads is not supported.

## Home Assistant's NexBlue integration

These facts come from the Home Assistant core source (`homeassistant/components/nexblue`, `dev`
branch) and its documentation. The session and plan code depends on them.

- The integration polls NexBlue's cloud about once a minute. It has no actions of its own, no
  session identifier, no session list, and no session start or end time.
- Each charger has a `charging_state` enum sensor (`idle`, `connected`, `charging`, `finished`,
  `error`, `lb_waiting`, `delay_waiting`, `ev_waiting`), `power` in kW, `energy` in kWh for the
  current session, `lifetime_energy`, `current_limit`, per-phase current and voltage, a
  `Charging enabled` and a `Cable lock state` binary sensor, and one charging switch.
- The switch reads on for `charging`, `lb_waiting` and `ev_waiting`, and changes as soon as a command
  is accepted. Hisingen therefore confirms commands from `charging_state`.
- `lb_waiting` is the load balancer holding the charger. `delay_waiting` is a delayed start on the
  charger, such as a schedule or EcoPilot.

Three design choices follow:

- Hisingen rebuilds a session from the rise in the session-energy counter, bounded by a counter reset
  or the cable coming out, and keys it by the start of the rise (`ha:<charger>:<start>`). The Hisingen
  component keys its own captures as `capture:<charger>:<id>`.
- Home Assistant's recorder keeps ten days of history by default, which limits reconstruction. The
  component records each session as it ends, with energy per 15-minute interval.
- A rise across a gap of more than 20 minutes is a total and is priced as an estimate.

`tibber.get_prices` returns `prices` per home as `start_time` and `price` entries. The example in its
documentation is spaced 15 minutes apart.

The component names its plan sensor `sensor.hisingen_home_charging_plan_<charger>`, where `<charger>`
is the charger id in lower case with each run of other characters replaced by one underscore. The
app builds the same name from the same rule.

## Tibber price and live data

`priceInfoRange` ends at the current slot, so a request that reaches past now also reads
`priceInfo { today tomorrow }`. Prices are requested newest first, page by page, for the span of the
sessions being priced. Hourly `consumption` and `production` reach back about two months.

Hisingen asks whether the home has a reader before it opens the live stream, which speaks
`graphql-transport-ws`. A home without one would be refused with "no active pulse devices found in
home". The token is sent once, in the handshake. A frame older than three minutes is shown as last known.

## Perific data

The monitor reports current and voltage per phase, so power is apparent power. Today's totals are the
difference between a running total at local midnight and the current one. History has one point per
minute, and Hisingen keeps the readings on the hour. Live values are read every 30 seconds. This was
checked against a live account on 2026-11-18 (Perific One, firmware 4.5.15, packet version 3).
