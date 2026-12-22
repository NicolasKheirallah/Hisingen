# Components

What each main component owns, how it is isolated and how it fails. Views and DTOs are left to the source. Paths are relative to `Sources/Hisingen/`.

## App shell

`AppDelegate` (`App/AppDelegate.swift`, `@MainActor`) is the application delegate. It creates the services, connects their callbacks, runs the launch migrations and passes state to `StatusItemController`. It also creates the automation controllers for schedules, conditions, locations and calendar events.

Two controllers hold the workflows that would otherwise sit in the shell:

| Component | Owns |
|---|---|
| `VehicleSessionController` (`Services/Refresh/`) | The active brand and VIN, the displayed `VehicleState`, session validity, brand switching and sign-out |
| `CommandCoordinator` | One remote command from request to receipt: capability gate, authorization, dispatch, audit and optimistic display |

A provider error that needs a new sign-in marks the session invalid and, when notifications are on, posts one alert.

## Refresh

`RefreshCoordinator` (`Services/Refresh/`, `@MainActor`) owns the polling and streaming lifecycle for one provider. It keeps timer, manual, wake and network refreshes from racing, and turns provider errors into diagnostics. It classifies each failure with `VehicleServiceError.isTransient` and `.requiresAuthentication`, then retries with backoff or emits `onEvent(.failed(...))`. See [Refresh system](refresh-system.md).

`GarageScanner` refreshes signed-in vehicles that are not on screen.

Tests: `RefreshCoordinatorTests`, `StreamPolicyTests`, `RefreshCoordinatorStreamTests`.

## Providers

`VehicleProviding` is the read and session seam, and extends the smaller `RemoteCommandExecuting`. See [Providers](providers.md).

**`PolestarAPI`** (actor) handles OIDC sign-in and GraphQL, and uses `PolestarGRPC` (actor) for what GraphQL does not cover. It keeps the access token in memory and stores only the refresh token. Concurrent callers share one token refresh and one C3 host discovery. `PolestarAuthorizationFlow` keeps each sign-in attempt's verifier, state and start time together. A failed optional read affects that field and leaves the rest of the refresh intact. See [Polestar API](../api/polestar.md).

**`PolestarDataPortalAPI`** reads the documented Polestar Developer Portal. See [Polestar Developer Portal](../api/polestar-developer-portal.md).

**`VolvoAPI`** (actor) handles OAuth2 with PKCE and Volvo's REST APIs, with the same shared token refresh. See [Volvo API](../api/volvo.md).

**`HTTPExchange`** is the buffered HTTP boundary both brands use. It limits response size, requires an HTTP response, maps transport errors and records a redacted diagnostic entry. It never replays a request. Streaming gRPC keeps its own byte stream, because buffering would change cancellation and delivery.

Tests: `GraphQLDecodingTests`, `VehicleCapabilityParsingTests`, `RequestConstructionTests`, `RemoteCommandTests`, `VolvoDecodingTests`, `VolvoModelIdentificationTests`, and the opt-in live suites in `Tests/HisingenTests/Integration/`.

## Domain model

`Domain/` builds as `HisingenDomain`, on top of `HisingenSupport`. It holds `VehicleState`, `VehicleCapabilityProfile`, `RemoteCommand`, `AppFeature` and `VehicleModelFamily`, as well as the calculations behind Log (`HistoryInsights`, `Statistics`) and the capability gate. Most of it is `Sendable` value types without stored state. It cannot import services, provider DTOs or UI. See [Vehicle domain](../domain/vehicle.md).

## Notifications

`Notifier` (`@MainActor`) compares consecutive snapshots and posts local notifications. `ChargingTransitionDetector` is a pure function from the stored baseline and the new state to a list of events and a new baseline, which prevents a repeat after a restart. Notifications are off when Hisingen does not run from an app bundle, so tests never post them. See [Notifications](../domain/notifications.md).

## Persistence

| Component | Role |
|---|---|
| `KeychainStore` | Every credential, with an in-memory cache in front |
| `PreferencesStore` | Typed access to `UserDefaults` for settings that are not secret |
| `VehicleDatabase` and its ledgers | SQLite schema, migrations, queries, retention and backup |
| `VehicleStateStore`, `VehicleHistoryRecorder` | The latest snapshot per VIN, and the ordered recording of history |
| `CarImageCache`, `VehicleArtworkStore` | Vehicle images, and their decoded versions |
| `LocalDataEraser` | Every deletion sequence |

See [Persistence](persistence.md) and [Keychain](../security/keychain.md).

## Sign-in and authorization

`SessionManager` restores stored credentials for refresh, connection tests and garage scans. `SignInCoordinator` runs interactive sign-in. `VolvoSignInPresenter` opens the system browser and resumes when the `hisingen://` callback arrives. Polestar's web sign-in uses an embedded browser with its own cookie store. See [Authentication](../api/authentication.md).

`RemoteActionAuthorizer` (`@MainActor`) decides whether a command needs a confirmation alert, Touch ID or the Mac password. The rules are in [Remote controls](../remote-controls.md#confirmation).

## Home charging

`HomeChargingModel` (`Services/HomeCharging/`, `@MainActor`) is the model behind the home charger card, its settings and the charger part of Log. It owns pairings, polling, command confirmation, session import, Tibber and the house meter. It has no reference to `RefreshCoordinator`. `HomeChargingStore` keeps pairings and plans in `UserDefaults` and logins in the Keychain. See [Home charging architecture](home-charging.md).

## Location, search and updates

- `ReverseGeocoder` (actor) turns coordinates into an address with Apple's geocoder and caches results in memory.
- `SpotlightIndexer` publishes a summary of the active vehicle to Spotlight, without the VIN, and removes it at sign-out.
- `UpdateService` (`@MainActor`) wraps Sparkle, which parses the appcast, verifies the archive and installs it. See [Updater architecture](../updater-architecture.md).

## UI

`StatusItemController` owns the status item, the panel, global shortcuts and the context menu. `HisingenContentView` is the SwiftUI root, and hosts the tabs and `SettingsView`. `ChargingMiniPanelController` shows an optional floating panel while a car charges.

Views take a `PanelModel` and return user actions through closures. All UI is `@MainActor`. See [the UI bridge](runtime.md#ui-bridge).
