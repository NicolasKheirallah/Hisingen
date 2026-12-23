# Persistence

Where Hisingen stores data on the Mac, and the code that owns it. See [Data retention](../data-retention.md) for periods and deletion, [Privacy architecture](../security/privacy.md) for the rules on sensitive data, and [Keychain](../security/keychain.md) for credentials.

| Storage | Owner | Used for |
|---|---|---|
| Keychain | `KeychainStore` | Passwords, tokens, client secrets and API keys |
| SQLite | `VehicleDatabase` and its ledgers | Vehicle state, history, images, spot prices and provider backoff |
| `UserDefaults` | `PreferencesStore`, `HomeChargingStore` | Preferences and home charging configuration |
| `~/Library/Caches/Hisingen/` | The Perific and ENTSO-E clients | House-meter hours and European prices |
| Memory | The provider clients and `ReverseGeocoder` | Capability results, request state and addresses |

## SQLite database

`VehicleDatabase` opens and manages `~/Library/Application Support/Hisingen/hisingen.sqlite3`. SQLite adds `-wal` and `-shm` files beside it. All three can contain sensitive data.

**Unavailable.** If the database or the Application Support directory cannot be opened, Hisingen uses a closed handle (`SQLiteDatabase.unavailable`), which logs and drops each write. It must not fall back to a temporary directory, because macOS purges those and the history would disappear without an error.

**Corrupt.** On open, an existing file that fails `PRAGMA quick_check` is renamed aside to `hisingen.sqlite3.corrupt-<timestamp>` (with its `-wal`/`-shm` siblings) and a fresh database is created, so the corrupt file can still be recovered by hand. A file that cannot be opened as SQLite at all (garbage, a truncated header) takes the same path, because it is unreadable by any build; failures that may clear on their own, such as a lock or a read-only volume, leave the file untouched and keep the closed handle.

A file over 128 MB is checked after launch instead, on its own connection, because the check reads the whole file and the open runs on the main thread. If that check fails, the next launch checks the file before opening it and moves it aside as above.

**Newer schema.** A store whose `PRAGMA user_version` is higher than `VehicleDatabase.latestSchemaVersion` was written by a newer build and is refused before any ledger reads it: `VehicleDatabase.schemaIncompatibility` carries both versions, the handle is closed, and Settings → SQLite Storage & Data explains that the data is untouched and that updating Hisingen will read it. The file is not migrated, backed up or quarantined, so the newer build can open it again unchanged.

**Migration.** Immediately before a schema migration runs (`PRAGMA user_version` is about to increase on a pre-existing database), `VehicleDatabase` writes a one-shot `VACUUM INTO` copy to `hisingen.sqlite3.pre-v<target>.bak`. It is never overwritten once present.

## SQLite schema

| Table | Contents |
|---|---|
| `vehicle_snapshots` | The latest `VehicleState.cacheableCopy` per VIN, with brand, model and timestamps |
| `charging_baselines` | The last charging state seen per VIN, so a restart does not repeat a notification |
| `command_receipts` | Visible command receipts per VIN |
| `charging_sessions`, `charging_samples` | Session summaries and their measurements |
| `charging_plan_records` | The planner's own plans: windows, target, deadline, revision, device and result |
| `telemetry_logs` | Odometer, trip meters, consumption and its unit, outside temperature, and coordinates if enabled |
| `vehicle_metric_log` | Battery level, charger power and similar readings, and session notes |
| `vehicle_activity` | Observed changes shown in Log |
| `battery_health_history` | Calculated State of Health milestones |
| `remote_commands_log` | Command audit |
| `connectivity_history`, `cabin_climate_history`, `air_quality_history`, `tyre_pressure_history`, `vehicle_warning_events` | Vehicle trends |
| `trip_tags`, `trip_details`, `logged_trips` | Trip purpose, addresses and trips entered by hand |
| `named_places` | Places the reader named, matched to trips by position |
| `trip_corrections`, `trip_log_exceptions`, `trip_import_batches` | Splits and joins of inferred trips, accepted mileage findings and which file each imported trip came from |
| `fuel_entries`, `maintenance_entries`, `vehicle_ownership` | Entries and ownership figures the user supplies |
| `vehicle_due_dates`, `trip_extras` | Inspection, insurance and tax dates; tolls, congestion and parking per trip in the currency paid |
| `ownership_records` | Lease terms, tyre sets, warranty limits, mileage rates, filed claims and saved range estimates, as JSON per car |
| `monthly_odometer_anchors`, `monthly_vehicle_rollups` | Monthly totals that outlive the detailed rows |
| `vehicle_images`, `custom_themes` | Artwork and themes |
| `electricity_prices`, `electricity_price_fetches` | Swedish spot prices |
| `provider_backoff` | Endpoints a provider client is not calling for now |

The authoritative definitions are in `VehicleDatabase.swift`, and `Fixtures/database-schema.txt` in the tests pins them. The tables below need more explanation than their columns give.

### `charging_sessions`

A row holds the session's times, battery levels, energy, power, place, lifecycle state, completion reason, energy source, confidence and coverage, together with the capacity, target and tariff that applied.

A paired home charger writes its side of the same charge onto this row, so one physical charge is
one row (`ChargingSessionLedger+Wallbox.swift`). A charger's session is matched by its key first, so
a repeated sync, a reconnect or a sleeping Mac changes nothing. It is then matched by overlap on the
same charger, which joins the same charge seen through a different source, and only then added as a
new row. A write reports one of `inserted`, `enriched`, `updated`, `unchanged` or `merged`.

### `electricity_prices` and `electricity_price_fetches`

The Charging Planner's Swedish spot-price series (`ElectricityPriceStore`).

```
electricity_prices(zone, start_at, end_at, sek_per_kwh)   PRIMARY KEY (zone, start_at)
electricity_price_fetches(zone PRIMARY KEY, fetched_at)
```

One row per published interval per zone, and one `fetched_at` per zone. Each fetch deletes the
zone's rows and writes the new series in one transaction, so the table never holds more than the
cache itself, about two days per zone. It is market data and not user history. Wipes, pruning and
backups ignore these tables, and a fresh fetch replaces everything.

### `battery_health_history`

Every value is a calculated estimate. New rows use the classification `calculated-v2`, and rows from the older method are marked `legacy-estimate`. A row is written only when enough time, distance or change has passed since the last one.

### `telemetry_logs`

The consumption unit is `kwh` or `l`. It is `NULL` for rows written before August 2026, which came from electric cars only. Log derives trips from consecutive movement readings when it is shown and does not store them.

A parked car with an unchanged odometer and trip meters is not recorded again within the heartbeat window, except for one reading that marks the end of a trip.

### `connectivity_history`

A row is written when the network type, signal strength or wake reason changes, or after an hour.

### `cabin_climate_history`

Interior and requested temperature, at most once an hour, for cars that report an interior temperature.

### `fuel_entries`

Fuel fill-ups entered by hand: date, litres, price per litre and an optional odometer reading. See [Charging](../domain/charging.md#fuel-fill-ups-hybrid--combustion).

### `remote_commands_log`

Every command attempt that reaches a provider is recorded with its VIN, command, outcome, time and duration. An attempt cancelled at the authentication prompt is not. Tokens and raw provider responses must not be stored here, including inside an error text.

## `VehicleStateStore` and `VehicleHistoryRecorder`

`VehicleStateStore` holds the per-vehicle snapshot, charging baseline and command receipts, one row per VIN each. Reads have no side effects. `activate()` runs once at launch: it deletes expired baselines and provider stand-downs, repairs old charging summaries, and deletes the `UserDefaults` caches that releases up to 2.0.1 wrote. Those caches are never read.

`VehicleHistoryRecorder.record(_:)` owns everything that happens to a fresh snapshot, in a fixed order: it loads the previous one, derives activity, saves the new one, and records telemetry, charging, air quality, connectivity, cabin climate and battery health where they apply. A serial writer does this off the main actor and keeps only the newest pending snapshot per VIN. SQLite uses a WAL writer and a separate read-only handle, so the Log tab does not wait for writes.

Until a queued write lands, `snapshot(for:)` answers from memory with the same reduced copy.

## `VehicleState.cacheableCopy`

The stored snapshot is a reduced copy of the live state. [Vehicle snapshot](../security/privacy.md#vehicle-snapshot) lists what it leaves out. Everything else is kept.

Before you add a field to `VehicleState`, decide whether it belongs in the copy. Consider whether it identifies a person, a vehicle or a place, whether a week-old value could mislead, and whether a history table suits it better.

## Charging history

SQLite is authoritative. Recording is off unless `store_charging_history` is on.

`ChargingSessionLedger` is the sole writer of lifecycle transitions. When charging begins, it reuses an active session or creates one.

If a location is available and precise location history is on, a place name or four-decimal coordinates are attached.

Charging samples form an append-only observation log of battery and electrical measurements.

Paused/scheduled observations keep a session open. A single idle/disconnected observation moves
it to `pending_completion`; a second confirms the stop. Faults interrupt immediately. Stale open
or zero-gain sessions become `abandoned`, and unfinished/abandoned rows are excluded from
completed history. A confirmed stop below the target is classified as interrupted rather than
completed. The last charging sample may supersede a stale stop-snapshot SoC.

Version-2 summaries are materialized from the observation log. Power is integrated only across
gaps of at most 15 minutes and becomes authoritative at 70% duration coverage; otherwise energy
falls back to SoC change × the session's saved usable-capacity reference. The chosen source,
confidence, coverage, completion reason, target, tariff/currency snapshot, and calculated cost
are stored with the header so every consumer reads the same interpretation.

At read time, missing start/end boundary samples are reconstructed from the durable session
header. If an older record contains zero energy but its samples prove an SoC gain, the estimate
is recovered from the current usable-capacity reference. While history recording is enabled,
`VehicleHistoryRecorder` also writes that recovered end SoC, energy, and power summary back to the
completed row on the next vehicle refresh. This makes cards, dashboards, aggregate statistics,
and later CSV exports agree; the repair is idempotent and never guesses when samples show no
gain.

## `UserDefaults`

Preferences include the active brand, the VIN per brand, nicknames, enabled features, notification and display settings, the electricity rate, vehicle reference overrides and the Volvo client ID. `PreferencesStore.perVehicleStores` lists every key that is keyed by VIN, with whether the vehicle or the user supplied it. The erase paths work from that list.

Home charging uses `home_charging_address_v1`, `home_charging_pairings_v1`, `home_charging_plan_records_v1`, `home_charging_grid_tariff_v1`, `home_charging_tibber_home_v1`, `home_charging_tibber_network_fee_v1` and `house_meter_v1`.

Secrets never go here. A `has_charger_credentials_<vendor>` flag records only that a login exists.

`UserDefaults.standard` is keyed on `CFBundleIdentifier`, so changing the identifier orphans every preference. `PreferencesStore.migrateLegacyDefaults()` carries values forward from the domains in `PreferencesStore.legacyDefaultsDomains`. The Keychain service and the SQLite path do not depend on the identifier.

## Clearing data

`LocalDataEraser` owns each destructive sequence. It commits the SQL before it clears the matching preferences and memory, so a failed delete leaves nothing half removed.

| Scope | Used by |
|---|---|
| `session` | Sign-out and account changes |
| `detach` | Signing out one of several cars |
| `locations` | Turning off precise location history |
| `samples` | Pruning on request |
| `compact` | Reclaiming space |
| `everything` | The two erase actions in Settings |

Sign-out and account changes also erase the history tables when `erase_history_on_sign_out` is on.

## Compatibility

A snapshot that cannot be decoded is treated as missing. The app fetches a new one.

SQLite schema changes must use explicit, `PRAGMA user_version`-gated migrations in `VehicleDatabase.runMigrations(from:)`, additive only (`ALTER TABLE ADD COLUMN`, `CREATE TABLE/INDEX IF NOT EXISTS`, in-place `UPDATE`). A migration must never `DROP` or recreate a table that can hold user history. Bump `VehicleDatabase.latestSchemaVersion` in lockstep with each new block. `DataRetentionHardeningTests.schemaMigrationPreservesExistingRows` opens a pre-`user_version` database with a row and asserts it survives the upgrade.

A column added to `createTables()` without a migration only reaches new installs, so `VehicleDatabaseSchemaParityTests` upgrades `Fixtures/legacy-database-v0.sql` and asserts the result is identical to a fresh install; it also checks every table and column the persistence layer writes, and pins the schema in `Fixtures/database-schema.txt`. `VehicleDatabaseOpenGuardTests` exercises the downgrade refusal and both quarantine paths.

## Tests

Persistence changes need tests for the behaviour they touch: expiry, the exclusions in `cacheableCopy`, location rows with the setting on and off, pruning, each erase scope, sign-out with history kept and erased, migration and schema parity, refusal of a newer store, and quarantine of a corrupt one. Use sanitized VINs, coordinates and accounts.

A change to what is stored must also update [Privacy architecture](../security/privacy.md), [Data retention](../data-retention.md) and the [privacy policy](../../PRIVACY.md).
