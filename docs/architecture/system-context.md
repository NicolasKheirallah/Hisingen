# System context

What Hisingen connects to, and why. Every connection goes directly from the user's Mac, and none passes through a Hisingen server. The diagram shows the vehicle providers and the default connections. The table below lists every system.

```mermaid
C4Context
    Person(user, "Vehicle owner", "Runs Hisingen on their own Mac")

    System(hisingen, "Hisingen", "macOS menu-bar app (AppKit + SwiftUI)")

    System_Ext(polestarId, "Polestar ID", "OIDC identity provider (undocumented client flow)")
    System_Ext(polestarGql, "Polestar GraphQL", "pc-api.polestar.com: coarse telemetry, vehicle discovery, images")
    System_Ext(c3, "C3 backend", "cnepmob.volvocars.com discovery + gRPC: detailed telemetry, schedules, OTA")
    System_Ext(pccs, "PCCS / Chronos", "api.pccs-prod.plstr.io: charge target, amp limit, remote commands")

    System_Ext(volvoId, "Volvo ID", "OAuth2 PKCE identity provider (documented)")
    System_Ext(volvoApi, "Volvo Connected Vehicle / Energy / Location API", "api.volvocars.com: REST, official Developer Portal")

    System_Ext(appleGeo, "Apple CoreLocation", "On-device/Apple-backed reverse geocoding (CLGeocoder)")
    System_Ext(openMeteo, "Open-Meteo", "Free weather API, no auth")
    System_Ext(githubApi, "GitHub Pages + Releases", "Signed Sparkle appcast and update archive")
    System_Ext(githubPages, "GitHub Pages", "Static OAuth redirect bridge for Volvo (site/oauth-callback.html)")

    System_Ext(keychain, "macOS Keychain", "Local credential storage")
    System_Ext(notifCenter, "Notification Center", "UNUserNotificationCenter")

    Rel(user, hisingen, "Signs in, views telemetry, issues remote commands")
    Rel(hisingen, polestarId, "OIDC login, token refresh")
    Rel(hisingen, polestarGql, "GraphQL queries (bearer token)")
    Rel(hisingen, c3, "gRPC-over-HTTP/2 (bearer token)")
    Rel(hisingen, pccs, "gRPC-over-HTTP/2 (bearer token)")
    Rel(hisingen, volvoId, "OAuth2 PKCE login, token refresh")
    Rel(hisingen, volvoApi, "REST (bearer token + VCC API key)")
    Rel(hisingen, appleGeo, "Coordinates, if Vehicle Location enabled")
    Rel(hisingen, openMeteo, "Coordinates, if Vehicle Weather enabled")
    Rel(hisingen, githubApi, "Signed appcast/archive, if Update Checks enabled")
    Rel(hisingen, githubPages, "Browser redirect only, no app data")
    Rel(hisingen, keychain, "Read/write tokens, passwords")
    Rel(hisingen, notifCenter, "Post/withdraw local notifications")
```

## External systems and why Hisingen talks to them

| System | Host(s) | Purpose | Optional? |
|---|---|---|---|
| Polestar ID | `polestarid.eu.polestar.com` | OIDC login and token refresh | No: required for Polestar |
| Polestar GraphQL | `pc-api.polestar.com/eu-north-1/{mystar-v2,mystar-public,app-backend}` | Vehicle discovery, coarse telemetry, studio images | No: required for Polestar |
| C3 backend | `cnepmob.volvocars.com` (discovery) + discovered gRPC host | Detailed telemetry, schedules, OTA, location, weather fallback | No: required for Polestar detail views |
| PCCS / Chronos | `api.pccs-prod.plstr.io:443` | Target SOC, amp limit, remote command invocation | No: required for Polestar charging/remote features |
| Volvo sign-in | `auth.volvocars.com` for client IDs that start with `vid-`; `volvoid.eu.volvocars.com` for the original `dc-` IDs | OAuth2 PKCE login and token refresh | No: required for Volvo |
| Volvo Connected Vehicle / Energy / Location API | `api.volvocars.com` | All Volvo telemetry and remote commands | No: required for Volvo |
| Apple CoreLocation (`CLGeocoder`) | Apple-operated | Reverse-geocode vehicle coordinates into a street address | Yes: on by default; stops when "Vehicle Location" is turned off |
| Open-Meteo | `api.open-meteo.com`, `air-quality-api.open-meteo.com` | Weather, air quality and solar radiation at the vehicle's location | Yes: on by default; stops when "Vehicle Weather" is turned off |
| NexBlue, Easee, Zaptec | `api.nexblue.com`, `api.easee.com`, `streams.easee.com` (`wss`), `api.zaptec.com` | Direct home-charger status, commands and session import | Yes: only when that charger is paired directly |
| Home Assistant | The address the reader enters, on the local network | Home-charger status, commands, plans and session import | Yes: only when Home Assistant is connected |
| Tibber | `api.tibber.com` (HTTPS and `wss`) | 15-minute prices, consumption, production and live house power | Yes: only when a Tibber home is connected |
| Perific (Enegic) | `api.enegic.com` | House-meter readings | Yes: only when a Perific meter is connected |
| Elpriset just nu.se | `www.elprisetjustnu.se` | Swedish spot prices for the Charging Planner | Yes: only when Swedish spot prices are used |
| Electricity Maps | `api.electricitymap.org` | Current carbon intensity for the grid zone | Yes: only when a token is saved |
| ENTSO-E Transparency Platform | `web-api.tp.entsoe.eu` | Day-ahead prices for European zones | Yes: only when a token is saved |
| Octopus Energy | `api.octopus.energy` | Public Agile half-hour unit rates for the planner | Yes: only when an Agile region is turned on |
| evcc | The local address the reader enters | Read-only status of one charging point | Yes: only when an address is saved |
| ntfy | `ntfy.sh`, or the server the reader enters | Phone alerts | Yes: only when chosen as the alert destination |
| GitHub Pages + Releases | `nicolaskheirallah.github.io/Hisingen/updates/appcast.xml` and GitHub release assets | Signed Sparkle feed and release notes (Pages) and the update archive (release asset) | Yes: on by default; stops when "Update Checks" is turned off |
| GitHub Pages | `nicolaskheirallah.github.io/Hisingen/oauth-callback.html` | Static bridge page: Volvo requires an `http(s)` redirect URI, so this page forwards the OAuth callback query string to Hisingen's `hisingen://` URL scheme. The page stores nothing; see [api/authentication.md](../api/authentication.md#why-an-https-callback-bridge-is-required). | No: required for Volvo sign-in |
| macOS Keychain | Local | Credential/token storage | No |
| Notification Center | Local | Charging/warning/security notifications | Yes: gated by the Notifications feature and OS permission |

Hisingen has no backend, analytics endpoint, crash reporter or advertising network, and no proxy in front of the providers. See [privacy.md](../security/privacy.md) for the data that crosses each connection.

## Provider differences

Polestar spans four hosts and three protocols: OIDC, GraphQL and gRPC. Polestar publishes no single API for what its own mobile app does, so Hisingen follows the behaviour of that app. Its documented Developer Portal is available as a read-only connection. Volvo has one documented REST API family behind one gateway. The [API overview](../api/overview.md#api-confidence) rates how well each interface is understood.
