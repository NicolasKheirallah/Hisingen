# Keychain

`Services/Persistence/Keychain.swift`.

## What's stored, and where

| Item | Keychain account | Service |
|---|---|---|
| Polestar account email | `polestar-email` | `io.kheirallah.hisingen` |
| Polestar password | `polestar-password` | `io.kheirallah.hisingen` |
| Polestar refresh token | `polestar-refresh-token` | `io.kheirallah.hisingen` |
| Polestar refresh token for remote commands | `polestar-command-refresh-token` | `io.kheirallah.hisingen` |
| Access token and expiry shared by the app and the command line | `polestar-oauth-session`, `polestar-command-oauth-session`, `volvo-oauth-session` (JSON) | `io.kheirallah.hisingen` |
| Your own Polestar Data Portal account ID, client ID and client secret | `polestar-dataportal-credentials` (JSON) | `io.kheirallah.hisingen` |
| Secrets of an account that is not active | `account-credentials-<account id>` (JSON) | `io.kheirallah.hisingen` |
| Volvo client secret, VCC API key, refresh token | `volvo-credentials-bundle` (one JSON blob: `{clientSecret, apiKey, sessionToken}`) | `io.kheirallah.hisingen` |
| Home Assistant long-lived access token | `home-assistant-long-lived-token` | `io.kheirallah.hisingen` |
| ENTSO-E token | `entsoe-transparency-token` | `io.kheirallah.hisingen` |
| Electricity Maps API key | `electricity-maps-api-key` | `io.kheirallah.hisingen` |
| Easee refresh token | `charger-credentials-easee` (JSON: `{username, token}`; the password is sent once to sign in and never stored) | `io.kheirallah.hisingen` |
| Phone alert destination | `phone-alert-target` (JSON: the ntfy server, topic and token, or the Home Assistant action) | `io.kheirallah.hisingen` |
| Zaptec account and password | `charger-credentials-zaptec` (JSON: `{username, password}`) | `io.kheirallah.hisingen` |
| NexBlue refresh token | `charger-credentials-nexblue` (the token alone; the password is sent once to sign in and never stored) | `io.kheirallah.hisingen` |
| Tibber access token | `charger-credentials-tibber` | `io.kheirallah.hisingen` |
| Perific access token | `charger-credentials-perific` (JSON: `{username, token, expiresAt}`; lasts a year, the password is never stored) | `io.kheirallah.hisingen` |

All items live under one `kSecAttrService` (`KeychainStore.app`). Isolation between Polestar and Volvo, and between the different Volvo secrets, is achieved by using distinct `kSecAttrAccount` values, not by using separate Keychain services. `Tests/HisingenTests/Unit/VolvoKeychainIsolationTests.swift` verifies this directly: deleting Polestar's session token leaves Volvo's untouched, and deleting Volvo's client secret leaves its API key untouched within the same bundle.

The charger and price items share one account scheme, `charger-credentials-<vendor>`, with the
vendor names `easee`, `zaptec`, `nexblue`, `tibber` and `perific`. Each write also sets a
`has_charger_credentials_<vendor>` flag in `UserDefaults`, which holds a yes or no and no secret,
so a settings screen can ask whether a login exists without reading the Keychain. The Electricity
Maps key has its own flag, `has_electricity_maps_key`. None of these items is written to a settings
archive, an export, a diagnostic log or a crash report. Signing out of a charger, disconnecting
Tibber or the house meter, removing the Electricity Maps key, or **Remove Connection and Token** on
the Home Charging settings card deletes the matching items.

A new password is tried with the vendor before it replaces a saved login. Zaptec issues no refresh
token, so its password has to be stored.

If an item cannot be deleted, the action that asked for it says so and keeps the connection, so you
can try again.

## Legacy migration

- **Easee and Perific passwords:** a password saved by an earlier version is used once more, to get
  the token that replaces it.
- **Unused portal token:** `polestar-dataportal-token`, which nothing reads any more, is deleted once.

- **Polestar password:** `Preferences.migrateLegacyPassword()`, run once at every launch before anything else, reads an old plaintext `polestar_password` `UserDefaults` key; if present and Keychain doesn't already have a password, it's moved into Keychain. The `UserDefaults` key is removed only after the Keychain read/write path succeeds; a Keychain failure retains the legacy value so migration can be retried.
- **Polestar email:** the `Preferences.email` and `PreferencesStore.email`
  getters migrate the legacy `polestar_email` `UserDefaults` value into the
  `polestar-email` Keychain account. The cleartext value is removed only after a
  successful Keychain write; new email values are never written to
  `UserDefaults`.
- **Volvo bundle:** `readVolvoBundle()` self-heals from three older single-purpose accounts (`volvo-client-secret`, `volvo-vcc-api-key`, `volvo-refresh-token`) into the current bundle format on first read, if the bundle account is empty but any legacy value exists.

## Accessibility level

Every write uses `kSecAttrAccessible: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly`.

**This is deliberate, and README.md/TERMS.md now say so.** `AfterFirstUnlockThisDeviceOnly` is weaker than `WhenUnlockedThisDeviceOnly` in one specific way: it only requires the device to have been unlocked *once since the last restart*, not that it be unlocked *at the moment of access*, so a background refresh can read these items while the screen is locked. That is precisely why it is used: a menu-bar app whose whole job is polling vehicle state on a timer cannot do that under `WhenUnlocked`, which would fail every refresh with the screen locked and force a re-authentication prompt on every wake. Both levels are `ThisDeviceOnly` (excluded from iCloud Keychain sync, never leaves the device via Apple's sync). The public-facing docs previously claimed the stricter level; they were corrected to match the code rather than the code tightened to match them.

## In-memory cache

`InMemorySecretCache` belongs to each `KeychainStore` and is guarded by an `NSLock`.
It caches successful and missing reads for 15 minutes (`KeychainStore.cacheLifetime`) and is
updated after successful saves and deletes. It is emptied when the Mac goes to sleep. An access
token a provider client is using stays in that client's memory; this cache holds only what came
from the Keychain.
A store serializes Security.framework operations so concurrent callers share the
first read instead of opening multiple authorization requests. Cache keys
combine the Keychain service and account, so isolated test services cannot
collide with production items.

## Several accounts and several processes

The active account's secrets live in the items above. Every other account keeps its own in
`account-credentials-<account id>`, and a finished switch deletes the bundle of the account that
became active, so no secret is stored twice. A switch that cannot clear the previous account's
items stops and keeps that account active. Signing out restores the next account only after the
provider client has deleted its own items. **Remove** beside an inactive account in Settings, Accounts
deletes its bundle and asks the provider to end that session.

The app and the `hisingen` command line share these items. A read, change and write of the Volvo
or data-portal bundle holds a lock file, so one process cannot undo the other's change.

A refresh token the Keychain refuses to save is kept in memory and saved again at the next
refresh, at most every 30 seconds. The retry is dropped after a sign-out or when the stored token
has changed.

## Error handling

`KeychainError.status(OSStatus)` wraps any Security-framework failure other than "item not found" (`errSecItemNotFound`, which is treated as a normal empty-read, not an error). `VehicleServiceError.map` converts any `KeychainError` into the generic `.secureStorage` case, surfaced to the user as "Hisingen couldn't update its protected Keychain session."

## What's deliberately *not* in the Keychain

- Vehicle telemetry, capability observations, and charging history: stored in the local SQLite database via `VehicleStateStore`, never Keychain (they aren't credentials).
- The Volvo Client ID: a public OAuth client identifier, stored in `Preferences`/`UserDefaults`.
- Anything shared between the two brands: there is no cross-brand Keychain item; see [architecture/providers.md](../architecture/providers.md).

## Which keychain holds the items

macOS lets an app use the data protection keychain only when it is signed with a
`keychain-access-groups` entitlement that an embedded provisioning profile allows. In that keychain
only code from the same team with the same bundle identifier can read an item, and the accessibility
class above applies. An app signed without a profile keeps its items in the login keychain, where
each item has an access list instead and the accessibility class has no effect.

The build adds the entitlement when `PROVISIONING_PROFILE` is set
(see [releases.md](../operations/releases.md#data-protection-keychain)). The first read or save of each
item then moves it. Going back to a build without the profile hides the moved items, and you have to
sign in again. The fallback is logged once per launch, and a diagnostic export states it under
`credentialStorage`.

## Updates and authorization prompts

Package and install the `.app` with the same Developer ID identity on each update.
The standalone SwiftPM binary is ad-hoc signed and must not replace the signed app.
An ad-hoc binary's identity is its code hash, which changes on every rebuild, and an item
it writes can come back with a partition list (`apple:`) that the signed app is not in, so the
signed app is then asked for the login password. `make run` signs the debug binary with the
app's identifier and team (`Scripts/run-signed.sh`), which gives it the same designated
requirement. If an item was already written that way, reset its partition list once with
`security set-generic-password-partition-list -S "teamid:<TEAM>" -s io.kheirallah.hisingen -k <login password> ~/Library/Keychains/login.keychain-db`.
`save` skips a write when the Keychain still holds the same value. The cache alone never decides.
Switching from a self-signed development build can require one-time authorization
for existing legacy items; signing cannot bypass the user's Keychain access controls.

Data-protection access falls back to the legacy Keychain only when the item is
missing or that storage is unavailable. Cancellation and access denial are errors,
not missing credentials. Migration deletes the legacy item only after a write to
data-protection storage itself succeeds, never after a fallback legacy write.
A save to data-protection storage also deletes the login keychain copy of the item.
Session restoration reads only the refresh token on the successful resume path;
password and email reads are deferred until password authentication is needed.
A Keychain denial does not trigger password fallback.
