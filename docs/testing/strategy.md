# Testing strategy

Tests use Swift Testing (`@Test`, `#expect`). Do not add XCTest cases. The normal run needs no account, no network and no credentials.

| Layer | Location | Scope |
|---|---|---|
| Unit | `Tests/HisingenTests/Unit/` | Domain logic, requests, coordination, storage and rendering |
| Fixtures | `Tests/HisingenTests/Fixtures/` | Sanitized provider responses, database schemas and update feeds |
| Widget | `Tests/HisingenWidgetTests/` | The app writes a snapshot and the widget reads it |
| Live | `Tests/HisingenTests/Integration/` | Real services. Opt-in only. |
| Home Assistant | `home-assistant/` | Python tests for the component |

The Windows app has its own tests. See [Windows verification](../windows/TEST-STRATEGY.md).

## Running tests

```bash
sh Scripts/build-lane.sh run --wait 1800 -- env HISINGEN_BUILD_CONFIGURATION=fixture sh Scripts/test.sh --skip Live --no-parallel
```

Add `--filter <suite>` to run one suite. `make test` uses the same selection.

## Which test to write

| Change | Test |
|---|---|
| Calculation, formatting, merging or capability rule | Unit test |
| Decoding a response | Decode test with a sanitized fixture, not an inline JSON string |
| Request body or headers | Compare the exact request without sending it |
| Coordination, retries or timing | Unit test with a mock provider and an injected clock |
| SQLite schema | The schema tests below |
| A fixed bug | A test that fails without the fix |
| Behaviour of a real service | Opt-in live test that only reads |

Sanitize a response before its first commit. Fixtures must not contain a real VIN, token, address, coordinate or account.

## Areas covered

| Area | Suites to start with |
|---|---|
| Charging transitions | `ChargingTransitionDetectorTests` |
| Capabilities | `VehicleCapabilityTests`, `VehicleCrossModelTests`, `VehicleCapabilityParsingTests` |
| Refresh and streaming | `RefreshCoordinatorTests`, `RefreshCoordinatorStreamTests`, `StreamPolicyTests` |
| Remote commands | `RemoteCommandTests`, `RequestConstructionTests` |
| Polestar | `GraphQLDecodingTests`, `ResumePathTests` |
| Volvo | `VolvoDecodingTests`, `VolvoEndpointFixtureTests` |
| Keychain | `KeychainCredentialStorageTests`, `KeychainMigrationTests`, `VolvoKeychainIsolationTests` |
| Interface | `FeatureRenderTests`, `DesignRenderTests`, `TabRenderContractTests` |
| Updates | `SparkleFeedTests` |

### Database schema

`VehicleDatabaseSchemaParityTests` compares the schema with `Fixtures/database-schema.txt`. After an intended change, regenerate the file with `HISINGEN_WRITE_SCHEMA_FIXTURE=1` and commit the difference. `Fixtures/legacy-database-v0.sql` is an old schema that must upgrade to exactly the current one. `VehicleDatabaseOpenGuardTests` checks that a database from a newer version is refused and that a damaged one is set aside.

### Updates

`SparkleFeedTests` gives Sparkle a newer and a malformed feed from a local server, without internet access.

## Not covered

- Clicks, focus order and window behaviour are checked by hand before a release. There is no `XCUITest` target.
- The coverage floor in `.github/coverage-floor.json` applies to macOS only.
- Keychain tests use separate service names, so the behaviour of the production Keychain is not tested automatically.
- No test runs Polestar and Volvo sessions at the same time.

## Why the suite runs serially

Always pass `--no-parallel`. Some suites check when the app does something, for example a refresh 50 ms later, and use real timers. On a small CI runner with hundreds of suites in parallel, a 120 ms wait has taken more than 10 seconds and failed for that reason alone.

Several suites also use shared state:

- Views read `PreferencesStore.shared`. A suite that changes it must restore the old value in `defer`.
- Keychain presence flags are in `UserDefaults.standard`. Save and restore them too.
- `PolestarDataPortalAPI.quotaStateStore` is global in the process. Release it in `defer`.
- Tests that erase data pass their own `clearAccounts` and image cache, so that they never touch the real Keychain.

Swift Testing runs suites in random order, so a test must not depend on another.

Some render suites write images and run only when a `HISINGEN_*_RENDERS` variable is set.

## Live integration tests

Live suites are named `Live*` and skip themselves without their variables. CI also excludes them by name.

| Suite | Variables |
|---|---|
| `LivePolestarReadOnlyIntegrationTests` | `HISINGEN_TEST_EMAIL`, `HISINGEN_TEST_PASSWORD`, optional `HISINGEN_TEST_VIN` |
| `LiveVolvoReadOnlyIntegrationTests` | `HISINGEN_TEST_VOLVO_CLIENT_ID`, `HISINGEN_TEST_VOLVO_CLIENT_SECRET`, `HISINGEN_TEST_VOLVO_VCC_API_KEY`, `HISINGEN_TEST_VOLVO_REFRESH_TOKEN`, optional `HISINGEN_TEST_VOLVO_VIN` |

Both only read, and the [live integration workflow](../operations/releases.md#live-integration) can run them. They do not wake a sleeping car.

The other live suites are diagnostic and each has its own variable. `HISINGEN_LIVE_CONTROLS=1` sends commands to a real car. Use it only with your own car, when you can see that it is safe.

Checks for home chargers are done by hand. See [Home charging checks](home-charging-checks.md).
