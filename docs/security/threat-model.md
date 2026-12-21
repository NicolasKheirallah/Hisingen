# Threat Model

A lightweight, practical pass, not a compliance exercise. Scope: the Hisingen macOS app itself, its two vehicle-provider integrations, and its release pipeline. Out of scope: Polestar's and Volvo's own backend security, which Hisingen has no visibility into or control over.

## Assets

| Asset | Where it lives | Why it matters |
|---|---|---|
| Polestar/Volvo refresh tokens | Keychain | Long-lived account access; theft gives ongoing read access to vehicle telemetry and (if scopes allow) commands |
| Polestar password | Keychain | Direct account takeover if stolen |
| Volvo client secret / VCC API key | Keychain | Account/app-level access to the user's Developer Portal application |
| Zaptec account and password; Easee and NexBlue refresh tokens; Perific token | Keychain | Account access at the vendor: reading charger and session history, and for a charger account, starting and pausing a charge |
| Tibber token | Keychain | Reads prices, consumption and production for the home, and live house power with a Pulse |
| Home Assistant long-lived token | Keychain | Access to the reader's Home Assistant, which can reach more than the charger |
| Electricity Maps key | Keychain | Low impact: a free token for a public carbon figure |
| Vehicle location | In-memory, `UserDefaults` cache (stripped in the cached copy; see below), third-party calls that are on by default | Physical safety/privacy implication if disclosed |
| Vehicle state (battery, locks, warnings) | `UserDefaults` cache | Privacy; also security-relevant (lock state) |
| Remote-command receipts | Bounded per-VIN `UserDefaults` collection, separate from telemetry | Reveals recent command intent and outcome |
| VIN | Cached state, notification identifiers, logs (never full state) | Identifies a specific physical vehicle |
| Account information (email, nickname) | Email: Keychain; nickname: `UserDefaults` | Privacy |
| Remote-control capability | Compiled into every build; each control is off until switched on in Settings | Physical vehicle actuation with the signed-in account |
| Release artifacts (`Hisingen.dmg`, `Hisingen.app.zip`, `SHA256SUMS`) | GitHub Releases | Supply-chain integrity: a tampered build would run with the user's Polestar/Volvo credentials |

## Threats (STRIDE, where it actually helps)

### Spoofing

- **Threat:** a malicious page or app intercepts the OAuth callback and impersonates Hisingen to capture an authorization code.
  **Mitigation:** PKCE on both providers (a stolen `code` is useless without the matching `code_verifier`, which never leaves the process). Polestar's redirect capture is scoped to an exact scheme/host/path match. Volvo's callback lands on Hisingen's own registered `hisingen://` URL scheme, which macOS restricts to the app that registered it; but see the open-redirect note below.
- **Threat:** a spoofed OIDC discovery document redirects Polestar login to an attacker-controlled endpoint.
  **Mitigation:** every URL from `.well-known/openid-configuration` is validated to be `https` and on a `polestar.com` (sub)domain before use.

### Tampering

- **Threat:** a modified/tampered Hisingen build is distributed and used to harvest credentials.
  **Mitigation:** release builds are Developer ID signed, hardened-runtime, notarized, and stapled; `spctl --assess` and checksum verification happen as part of the release pipeline itself. Ad-hoc local builds (`make app`) are explicitly *not* trusted the same way and re-signing on every rebuild is a known friction point (see [operations/troubleshooting.md](../operations/troubleshooting.md)) rather than a hidden risk; the tradeoff is documented, not silent.
- **Threat:** a malicious/compromised vehicle-API response is decoded into a value that corrupts app state or crashes the process.
  **Mitigation:** all decoding uses `Codable`/`try?` with graceful degradation (a decode failure removes that one field, doesn't crash); buffered provider traffic goes through `HTTPExchange`, which enforces per-operation response limits (including the 5 MB image limit), while other integrations apply their own bounded limits.

### Repudiation

Not a meaningful category here; there's no multi-party transaction log to dispute; the closest analog is remote-command confirmation, covered under "remote control surface" below.

### Information Disclosure

- **Threat:** Keychain items readable by another process or after device compromise.
  **Mitigation:** `ThisDeviceOnly` accessibility (no iCloud sync), and an access group of the app's own when the build embeds a provisioning profile. Without one the items sit in the login keychain, protected by each item's access list. See [keychain.md](keychain.md#which-keychain-holds-the-items).
- **Threat:** the on-disk telemetry cache leaks PII if the Mac (or a backup of it) is compromised.
  **Mitigation:** `VehicleState.cacheableCopy` strips registration number, owner name, odometer/service details, fluid warnings, weather, and image data before persistence; precise saved-location coordinates are discarded before they ever reach the domain model. What remains cached (VIN, battery%, charging state) is a deliberate, smaller trade-off, not an oversight; see [privacy.md](privacy.md).
- **Threat:** a charger or price login leaks through a log, an export or an error message.
  **Mitigation:** the credential type prints as redacted, and the logins live in the Keychain and
  nowhere else, never in preferences, exports, logs or error text. See [keychain.md](keychain.md).
- **Threat:** the Home Assistant token is read off the local network.
  **Mitigation:** Hisingen asks for consent before it saves an `http` address. After that the token
  is sent as a bearer header and the connection is not upgraded. Use an `https` address. See [overview.md](overview.md#network-transport).
- **Threat:** vehicle coordinates leak to a third party unexpectedly.
  **Mitigation:** reverse geocoding (Apple) and weather (Open-Meteo) each have a feature toggle, and coordinates sent to Open-Meteo are rounded to two decimals. Both toggles are on by default, so a user who has not reviewed Settings is sharing coordinates. The Vehicle Weather row in Settings, the README and the [privacy policy](../../PRIVACY.md) disclose the Open-Meteo request.
- **Threat:** logs capture a token or full vehicle payload.
  **Mitigation:** convention-based, not tooling-enforced; see [security/overview.md](overview.md#logs).

### Denial of Service

- Out of Hisingen's control in the sense that Polestar/Volvo could rate-limit or block a client; Hisingen's own behavior here is *defensive*, not offensive: exponential backoff with jitter, `Retry-After` compliance (Polestar), and per-capability cooldowns exist specifically so Hisingen doesn't become a source of excess load against either backend. See [architecture/refresh-system.md](../architecture/refresh-system.md).

### Elevation of Privilege

- **Threat:** a remote command executes without the user's knowledge or consent.
  **Mitigation:** see "remote control surface" below: this is the most deliberately hardened part of the app specifically because the blast radius (an actual vehicle actuation) is the highest of anything Hisingen does.
- **Threat:** a compromised dependency introduces malicious code.
  **Mitigation:** `Package.swift` declares ten external packages, each pinned to an exact version and recorded in `Package.resolved`: Sparkle for updates, and gRPC Swift 2 with its Apple networking packages for Polestar. CI builds with `--force-resolved-versions`, dependency review checks pull requests, and [third-party notices](../../THIRD_PARTY_NOTICES.md) list what ships. A pin stops a surprise upgrade; it does not make a compromised release safe, so a version bump still needs review. The protobuf messages are hand-written, which avoids `SwiftProtobuf` and its code generator ([ADR-0008](../adr/0008-hand-rolled-grpc-no-swiftprotobuf.md)).

## Remote control surface

The single highest-consequence capability in the app, and the most explicitly guarded:

1. **Compiled into every build, disabled by default.** The former `HISINGEN_EXPERIMENTAL_REMOTE` compile flag was removed in [ADR-0009](../adr/0009-remote-commands-compiled-into-all-builds.md). A release binary contains dispatch code, but no remote `AppFeature` is in `FeatureSelection.default`; each must be switched on in Settings, and `CommandCoordinator` refuses any command whose feature is off.
2. **Reach is decided per car, not hardcoded.** A control works only when the provider adapter implements the command and the car or account reports it. For Polestar, `PolestarAPI.dispatchCommand` checks its command catalog. For Volvo, `VolvoCommandCatalog` holds both the endpoint and the name the car advertises, so the control on screen and the request sent cannot disagree. A command neither table knows throws `RemoteCommandError.unsupported`.
3. **Every command goes through one dispatcher.** The panel, menu bar, Shortcuts, command line, widgets, deep links and automations all use `CommandCoordinator` ([ADR-0012](../adr/0012-single-remote-command-dispatch-authority.md)), which holds one command at a time.
4. **Confirmation depends on risk and origin.** `RemoteActionAuthorizer` shows an alert naming the car and the command for every security-sensitive or destructive command, and for any command that came from a deep link or a widget. A routine command started in the app is sent without an alert unless "require authentication for remote controls" is on ([ADR-0010](../adr/0010-biometric-confirmation-default-off-for-routine-commands.md)). An unanswered alert counts as declined after 120 seconds.
5. **Security-sensitive and destructive commands also need the Mac's owner** (`LAContext`, Touch ID or the login password) before dispatch. The setting above extends that to routine commands, and turning it off needs the same proof.
6. **A backend acknowledgment is never treated as confirmed execution.** `RemoteCommandOutcome` distinguishes `.accepted`, `.delivered`, and `.completed`; `RefreshCoordinator` requires fresh matching telemetry before marking an observable command confirmed. Optimistic values remain display-only and TERMS.md is explicit that Hisingen does not guarantee physical execution.

## Open redirect note (Volvo bridge page)

`docs/oauth-callback.html` (served from GitHub Pages) forwards its entire query string verbatim to `hisingen://oauth/volvo/callback`. Because Hisingen validates the OAuth `state` parameter after receiving the callback, an attacker who could get a user to visit that bridge page with a crafted query string couldn't complete a real sign-in (no valid `code`/`state` pair without going through Volvo's actual authorization server); but this is worth naming explicitly as a control that depends on `state` validation happening correctly on the receiving end, not on the bridge page itself doing any validation (it does none, by design; it's a dumb pass-through).

## Not modeled here

Physical vehicle security (locks, alarm, actual driving systems) is Polestar's/Volvo's responsibility, not Hisingen's: Hisingen is a read-mostly telemetry client, and its threat surface is credential handling, local caching, and (for the narrow, gated remote-control path) command confirmation, not vehicle firmware or CAN-bus security.
