# Component Map

The architecturally significant pieces, one per section. Each states what it owns, how it's isolated, and how it fails. File-level detail (every SwiftUI view, every DTO) is deliberately left out; read the source for that.

## AppDelegate (`App/AppDelegate.swift`)

**Purpose:** app shell: the only `NSApplicationDelegate`, owns the single instances of everything else.

**Responsibilities:** installs the menu bar, migrates the legacy plaintext password, constructs `StatusItemController`/`RefreshCoordinator`/`Notifier`/`UpdateService`/`RemoteActionAuthorizer`, wires every callback between them, resumes a stored session at launch, handles brand switching (`switchActiveBrand`), dispatches remote commands, handles the `hisingen://` URL callback.

**Main types:** `AppDelegate`.

**Dependencies:** `PolestarAPI`, `VolvoAPI`, `RefreshCoordinator`, `StatusItemController`, `Notifier`, `UpdateService`, `RemoteActionAuthorizer`, `VolvoSignInPresenter`, `Preferences`, `Keychain`.

**State it owns:** `latest: VehicleState?`, `lastError`, `sessionValid`, `lastDiagnostics`, `remoteCommandInProgress`, and which `VehicleProviding` (`activeProvider`) is currently active.

**Isolation:** `@MainActor` class.

**Inputs:** OS lifecycle callbacks, `RefreshCoordinator` callbacks, UI closures from `StatusItemController`.

**Outputs:** calls `statusController.render(...)` to push state into the UI; issues remote commands to `activeProvider`.

**Failure modes:** a provider throwing `requiresAuthentication` flips `sessionValid = false` and (if the Notifications feature is on) triggers an auth-required local notification. Remote command failures surface as an `NSAlert`, never crash the app.

## RefreshCoordinator (`Services/Refresh/RefreshCoordinator.swift`)

Owns the entire polling lifecycle for one `VehicleProviding` instance. See [refresh-system.md](refresh-system.md) for the full write-up; summary here:

**Purpose:** prevent timer, manual, wake, and network-recovery refreshes from racing each other or hammering the backend, and turn provider errors into UI-facing diagnostics.

**Main types:** `RefreshCoordinator`, `RefreshCoordinatorEvent`, `RefreshPolicy`, `DiagnosticsSnapshot`, `Trigger`.

**State it owns:** in-flight `Task`, a `generation` counter, `failureCount`, `rateLimitedUntil`, `sleeping`, `networkAvailable`, the `NWPathMonitor`, and the last known `VehicleState`/`[CarSummary]`.

**Isolation:** `@MainActor` class. Its `NWPathMonitor` callback runs on a private `DispatchQueue` and hops back via `Task { @MainActor in ... }` before touching any state.

**Failure modes:** every failure is classified via `VehicleServiceError.isTransient`/`.requiresAuthentication` and either retried with backoff or surfaced through `onEvent(.failed(...))`.

**Relevant tests:** `Tests/HisingenTests/Unit/RefreshCoordinatorTests.swift`, `ChargingTransitionDetectorTests.swift` (shares the backoff-formula tests).

## PolestarAPI (`Services/API/PolestarAPI.swift`) + PolestarGRPC*

**Purpose:** the `VehicleProviding` conformance for Polestar. Owns OIDC login, GraphQL calls, and dispatches to a hand-rolled gRPC client for everything GraphQL doesn't cover.

**Main types:** `actor PolestarAPI`, `PolestarAuthorizationFlow`, `actor PolestarGRPC`, `PolestarGRPCCapabilities` (extension), `PolestarGRPCRemote` (extension), `PolestarError`.

**State it owns:** access/refresh token and expiry (in-memory only: only the refresh token is persisted), two independent PKCE flow states, `cars`, per-VIN capability cache and backoff tables, the discovered C3 gRPC host, an ephemeral `URLSession` (recreated on `resetSession()`). `PolestarAuthorizationFlow` keeps each verifier, state, start time, progress flag, and invalidation generation atomic.

**Isolation:** `actor`. Token refresh and C3 host discovery both use the "single stored `Task`, everyone awaits it" pattern to prevent duplicate concurrent requests.

**Failure modes:** see [api/polestar.md](../api/polestar.md#error-handling) and [architecture/capabilities.md](capabilities.md); a failed optional-capability fetch degrades that one field, not the whole refresh.

**Relevant tests:** `GraphQLDecodingTests`, `VehicleCapabilityParsingTests`, `RequestConstructionTests`, `ResumePathTests`, `RemoteCommandTests`, plus `Integration/LivePolestarIntegrationTests.swift` (credential-gated, opt-in).

## HTTPExchange (`Services/API/HTTPExchange.swift`)

**Purpose:** the buffered HTTP boundary shared by both providers. One non-replaying operation
enforces response-size limits, requires an HTTP response, maps transport errors into the provider
error vocabulary, and records a redacted diagnostic result. Streaming gRPC keeps its dedicated
byte-stream path because buffering would change cancellation and delivery semantics.

## VolvoAPI (`Services/API/VolvoAPI.swift`)

**Purpose:** the `VehicleProviding` conformance for Volvo. Owns OAuth2 PKCE login against Volvo ID and all REST calls to Volvo's Connected Vehicle / Energy / Location APIs.

**Main types:** `actor VolvoAPI`, `VolvoError`, DTOs in `VolvoModels.swift`.

**State it owns:** access/refresh token and expiry, `cars`, per-VIN vehicle-details/capability caches, per-endpoint backoff table, `remoteCommandsInFlight`.

**Isolation:** `actor`. Same single-stored-`Task` refresh-coalescing pattern as `PolestarAPI`.

**Failure modes:** see [api/volvo.md](../api/volvo.md#error-handling).

**Relevant tests:** `VolvoDecodingTests`, `VolvoModelIdentificationTests`, `VolvoKeychainIsolationTests`, plus `Integration/LiveVolvoIntegrationTests.swift` (credential-gated, opt-in).

## VehicleProviding (`Services/API/VehicleProviding.swift`)

**Purpose:** the read/session seam. It extends the smaller `RemoteCommandExecuting` seam so refresh consumers need not depend on every provider operation. `ProviderCommandCatalog` is the single provider-implementation map used by both UI gating and dispatch. See [providers.md](providers.md).

## Domain model (`Domain/*.swift`)

`Domain/` builds as the SwiftPM target `HisingenDomain`, on top of `HisingenSupport` (`Support/`). Neither can import `Services/`, the provider DTOs or UI; see [ADR 0014](../adr/0014-compiler-enforced-module-layers.md) and the module layers in [repository-layout.md](../development/repository-layout.md#module-layers).

**Purpose:** the shared vocabulary: `VehicleState`, `VehicleCapabilityProfile`/`VehicleProbedCapabilities`, `RemoteCommand`, `AppFeature`, `VehicleModelFamily`.

**Main types:** see [domain/vehicle.md](../domain/vehicle.md) for the full model.

**State it owns:** none: these are value types (`struct`/`enum`), all `Sendable`, `Codable`. `VehicleState.mergingLastKnown(from:features:)` is the one non-trivial piece of behavior living here; see [data-flow.md](data-flow.md).

## Notifier + ChargingTransitionDetector (`Services/Notifications/*.swift`)

**Purpose:** turn consecutive `VehicleState` snapshots into local notifications, without spamming the same event twice.

**Main types:** `Notifier` (`@MainActor`, `UNUserNotificationCenterDelegate`), `ChargingTransitionDetector` (stateless `struct`), `ChargingBaseline` (persisted state).

**State it owns:** `Notifier` owns `previousStateByVIN`, notification-permission status, and an "auth notice already posted" flag. `ChargingTransitionDetector` owns nothing: it's a pure function from `(previous baseline, current state) → (events, new baseline)`.

**Isolation:** `Notifier` is `@MainActor`. `ChargingTransitionDetector` needs no isolation: it's a value type.

**Failure modes:** disabled entirely when not running as a real `.app` bundle (`swift test`/CLI), so the test suite never posts real notifications.

**Relevant tests:** `ChargingTransitionDetectorTests`, `RegressionFixTests` (rain/evening-unlocked conditions).

See [domain/notifications.md](../domain/notifications.md).

## Persistence trio (`Services/Persistence/*.swift`)

**Keychain.swift**: `KeychainStore` (value type) + `InMemorySecretCache` (the one manual-lock singleton in the codebase). Stores Polestar's email/password/refresh-token and Volvo's client-secret/API-key/refresh-token in purpose-specific Keychain accounts.

**Preferences.swift**: `@MainActor enum Preferences`, a typed façade over `UserDefaults` for every non-secret setting (VIN, nicknames, feature selection, notification toggles, theme, etc.).

**VehicleStateStore.swift**: snapshot-cache entry point. It delegates each fresh snapshot to `VehicleHistoryRecorder`, whose `record(_:)` operation owns the complete activity, telemetry, charging, air-quality, connectivity, climate, and battery-health persistence workflow. SQLite remains authoritative and schema-compatible; the `UserDefaults` snapshot is migration-only.

See [persistence.md](persistence.md) and [security/keychain.md](../security/keychain.md).

## RemoteActionAuthorizer + VolvoSignInPresenter (`Services/Security/*.swift`)

**RemoteActionAuthorizer**: `@MainActor` class. Shows an `NSAlert` confirmation for every remote command, and additionally requires `LAContext.evaluatePolicy(.deviceOwnerAuthentication)` (Touch ID or Mac password) for `.securitySensitive`/`.destructive`-risk commands.

**VolvoSignInPresenter**: `@MainActor` class. Drives Volvo's OAuth flow through the system browser (`NSWorkspace.shared.open`, not `ASWebAuthenticationSession`) and resumes a suspended continuation when the `hisingen://` callback URL arrives.

See [api/authentication.md](../api/authentication.md).

## ReverseGeocoder (`Services/Location/ReverseGeocoder.swift`)

**Purpose:** turn vehicle coordinates into a street address using Apple's `CLGeocoder`, with an in-memory-only cache.

**Isolation:** true Swift `actor`: the one component in the codebase with no `@MainActor`/manual-lock caveat.

## UpdateService (`Services/Updates/UpdateService.swift`)

**Purpose:** expose Sparkle's signed, native macOS updater to the menu-bar application without reimplementing appcast parsing, archive verification, installation, or relaunching.

**Isolation:** `@MainActor` class. Sparkle owns its update-session serialization; `UpdateService` only maps state into the menu UI and writes secret-free unified logs. See [updater-architecture.md](../updater-architecture.md).

## UI (`UI/*.swift`)

**Purpose:** render `VehicleState`/`VehicleCapabilityProfile` and turn user actions into closures back up to `AppDelegate`.

**Main types:** `StatusItemController` (AppKit: `NSStatusItem`, `NSPopover`, global hotkeys, context menu), `HisingenContentView` (SwiftUI root), `VehicleTabView`, `ControlsTabView`, `SettingsView`, `AccountCredentialsForm`, `WelcomeSignInView`, `HisingenTheme` (design system).

**Isolation:** everything is declared `@MainActor`; there is no cross-actor hop between AppKit and SwiftUI in this app. `StatusItemController` constructs one `PopoverRootView` per panel session and pushes later state through `PopoverViewModel`, avoiding `NSHostingController.rootView` replacement on telemetry refreshes.

See [runtime.md](runtime.md#ui-bridging) for the exact bridging mechanism.

## Added 2026-08-22

- **`Services/Integration/SpotlightIndexer`**: publishes the active vehicle snapshot to the
  local CoreSpotlight index (no VIN in the index; wiped on sign-out).
- **`UI/ChargingMiniPanel`** (`ChargingMiniPanelController`): borderless non-activating
  NSPanel shown while charging; position autosaved; driven from `AppDelegate`'s state handler.
- **`Domain/HistoryInsights`**: pure computations behind the History dashboard: charge curves
  (incl. voltage/current), 10–80 % timing, idle tail, loss/tariff estimates, seasonal split,
  monthly mileage, battery slope/projection, command statistics, data coverage, filter-life
  and cost-per-km estimates, service projection, anomaly detection.
- **`Domain/Statistics`**: additional aggregate helpers used by History cards.
- **Persistence additions**: `connectivity_history`, `cabin_climate_history`,
  `fuel_entries`, `telemetry_logs.avg_consumption_unit`; full JSON backup export.

## HomeChargingModel (`Services/HomeCharging/HomeChargingModel.swift`)

The `@MainActor` model behind the home charger card, Settings, Electricity and the charger part of
History. `AppDelegate.homeCharging` creates it lazily. It owns pairings, a 60-second poll (10
seconds while a command waits), command confirmation, session import, Tibber and the house meter.
It has no reference to `RefreshCoordinator` and runs its own loop. State lives in
`HomeChargingStore`: `UserDefaults` for pairings, plans, the grid tariff and the Tibber choice, and
the Keychain for logins. See [home-charging.md](home-charging.md).
