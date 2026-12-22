# Providers

Polestar and Volvo differ in protocol, sign-in and data. `VehicleProviding` hides those differences, so the rest of the app works with `VehicleState`, `RemoteCommand` and `VehicleServiceError`.

Home chargers have a separate interface, `DirectChargerProvider`. See [Home charging](home-charging.md).

## The protocol

| Requirement | Purpose |
|---|---|
| `brand`, `executeRemoteCommand(_:vin:)` | From `RemoteCommandExecuting`, for code that only sends commands |
| `authenticate`, `restoreSession`, `prepareSession`, `resetSession`, `signOut` | Session lifecycle |
| `acceptsStoredPasswordSignIn` | Whether a stored password may be used if the token is rejected |
| `cars`, `resolvedVIN(preferred:)`, `reloadVehicleMetadata(vin:features:)` | Vehicle discovery |
| `fetchVehicleState(vin:features:cachePolicy:)` | One complete reading, limited to the enabled features |

The source is in `Services/API/VehicleProviding.swift`. `VehicleMetadataProviding` and `VehicleLiveStreaming` are optional extras that not every provider supports.

| Type | Role |
|---|---|
| `PolestarAPI` | Polestar's consumer services. Uses `PolestarGRPC` for gRPC. |
| `PolestarDataPortalAPI` | Polestar's read-only Developer Portal |
| `PolestarAugmentedProvider` | Combines Polestar connections |
| `PortalFallbackProvider` | Fills domains that the portal cannot serve from the consumer session |
| `VolvoAPI` | Volvo's developer APIs |

## What each side owns

The provider layer owns sign-in, tokens, requests, DTOs, decoding, caching per endpoint and its own error type. Each error type converts to `VehicleServiceError`. The Polestar connection covers several services: Polestar ID, a GraphQL gateway, the C3 gRPC backend and the PCCS charging service.

Shared code owns polling, storage, notifications, authorization and the interface. `ProviderCommandCatalog` lists the commands that Hisingen implements for each brand. `CapabilityGate` and the provider both check it, so a command missing from the catalog is not offered or sent.

`VehicleSessionController` owns the selected brand and VIN. `SessionManager.restore` chooses the credential for a refresh, a connection test or a garage scan. See [Sessions](../api/authentication.md#sessions).

## Polestar

### Sign-in

- A new sign-in ends work that belongs to the previous one. Session and command generations stop a late token response from replacing a newer login.
- Sign-in runs in a separate candidate session. Its tokens and vehicles are published together only if it is still current, so a failed attempt leaves the working session intact.
- Commands are enabled only after both grants are shown to belong to the same account. The subjects must match, or the verified email addresses if the subjects differ by client. A stored command session is checked again when it is restored.
- If Keychain cannot store a rotated refresh token, the token is kept in memory and the caller gets the error.
- The embedded browser retries the authorization address once if the website ends on polestar.com without calling back. The retry keeps the same cookies, state and PKCE challenge.

### Reading

- Results are checked against the session generation before they are returned or cached. A cancelled request does not start a cooldown.
- Requests for the same reading share one call. Cancelling one caller does not cancel the others.
- A command raises the cache generation for its VIN, so a request that started earlier cannot restore old values.
- Each reading keeps its source, request time and cache status. A charge target or current limit is confirmed only by its own endpoint.
- An authentication error, rate limit, cancellation or network failure stops the attempt to use an alternative endpoint. An unsupported endpoint allows it.
- An `UNIMPLEMENTED` answer is remembered for 24 hours for that host, VIN and RPC.

[Capabilities](capabilities.md#caching-and-backoff) lists the cache times.

### Developer Portal

Each request reserves a place in the daily quota before it is sent, token requests and retries included. Battery data comes first, and optional domains take turns within what remains. A denial applies to one combination of credentials and vehicle. New credentials clear tokens, vehicles and caches.

### gRPC transport

The transport uses gRPC Swift 2 over HTTP/2 with hand-written codecs, because Polestar does not publish its message definitions. Commands are never repeated automatically. If a command gets an explicit reply and the call then ends with a deadline status, the reply is used. The result is still confirmed only by telemetry. See the [transport record](polestar-trailers-2026-10-31.md).

## Adding a brand

See [Adding a provider](../development/adding-a-provider.md).
