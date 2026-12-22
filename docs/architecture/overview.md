# Architecture overview

Hisingen is one macOS process. Its SwiftPM targets are layered: `HisingenSupport`, `HisingenDomain`, `HisingenGlyphs`, `HisingenIntents`, the app executable and the widget extension. There is no backend, daemon or XPC service.

```mermaid
flowchart TB
    UI["UI: StatusItemController (AppKit), HisingenContentView and its tabs (SwiftUI)"]
    AD["AppDelegate: app shell and wiring"]
    VS["VehicleSessionController: active brand, VIN and displayed state"]
    CC["CommandCoordinator: remote commands"]
    RC["RefreshCoordinator: polling, streaming, backoff"]
    N["Notifier"]
    HC["HomeChargingModel: chargers, prices, house meter"]
    P["PolestarAPI, PolestarGRPC, Developer Portal"]
    V["VolvoAPI"]
    DB[("VehicleStateStore, SQLite")]

    AD --> VS
    AD --> CC
    AD --> HC
    AD --> N
    AD -->|render| UI
    UI -->|closures| AD
    VS --> RC
    CC --> P
    CC --> V
    RC -->|VehicleProviding| P
    RC -->|VehicleProviding| V
    RC --> DB
```

Both providers produce the same `VehicleState`. Code above the `VehicleProviding` seam reads that model and does not handle provider payloads.

## Layers

| Layer | Location under `Sources/Hisingen/` | Scope |
|---|---|---|
| UI | `UI/` | Shared. A few places check the brand, for example for badge text. |
| App shell | `App/`, `main.swift` | Shared. Builds the services and connects them. |
| Refresh, notifications, persistence, security | `Services/Refresh`, `Services/Notifications`, `Services/Persistence`, `Services/Security` | Shared. Work with `VehicleProviding`, `VehicleState` and VINs. |
| Home charging, prices | `Services/HomeCharging`, `Services/Market` | Independent of the vehicle providers. |
| Domain model | `Domain/` | Shared value types. |
| Provider contract | `Services/API/VehicleProviding.swift` | The seam. |
| Providers | `Services/API/Polestar*.swift`, `Services/API/Volvo*.swift` | Specific to one brand. |

Request construction, DTOs, decoding, capability rules and error mapping are written once per provider, because Polestar uses GraphQL and gRPC while Volvo uses REST. The compiler enforces the Support and Domain layers ([ADR 0014](../adr/0014-compiler-enforced-module-layers.md)). Services and UI are in one target, so nothing but review stops a view from reading a DTO.

## The garage

`FleetStore` owns the list of vehicles and their latest snapshots. It keeps a discovery list per brand, loads missing snapshots through `VehicleStateStore`, and produces the `FleetSnapshot` that Settings, the vehicle switcher and the menu bar tooltip read. Optimistic command values can appear in the active display state but are never stored. Clearing an account removes only that brand's vehicles.

## Further reading

| Topic | Page |
|---|---|
| External systems | [System context](system-context.md) |
| Responsibilities and failure modes of each component | [Components](components.md) |
| Launch, first render and the UI bridge | [Runtime flow](runtime.md) |
| One refresh from response to screen | [Data flow](data-flow.md) |
| Polling, streaming and backoff | [Refresh system](refresh-system.md) |
| The provider seam | [Providers](providers.md) |
| Whether a car supports a feature | [Capabilities](capabilities.md) |
| Where state lives | [State management](state-management.md), [Persistence](persistence.md) |
| Actors, locks and cancellation | [Concurrency](concurrency.md) |
| Chargers, prices and grid tariffs | [Home charging](home-charging.md) |
| Logs and the diagnostic bundle | [Logging](logging.md) |
| Themes, images and animation | [Themes and image caching](theme-and-caching-architecture.md), [Motion system](motion-system.md), [Vehicle motion](vehicle-motion.md) |
| Known debt | [Technical debt](technical-debt.md) |
