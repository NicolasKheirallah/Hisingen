# Data retention

How long Hisingen keeps each kind of data on your Mac, and what removes it. The [privacy policy](../PRIVACY.md) is the user-facing summary. [Privacy architecture](security/privacy.md) covers what leaves the Mac, and [Persistence](architecture/persistence.md) describes the storage code.

Polestar, Volvo Cars, Apple and the other services Hisingen contacts have their own retention policies.

## Storage locations

| Storage | Used for |
|---|---|
| macOS Keychain | Passwords, tokens and API keys. See [Keychain](security/keychain.md) |
| SQLite: `~/Library/Application Support/Hisingen/hisingen.sqlite3`, with `-wal` and `-shm` files | Vehicle state and history |
| `~/Library/Application Support/Hisingen/api-diagnostics.json` and `api-diagnostics.journal` | Redacted log of recent requests |
| `~/Library/Caches/Hisingen/` | House-meter hours and ENTSO-E prices |
| `~/Library/Application Support/Hisingen/Receipts/` | Receipts you attached to charging sessions, in one folder per vehicle named by a digest |
| `UserDefaults` | Preferences, home charging configuration and Log setup |
| Memory | Addresses, provider capability results and short-lived request state |

## Retention periods

| Data | Storage | Kept for |
|---|---|---|
| Last known vehicle state | SQLite | 7 days |
| Charging transition baseline | SQLite | 7 days |
| Command receipts | SQLite | All pending receipts and the five most recent finished ones per vehicle |
| Charging samples | SQLite | 90 days by default; 30, 180 or 365 by choice |
| Historical telemetry | SQLite | The same selected period |
| Battery level, charger power and other metric readings | SQLite | The same selected period |
| Charging sessions and their notes | SQLite | 730 days, then monthly totals only |
| Monthly totals of distance, charging energy, cost and session count | SQLite | Until history is erased. They hold no positions, times or place names |
| Observed changes, connectivity and cabin climate | SQLite | 180 days |
| Remote-command audit | SQLite | 180 days |
| Air quality, tyre pressure and cleared warnings | SQLite | 365 days. An active warning is kept |
| Trip purpose tags and details | SQLite | 365 days after the last change. Trips you enter by hand, and what you wrote about them, do not expire |
| Battery-health estimates | SQLite | 3,650 days |
| Due dates and trip extras (tolls, congestion, parking) | SQLite | Until you delete them or erase history |
| Fuel fill-ups and maintenance entries | SQLite | Until you delete them or erase history |
| Vehicle images | SQLite | 120 days, and at most 24 |
| Swedish spot prices | SQLite | Replaced on each fetch, about two days per zone |
| House-meter hours and ENTSO-E prices | `~/Library/Caches/Hisingen/` (`0600`) | Up to 64 days of hourly house use. macOS can remove the cache sooner |
| Request log | `api-diagnostics.json` and `api-diagnostics.journal` | 24 hours, with a limit of 10,000 rows and 8 MB per vehicle and 30,000 rows and 32 MB in total |
| Credentials | Keychain | Until you sign out, disconnect, replace or erase them |
| Receipts on charging sessions | `~/Library/Application Support/Hisingen/Receipts/` (`0600`) | Until you remove them, delete the session or erase the vehicle's data. They outlive a session that expires |
| Log setup per vehicle: budget, lease, petrol and plan figures, trip rules, named places with their coordinates, tolls | `UserDefaults` | Until you change them or erase the vehicle's data. Clearing saved locations removes the named places |
| Preferences | `UserDefaults` | Until you change or reset them |
| Addresses from reverse geocoding | Memory | Until Hisingen quits. Addresses looked up in the Mileage Log are stored with their trips |
| Exports and backups | A location you choose | Until you delete them |

### When cleanup runs

`HistoryRetention` checks at launch and every six hours while the app runs, and prunes at most once a week. A row can therefore outlive its period by about a week, or longer if Hisingen is not running. **Prune Samples** in **Settings → Privacy & Data** runs at once.

Before telemetry is deleted, its distance is added to the total for its month. Before a charging session is deleted, its energy and cost are added. Each happens in the same transaction as the deletion, so a failed prune keeps the rows and counts nothing twice.

An expired vehicle state is discarded when Hisingen next reads it, and expired baselines are removed at launch.

## What is off by default

### Charging history

Charging sessions, samples and metric readings are recorded only when **Store charging history** is on (`store_charging_history`).

### Location

Coordinates are stored only when **Store precise location history** is on (`persist_location_history`). Hisingen then writes them to historical telemetry, and stores the name of a saved charge location or coordinates rounded to four decimals with each charging session. Pruning samples does not remove a session's location.

Turning the setting off clears the stored coordinates and charging locations for the selected vehicle. The last known vehicle state never contains the live position.

## Records in more detail

- **Charging sessions** contain the times, battery levels, energy, power, coverage, completion reason, tariff, currency and estimated cost. A session that never gained charge is marked abandoned and hidden.
- **Charging plan records** contain the windows, target, deadline, device and result of each plan that Auto-Start ran. They are stored only while **Store charging history** is on and are kept as long as charging sessions.
- **Charging samples** contain battery level, power, voltage and current. They have no coordinates.
- **Historical telemetry** contains the odometer, trip meters, consumption, outside temperature and, if enabled, coordinates. Repeated readings of a parked car are skipped, apart from one that marks where a trip ended. Trips in Log are worked out from these rows when shown.
- **Battery-health estimates** are calculated on the Mac and are not readings from the vehicle's battery-management system. New rows are marked `calculated-v2`; rows from the older method are marked `legacy-estimate`.
- **The remote-command audit** contains the VIN, command, result, time, duration and any error.
- **Weather** can be part of the last known vehicle state. A position fetched only for weather is not stored.

## Home charging and electricity services

| Data | Storage | Removed when |
|---|---|---|
| Measurements from a charger, whether read live or imported | The same `charging_sessions` row as the car's own record | It follows the rules for charging sessions |
| Pairings, plans, the grid tariff, the Tibber home, its network fee and the chosen house meter | `UserDefaults` | You unpair the charger or disconnect the service |
| Receipt files you attach to charging sessions | History database, included in full database backups | You remove them, the session ages out, or you erase the car or all data |
| Tokens, and the Zaptec account and password | Keychain | You sign out of or disconnect the service |
| House-meter hours | `~/Library/Caches/Hisingen/` | You change or disconnect the meter, or erase all data |

Unpairing a charger or disconnecting a service keeps sessions that were already recorded. Erasing local history removes them.

**Remove Connection and Token**, under **Settings → Connections → Home Charging**, removes the pairings, plans, Home Assistant connection, direct charger logins, Tibber connection, grid tariff and house meter. The Electricity Maps token has its own remove button.

Spot prices are public market data. Erase, prune and backup operations leave them out.

## Sign-out

Signing out removes the account's credentials, vehicle state, charging baselines and command receipts.

It keeps the history tables unless **Settings → Privacy & Data → Erase local history on sign out** is on (`erase_history_on_sign_out`, off by default). An accidental sign-out or a refused Keychain prompt therefore does not discard months of data.

If the account has other cars, signing out one car keeps the session. Hisingen hides that VIN and clears its vehicle state, receipts, baseline and planner state. It keeps the nickname, theme and other choices you made, so **Bring Back** restores the car as it was. Hidden VINs and the account's known VINs are stored in `UserDefaults` (`detached_vehicles_v1`, `polestar_known_vins_v1`, `volvo_known_vins_v1`) until the whole account signs out.

When the configured account changes, Hisingen clears the vehicle state so that one account's readings are not shown for another. History follows the same setting as sign-out.

## Erase

**Erase This Vehicle's Local Data** removes one VIN's rows from every history table, with its images, attached receipts, Log setup and request log. **Erase All Local Vehicle Data** does so for every vehicle, and also removes saved accounts and home charging credentials. Both ask for confirmation and wait for the database transaction before they report success.

If the Keychain refuses a deletion, Hisingen reports it. The vehicle data has already been removed at that point, and you can run the erase again.

## Exports and backups

Before either erase, the confirmation lists the affected cars, the stored history, the recovery copies beside the database, the weekly backups that are kept, and reminds you that exported files and Time Machine or disk snapshots are outside Hisingen's control.

Erasing data in Hisingen does not touch copies outside it, including Time Machine backups, APFS snapshots and disk images.

Monthly reports saved to a folder you chose also stay there.

**History exports** can contain VINs, times, charging history and, if enabled, locations. **Settings archives** contain only appearance, feature, update, tariff and notification preferences.

**Database backups** (`.sqlite`) are complete copies of the vehicle database, including any saved locations. Hisingen creates them with mode `0600`. By default they are neither encrypted nor signed. With **Encrypt Backups** on, weekly copies and manual exports are `.hisbackup` archives (AES-GCM, key derived from your passphrase with PBKDF2), which open on any Mac with that passphrase. The passphrase is kept in the Keychain and cannot be recovered. A plain copy made earlier stays readable until you convert or delete it. Automatic Backup keeps the last four weekly copies and one a month for a year.

**Restoring** a backup replaces the history tables, after a preview of its schema version, cars, rows and date range beside what this Mac holds. Cancelling the preview changes nothing. **Check a Backup** restores a copy into a temporary database, reads sample records back and removes the temporary files; the date of the last successful check is kept apart from the backup date. Hisingen first writes the current database to `hisingen.sqlite3.pre-restore-<version>.bak` beside the live file and refuses to continue if it cannot. Custom themes, images, spot prices and provider backoff state are carried over from the current database. [Database backup and restore](security/privacy.md#database-backup-and-restore) covers what the restore checks.

Do not commit any of these files, attach them to a public issue or include them in a release:

- `hisingen.sqlite3`, `hisingen.sqlite3-wal` and `hisingen.sqlite3-shm`
- `hisingen.sqlite3.pre-v*.bak` and `hisingen.sqlite3.pre-restore-*.bak`
- `hisingen.sqlite3.corrupt-*`
- exported `.sqlite` backups

## For contributors

Update this document in the same change when you alter a retention period, a stored field, location handling, sign-out, erase, export or credential storage. Persistence tests should cover expiry, pruning, the two erase scopes, sign-out with the history setting on and off, and row preservation across a schema migration.
