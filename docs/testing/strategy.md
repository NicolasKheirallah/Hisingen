# Testing Strategy

Hisingen's test suite uses Apple's **Swift Testing** framework (`@Test`, `#expect`), not XCTest. `Scripts/test.sh` builds once and runs the deterministic suite, skipping the `Live` suites.

## Layers

**Unit tests** (`Tests/HisingenTests/Unit/`, over 300 files): no network, no real Keychain access except where explicitly testing Keychain isolation itself (with per-test unique service names). Covers formatting, model/capability logic, error mapping, request construction (asserting exact wire format without sending it), and regression cases for specific past bugs.

**Fixture-based decode tests**: a subset of the unit tests (`GraphQLDecodingTests`, `VehicleCapabilityParsingTests`, `VolvoDecodingTests`) that decode real (sanitized) API response shapes from `Tests/HisingenTests/Fixtures/` rather than hand-built JSON strings, so decoding logic is tested against response shapes that actually occurred, including partial/error/edge-case variants

**Integration tests** (`Tests/HisingenTests/Integration/`, ten `Live*` files): real network calls against the live Polestar and Volvo backends. Gated by a **runtime** Swift Testing `.disabled(if:)` trait checking for required environment variables, not a compile-time flag; the files always compile, they just self-skip when credentials aren't present. `ci.yml`'s regular test step additionally passes `--skip Live` as defense-in-depth (so these suites are excluded by name, not just by their own credential gate), and they're only actually exercised via the separate `workflow_dispatch`-triggered `live-integration.yml`, or locally with real credentials. See [live integration tests](#live-integration-tests) below and [operations/ci.md](../operations/ci.md).

**UI tests**: there is no `XCUITest` target. `FeatureRenderTests`, `DesignRenderTests` and `TabRenderContractTests` render the real SwiftUI views and assert on their output, and `Scripts/verify-ui-discipline.mjs`, `verify-surface-discipline.mjs` and the contrast and localization checks gate layout rules in CI. Interaction on a real desktop is still checked by hand.

**Regression tests** (`RegressionFixTests.swift`): named after specific past bugs (update-checker URL pointing at the right fork, "available" vs. "installed" software-version semantics not being conflated, Digital Twin climate-off never misreported as ventilating/heating, service warnings surviving a transient health-fetch failure but clearing on a genuinely clean response, rain/evening-unlocked condition detection). This is where "we broke this once, don't break it again" lives.

**Widget snapshot tests** (`Tests/HisingenWidgetTests/`): a second test target importing both the app and the extension binary. The wire types have one definition (`HisingenIntents`), but the writer still lives in the app and the reader in the extension, so `WidgetSnapshotRoundTripTests` writes with one and decodes with the other, pinning the exchange end to end.

## What belongs in each layer

- **Pure logic** (formatting, model classification, merge rules, capability resolution, error mapping) → unit test, no fixture needed.
- **Anything that decodes a real API response shape** → fixture-based decode test, using a sanitized fixture rather than an inline JSON literal, so the test doubles as documentation of what a real response looks like.
- **Anything that constructs a request body/headers** → a `RequestConstructionTests`/`RemoteCommandTests`-style test asserting the exact wire format, without actually sending it.
- **Anything that can only be verified against the real backend** (does this endpoint still exist, does this scope still grant this access, does a real vehicle actually respond the way the DTOs assume) → integration test, credential-gated, opt-in and, per the project's own stated policy, **read-only unless there is an extremely strong reason otherwise**.

## Test coverage matrix

| Area | Unit | Fixture | Integration | Live |
|---|---:|---:|---:|---:|
| Polestar authentication | ✓ (`ResumePathTests`) | | | ✓ (`LivePolestarIntegrationTests`) |
| Volvo authentication | | ✓ (`token-response` fixture) | | ✓ (`LiveVolvoIntegrationTests`; see known CI issue below) |
| Vehicle discovery / model identification | ✓ | ✓ | | ✓ |
| Charging (state, formatting) | ✓ (`ChargingTransitionDetectorTests`, `RegressionFixTests`) | ✓ | | ✓ (read path only) |
| Capabilities | ✓ (`VehicleCapabilityTests`, `VehicleCrossModelTests`) | ✓ (`VehicleCapabilityParsingTests`) | | |
| Notifications | ✓ (`ChargingTransitionDetectorTests`, `RegressionFixTests` rain/evening-unlocked) | | | |
| Keychain isolation | ✓ (`KeychainCredentialStorageTests`, `KeychainMigrationTests`, `KeychainProductionGuardTests`, `VolvoKeychainIsolationTests`) | | | |
| Refresh coordination (coalescing, backoff) | ✓ (`RefreshCoordinatorTests`) | | | |
| Remote command construction and coordination | ✓ (`RemoteCommandTests`, `RequestConstructionTests`) | | | (live command execution is intentionally excluded) |
| GraphQL decoding, error handling | ✓ | ✓ (`GraphQLDecodingTests`) | | |
| Volvo REST decoding | | ✓ (`VolvoDecodingTests`, 26 tests) | | ✓ (read path only) |
| Input boundary validation | ✓ (`InputBoundaryTests`) | | | |
| Desktop widget snapshot (writer, reader, staleness) | ✓ (`WidgetSnapshotWriterTests`, `WidgetSnapshotRoundTripTests`) | | | |
| SQLite schema parity, downgrade and corruption guards | ✓ (`VehicleDatabaseSchemaParityTests`, `VehicleDatabaseOpenGuardTests`) | ✓ (`legacy-database-v0.sql`, `database-schema.txt`) | | |
| Sparkle update feed (newer and malformed appcast) | ✓ (`SparkleFeedTests`, loopback fixture server) | ✓ (`appcast-newer.xml`, `appcast-malformed.xml`) | | |
| UI rendering | ✓ (`FeatureRenderTests`, `DesignRenderTests`, `TabRenderContractTests`) | | | none; interaction is checked by hand |

## Known gaps

- **No UI-automation coverage.** Rendering is asserted, but clicks, focus order and window behaviour are verified by hand before release.
- **No Windows coverage gate.** `.github/coverage-floor.json` gates the macOS layers only; the Windows port's tests are not measured.
- **No cross-version cache-migration test**: nothing in the suite loads an old-format `VehicleStateStore` cache and asserts graceful degradation; the behavior is understood from reading the code (`try?` decode → silent cold start) but not pinned by a test. See [architecture/persistence.md](../architecture/persistence.md#cache-design-vehiclestatestore).
- **Production Keychain integration behavior** still relies primarily on the
  Security framework itself; unit tests use isolated service names and verify
  email migration plus separation between draft and committed credentials.
- **No cross-provider concurrency test** exercises Polestar and Volvo sessions running at once, since only one brand is ever active at a time in the current UI; see [architecture/technical-debt.md](../architecture/technical-debt.md).

## Schema and updater guardrails

`VehicleDatabaseSchemaParityTests` keeps three SQLite surfaces in step: a checked-in
`Fixtures/database-schema.txt` describes the app's real schema (regenerate it with
`HISINGEN_WRITE_SCHEMA_FIXTURE=1` and commit the diff), `Fixtures/legacy-database-v0.sql` is the
schema an install from before `PRAGMA user_version` has and must upgrade to exactly the
fresh-install schema, and every table and column named by an `INSERT`/`UPDATE`/`DELETE` in
`Sources/Hisingen` must exist on that upgraded store. `VehicleDatabaseOpenGuardTests` covers the
refusal of a store written by a newer build and the quarantine of damaged files.
`SparkleFeedTests` serves `Fixtures/appcast-newer.xml` and `appcast-malformed.xml` from a
loopback HTTP server to Sparkle's real updater, so the feed parser and the app's delegate
mapping are exercised without internet access.

## Live integration tests

Ten `Live*` files make real network calls. The two below are the read-only suites that CI runs. The others are probes that each need their own opt-in variable (for example `HISINGEN_ENABLE_POLESTAR_READ_PROBE=1`, or `HISINGEN_LIVE_CONTROLS=1` for the control probes that act on a real vehicle) and run only by hand. The two read-only suites are gated to stay read-only by design and by CI configuration:

- **`LivePolestarIntegrationTests.swift`**: `LivePolestarReadOnlyIntegrationTests` is the complete Polestar live suite: authenticate, discover, fetch, restore a session, and sign out. It contains no remote commands, API probing, schema introspection, or sensitive diagnostic output.
- **`LiveVolvoIntegrationTests.swift`**: `LiveVolvoReadOnlyIntegrationTests`, purely read-only (resumes a session from a pre-obtained refresh token, discovers vehicles, fetches state, verifies Keychain persistence round-trips).

**Required environment variables:**

| Test | Variables |
|---|---|
| Polestar | `HISINGEN_TEST_EMAIL`, `HISINGEN_TEST_PASSWORD`, optionally `HISINGEN_TEST_VIN` |
| Volvo | `HISINGEN_TEST_VOLVO_CLIENT_ID`, `HISINGEN_TEST_VOLVO_CLIENT_SECRET`, `HISINGEN_TEST_VOLVO_VCC_API_KEY`, `HISINGEN_TEST_VOLVO_REFRESH_TOKEN`, optionally `HISINGEN_TEST_VOLVO_VIN` |

The Volvo job's env var (`HISINGEN_TEST_VOLVO_VCC_API_KEY`) matches what `LiveVolvoIntegrationTests.swift` checks, and the workflow filters specifically to `LiveVolvoReadOnlyIntegrationTests`; so, unlike an earlier revision of this workflow, a populated secret set now actually exercises live Volvo credentials in CI rather than silently self-skipping. See [operations/ci.md](../operations/ci.md).

Neither test can wake a sleeping vehicle on its own; they read whatever state the backend currently reports, same as a normal refresh.

## The deterministic suite runs serialized

Every gate that runs the deterministic suite passes `--no-parallel`: `ci.yml`,
`release.yml`, `Scripts/ci-local.sh`, `Scripts/release.sh`, and the `Makefile`'s `test` target.
Add it to any new caller.

The suite is not parallel-safe under a small runner, because a large part of it is
schedule-sensitive by design. Tests like `RefreshCoordinatorStreamTests` and
`PopoverRefreshCoalescerTests` assert on *when* the app will do something next — a confirmation
poll 50 ms out, a coalescing window of 120 ms — and they drive real timers to get there. Those
assertions hold while the actor they share has room to run them. On a three-core GitHub runner,
hundreds of suites running at once do not leave that room: a 120 ms coalescing window has been measured taking
over 10 s to fire, twice, on two different workflows. The failure says nothing about the
coalescer and everything about the runner.

Serializing costs about twice the wall clock (roughly 28 s against 13 s on a developer Mac,
about ten minutes for the whole `build-and-test` job) and removes the whole class of noise, so a
red run means a real defect. Omitting `--no-parallel` still runs the suites in parallel, so drop
it deliberately if you want to reproduce a contention bug.

This is a property of the runner, not of the tests: if the suite moves to a larger runner, or
the timing-sensitive suites get injected clocks, re-measure before assuming serialization is
still needed.

### Shared state the suite still owns, and why

No test is skipped to hide an order dependency. (Eight render suites are opt-in image
generators gated by `HISINGEN_*_RENDERS`-style environment variables; they are skipped because
they write PNG artifacts, not to avoid a dependency.) A few suites still touch state that
outlives one test, and the reasons are recorded here instead:

- `PreferencesStore.shared` is what the panel, settings and render paths read. Inspection and
  render suites (`PanelInspectionTests`, `HomeChargingInspectionTests`,
  `DirectChargingInspectionTests`, `HouseMeterInspectionTests`, `DesignRenderTests`) read or
  temporarily set it, restoring the previous value in `defer`. They are order-independent
  because they restore, but they cannot run in parallel with another suite that changes the
  same preference. Threading a store through those views would be a production change, not a
  test cleanup.
- Keychain presence bits are a production contract in `UserDefaults.standard` (they let views
  ask "is a session saved" without a Security.framework read). `PolestarDataPortalTests` and
  `AccountConnectionModelTests` save and restore the bits they set.
- `PolestarDataPortalAPI.quotaStateStore` is a process-global test seam. Every test that seeds
  it now releases it with `defer`, including `PolestarPortalHardeningTests`, which previously
  leaked the first seeding into later tests.
- A full-fleet erase reaches the account store and therefore the Keychain. `LocalDataEraser`
  takes an injectable `clearAccounts` hook, exactly like `clearWidgetSnapshot` and
  `memoryCaches`; erase suites pass a no-op and a fresh `CarImageCache`, so none can block on
  an authorization prompt. `LocalDataEraserTests.theWholeFleetEraseClearsEveryAccount` still
  exercises the default path (on a throwaway Keychain service) so the app's real account
  clearing stays covered. `VehicleDatabaseOpenGuardTests` and the widget suites use the same
  scoped-service discipline.
- Reminder tests used to register their defaults suite in `UserDefaults.standard` and sweep it
  on the next call; they now own a UUID-scoped suite that removes itself in `deinit`.
- Swift Testing randomizes suite and test order even with `--no-parallel` and exposes no seed
  on this toolchain, so repeatability is checked by running the same command twice and
  comparing the executed set and per-test statuses rather than a fixed sequence. The two runs
  below executed different orders and both passed, which is the stronger property.

## Test framework (2026-08-22)

The suite is **Swift Testing** (`import Testing`) exclusively. The current CommandLineTools
toolchain cannot compile `import XCTest`, so new test files must use `@Test` structs with
`#expect`/`#require`. Fixture JSON files under the tests target cover provider decoding;
wire-level proto fixtures are built inline with the `Protobuf.*Field` helpers.
