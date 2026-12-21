# Privacy Architecture

This document describes Hisingen's privacy-relevant data flows and storage behavior from an implementation perspective.

For the user-facing privacy policy, see [`../../PRIVACY.md`](../../PRIVACY.md).

For retention periods and deletion behavior, see [`../data-retention.md`](../data-retention.md).

For the persistence architecture, see [`../architecture/persistence.md`](../architecture/persistence.md).

## Design Principle

Hisingen is local-first.

There is no Hisingen-operated backend receiving vehicle telemetry, credentials, location, remote commands, or usage analytics.

Most data processing happens inside the macOS application.

External communication is limited to the vehicle provider and explicitly used third-party services required by enabled features.

---

## Data Flow Summary

| Destination | Data that may be sent | Purpose | Required? |
|---|---|---|---|
| Polestar-operated services | Authentication material, bearer tokens, VIN, requested vehicle data and commands | Polestar integration | Required for Polestar use |
| Volvo Cars services | OAuth material, bearer tokens, VCC API configuration where applicable, VIN, requested vehicle data and commands | Volvo integration | Required for Volvo use |
| Apple `CLGeocoder` | Latitude and longitude | Reverse-geocode vehicle location | Only when address resolution is used |
| Open-Meteo | Latitude and longitude | Weather and air quality at the vehicle's location | Only when Vehicle Weather is enabled and Open-Meteo is used |
| NexBlue, Easee or Zaptec cloud (`api.nexblue.com`, `api.easee.com`, `api.zaptec.com`) | Account and password to sign in (Zaptec signs in again whenever its one-hour token ends; NexBlue and Easee send the password once and then a refresh token), bearer token, charger identifier, charger commands | Direct home-charger status, commands and session import | Only when that charger is paired directly |
| Your Home Assistant | Long-lived access token, charger commands, plans | Home-charger status, commands and plans through the reader's own instance on the local network | Only when Home Assistant is connected |
| Tibber (`api.tibber.com`) | Access token, home identifier, price, consumption and production requests, and the live stream when a Pulse is paired | Electricity prices, session costs and house load | Only when a Tibber home is connected |
| Perific cloud (`api.enegic.com`) | Account sign-in, meter requests | House-meter readings | Only when a Perific meter is connected |
| Elpriset just nu.se (`www.elprisetjustnu.se`) | A request for one price zone and day, no account | Swedish spot prices | Only when Swedish spot prices are used |
| Electricity Maps (`api.electricitymap.org`) | Access token and the price-zone name | Live grid carbon line under the Charging Planner | Only when a token is saved |
| Hisingen update feed / GitHub Releases | Application/version-related HTTP request metadata | Signed update checking and download | Only when update checking is enabled |
| GitHub Pages OAuth callback | Volvo OAuth authorization response and state as part of browser redirect | Return Volvo OAuth result to the desktop app | Required for the normal Volvo OAuth flow |
| Hisingen-operated server | Nothing | No Hisingen backend exists | N/A |

Third-party infrastructure may independently record ordinary request metadata according to its own policies.

---

## Authentication Data

### Polestar

Hisingen communicates directly with Polestar-operated identity and vehicle services.

Authentication information required to establish or restore the user's Polestar session is handled locally by Hisingen and the provider.

Sensitive persisted authentication material is stored using the macOS Keychain rather than the vehicle-history database or ordinary telemetry caches.

### Volvo

Official Hisingen releases support a built-in Volvo Developer application configuration.

Normal users do not need to create their own Volvo Developer Portal application.

Advanced users may optionally configure a custom application containing values such as:

- Client ID;
- Client Secret; and
- VCC API Key.

Custom sensitive credentials are stored using Hisingen's credential-storage mechanisms.

The user's Volvo ID authentication takes place with Volvo in the system browser. Hisingen does not directly request or persist the user's Volvo ID password.

Developer application credentials and user account credentials are separate security concepts.

---

## Keychain Boundary

Sensitive authentication material that must survive application restarts belongs in the macOS Keychain.

This includes provider session material and sensitive custom Volvo developer configuration where applicable.

- Fetched from the provider (Polestar's `DtlInternetService`/`GetLastKnownLocation`, Volvo's `/location/v1/vehicles/{vin}/location`) only when the "Vehicle Location" feature is enabled, which it is by default. Vehicle Weather can also fetch the position; see [below](#vehicle-weather-can-also-obtain-location).
- Sent to Apple's `CLGeocoder` (reverse geocoding) only when that same feature is on; this is an Apple system framework call, not a raw HTTP request Hisingen constructs, and Apple's own privacy handling for `CLGeocoder` applies.
- Sent to Open-Meteo, unauthenticated, only while "Vehicle Weather" is enabled, which it is by default; this is an explicit **HTTPS** request Hisingen constructs (`api.open-meteo.com/v1/forecast` and `air-quality-api.open-meteo.com/v1/air-quality`, no API key, coordinates rounded to two decimals as query parameters).
- Never sent anywhere else. Precise coordinates for *saved charging locations* (as opposed to the vehicle's current position) are explicitly discarded before they ever reach the domain model; Hisingen keeps the schedule's time/weekday/active fields but drops the location and any alias/name attached to it.
- Never written to the on-disk telemetry cache: `VehicleState.cacheableCopy` (`Domain/VehicleState.swift`) builds its persisted copy by calling `VehicleState`'s memberwise initializer with only a specific subset of fields passed explicitly; every field it *doesn't* pass (including `location` and `exteriorStatus`) falls back to that initializer's default value, which is `nil`/empty for all of them. So the current vehicle position never reaches disk, full stop, regardless of feature toggles.

## VIN

VIN is the primary vehicle identifier used throughout Hisingen.

It may be:

- sent to the vehicle's manufacturer;
- stored in SQLite vehicle-history tables;
- stored in cached vehicle snapshots;
- stored in charging history;
- stored in battery-health history;
- stored in telemetry history;
- stored in remote-command audit history;
- used as part of local application state; and
- used in local notification identifiers.

Hisingen does not need to send VIN to Apple or Open-Meteo for geocoding or weather requests.

VIN should be treated as sensitive vehicle-identifying information in:

- logs;
- screenshots;
- issue reports;
- test fixtures; and
- exported data.

---

## Vehicle Location

Vehicle location is one of the most privacy-sensitive data types Hisingen processes.

It is important to distinguish between four different forms of location handling:

1. the live `VehicleState.location` field;
2. cached vehicle snapshots;
3. historical telemetry and charging records;
4. third-party processing for geocoding and weather.

These have different persistence behavior.

### Live vehicle location

When Vehicle Location is enabled and supported, Hisingen may request the latest reported vehicle position from the relevant provider.

A `VehicleLocation` can contain:

- latitude;
- longitude;
- heading;
- speed where available; and
- timestamp.

For Volvo, the Location API request is enabled by the Vehicle Location feature.

For Polestar, the Vehicle Location feature similarly controls whether location is exposed as part of the returned `VehicleState`.

### Vehicle Weather can also obtain location

Vehicle Weather is a separate feature.

The Polestar weather implementation may internally request the vehicle's current location and use those coordinates to obtain weather information even if the separate Vehicle Location display feature is disabled.

This means:

**Disabling Vehicle Location does not necessarily prevent location from being retrieved while Vehicle Weather remains enabled.**

If a user does not want vehicle coordinates sent to Open-Meteo, Vehicle Weather must also be disabled.

The coordinates used internally for a weather lookup are not automatically assigned to `VehicleState.location` when the Vehicle Location feature itself is disabled.

---

## Location and Cached Vehicle Snapshots

`VehicleState.cacheableCopy` deliberately sets:

`location: nil`

before the snapshot is persisted.

Therefore the cached `VehicleState` payload stored in:

- SQLite `vehicle_snapshots`; and
- the `cached_vehicle_snapshots_v1` `UserDefaults` cache that releases up to 2.0.1 wrote, which is deleted at launch

does not contain the current `VehicleState.location`.

This protection is real but must not be described as:

> Location never reaches disk.

That statement is false because other persistence paths separately store location information.

---

## Location and Historical Telemetry

`VehicleStateStore.save(_:)` records historical telemetry in SQLite when sufficient telemetry is available.

The `telemetry_logs` table contains:

- VIN;
- timestamp;
- odometer;
- manual trip meter;
- automatic trip meter;
- average consumption;
- ambient temperature;
- latitude;
- longitude.

When the current `VehicleState` contains location, its latitude and longitude are passed to the historical telemetry recorder.

The telemetry recorder avoids writing identical stationary readings on every refresh, but historical coordinates can still remain in SQLite.

The distinction is therefore:

> Current location is excluded from cached vehicle snapshots, but location may be persisted separately as historical telemetry.

---

## Location and Charging History

When a new charging session begins, Hisingen may derive a charging-location string from the current vehicle coordinates.

When both latitude and longitude are available, the current implementation formats the value to four decimal places before storing it with the charging-session header.

A charging-session record can therefore contain an approximate location such as:

`57.7089°, 11.9746°`

This location remains part of the charging-session record even after individual charging samples are pruned.

The value is local to the user's SQLite database unless explicitly exported, copied, backed up, or shared.

---

## Saved Charging Schedules

Provider charging schedules and saved charging locations are separate from Hisingen's locally recorded charging-session history.

Hisingen should avoid persisting provider-specific charging-location metadata that is not required by the application's domain model.

Do not confuse:

- a provider-defined saved charging location or schedule; with
- Hisingen's locally recorded approximate location for a historical charging session.

They represent different data flows.

---

## Reverse Geocoding

Hisingen uses Apple's `CLGeocoder` when it needs to turn coordinates into a human-readable place or address.

The Hisingen-side reverse-geocoding cache is an in-memory dictionary.

It is not persisted by `ReverseGeocoder`.

The cache exists only for the lifetime of the running process.

Coordinates processed through `CLGeocoder` are still handled by Apple infrastructure according to Apple's own privacy practices.

A process-local cache must not be described as meaning that Apple does not receive the coordinates.

---

## Open-Meteo

For Polestar Vehicle Weather, Hisingen first attempts to obtain current vehicle coordinates.

When valid coordinates are available, Hisingen can call Open-Meteo using latitude and longitude in the request URL.

The request does not intentionally contain:

- VIN;
- manufacturer password;
- OAuth access token;
- refresh token;
- Volvo Client Secret; or
- VCC API Key.

Open-Meteo receives the coordinates and ordinary HTTP request metadata.

If the Open-Meteo lookup fails, the provider-specific weather path may be attempted where supported.

---

## GitHub Pages OAuth Callback

The normal Volvo OAuth flow uses the static callback:

`https://nicolaskheirallah.github.io/Hisingen/oauth-callback.html`

The browser receives the authorization result from Volvo and visits the callback page.

The callback then hands control back to the Hisingen application through its registered local URL scheme.

The callback page is not:

- an authentication database;
- a token exchange service;
- a Hisingen account service;
- a vehicle-data backend; or
- a remote-command relay.

However, the browser request itself passes through GitHub-hosted infrastructure.

Documentation must therefore avoid saying that no authentication-related information ever passes through a third party.

The more accurate statement is:

> Hisingen does not operate a backend that receives the OAuth response; the Volvo browser callback passes through a static GitHub Pages bridge before returning to the local application.

---

## Vehicle Snapshot Persistence

`VehicleState.cacheableCopy` is the form stored as the last-known vehicle snapshot.

It deliberately excludes:

- registration number;
- owner first name;
- current location;
- exterior vehicle image data;
- interior vehicle image data; and
- the transient unavailable-feature list.

It currently retains substantially more than battery state.

Depending on what was available in the original state, the cached copy can contain:

- VIN;
- model and model year;
- battery level;
- range;
- charging state;
- charging measurements;
- vehicle availability;
- odometer;
- service information;
- fluid warnings;
- exterior and lock state;
- vehicle-health details;
- software information;
- charging schedules;
- climate status and timers;
- trip meters;
- connectivity information;
- air-quality information;
- battery diagnostics;
- weather;
- capability observations;
- charging samples and domain charging sessions;
- powertrain;
- fuel state;
- selected vehicle-configuration information;
- warranty information;
- timestamps; and
- data warnings.

Any documentation claiming the cached snapshot is only "battery and charging data" is outdated.

Adding a new field to `VehicleState` does not automatically determine whether it is safe to persist.

Every new privacy-sensitive field must be reviewed before being added to `cacheableCopy`.

---

## Owner Name and Registration Number

`VehicleState.cacheableCopy` explicitly removes:

- `ownerFirstName`; and
- `registrationNo`.

These values may be available in the live in-memory vehicle state and displayed to the user when enabled, but they are not included in the persisted cached vehicle snapshot.

They must not be reintroduced into persistence without an explicit privacy review.

---

## Vehicle Images

Exterior and interior vehicle image bytes are not included in `VehicleState.cacheableCopy`.

Image caching has its own lifecycle and should be documented separately if persistent image caching is introduced or changed.

Screenshots included in the public repository must be manually reviewed for:

- VIN;
- registration number;
- account information;
- exact location;
- addresses;
- QR codes;
- developer credentials; and
- other identifying information.

Image metadata should also be treated as potentially sensitive.

---

## SQLite Vehicle Database

Hisingen uses a local SQLite database at:

`~/Library/Application Support/Hisingen/hisingen.sqlite3`

SQLite may also use:

- `hisingen.sqlite3-wal`
- `hisingen.sqlite3-shm`

The current database contains tables for:

- vehicle snapshots;
- charging sessions;
- charging samples;
- battery-health history;
- historical telemetry; and
- remote-command audit information.

The database contains VINs.

Depending on enabled features and available telemetry, it may also contain precise or approximate vehicle location information.

The database must therefore be treated as sensitive local application data.

Settings can copy this database to a user-chosen file and restore one, which writes a
`.pre-restore` copy back beside the live database first. Both surfaces are described under
[2026-12-01 additions](#2026-12-01-additions).

It must not be:

- bundled into application releases;
- uploaded as a diagnostic artifact by default;
- committed to Git;
- attached to public issues; or
- copied into CI artifacts.

---

## UserDefaults

Hisingen uses `UserDefaults` for ordinary preferences and several local state caches.

Examples include:

- active provider;
- selected VIN;
- vehicle nicknames;
- enabled features;
- notification preferences;
- electricity price;
- UI preferences;
- cached vehicle snapshots;
- charging baselines; and
- non-secret developer identifiers.

`UserDefaults` must not be used for passwords, refresh tokens, Client Secrets, VCC API Keys, or other sensitive authentication material.

VIN and cached vehicle information stored through `UserDefaults` should still be considered local sensitive data even though they are not authentication secrets.

---

## Data Deletion

Sign-out calls the global vehicle-state clear path. It always clears:

- cached vehicle snapshots (both the SQLite `vehicle_snapshots` rows and the `UserDefaults` mirror); and
- charging-state baselines.

It clears the durable SQLite vehicle-history tables only when the user has enabled
**Settings → Privacy & Data → "Erase local history on sign out"**
(`erase_history_on_sign_out`, off by default). With the default, sign-out leaves
the historical database intact so ordinary session churn does not destroy data;
the "Erase local vehicle data" action is the deliberate path for removing it.

A connected Perific meter also leaves up to 64 days of hourly house use in
`~/Library/Caches/Hisingen/perific.sqlite`, because those hours can show when somebody is home. The
folder is `0700` and the files are `0600`. Disconnecting or changing the meter removes the file, and
so does erasing all local data.

Provider authentication cleanup is then handled by the provider integration.

See [`../data-retention.md`](../data-retention.md) for detailed retention and deletion semantics.

---

## Backups and Copies

"Local only" does not mean "exists in exactly one place."

Local Hisingen data can be copied by:

- Time Machine;
- filesystem snapshots;
- other backup software;
- disk cloning;
- user-created exports;
- diagnostic bundles; or
- manual file copies.

Hisingen cannot delete copies that have already been created outside its application storage.

---

## Logging

Logs must not intentionally contain:

- account passwords;
- access tokens;
- refresh tokens;
- OAuth authorization codes;
- Client Secrets;
- VCC API Keys;
- authentication cookies; or
- complete authenticated API responses.

VINs, locations, account identifiers, registration numbers, and user-facing error messages should be treated as privacy-sensitive when logging.

Use privacy-aware OSLog interpolation where applicable.

---

## Diagnostics and Issue Reports

Public issue templates and troubleshooting documentation should instruct users to sanitize:

- VIN;
- registration number;
- email address;
- owner information;
- vehicle coordinates;
- home address;
- OAuth codes;
- tokens;
- custom developer credentials; and
- raw provider responses.

Security-sensitive information should be reported privately according to [`../../SECURITY.md`](../../SECURITY.md).

---

## Privacy Invariants

Changes should preserve the following invariants:

1. Account authentication secrets are not stored in the vehicle-history database.
2. Production credentials are not committed to the repository.
3. No Hisingen-operated backend receives user vehicle telemetry.
4. Current `VehicleState.location` is not included in the cached snapshot.
5. Historical location storage is documented wherever telemetry or charging history stores it.
6. Third-party coordinate processing stops when the relevant feature is turned off. Vehicle Location and Vehicle Weather are on by default.
7. Vehicle Weather is treated as location-sensitive even if Vehicle Location display is disabled.
8. New `VehicleState` fields receive a persistence/privacy review before being added to `cacheableCopy`.
9. Public logs, fixtures, screenshots, and documentation use sanitized data.
10. Data-retention documentation is updated when storage behavior changes.

---

## Review Checklist for New Features

Any feature that introduces a new vehicle field should answer:

- Is the field fetched from the provider?
- Is it displayed only in memory?
- Is it included in `VehicleState.cacheableCopy`?
- Is it written to SQLite separately?
- Is it written to `UserDefaults`?
- Is it stored in Keychain?
- Is it sent to a third party?
- Is it exported?
- Does it contain location or personal information?
- How long is it retained?
- What deletes it?
- Can it appear in logs or diagnostics?
- Does the root privacy policy need to change?

If any answer changes Hisingen's privacy model, update the relevant documentation in the same pull request.

---

The Polestar account email is stored in the macOS Keychain under the
`polestar-email` account. Existing `polestar_email` values are migrated from
`UserDefaults` on first read and removed after a successful Keychain write.

## What the local cache actually retains

The privacy documentation has intentionally separate responsibilities:

- [`../../PRIVACY.md`](../../PRIVACY.md): user-facing privacy policy.
- [`privacy.md`](privacy.md): technical data-flow and privacy boundaries.
- [`../data-retention.md`](../data-retention.md): retention and deletion.
- [`../architecture/persistence.md`](../architecture/persistence.md): storage implementation.

These documents must not contradict each other.

---

## 2026-08-22 additions

### Screenshot Privacy Mode
Settings → Appearance toggle. When enabled, views marked `.privacySensitive()` (VIN,
registration plate, GPS coordinates, resolved address) render as SwiftUI placeholders under
`.redacted(reason: .privacy)` across the main window. Menu-bar text is unaffected (AppKit).

### System Spotlight index
The active vehicle's nickname/model, battery %, range and charging flag are published to the
local macOS Spotlight index (`CoreSpotlight`) so searching the car's name shows its state.
The **VIN is never written to the index**; entries are deleted on sign-out. Index contents
never exceed what the dashboard already displays.

### Reverse-geocoded address
The parking-location card resolves coordinates to a street/city via Apple `CLGeocoder`
through the existing in-process `ReverseGeocoder` (memory cache keyed at 4-decimal
precision). Coordinates go to Apple for lookup only when the location feature is enabled;
results stay local. The coordinate row remains below the address and both honour privacy
mode.

### Manual fuel fill-ups
Stored locally in SQLite; never sent anywhere.

### Full JSON backup export
User-initiated file export of all local history tables. Coordinates are included **only**
when the location-history preference is on. There is deliberately no JSON import path: a
tampered document must not be able to inject telemetry. The separate SQLite database restore
described under [2026-12-01 additions](#2026-12-01-additions) does accept a whole database
file, and replaces the store wholesale rather than merging rows; read that section before
treating a restore as anything more than a file replacement.

### Settings transfer

Settings → Privacy & Data can export or import an XML property-list archive of non-secret
preferences. The transfer allowlist excludes any key containing an email, VIN, nickname,
password, secret, API key, token, or session. Import rejects keys outside that allowlist and
requires confirmation before replacing current preferences. Keychain items and SQLite
history are never part of this archive. Active-account selection, precise-location retention,
device-owner-authentication policy, and remote-command feature grants are also excluded so
an imported convenience profile cannot grant sensitive access.

---

## 2026-12-01 additions

### SQLite database backup export and restore

Settings → Privacy & Data can export the whole SQLite database and restore one.

The exported file is a `VACUUM INTO` copy of `hisingen.sqlite3`, so it holds everything the
live database holds: VINs, charging sessions and samples, historical telemetry, saved charging
places, historical coordinates when the location-history preference is on, battery-health,
air-quality and tyre-pressure history, fuel and maintenance entries, remote-command audit
rows, cached vehicle images, custom themes, and the electricity-price and provider-backoff
caches. It is created owner-read/write only (`0600`), because it is the same sensitive data
the live database is. It is **not** encrypted.

It also carries no authenticity guarantee. The only thing that identifies it as ours is a
four-byte `application_id` pragma that this app writes, and anyone can write the same four
bytes into any SQLite file. There is no signature, no digest manifest, and no key.

Restore validates the selected file structurally, and nothing further:

- the staged copy opens and `PRAGMA quick_check` returns `ok`;
- `application_id` and `user_version` are values this build understands;
- it declares no triggers, views, or virtual tables;
- `PRAGMA foreign_key_check` is clean; and
- every table and column it contains also exists in the current schema with the same declared
  type, primary-key position, and nullability, and the core history tables are present.

That is exactly what it is: a shape check. It cannot tell a Hisingen export from a file
someone assembled to satisfy those conditions, so a crafted backup can inject telemetry,
location history, or audit rows, and can replace or delete any history row for any VIN. A
restored file is trusted exactly as much as a database file copied into
`~/Library/Application Support/Hisingen` by hand. The confirmation dialog states that local
vehicle history is replaced before the copy starts, and the file never leaves the user's
control without that deliberate choice.

Before the restore replaces any page, the current database is copied to
`hisingen.sqlite3.pre-restore-<version>.bak` beside the live database (`0600`, written with
`VACUUM INTO`). Only the snapshot for the running schema version is kept; the rest are
rotated. A failed snapshot aborts the restore, so Hisingen never destroys a database it could
not first copy.

Tables that hold settings or cache state rather than history (`custom_themes`,
`vehicle_images`, `electricity_prices`, `electricity_price_fetches`, `provider_backoff`) are
copied back from that snapshot, so restoring history does not replace the reader's themes,
cached images, price cache, or provider backoff state. Keychain items, `UserDefaults`
preferences, and account sessions are never part of the file and are never touched.

A backup written by an older build is restored into the current schema: the staged copy's
`user_version` may be below `latestSchemaVersion`, and the migrator that runs at launch also
runs after the pages are replaced. A backup written by a newer build is refused with a message
asking the user to update Hisingen, and nothing is replaced.
