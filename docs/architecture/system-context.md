# System Context

What Hisingen talks to, and why. Everything here is a direct connection from the user's Mac; there is no Hisingen-operated server in the middle of any of these.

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
    System_Ext(githubPages, "GitHub Pages", "Static OAuth redirect bridge for Volvo (docs/oauth-callback.html)")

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

| System | Host(s) | Purpose | Opt-in? |
|---|---|---|---|
| Polestar ID | `polestarid.eu.polestar.com` | OIDC login and token refresh | No: required for Polestar |
| Polestar GraphQL | `pc-api.polestar.com/eu-north-1/{mystar-v2,mystar-public,app-backend}` | Vehicle discovery, coarse telemetry, studio images | No: required for Polestar |
| C3 backend | `cnepmob.volvocars.com` (discovery) + discovered gRPC host | Detailed telemetry, schedules, OTA, location, weather fallback | No: required for Polestar detail views |
| PCCS / Chronos | `api.pccs-prod.plstr.io:443` | Target SOC, amp limit, remote command invocation | No: required for Polestar charging/remote features |
| Volvo ID | `volvoid.eu.volvocars.com` | OAuth2 PKCE login and token refresh | No: required for Volvo |
| Volvo Connected Vehicle / Energy / Location API | `api.volvocars.com` | All Volvo telemetry and remote commands | No: required for Volvo |
| Apple CoreLocation (`CLGeocoder`) | Apple-operated | Reverse-geocode vehicle coordinates into a street address | **No**: on by default; stops when "Vehicle Location" is turned off |
| Open-Meteo | `api.open-meteo.com` | Weather at the vehicle's parked location | **No**: on by default; stops when "Vehicle Weather" is turned off |
| NexBlue, Easee, Zaptec | `api.nexblue.com`, `api.easee.com`, `api.zaptec.com` | Direct home-charger status, commands and session import | **Yes**: only when that charger is paired directly |
| Home Assistant | The address the reader enters, on the local network | Home-charger status, commands, plans and session import | **Yes**: only when Home Assistant is connected |
| Tibber | `api.tibber.com` (HTTPS and `wss`) | 15-minute prices, consumption, production and live house power | **Yes**: only when a Tibber home is connected |
| Perific (Enegic) | `api.enegic.com` | House-meter readings | **Yes**: only when a Perific meter is connected |
| Elpriset just nu.se | `www.elprisetjustnu.se` | Swedish spot prices for the Charging Planner | **Yes**: only when Swedish spot prices are used |
| Electricity Maps | `api.electricitymap.org` | Live grid carbon line for Swedish price zones | **Yes**: only when a token is saved |
| GitHub Pages + Releases | `nicolaskheirallah.github.io/Hisingen/updates/appcast.xml` and GitHub release assets | Signed Sparkle feed and release notes (Pages) and the update archive (release asset) | **No**: on by default; stops when "Update Checks" is turned off |
| GitHub Pages | `nicolaskheirallah.github.io/Hisingen/oauth-callback.html` | Static bridge page: Volvo requires an `http(s)` redirect URI, so this page forwards the OAuth callback query string to Hisingen's `hisingen://` URL scheme. It never sees or stores anything; see [api/authentication.md](../api/authentication.md#volvo-oauth2-pkce-with-a-redirect-uri-bridge). | No: required for Volvo sign-in |
| macOS Keychain | Local | Credential/token storage | No |
| Notification Center | Local | Charging/warning/security notifications | **Yes**: gated by the Notifications feature and OS permission |

Not present: no Hisingen-operated backend, no analytics/telemetry endpoint, no crash reporter, no ad network, no gRPC/GraphQL proxy. Every non-Apple network call in the app is to Polestar, Volvo, Open-Meteo, GitHub, a home-charging vendor, Tibber, Perific, Elpriset just nu.se, Electricity Maps or the Home Assistant address the reader entered, and every one of those is enumerated above; see [security/privacy.md](../security/privacy.md) for what data crosses each connection.

## Two provider surfaces, one shared client

Note that Polestar alone spans four hosts and three protocols (OIDC, GraphQL, hand-rolled gRPC) because Hisingen is reconstructing what the official Polestar mobile app does; there is no single documented Polestar API. Volvo is one documented REST API family behind one gateway. This asymmetry shows up throughout the codebase; see [api/overview.md](../api/overview.md#api-confidence) for the confidence rating on each.
