# Maintainer runbooks

How to diagnose reported problems. [Help](../help.md) is the version for users.

## Start with a diagnostic report

Ask for a report from **Settings → SQLite Storage & Data → Export Diagnostic Logs**. It is one JSON file:

| Section | Content |
|---|---|
| `meta` | App, macOS and hardware versions, locale and time zone |
| `refreshDiagnostics` | Refresh state, live stream figures and commands waiting for confirmation |
| `apiRequests` | Requests from the last 24 hours, grouped by car |
| `apiRequestPartitions` | Number of requests and time range for each group |
| `unifiedLog` | Hisingen's own log entries from the last 24 hours |
| `commandAudit` | Recent remote commands and results |
| `databaseStats` | Database size and row counts |
| `polestarVDMS` | Present only while that source is in backoff |

VINs, identifiers and credentials are redacted before the file is written. Group names are hashes, so ask the user which car is which in the app's log inspector. The group `legacy` holds requests that cannot be linked to a car.

Read `refreshDiagnostics.refreshAttempts` first, to see whether refresh has ever worked. Then read `lastError`, and match the time of a failed request to the log. See [Logging](../architecture/logging.md).

If the report cannot be exported, ask for the output of:

```bash
log show --predicate 'subsystem == "io.kheirallah.hisingen"' --last 24h
```

## User problems

### Sign-in fails

- **Polestar:** `.invalidCredentials` means that Polestar rejected the email or password. `.callbackRejected` means that Hisingen could not follow the sign-in page, or that `state` did not match. If several users report the second, see [Polestar changes sign-in](#polestar-changes-sign-in).
- **Volvo:** find out whether the browser returned to Hisingen. If it did not, the authorization request failed. If it did, read `error` and `error_description` in the callback.
- An incorrect system clock affects token expiry for both.

### The app asks for sign-in again

The provider rejected the refresh token, for example because the password changed, access was withdrawn or the token expired. The user must sign in again. If it happens within hours of signing in, check the token refresh in `TokenLifecycle`.

### A car is missing

- **Polestar:** check whether both discovery sources returned an empty list. See [Vehicle discovery](../api/polestar.md#vehicle-discovery). A secondary driver's account may have no list, and the user can then enter the VIN in Settings.
- **Volvo:** with a custom application, confirm that the Connected Vehicle product is added in the developer portal.

### Readings are old

Compare `vehicleReportedAt` with `fetchedAt`. If the fetch is recent and the report is old, the car is asleep and nothing is wrong. See [Freshness](../architecture/data-flow.md#freshness).

If the fetch is old too, check `nextRefresh`, `lastError`, `networkAvailable` and `rateLimitedUntil`. If `refreshInProgress` stays true, a request may not be timing out. Relaunching clears the state in memory.

### One reading or control disappeared

Look at `unavailableFeatures` and `dataWarnings`. An optional request that failed waits between five minutes and six hours before it is tried again. See [Caching and backoff](../architecture/capabilities.md#caching-and-backoff). Also check that the feature is on, because values for a disabled feature are not kept.

A control can disappear when an observation is older than six hours and the model table gives a more careful answer. A refresh normally restores it. The Car tab shows the reason a provider gave.

### Too many requests (HTTP 429)

Refresh pauses until the time in `Retry-After`, or follows the normal [backoff](../architecture/refresh-system.md#retry--backoff). If it happens often in normal use, look for duplicate requests in `apiRequests` and check [coalescing](../architecture/refresh-system.md#coalescing).

### A home charger, Tibber or the house meter stops updating

The Home Charging card in Settings gives the state. Common causes are a rejected token, a vendor's rate limit (Easee allows 10 session requests an hour), a changed Home Assistant address or a missing local network permission. See [Troubleshooting](../home-charging.md#troubleshooting) in the user guide. If the vendor changed its API, fix the provider in `Services/HomeCharging/Direct/`.

### Keychain errors

`KeychainError` contains the `OSStatus`. In a development build, a changed signature is the usual cause. See [Signing](../development/getting-started.md#signing). In a signed release, treat it as a bug.

### Launch at login does not work

Check `SMAppService.mainApp.status`. `.requiresApproval` means that the user must allow Hisingen under **System Settings → General → Login Items**. It works only in an app bundle.

### The global shortcut does not work

It needs Accessibility permission, under **System Settings → Privacy & Security → Accessibility**. A build with a new signature loses the permission. Hisingen checks again when it becomes active, so a relaunch is not needed.

### Questions with an expected answer

| Report | Explanation |
|---|---|
| Tyre pressure is missing | Some cars report only a warning level. See the [capability matrix](../domain/capability-matrix.md). |
| Text is hidden behind bars | Screenshot Privacy Mode is on, under Settings → Privacy & Data |
| Imported settings contain no account or car | Settings archives leave out credentials, VINs, nicknames and history |
| The floating charging panel does not appear | It must be turned on under Settings → Menu Bar & Panel, and the car must be charging |
| The parked address is unavailable | Apple returned no address. The coordinates are still shown. |
| Database maintenance failed | Settings shows the SQLite error. Check that Hisingen can write to Application Support, then try **Compact history file** before removing old readings. |

## Provider changes

### Polestar changes sign-in

The password sign-in reads Polestar's login page, so a new page can break it. The embedded browser sign-in is the workaround for users.

1. Reproduce the failure and save the new page as a fixture, without personal data.
2. Update `extractResumePath` in `PolestarAPI.swift`. Keep the existing patterns.
3. Add a test to `ResumePathTests.swift`.
4. If Polestar added a step, compare it with the current website before you implement it.

### Volvo changes sign-in

Check developer.volvocars.com for announcements, then compare the authorization and token requests with `VolvoAPI.swift` and `VolvoIdentityProvider.swift`.

### A response format changes

A decoding failure in an optional field makes the field disappear without a visible error, so a user report is often the first sign. Save a sanitized response, update the fixture and DTO, and add a test if the field had none.

- **GraphQL:** an error that names a field arrives together with partial data. Change the query and the DTO together.
- **gRPC:** a renumbered field gives an implausible value and no error, because the messages have no published schema. List all fields of a response with `Protobuf.fields` and compare them with the parser.

### One Polestar service fails

| Failing | Likely cause |
|---|---|
| Exterior, health, software and location, while battery works | C3 discovery (`cnepmob.volvocars.com`) or the C3 host |
| Charge target, current limit and schedules only | The PCCS host (`api.pccs-prod.plstr.io`) |
| Everything | Sign-in or the account |

A gRPC status 16 with the message `Access denied` means that this client may not use the service. It does not mean that the session has expired. Confirm that other calls with the same token succeeded in the same refresh. See [Errors and rate limits](../api/errors-and-rate-limits.md#grpc-status-mapping-polestar-only).

### A new model appears

Add it to `VehicleModelFamily` with `.backendDependent` defaults and let the provider's answers decide. Do not check for the model anywhere else. See the [capability matrix](../domain/capability-matrix.md#changing-the-table).

## Build and release

### CI fails

Run `make doctor` and `make ci` locally. Common causes are a new runner image, an isolation error in Swift 6, or a check of the bundle's signature or `Info.plist`. See [Continuous integration](ci.md).

### Notarization fails

Read Apple's log with `xcrun notarytool log <submission-id>`. Look for a nested binary without a valid signature or the hardened runtime, or a certificate other than Developer ID Application. Temporary errors are retried automatically.

### A release stops

A version that does not match its tag and an unclean working tree stop the process at the start. For later stages, use **Re-run failed jobs** so that finished artifacts are reused. See [Retrying failures](releases.md#retrying-failures).
