# Volvo API map (Windows implementation and macOS parity)

> **11 Dec 2026, code trace at `d5453175`.** Read-only tracing of the Windows Volvo stack and
> the macOS Volvo service. No Volvo endpoint was called, no app was launched and nothing was
> built for this map. Every row carries a `file:line` citation; statements labelled
> *inference* are readings of the cited code, not observed live behaviour.
>
> Existing prose that this map does not replace: the user-facing endpoint list in
> [../api/volvo.md](../api/volvo.md), the flow walkthrough in
> [../api/authentication.md](../api/authentication.md), the field table in
> [../api/field-mappings.md](../api/field-mappings.md), and the Windows status context in
> [FEATURE-PARITY.md](FEATURE-PARITY.md), [NOW-PARITY.md](NOW-PARITY.md) and
> [PROVIDER-VALIDATION-MATRIX.md](PROVIDER-VALIDATION-MATRIX.md). Where those documents and
> the code disagree, the disagreement is named in [Existing docs](#existing-docs) below.

Counting convention: an *endpoint template* is one method plus one path shape. The table
below has 24 templates: 23 the Windows code can call (authorize, token, userinfo and 20 API
templates) plus token revocation, which only macOS calls. The command POST template expands
to 10 concrete actions in the [Commands](#commands) table.

## Overview: auth model and trust boundaries

### Client registration tiers

A Volvo call needs three registration values: client ID, client secret and the VCC API key
(`VolvoHttpTransport.ClientIdVariable` etc., `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:18`).
Windows resolves one complete all-or-nothing tier, in this order
(`Windows/src/Hisingen.App/App.Composition.cs:367`):

1. the DPAPI-stored registration the user entered (Custom App),
2. the build-time embedded registration (assembly metadata written at build time from the
   `VOLVO_CLIENT_ID` / `VOLVO_CLIENT_SECRET` / `VOLVO_VCC_API_KEY` environment variables or
   the untracked `.env.secrets`, `Windows/src/Hisingen.App/Hisingen.App.csproj:41`),
3. the process environment (the developer fallback).

An incomplete tier falls through instead of failing construction
(`Windows/src/Hisingen.App/App.Composition.cs:404`). macOS resolves the same three values as
configured client ID else built-in generated client ID, and Keychain-stored secret/API key
else built-in (`Sources/Hisingen/Services/API/VolvoAPI.swift:227`,
`Sources/Hisingen/Services/API/BuiltinVolvoSecrets.swift:11`). No secret values are
reproduced in this map.

Which identity system a registration belongs to is decided by the client ID prefix alone:
`vid-` selects Volvo ID, anything else selects the legacy system
(`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:100`,
`Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:16`). A missing client ID also
falls back to legacy on Windows
(`Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:264`).

### Stored credentials and tokens

- Windows stores the client registration, the read refresh token, the command refresh token
  and the account subject in DPAPI user-scope files (entropy
  `Hisingen.Windows.Credentials.v1`, per-user directory, atomic replace;
  `Windows/src/Hisingen.Persistence/Security/ProtectedCredentialStore.cs:74`).
  Inference from the slot layout: the read slot holds the refresh token alone
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:591`), the write slot holds a
  JSON document of refresh token, subject and granted scopes
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2393`), and the identity
  slot holds the subject string (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:390`).
  Access tokens stay in memory (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:604`).
  A legacy read slot containing a JSON grant document is still read for its refresh token
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1540`).
- The read-scope record (requested scopes, granted scopes, tier, times) is deliberately
  non-secret preference data, separate from the token and not transferable in a settings
  archive (`Windows/src/Hisingen.Persistence/Providers/VolvoScopeStore.cs:31`).
- macOS persists the session refresh token and client secret/API key in the Keychain
  (persist closure `Sources/Hisingen/Services/API/VolvoAPI.swift:214`, reads
  `Sources/Hisingen/Services/API/VolvoAPI.swift:231`).

### Redirect URI and callback trust

- The registered redirect on both platforms is the static HTTPS bridge page
  `https://nicolaskheirallah.github.io/Hisingen/oauth-callback.html`
  (`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:27`,
  `Sources/Hisingen/Services/API/VolvoCallback.swift:15`), which forwards to the app scheme
  `hisingen://oauth/volvo/callback`
  (`Windows/src/Hisingen.Persistence/Auth/VolvoSignInHost.cs:23`,
  `Sources/Hisingen/Services/API/VolvoCallback.swift:13`).
- Windows registers only the HTTPS redirect plus its exact host for approval
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:438`); the callback
  authority then refuses userinfo, fragments, unlisted query keys, duplicate `code`, wrong
  provider/account/grant, expired or replayed state, redirect mismatch and PKCE mismatch
  (`Windows/src/Hisingen.Persistence/Security/OAuthCallbackAuthority.cs:161`). An accepted
  flow is consumed so a replay cannot bind a second session; a mismatched live flow stays
  pending for the genuine callback
  (`Windows/src/Hisingen.Persistence/Security/OAuthCallbackAuthority.cs:282`).
- macOS checks scheme, host, port, path and embedded credentials against the two registered
  URIs before any code is exchanged (`Sources/Hisingen/Services/API/VolvoCallback.swift:75`).
- On Windows the embedded sign-in window intercepts navigation to the hosted page, so the
  flow does not depend on the OS delivering the app scheme (inference from the comment and
  wiring at `Windows/src/Hisingen.App/MainWindow.SignIn.cs:205`); a paste-back field exists
  as fallback (`Windows/src/Hisingen.App/MainWindow.SignIn.cs:610`).

### Developer vs regular accounts

At API level there is no Developer/Regular variant switch in the Volvo code today. The
Windows sign-in page sends both account types through the one shared `Begin`, and the code
states that the variant changes only which account the reader signs in with on Volvo's page,
not the flow or the registration (`Windows/src/Hisingen.App/MainWindow.SignIn.cs:190`).
The Developer Portal feed branch above it is Polestar-only and refuses Volvo there
(`Windows/src/Hisingen.App/MainWindow.SignIn.cs:115`). What does change the wire behaviour
is which registration tier resolves (above): the client ID prefix then picks the legacy or
Volvo ID host family, and the application's approved scopes decide what the token echo
contains. macOS has the same shape: built-in keys by default, a Custom App registration
when the user enters their own (`Sources/Hisingen/UI/Settings/AccountCredentialsForm+Volvo.swift:9`),
one `beginSignIn` path for both (`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:12`).

## Endpoints

Auth key: **Basic** is the OAuth client credential; **Bearer + VCC** is
`Authorization: Bearer …` plus the `vcc-api-key` header on `api.volvocars.com` calls.
Windows puts the provider's bearer ahead of the transport's own login token
(`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:461`) and adds
`traceparent` and `vcc-api-operationid` to every wire request
(`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:448`), as macOS does
(`Sources/Hisingen/Services/API/VolvoAPI+Transport.swift:28`).

| Method | Path / URL template | Auth | Purpose | Windows source | macOS parity |
| --- | --- | --- | --- | --- | --- |
| GET (browser) | Legacy authorize `https://volvoid.eu.volvocars.com/as/authorization.oauth2` | none (PKCE + state in query) | Start read or command sign-in for non-`vid-` clients | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:33`, chosen at `:100` | Same, `Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:24` |
| GET (browser) | Volvo ID authorize `https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/auth` | none | Same for `vid-` clients (the `realms/volvocars` OIDC realm) | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:35` | Same, `Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:26` |
| POST | Token: legacy `https://volvoid.eu.volvocars.com/as/token.oauth2` or Volvo ID `https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/token` | Basic | `authorization_code` exchange and `refresh_token` renewal | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:34` and `:37`; body built at `Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1558` | Same hosts, `Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:33` and `:35`; see token-body gap G11 |
| GET | Userinfo: Volvo ID `…/protocol/openid-connect/userinfo` or legacy `https://volvoid.eu.volvocars.com/idp/userinfo.openid` | Bearer (+ VCC on the Windows wire, see note) | Read the `sub` subject that binds the command grant to the signed-in account | `Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1579`, URL chosen at `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:220` | Absent: no Volvo userinfo URL exists in `Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:21` (gap G15) |
| POST | Revoke `https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/revoke` | Basic | Best-effort refresh-token revocation on sign-out, Volvo ID clients only | Absent: Windows sign-out only purges local slots, `Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1362` | Present, `Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:178` (gap G1) |
| GET | `https://api.volvocars.com/connected-vehicle/v2/vehicles` | Bearer + VCC | Vehicle discovery list (VINs) | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:227` | Same, `Sources/Hisingen/Services/API/VolvoAPI.swift:404` |
| GET | `…/connected-vehicle/v2/vehicles/{vin}` | Bearer + VCC | Vehicle details per VIN | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:297` | Same, `Sources/Hisingen/Services/API/VolvoAPI.swift:458`; caching differs (gap G10) |
| GET | `…/connected-vehicle/v2/vehicles/{vin}/odometer` | Bearer + VCC | Odometer | One of three subcalls merged behind the logical `/status` path, `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:358` | Same endpoint called directly, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:69`; gating differs (gap G8) |
| GET | `…/vehicles/{vin}/fuel` | Bearer + VCC | Fuel level and range | Merged `/status` subcall, `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:362` | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:46`; litres field differs (gap G3) |
| GET | `…/vehicles/{vin}/command-accessibility` | Bearer + VCC | Availability status merged into the telemetry snapshot | Merged `/status` subcall, `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:363` | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:108`; reason text differs (gap G4) |
| GET | `https://api.volvocars.com/energy/v2/vehicles/{vin}/state` | Bearer + VCC | Energy/charging state | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:235` | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:50` |
| GET | `…/connected-vehicle/v2/vehicles/{vin}/doors` | Bearer + VCC | Central lock and openings | Logical `/now-status/doors` mapped at `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:254` | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:54` |
| GET | `…/vehicles/{vin}/windows` | Bearer + VCC | Window and sunroof state | `/now-status/windows`, same mapping line as doors | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:57` |
| GET | `…/vehicles/{vin}/tyres` | Bearer + VCC | Per-wheel tyre warnings (no pressure values) | `/now-status/tyres`, same mapping line | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:60` |
| GET | `…/vehicles/{vin}/diagnostics` | Bearer + VCC | Service and fluid warnings, workshop strings | `/now-status/diagnostics`, same mapping line | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:63` |
| GET | `…/vehicles/{vin}/engine` | Bearer + VCC | Engine diagnostics (coolant/oil warnings) | Logical name `engine-diagnostics` mapped to `/engine`, `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:262` | Same path, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:66` |
| GET | `…/vehicles/{vin}/statistics` | Bearer + VCC | Trip meters, consumption, distance-to-empty | `/now-status/statistics`, same mapping line as doors | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:72` |
| GET | `…/vehicles/{vin}/brakes` | Bearer + VCC | Brake-fluid warning, pad status, parking brake | `/now-status/brakes`, same mapping line | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:87` |
| GET | `…/vehicles/{vin}/warnings` | Bearer + VCC | Individual lamp warnings | `/now-status/warnings`, same mapping line | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:90` |
| GET | `…/vehicles/{vin}/engine-status` | Bearer + VCC | Engine running state | `/now-status/engine-status`, same mapping line | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:101` |
| GET | `https://api.volvocars.com/location/v1/vehicles/{vin}/location` | Bearer + VCC | GeoJSON position, heading, speed | Logical `location` mapped at `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:260` | Same, `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:76` |
| GET | `…/energy/v2/vehicles/{vin}/capabilities` | Bearer + VCC | Per-field energy support flags | Logical `energy-capabilities` mapped at `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:261` | Same, `Sources/Hisingen/Services/API/VolvoAPI+Capabilities.swift:9` |
| GET | `…/energy/v2/vehicles/{vin}/voc-subscription` | Bearer + VCC | Premium VOC subscription flag (PHEV Classic only) | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:276`; payload shape differs (gap G2) | Same, `Sources/Hisingen/Services/API/VolvoAPI+Subscription.swift:25` |
| GET | `…/connected-vehicle/v2/vehicles/{vin}/commands` | Bearer + VCC | Advertised command list gating remote controls | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:270` | Same, `Sources/Hisingen/Services/API/VolvoAPI+Commands.swift:27`; envelope tolerance differs (gap G12) |
| POST | `…/vehicles/{vin}/commands/{action}` | Bearer + VCC | Invoke one advertised command (10 actions) | `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:284` | Same, `Sources/Hisingen/Services/API/VolvoAPI.swift:278` |

Notes on the table. The Windows transport also answers two *logical* paths that are not
Volvo endpoints: `/status`, which merges odometer + fuel + command-accessibility
(`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:358`), and the
`/now-status/…` names the provider uses internally
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:229`). Vehicle images are not
an API template on either platform: the URLs ride inside the vehicle-details payload
(field table below); macOS downloads the bytes in the provider
(`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:579`) while Windows only exposes
validated HTTPS URIs to consumers
(`Windows/src/Hisingen.Persistence/Refresh/VolvoProviderAdapter.cs:74`, gap G14). The
userinfo row's VCC note: the Windows transport sends the non-token header set (including
`vcc-api-key`) to userinfo too, because only the token path takes the Basic branch
(`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:443`).

## OAuth flows

### Authorization request

| Parameter | Windows | macOS |
| --- | --- | --- |
| `response_type` / `response_mode` | `code` / `query` (`Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:80`) | `code` / `query` (`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:47`) |
| PKCE | S256 only, enforced (`Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:39`); verifier from the one-time callback authority (`Windows/src/Hisingen.Persistence/Security/OAuthCallbackAuthority.cs:103`) | S256 (`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:50`) |
| `redirect_uri` | Exact registered HTTPS bridge URI, rechecked against the pending request (`Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:54`) | Hosted bridge URL (`Sources/Hisingen/Services/API/VolvoAPI.swift:22`) |
| Flow lifetime | 10 minutes in both the host (`Windows/src/Hisingen.Persistence/Auth/VolvoSignInHost.cs:26`) and the authority (`Windows/src/Hisingen.Persistence/Security/OAuthCallbackAuthority.cs:32`) | Pending PKCE flow consumed only on a matching callback (`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:70`) |

### Grant types

Only two grant types are used for Volvo on either platform, both as
`application/x-www-form-urlencoded` POSTs with a Basic Authorization header
(`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:453`,
`Sources/Hisingen/Services/API/VolvoAPI.swift:841`):

- `authorization_code` with `code`, `redirect_uri`, `code_verifier`
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1558`,
  `Sources/Hisingen/Services/API/VolvoAPI.swift:471`). Windows additionally includes
  `client_id` in the body; macOS does not (gap G11).
- `refresh_token` with the stored refresh token
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1490`,
  `Sources/Hisingen/Services/API/VolvoAPI.swift:553`).

There is no password grant and no client-credentials grant for Volvo in either codebase:
the macOS password entry point throws `callbackRejected`
(`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:75`).

### Scopes per grant

Scope tokens are identical strings on both platforms. The tier lists are defined once per
platform at `Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:137`
(core, command-read and restricted lists) and
`Sources/Hisingen/Services/API/VolvoAPI.swift:28` (same three lists).

| Tier / grant | Scope set | Source |
| --- | --- | --- |
| Core | `openid`, `conve:battery_charge_level`, `conve:brake_status`, `conve:diagnostics_engine_status`, `conve:diagnostics_workshop`, `conve:doors_status`, `conve:engine_status`, `conve:fuel_status`, `conve:lock_status`, `conve:odometer_status`, `conve:trip_statistics`, `conve:tyre_status`, `conve:vehicle_relation`, `conve:warnings`, `conve:windows_status`, `energy:capability:read`, `energy:state:read` | `Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:137` |
| Standard (read) | Core + `conve:commands`, `conve:command_accessibility`, `conve:climatization_start_stop` | `Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:148` |
| Full (read, restricted wanted) | Standard + `conve:lock`, `conve:unlock`, `conve:engine_start_stop`, `conve:honk_flash`, `location:read` (minus `location:read` in the drop-location cascade step) | `Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:156` |
| Command (write) | `openid`, `conve:commands`, plus the selected command scopes; selectable scopes are the command-read and restricted lists minus `location:read` | `Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:365` and `:382` |

The Windows read sign-in starts at Full when the restricted opt-in is on, else Standard
(`Windows/src/Hisingen.Persistence/Auth/VolvoSignInHost.cs:115`); with no explicit tier the
provider floor is Core (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:434`).
macOS always starts the cascade at Full (`Sources/Hisingen/Services/Security/SignInCoordinator.swift:204`),
which is the same scope set when restricted is wanted and the same as Standard when it is
not (`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:29`). The cascade on
`invalid_scope` is the same four steps on both platforms — Full, Full without location,
Standard, Core (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:249`,
`Sources/Hisingen/Services/API/VolvoAPI.swift:65`) — but Windows detects it at the token
exchange and hands back a narrower URL
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:511`,
`Windows/src/Hisingen.Persistence/Auth/VolvoSignInHost.cs:180`), while macOS retries whole
browser round trips in its sign-in coordinator
(`Sources/Hisingen/Services/Security/SignInCoordinator.swift:251`).

The structural difference is that Windows splits the grants: a read sign-in and a separate
command sign-in (`CredentialGrant.Read` / `CredentialGrant.Write` slots). Completion of the
command sign-in requires the token echo to confirm every requested scope plus a refresh
token, then binds the subject from userinfo
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:537`). `StoredCommandScopes`
returns the scopes persisted in that write grant, empty when the identity does not match or
the grant is marked unstored (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1980`).
macOS uses the one session grant for reads and commands alike; restricted scopes are
requested at that sign-in and later gates read the recorded grant echo
(`Sources/Hisingen/Domain/CapabilityGate.swift:141`). Cabin climate is the exception that
proves the split: Windows treats climate as a read-grant command
(`Windows/src/Hisingen.Persistence/Commands/CommandRouter.cs:80`) because
`conve:climatization_start_stop` is in the standard read set, while every other Volvo
command needs the write grant (gap G7).

### Token lifetimes, refresh and replay handling

- Lifetime is server-supplied `expires_in`. Windows refuses values outside
  1…31,536,000 seconds (`Windows/src/Hisingen.Persistence/Security/TokenLifecycle.cs:9`,
  applied at `Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1704`); macOS
  only requires a positive decoded value (`Sources/Hisingen/Services/API/VolvoAPI.swift:623`).
- Renewal margin is the same formula on both platforms: half the lifetime capped at 300 s
  (`Windows/src/Hisingen.App/App.Composition.cs:433`,
  `Sources/Hisingen/Services/API/VolvoAPI.swift:494`), with a 10-second minimum regrant
  interval that collapses a telemetry fan-out into one grant
  (`Windows/src/Hisingen.App/App.Composition.cs:434`,
  `Sources/Hisingen/Services/API/VolvoAPI.swift:209`).
- Rotation: a rotated refresh token is written to the protected store before the new access
  token is used (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1514`). If
  that write fails, the read grant keeps the rotated token in memory only, while the
  command grant fails closed, purges the retired stored copy and refuses further commands
  until re-authorization (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1647`).
  The shared lifecycle also remembers retired tokens and flags replay of an
  already-rotated token (`Windows/src/Hisingen.Persistence/Security/TokenLifecycle.cs:49`).
- A 401 on a read renews the grant and replays the read exactly once on both platforms
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2145`,
  `Sources/Hisingen/Services/API/VolvoAPI.swift:642`).
- The read scope record is updated from the token response's `scope` echo when present;
  a missing echo falls back to the requested list on Windows
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:609`) and leaves the
  previous record untouched on macOS (`Sources/Hisingen/Services/API/VolvoAPI.swift:106`).

## Commands

All Volvo commands are `POST …/connected-vehicle/v2/vehicles/{vin}/commands/{action}` with
a JSON body. The body is `{}` for every command except engine start
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2033`,
`Sources/Hisingen/Services/API/VolvoAPI.swift:270`). Windows additionally refuses any
`/command/…` path not in its known table before sending
(`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:284`).

| CommandCase (RemoteCommand) | Method + action | Body keys | Capability / scope gate |
| --- | --- | --- | --- |
| `Lock` | POST `lock` | `{}` | Advertised in `/commands`; write grant holding `conve:lock` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2015`) |
| `Unlock` | POST `unlock` | `{}` | Advertised; write grant holding `conve:unlock` |
| `LockReducedGuard` | POST `lock-reduced-guard` | `{}` | Advertised; write grant holding `conve:lock` |
| `StartClimate` | POST `climatization-start` | `{}` | Advertised; read grant (rides `conve:climatization_start_stop`), no write grant needed (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2047`) |
| `StopClimate` | POST `climatization-stop` | `{}` | Advertised; read grant, as above |
| `StartEngine` | POST `engine-start` | `runtimeMinutes` (int, see gate note) | Advertised; write grant holding `conve:engine_start_stop`; runtime must parse as an integer 1–15 or the call returns `invalid_runtime` without sending (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2034`) |
| `StopEngine` | POST `engine-stop` | `{}` | Advertised; write grant holding `conve:engine_start_stop` |
| `HonkAndFlash` | POST `honk-flash` | `{}` | Advertised (list may spell it `honk-and-flash`); write grant holding `conve:honk_flash` |
| `FlashLights` | POST `flash` | `{}` | Advertised; write grant holding `conve:honk_flash` |
| `HonkHorn` | POST `honk` | `{}` | Advertised; write grant holding `conve:honk_flash` |

Endpoint/action spellings come from one table per platform
(`Windows/src/Hisingen.Persistence/Providers/VolvoCommandSink.cs:24`,
`Sources/Hisingen/Domain/VolvoCommandCatalog.swift:32`) and the advertised-name mapping is
the matching half of the same table
(`Sources/Hisingen/Domain/VolvoCommandCatalog.swift:53`). The Windows provider rechecks the
advertised list immediately before sending (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2044`);
the delivery-support ceiling refuses the other 23 of the 33 `CommandCase` values for Volvo
before the sink is reached (`Windows/src/Hisingen.Persistence/Commands/CommandRouter.cs:41`,
case list at `Windows/src/Hisingen.Persistence/Commands/CommandAuthority.cs:10`). macOS
returns `unsupported` for every command outside the same 10
(`Sources/Hisingen/Domain/VolvoCommandCatalog.swift:54`).

One wiring subtlety worth knowing: the parameterless `VolvoCommandSink` shipped in the
provider assembly has an empty production endpoint table and refuses everything with
`command_transport_unavailable` (`Windows/src/Hisingen.Persistence/Providers/VolvoCommandSink.cs:22`).
The app does not use that instance; composition passes `VolvoProvider.CreateCommandSink()`, the
transport-backed sink, (`Windows/src/Hisingen.App/App.Composition.cs:258`,
`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2025`). The claim in
[NOW-PARITY.md](NOW-PARITY.md) that the production sink "remains unavailable" is therefore
stale against the code (see [Existing docs](#existing-docs)).

## Data fields consumed

Envelope and wrapper rules (Windows): a root `data` object is unwrapped
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2260`); each field may be a
wrapped `{value, status, unit}` object or a bare scalar
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1862`); a wrapped field whose
`status` is present and not `OK` reads as missing
(`Windows/src/Hisingen.Domain/Providers/VolvoTelemetry.cs:310`); literal `"null"` /
`"undefined"` strings collapse to absent
(`Windows/src/Hisingen.Domain/Providers/VolvoTelemetry.cs:288`). macOS decodes the same
shapes into `VolvoField` (`Sources/Hisingen/Services/API/VolvoModels.swift:26`), including
the error-state `code` → `unavailableReason` path Windows does not keep (gap G4).

| Endpoint | JSON keys consumed (Windows) | macOS-only keys in the same payload |
| --- | --- | --- |
| Vehicles list + details | `vin`; from details/summary: `descriptions.model`, `modelYear`/`year`, `specifications.fuelType`/`fuel`, `driveType`, `batteryCapacityKWH`, `externalColour`/`externalColours[]`, `gearbox`, `specifications.enginePowerKw`, `grossWeightKg`, `numberOfSeats`, `numberOfDoors`, `descriptions.steering`, `descriptions.upholstery`, `images.exteriorImageUrl`, `images.interiorImageUrl`/`internalImageUrl`, plus `capabilities…isSupported` flags (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1762`) | Same fields decoded in `Sources/Hisingen/Services/API/VolvoModels.swift:118`; brand/make spellings are Windows-only tolerance |
| Energy state | `batteryChargeLevel`, `electricRange`, `chargingPower`, `chargingCurrentLimit`, `targetBatteryChargeLevel` (fallback `targetBatteryLevel`), `estimatedChargingTimeToTargetBatteryChargeLevel`, `chargingStatus`, `chargingSystemStatus` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:711`); plus `chargerConnectionStatus`, `chargingCurrent`, `chargingVoltage` in the Now readings (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1244`) | `chargingType`, `chargerPowerStatus`, `estimatedChargingTimeToFull` (`Sources/Hisingen/Services/API/VolvoModels.swift:248`), gap G3 |
| Status merge (odometer) | `odometer` → `odometerKm` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:725`) | Same (`Sources/Hisingen/Services/API/VolvoModels.swift:595`) |
| Status merge (fuel) | `fuelLevelPercent`, `speed` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:727`); `distanceToEmpty`/`distanceToEmptyTank` for fuel range (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1263`) | `fuelAmount`, `fuelAmountLiters`, `batteryChargeLevel` (`Sources/Hisingen/Services/API/VolvoModels.swift:675`), gap G3 |
| Status merge (availability) | `availabilityStatus` → boolean only (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1891`) | `unavailableReason` mapped to a display reason (`Sources/Hisingen/Services/API/VolvoModels.swift:781`), gap G4 |
| Doors / windows | Opening tokens for `frontLeftDoor…tankLid`, `frontLeftWindow…sunroof`; `centralLock`; per-field timestamps (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1291`, panel list at `Windows/src/Hisingen.Persistence/Refresh/NowTelemetry.cs:30`) | Same fields (`Sources/Hisingen/Services/API/VolvoModels.swift:441`) |
| Tyres | `frontLeft`, `frontRight`, `rearLeft`, `rearRight` warning tokens (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1307`) | Same; macOS also distinguishes `NO_SENSOR` variants (`Sources/Hisingen/Services/API/VolvoModels.swift:496`) |
| Diagnostics | `serviceWarning`, fluid-warning fields, `distanceToService`, `timeToService`, `engineHoursToService`, `workshopName`, `workshopId` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:855` and `:1321`) | Same (`Sources/Hisingen/Services/API/VolvoModels.swift:512`), plus `serviceTrigger` display |
| Engine (`/engine`) | Read through the same Now-readings path as diagnostics (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:999`) | Same (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:64`) |
| Statistics | `tripMeterManual`, `tripMeterAutomatic`, `distanceToEmptyBattery`, `distanceToEmptyTank`, `averageEnergyConsumption*`, `averageFuelConsumption*`, `averageSpeed`, `averageSpeedAutomatic`, `electricDistance`, `fuelDistance`, `regeneratedEnergy` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1005`) | Same set plus manual-trip average speed (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:499`), gap G3 |
| Brakes | `brakeFluidLevelWarning`, `frontBrakePadStatus`, `rearBrakePadStatus`, `parkingBrakeStatus` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1058`) | Same (`Sources/Hisingen/Services/API/VolvoModels.swift:767`) |
| Warnings | 22 lamp fields `brakeLightCenterWarning…reverseLightsWarning`, collapsed to `exteriorLightWarning` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1090`) | Same fields with per-lamp labels (`Sources/Hisingen/Services/API/VolvoModels.swift:822`) |
| Engine-status | `engineStatus` → running flag (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1272`) | Same (`Sources/Hisingen/Services/API/VolvoModels.swift:755`) |
| Location | `geometry.coordinates[]` (lat/lon, altitude when non-zero), `properties.heading` (string **or** number, `Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1220`), `speed` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1183`) | Same, heading string-only (`Sources/Hisingen/Services/API/VolvoModels.swift:718`) — Windows is the more tolerant decoder here |
| Energy capabilities | `isSupported` per flag for battery/range/connection/system-status/status/type/power-status/power/estimated-time/current-limit/target keys, nested `getEnergyState` or flat (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1139`) | Same flags probed into capabilities (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:317`) |
| VOC subscription | `hasPremiumSubscription` at root or under `data` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:991`) | `vocSubscription.hasPremiumSubscription` nested object (`Sources/Hisingen/Services/API/VolvoModels.swift:370`), gap G2 |
| Command list | `data[]` items: `href` tail preferred, else `command`, `_` normalised to `-` (`Windows/src/Hisingen.Persistence/Providers/VolvoCommandCapabilities.cs:18`) | Same normalisation (`Sources/Hisingen/Services/API/VolvoModels.swift:700`) |
| Command response | `data.invokeStatus`, `data.failureReason`/`failure_reason` (literal keys), `data.readyToUnlock` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2088`) | `invokeStatus` enum mapping, `readyToUnlockUntil`, `message` (`Sources/Hisingen/Services/API/VolvoModels.swift:904`), gap G5 |

Unknowns: a missing core reading stays null and is named in the snapshot's missing list
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1848`); completeness is
Complete/Partial/Unavailable from the answered set, with rate-limiting forced to Partial
and both-endpoints-failed forced to Unavailable
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:831`). Unrecognised tokens
stay unknown rather than being guessed: charging tokens keep their raw text on Windows
(`Windows/src/Hisingen.Domain/Providers/VolvoTelemetry.cs:24`) and availability tokens
outside AVAILABLE/UNAVAILABLE read as null
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1899`). Unit conversion is
canonical on both platforms (miles/mph → km, kW → W, consumption spellings normalised;
`Windows/src/Hisingen.Domain/Providers/VolvoTelemetry.cs:332`,
`Sources/Hisingen/Services/API/VolvoModels.swift:71`).

Per-model and capability gating differences worth recording:

- Powertrain classification: Windows tries `fuelType`, then falls back to `driveType`, and
  attaches factory PHEV battery references by model/year
  (`Windows/src/Hisingen.Domain/Providers/VolvoTelemetry.cs:139`); macOS classifies from
  `fuelType` alone (`Sources/Hisingen/Services/API/VolvoModels.swift:225`). Both treat
  `NONE` as BEV.
- The VOC subscription read is PHEV-only on both: Windows remembers the discovered
  powertrain and skips otherwise (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:753`);
  macOS gates on the classified powertrain (`Sources/Hisingen/Services/API/VolvoAPI+Subscription.swift:38`).
- Energy-capabilities probing: Windows also reads `isSupported` flags out of the vehicle
  detail payload at discovery (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1779`)
  in addition to the capabilities endpoint; macOS probes only the endpoint response
  (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:317`), gap G16.
- Location is only requested when the recorded grant may carry `location:read` (unknown
  record still reads) on both platforms
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:918`,
  `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:42`).

## Error handling, retry, timeouts, pinning

| Behaviour | Windows | macOS |
| --- | --- | --- |
| HTTP status → error code | 400 `bad_request`, 401 `unauthorized`, 403 `forbidden`, 429 `rate_limited` (+ parsed `Retry-After`), ≥500 `server_error`; error bodies are redacted before surfacing (`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:470`) | Shared status ladder into Volvo error cases (`Sources/Hisingen/Services/API/VolvoServiceError.swift:92`) |
| Timeout / network | Client timeout 20 s for the Volvo named client (`Windows/src/Hisingen.Persistence/Http/TypedHttpClientFactory.cs:131`); a transport timeout surfaces as 408 `request_timeout`, a network failure as status 0 `network_error` (`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:433`) | Ephemeral session, 20 s request / 30 s resource timeouts (`Sources/Hisingen/Services/API/VolvoAPI.swift:846`) |
| Redirects | `AllowAutoRedirect: false` for every named client (`Windows/src/Hisingen.Persistence/Http/TypedHttpClientFactory.cs:127`) | Default session behaviour; no Volvo-specific redirect handling in the traced files |
| Retry on 429 | One GET-only retry after a usable `Retry-After` within the client's 5 s budget; writes never retry (`Windows/src/Hisingen.Persistence/Http/RetryAfterDelegatingHandler.cs:37`) | No transport-level retry; 429 is classified with its `Retry-After` and left to the refresh backoff (`Sources/Hisingen/Services/API/VolvoServiceError.swift:100`) |
| Retry on 401 | Renew once and replay the read once (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2145`) | Renew once and replay once; a 401 body mentioning the VCC API key becomes `appNotConfigured` (`Sources/Hisingen/Services/API/VolvoAPI.swift:643`) |
| Partial reads | One failed of energy/status leaves the other's readings; both failed is Unavailable (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:696`). Optional endpoints fail alone and stand down (below) | Optional endpoints fail alone via the `optional` wrapper; request-level failures (auth, 429, server, network) propagate (`Sources/Hisingen/Services/API/VolvoAPI.swift:788`) |
| Command outcome unknown | HTTP 0/408/≥500, unreadable 2xx body, timeout-status tokens and unrecognised statuses all throw outcome-unknown (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2076`) | Timeout/connection loss after the request left, 5xx and unreadable 2xx are outcome-unknown; errors raised before sending are not (`Sources/Hisingen/Services/API/VolvoAPI.swift:288`, `:351`) |
| Command quota | POSTs serialised with a minimum 6 s gap (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2059`); command list cached 15 minutes as quota protection (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1915`) | 6 s chained throttle (`Sources/Hisingen/Services/API/VolvoAPI.swift:367`); 15-minute command-list freshness (`Sources/Hisingen/Services/API/VolvoAPI.swift:177`) |
| Certificate pinning | None in the Volvo path: the shared factory builds a plain `SocketsHttpHandler` with no validation callback (`Windows/src/Hisingen.Persistence/Http/TypedHttpClientFactory.cs:78`) | None in the Volvo path: a plain ephemeral `URLSession` (`Sources/Hisingen/Services/API/VolvoAPI.swift:847`) — *inference from absence: neither traced transport overrides certificate validation* |
| Endpoint trust checks | Authorization endpoint must be absolute HTTPS with no reserved duplicate query keys (`Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:44`); redirect host must be on the approved list (`Windows/src/Hisingen.Persistence/Security/OAuthCallbackAuthority.cs:68`); VINs are escaped into paths (`Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:641`) | Callback registration checks (`Sources/Hisingen/Services/API/VolvoCallback.swift:75`); image URLs must be HTTPS (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:581`) |

Stand-downs for optional endpoints: Windows keeps per-VIN/per-endpoint stand-downs only in
memory (403/404/410 → 1 hour, other failures and unreadable bodies → 5 minutes, 401 exempt)
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:966`), cleared on sign-out
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1376`). macOS uses a durable
backoff store with the same 1-hour/5-minute split, preserved across session resets
(`Sources/Hisingen/Services/API/VolvoAPI.swift:774`,
`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:147`). Optional-endpoint TTLs
are the same numbers with different membership — Windows caches statistics/brakes/location
15 min, tyres/diagnostics/warnings/engine 5 min, capabilities/subscription 1 hour
(`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:958`); macOS additionally
caches odometer and fuel for 15 min and command-accessibility for 5 min
(`Sources/Hisingen/Services/API/VolvoAPI.swift:803`), feeding gap G8.

## Gaps vs macOS

Each gap states the Windows behaviour first, with the macOS counterpart second.

- **G1 — Token revocation missing on Windows.** Windows sign-out purges local credential
  slots and in-memory state only (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1362`).
  macOS sends a best-effort `POST …/openid-connect/revoke` with
  `token` + `token_type_hint=refresh_token` for Volvo ID clients
  (`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:178`,
  URL at `Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:46`); legacy clients get
  no revocation call on macOS either.
- **G2 — VOC subscription payload shape mismatch.** Windows reads a flat
  `hasPremiumSubscription` at the root or under `data`
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:991`). The shape macOS
  decodes (and its sanitized fixture uses) is a nested `vocSubscription` object
  (`Sources/Hisingen/Services/API/VolvoModels.swift:370`). On that shape the Windows read
  returns no flag.
- **G3 — macOS-consumed fuel/energy fields Windows does not read.** macOS surfaces fuel
  litres (`Sources/Hisingen/Services/API/VolvoModels.swift:683`), charging type, charger
  power status and estimated-time-to-full
  (`Sources/Hisingen/Services/API/VolvoModels.swift:254`,
  `Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:446`), and manual-trip average
  speed (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:499`). The Windows Volvo
  provider's consumed-field lists contain none of these
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:711` and `:1005`);
  `chargingType`/`chargerPowerStatus` appear on Windows only as capability-flag names
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1146`).
- **G4 — Availability reason and degraded-field reasons are dropped on Windows.** Windows
  reduces `availabilityStatus` to a boolean (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1891`)
  and its wrapped-number reader keeps only value/status/unit
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1862`). macOS maps
  `unavailableReason` codes (`NO_INTERNET`, `POWER_SAVING_MODE`, `CAR_IN_USE`, …) to a
  display reason (`Sources/Hisingen/Services/API/VolvoModels.swift:781`) and attaches
  per-field degraded readings to the provider report
  (`Sources/Hisingen/Services/API/VolvoScopeCatalog.swift:119`).
- **G5 — Command outcome mapping is lossier on Windows.** Windows maps its rejected-status
  list to a plain `rejected` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2106`),
  treats `UNKNOWN` and timeout tokens as outcome-unknown
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2116`), throws
  outcome-unknown on any unrecognised status
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2130`), and ignores
  `readyToUnlockUntil` and `message` (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2097`).
  macOS maps every documented `invokeStatus` to an outcome or a specific failure reason
  (`Sources/Hisingen/Services/API/VolvoModels.swift:927`), deliberately does not fail
  `UNKNOWN` (`Sources/Hisingen/Services/API/VolvoModels.swift:937`), falls back to
  `accepted` when no outcome token is present
  (`Sources/Hisingen/Services/API/VolvoAPI.swift:343`), and includes the ready-to-unlock
  countdown (`Sources/Hisingen/Services/API/VolvoAPI.swift:331`).
- **G6 — Dead-grant classification (field-exact since the 2026-12-11 hardening).** Windows now
  deletes the stored read grant only when a failed refresh body's top-level `error` field is
  exactly `invalid_grant` or `expired_token`
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1671`), and logs the parsed code
  (`volvo-dead-grant: oauth:<code>`) at purge time; Polestar logs `polestar-dead-grant` likewise.
  This matches the macOS dead set (`Sources/Hisingen/Services/API/OAuthErrorBody.swift:8`) and its
  purge (`Sources/Hisingen/Services/API/VolvoAPI.swift:575`). Still Windows-narrower: macOS
  distinguishes `invalid_client`/`unauthorized_client` as rejected app credentials
  (`Sources/Hisingen/Services/API/VolvoAPI.swift:601`), which Windows still surfaces generically.
  (Earlier revision of this map described the pre-hardening substring match on `invalid_grant` only.)
- **G7 — Split read/write grants are Windows-only.** Windows demands a separate write
  grant (its own sign-in, userinfo subject binding and per-command refresh) for every
  Volvo command except climate (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:537`,
  `:1591`, `:2047`). macOS dispatches all commands on the single session token after a
  scope/capability gate (`Sources/Hisingen/Services/API/VolvoAPI+Commands.swift:60`,
  `Sources/Hisingen/Domain/CapabilityGate.swift:138`). Practical consequence in code:
  restricted scopes earned at a Windows *read* sign-in do not by themselves authorise a
  non-climate command.
- **G8 — The merged `/status` read changes gating and caching.** Windows always fetches
  odometer + fuel + command-accessibility with every telemetry read
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:689`,
  `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:358`) and holds no
  cache for them (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:958`).
  macOS fetches each only when its feature/powertrain gate asks
  (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:45`, `:67`, `:104`) and caches
  odometer/fuel 15 min and command-accessibility 5 min
  (`Sources/Hisingen/Services/API/VolvoAPI.swift:809`). Windows also gates `engine-status`
  on a non-null fuel level alone (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:913`);
  macOS additionally pulls it for charging/battery features on non-BEV powertrains
  (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:96`).
- **G9 — Optional-endpoint stand-downs are in-memory on Windows, durable and coalesced on
  macOS.** Windows stand-downs live in process dictionaries and are cleared by sign-out
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:289`, `:1376`), and its
  optional loop is sequential with no in-flight sharing
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:759`). macOS persists
  stand-downs in `ProviderBackoffStore`, preserves them across resets
  (`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:147`), and coalesces
  concurrent reads of one endpoint onto one flight
  (`Sources/Hisingen/Services/API/VolvoAPI.swift:724`).
- **G10 — Discovery fallback and detail caching differ.** Windows throws
  `VolvoDiscoveryException` on a refused or unreadable vehicle list and distinguishes it
  from an empty garage (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:645`);
  it re-reads each VIN's details on every discovery with a summary fallback per VIN
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1748`). macOS caches
  vehicle details for the session (`Sources/Hisingen/Services/API/VolvoAPI.swift:456`) and
  degrades a non-request-level discovery failure to the saved-VIN placeholder
  (`Sources/Hisingen/Services/API/VolvoAPI.swift:436`).
- **G11 — Token-request wire format differs.** Windows sends `client_id` in the code and
  refresh bodies (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1558`,
  `:1490`; the direct verifier login does the same at
  `Windows/src/Hisingen.Persistence/Providers/VolvoHttpTransport.cs:181`). macOS sends only
  the grant fields plus Basic auth (`Sources/Hisingen/Services/API/VolvoAPI.swift:471`,
  `:553`). Whether the extra field matters to either identity system is *inference only*;
  no live call was made for this map.
- **G12 — Command-list envelope tolerance.** Windows accepts only a `data` array
  (`Windows/src/Hisingen.Persistence/Providers/VolvoCommandCapabilities.cs:15`) and throws
  on an unreadable 200 body (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1956`).
  macOS accepts either the envelope or a bare array
  (`Sources/Hisingen/Services/API/VolvoAPI.swift:696`).
- **G13 — Engine runtime: strict rejection vs clamping.** Windows refuses engine start
  without sending when `minutes` is not an integer in 1–15
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:2034`). macOS clamps the
  runtime into 1–15 (`Sources/Hisingen/Services/API/VolvoAPI.swift:271`).
- **G14 — Vehicle images: byte download lives in different layers.** macOS downloads and
  caches exterior/interior image bytes inside the provider (HTTPS only, 5 MB cap)
  (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:579`). Windows exposes only
  validated HTTPS URIs from the adapter
  (`Windows/src/Hisingen.Persistence/Refresh/VolvoProviderAdapter.cs:126`); fetching, if
  any, is a consumer's job outside the Volvo provider.
- **G15 — Userinfo subject binding is Windows-only.** Windows reads `sub` from userinfo to
  bind the command grant to the read account and re-verifies it on every command-token
  refresh (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1579`, `:1630`).
  macOS stores only which identity *system* issued the session
  (`Sources/Hisingen/Services/API/VolvoAPI+Authentication.swift:104`) and has no Volvo
  userinfo call among its identity URLs
  (`Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:21`).
- **G16 — Lifetime bound and capability-probe source.** Windows rejects token lifetimes
  over one year (`Windows/src/Hisingen.Persistence/Security/TokenLifecycle.cs:9`); macOS
  accepts any positive `expires_in` (`Sources/Hisingen/Services/API/VolvoAPI.swift:623`).
  Windows also derives energy capability flags from the discovery detail payload
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:1779`) where macOS probes
  only the capabilities endpoint
  (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:317`).

## Documented but not implemented in code

Labelled *not-implemented-in-code*: mentioned by code comments or repository docs, with no
corresponding call in either traced implementation.

- `conve:navigation` scope — deliberately never requested (nothing reads it; it can expose
  destinations), `Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:53`. The
  Windows scope lists likewise omit it
  (`Windows/src/Hisingen.Persistence/Security/AuthorizationRequestBuilder.cs:137`).
- `conve:connectivity_status` and `conve:environment` scopes — formerly requested on
  macOS, removed because nothing reads those endpoints and an unapproved scope fails the
  whole authorization, `Sources/Hisingen/Services/API/VolvoIdentityProvider.swift:56`.
  Not requested on Windows either (same lists).
- Climate-*status* GET and software/OTA resources — macOS records climate as command-only
  (every GET spelling 404s) and software as unreported
  (`Sources/Hisingen/Services/API/VolvoAPI+Telemetry.swift:193`). Windows has no such path
  in its now-status allowlist
  (`Windows/src/Hisingen.Persistence/Providers/VolvoProvider.cs:230`). The 2026-08 sweep
  results behind this (`/environment`, `/climatization-status`, `/software`, `/ota` → 404;
  Energy v1 and Extended Vehicle API → 410) are recorded in
  [../api/volvo.md](../api/volvo.md) at "Supported endpoints".
- Sent-command status polling (`GET …/commands/{id}`) — removed in Connected Vehicle v2;
  the command response is synchronous and neither platform polls
  (`Sources/Hisingen/Services/API/VolvoModels.swift:897`).
- Window, tailgate, trunk, cleaning, charge-target/limit, schedule and OTA *commands* on
  Volvo — no invocation path exists in either command catalog
  (`Sources/Hisingen/Domain/VolvoCommandCatalog.swift:30`,
  `Windows/src/Hisingen.Persistence/Providers/VolvoCommandSink.cs:24`); the user-facing
  matrix agrees in [../remote-controls.md](../remote-controls.md).
- Climate temperature/seat-heater parameters — the public climatization endpoint accepts
  no such body, so both platforms send `{}` (see Commands). Recorded in
  [../api/volvo.md](../api/volvo.md), "Remote commands".

## Existing docs

- [../api/volvo.md](../api/volvo.md) is the macOS endpoint/field reference and remains the
  prose source for payload shapes; this map adds the Windows logical-path layer and the
  parity column rather than duplicating it. Its gateway paragraph still names only the
  legacy identity host — the code on both platforms now selects legacy vs Volvo ID by
  client-ID prefix (Overview).
- [../api/errors-and-rate-limits.md](../api/errors-and-rate-limits.md) states Volvo never
  parses `Retry-After`; the traced code now parses it at the classification call sites
  (`Sources/Hisingen/Services/API/VolvoAPI.swift:620`) and on Windows returns it in the
  telemetry snapshot (`Windows/src/Hisingen.Persistence/Refresh/VolvoProviderAdapter.cs:95`).
  Treat that doc's Volvo row as stale.
- [NOW-PARITY.md](NOW-PARITY.md) says the Volvo production command sink remains
  unavailable and live delivery is unverified. The first half is superseded by the
  transport-backed sink wired in composition (Commands); the unverified-live half still
  matches the code trace — nothing here was exercised against a real account.
- [PROVIDER-VALIDATION-MATRIX.md](PROVIDER-VALIDATION-MATRIX.md) already records the
  deterministic-only status of Volvo live OAuth; this map changes no claim there.
- Setup instructions (own developer application, exact callback URL) live in
  [../install.md](../install.md); command availability semantics in
  [../remote-controls.md](../remote-controls.md). Both are linked, not copied.

## Scope and limits

Trace covers `Windows/src/Hisingen.Persistence/Providers/Volvo*`,
`Windows/src/Hisingen.Persistence/Auth/VolvoSignInHost.cs`, the shared HTTP/OAuth helpers
they call, `Sources/Hisingen/Services/API/Volvo*` and the two Volvo domain files. Test
fixtures were used only to confirm payload shapes (G2). Anything the code does not decide —
for example whether Volvo's legacy token endpoint accepts the extra `client_id` body field
(G11) — is marked *inference* and was not exercised live.
