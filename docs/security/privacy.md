# Privacy architecture

This document describes what data leaves the Mac, what is stored on it, and the rules that code changes must keep. The [privacy policy](../../PRIVACY.md) is the user-facing version. [Data retention](../data-retention.md) lists periods and deletion, and [Persistence](../architecture/persistence.md) describes the storage code.

There is no Hisingen-operated backend. Every connection goes from the Mac to the vehicle provider or to a third-party service that a feature uses.

## Data flows

| Destination | Data sent | When |
|---|---|---|
| Polestar | Sign-in, bearer tokens, VIN, data requests and commands | Polestar account connected |
| Volvo Cars | OAuth parameters, bearer tokens, VCC API key, VIN, data requests and commands | Volvo account connected |
| Apple `CLGeocoder` | Coordinates | Vehicle Location on (default), or addresses looked up in the Mileage Log |
| Open-Meteo (`api.open-meteo.com`, `air-quality-api.open-meteo.com`) | Coordinates rounded to two decimals; panel tilt and direction if entered | Vehicle Weather on (default) |
| Update feed on GitHub Pages, and GitHub Releases | HTTP request metadata | Update Checks on (default) |
| OAuth callback page on GitHub Pages | Volvo authorization code and `state`, in the browser redirect | Volvo sign-in |
| NexBlue, Easee, Zaptec (`api.nexblue.com`, `api.easee.com`, `streams.easee.com`, `api.zaptec.com`) | Sign-in, bearer token, charger identifier, commands | Charger paired directly |
| Home Assistant, at the address entered | Long-lived token, charger commands, plans, and phone alerts if chosen | Home Assistant connected |
| Tibber (`api.tibber.com`) | Token, home identifier, price, consumption, production and live-power requests | Tibber home connected |
| Perific (`api.enegic.com`) | Sign-in, meter requests | House meter connected |
| Elpriset just nu.se (`www.elprisetjustnu.se`) | Price zone and day | Swedish spot prices used |
| ENTSO-E (`web-api.tp.entsoe.eu`) | Token, price zone and dates | ENTSO-E token saved |
| Octopus Energy (`api.octopus.energy`) | The Agile region letter and dates. No account or key | An Octopus Agile region turned on |
| evcc, at a local address entered | A read request for its state. No token, no commands | An evcc address saved and its card open |
| Electricity Maps (`api.electricitymap.org`) | Token and zone | Electricity Maps token saved |
| ntfy (`ntfy.sh` or the server entered) | Alert title and text, and the topic and token | Phone alerts set to ntfy |

Vehicle identifiers and manufacturer credentials go only to the manufacturer. Any service can record ordinary request metadata, including the IP address.

## Authentication data

Secrets that must survive a restart are stored in the Keychain and nowhere else. [Keychain](keychain.md) lists each item.

- **Polestar:** the password is entered in Hisingen, sent to Polestar ID and stored in the Keychain so that a session can be restored.
- **Volvo:** sign-in happens on Volvo's page in the system browser. Hisingen never receives the password. Release builds include a Volvo developer application; a user can replace it with their own.
- **Chargers and meters:** Zaptec issues no refresh token, so its account and password are stored. Easee, NexBlue and Perific passwords are exchanged for a token and not stored.

The Volvo callback passes through a static page on GitHub Pages, so GitHub handles a request that contains the authorization code. The code is useless without the PKCE verifier, which stays in the app. Do not write that no authentication data passes through a third party.

## Location

Position is handled in four separate ways, and each has its own rule.

| Path | Behaviour |
|---|---|
| Live state | `VehicleState.location` is fetched while Vehicle Location is on and held in memory |
| Vehicle snapshot | `VehicleState.cacheableCopy` leaves out the position, its timestamps and the provider's saved charge locations |
| History | Coordinates are stored in `telemetry_logs`, and a place name or four-decimal coordinates in `charging_sessions`, only when `persist_location_history` is on. It is off by default |
| Third parties | Full coordinates go to Apple for geocoding. Coordinates rounded to two decimals go to Open-Meteo |

Do not write that location never reaches disk. It does when the user turns on precise location history.

**Vehicle Weather can fetch the position on its own.** With Vehicle Location off, the Polestar weather path still requests the position for the lookup. It is not assigned to `VehicleState.location`, so it is neither shown nor stored. Treat Vehicle Weather as location-sensitive.

`ReverseGeocoder` keeps addresses in memory only. Addresses looked up in the Mileage Log are written to `trip_details`.

## VIN

The VIN is the key for almost all per-vehicle state. It is sent to the manufacturer, stored in SQLite and `UserDefaults`, and used in local notification identifiers. It is not sent to any other service. Treat it as sensitive in logs, screenshots, fixtures and exports.

## Vehicle snapshot

`VehicleState.cacheableCopy` (`Domain/VehicleState.swift`) is what Hisingen stores as the last known state. It removes:

- the location and its reading dates
- the registration number and the owner's first name
- exterior and interior image data
- saved charge locations, embedded charging sessions, the charge-now flag and the list of unavailable features

Everything else is kept, including the VIN, odometer, locks, warnings, software, climate, trip meters, connectivity, weather and configuration. A new `VehicleState` field needs a decision about persistence before it is added.

## Local surfaces

- **Screenshot Privacy Mode** redacts views marked `.privacySensitive()`: the VIN, registration, coordinates and address. Menu bar text is drawn by AppKit and is not affected.
- **Spotlight** receives the active vehicle's name, battery, range and charging state. The VIN is never indexed, and the entry is deleted on sign-out.
- **The widget** reads a small file in the App Group container. Signing out or erasing the active vehicle removes it.
- **House-meter hours** can show when somebody is home. Their cache folder is `0700` and the files are `0600`.
- **Vehicle images** are cached in SQLite, apart from the snapshot.

## Exports and transfers

**The JSON export** contains the history tables, with coordinates only while precise location history is on. There is no JSON import, so a modified document cannot add records.

**The settings archive** is a property list with an allowlist of non-secret preferences. Any key that contains an email, VIN, nickname, password, secret, API key, token or session is excluded. The active account, location retention, the device-owner authentication setting and remote-control permissions are excluded too, so an imported archive cannot widen access. Import rejects unknown keys and asks for confirmation.

### Database backup and restore

**Settings → Privacy & Data** can export the SQLite database and restore one. The export is a `VACUUM INTO` copy with mode `0600`. It contains everything in the live database and is not encrypted.

A restore checks the structure of the file:

- it opens, and `PRAGMA quick_check` returns `ok`
- `application_id` and `user_version` are values this build understands
- it declares no triggers, views or virtual tables
- `PRAGMA foreign_key_check` is clean
- each table and column exists in the current schema with the same type, key position and nullability, and the core history tables are present

> [!IMPORTANT]
> A backup is not signed. `application_id` is a four-byte marker that anyone can write, so the checks cannot tell a Hisingen export from a crafted file. A restored file can add, change or remove history for any VIN. It deserves the same trust as a file copied into the application support folder by hand.

Hisingen writes the current database to `hisingen.sqlite3.pre-restore-<version>.bak` first, and stops if that fails. It keeps only the copy for the running schema version. The tables `custom_themes`, `vehicle_images`, `electricity_prices`, `electricity_price_fetches` and `provider_backoff` are copied back from it. A backup from an older build is migrated after the restore, and one from a newer build is refused. Preferences and the Keychain are not part of a backup.

## Logs and diagnostics

Do not log passwords, tokens, authorization codes, client secrets, API keys, cookies or complete authenticated responses. Treat VINs, positions, account identifiers and registration numbers as sensitive, and use privacy-aware `OSLog` interpolation.

Issue templates ask reporters to remove the same information, and [SECURITY.md](../../SECURITY.md) gives the private reporting route. Before publishing a screenshot, check it for a VIN, registration, address, position, QR code or account name, and check its metadata.

## Rules for changes

1. Secrets stay in the Keychain. They are not written to SQLite, `UserDefaults`, exports or logs.
2. Production credentials are not committed.
3. No Hisingen-operated service receives vehicle data.
4. The live position is not part of the vehicle snapshot.
5. Position history is written only while its setting is on.
6. Turning off a feature stops its third-party requests.
7. Fixtures, screenshots and examples use sanitized data.

For a new field or feature, answer these questions in the pull request:

- Which service supplies it, and does it go to another one?
- Is it stored, and in which storage?
- Does it contain a position or personal information?
- How long is it kept, and what deletes it?
- Can it appear in an export, log or diagnostic file?

If an answer changes what this document, [Data retention](../data-retention.md), [Persistence](../architecture/persistence.md) or the [privacy policy](../../PRIVACY.md) says, update them in the same pull request.
