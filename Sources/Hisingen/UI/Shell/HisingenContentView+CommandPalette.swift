import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension Notification.Name {
    static let hisingenToggleCommandPalette = Notification.Name("io.kheirallah.hisingen.toggleCommandPalette")
    static let hisingenOpenDetachedDashboard = Notification.Name("io.kheirallah.hisingen.openDetachedDashboard")
}

extension HisingenContentView {
    func buildCommandPaletteItems() -> [CommandPaletteItem] {
        var items: [CommandPaletteItem] = []
        let hotkeys = preferences.globalHotkeys

        // Navigation (derived from visible tabs so ⌘1–⌘9 hints match active tab order)
        let composition = preferences.displayedTabComposition
        for (index, tab) in composition.visibleTabs().enumerated() {
            let hint = index < 9 ? "⌘\(index + 1)" : nil
            switch tab {
            case .builtIn(.vehicle):
                items.append(CommandPaletteItem(id: "tab:now", title: L10n.text("Go to Now"), symbol: BuiltInTab.vehicle.symbol, category: .navigation, shortcutHint: hint, keywords: ["now", "overview", "battery", "home"]))
            case .builtIn(.controls):
                items.append(CommandPaletteItem(id: "tab:plan", title: L10n.text("Go to Plan"), symbol: BuiltInTab.controls.symbol, category: .navigation, shortcutHint: hint, keywords: ["plan", "controls", "climate", "schedule", "charging"]))
            case .builtIn(.history):
                items.append(CommandPaletteItem(id: "tab:log", title: L10n.text("Go to Log"), symbol: BuiltInTab.history.symbol, category: .navigation, shortcutHint: hint, keywords: ["log", "history", "trips", "sessions", "export"]))
            case .builtIn(.info):
                items.append(CommandPaletteItem(id: "tab:car", title: L10n.text("Go to Car"), symbol: BuiltInTab.info.symbol, category: .navigation, shortcutHint: hint, keywords: ["car", "info", "specs", "tyres", "diagnostics"]))
            case .builtIn(.settings):
                break
            case .custom(let id):
                if let custom = composition.customTab(id) {
                    items.append(CommandPaletteItem(id: "tab:custom:\(id)", title: custom.name, symbol: custom.symbol, category: .navigation, shortcutHint: hint, keywords: [custom.name]))
                }
            }
        }

        // Window & App
        items.append(CommandPaletteItem(id: "action:refresh", title: L10n.text("Refresh Telemetry"), symbol: "arrow.clockwise", category: .window, shortcutHint: "⌘R", keywords: ["refresh", "sync", "update"]))
        items.append(CommandPaletteItem(id: "action:detach", title: L10n.text("Open Dashboard Window"), symbol: "macwindow.on.rectangle", category: .window, shortcutHint: hotkeys.detachDashboard.displayLabel, keywords: ["window", "detach", "dashboard", "history"]))
        items.append(CommandPaletteItem(id: "action:settings", title: L10n.text("Open Settings"), symbol: "gearshape", category: .window, shortcutHint: "⌘,", keywords: ["settings", "preferences", "account", "hotkeys"]))

        // Vehicles in garage
        for (index, vin) in fleet.vehicles.enumerated() {
            let snapshot = fleet.snapshot(for: vin)
            let name = preferences.formattedVehicleTitle(
                vin: vin,
                modelName: snapshot?.identity.modelName,
                modelYear: snapshot?.identity.modelYear,
                registrationNo: snapshot?.identity.registrationNo,
                fallbackBrand: snapshot?.model.brand ?? commandBrand
            )
            let hint = index < 9 ? "⌃⌥\(index + 1)" : nil
            items.append(CommandPaletteItem(
                id: "car:\(vin)",
                title: name,
                subtitle: vin == activeVin ? L10n.text("Active vehicle") : L10n.text("Switch vehicle"),
                symbol: "car.2",
                category: .vehicle,
                shortcutHint: hint,
                keywords: ["switch", "car", "vehicle", name]
            ))
        }

        // Remote commands (gated by opt-in feature switches and vehicle capability profile)
        if let state {
            let profile = state.capabilityProfile
            let enabled = preferences.features.enabled
            let allows: (AppFeature, VehicleCapability) -> Bool = { feature, capability in
                enabled.contains(feature) && profile.support(for: capability) != .unavailable
            }
            if allows(.remoteLocks, .locks) {
                items.append(CommandPaletteItem(id: "cmd:lock", title: L10n.text("Lock Vehicle"), symbol: "lock", category: .command, keywords: ["lock", "doors", "security"]))
                if profile.support(for: .remoteUnlock) != .unavailable {
                    items.append(CommandPaletteItem(id: "cmd:unlock", title: L10n.text("Unlock Vehicle"), symbol: "lock.open", category: .command, keywords: ["unlock", "doors", "security"]))
                }
            }
            if allows(.remoteClimate, .climateStartStop) {
                items.append(CommandPaletteItem(id: "cmd:climate-start", title: L10n.text("Start Cabin Climate"), symbol: "fan", category: .command, keywords: ["climate", "heat", "cool", "precondition"]))
                items.append(CommandPaletteItem(id: "cmd:climate-stop", title: L10n.text("Stop Cabin Climate"), symbol: "fan.slash", category: .command, keywords: ["climate", "stop"]))
            }
            if allows(.remoteCharging, .chargingScheduleOverride) {
                items.append(CommandPaletteItem(id: "cmd:charge-now", title: L10n.text("Charge Now"), symbol: "bolt", category: .command, keywords: ["charge", "override", "charging"]))
            }
            if allows(.remoteHonkFlash, .honkAndFlash) {
                items.append(CommandPaletteItem(id: "cmd:honk", title: L10n.text("Honk and Flash Vehicle"), symbol: "horn", category: .command, keywords: ["honk", "flash", "locate", "lights"]))
            }
            if allows(.remotePreCleaning, .preCleaning) {
                items.append(CommandPaletteItem(id: "cmd:preclean", title: L10n.text("Start Cabin Pre-Cleaning"), symbol: "aqi.medium", category: .command, keywords: ["clean", "air", "purify"]))
            }
        }
        return items
    }

    func handleCommandPaletteItem(_ item: CommandPaletteItem) {
        switch item.id {
        case "tab:now": open(.vehicle)
        case "tab:plan": open(.controls)
        case "tab:log": open(.history)
        case "tab:car": open(.info)
        case "action:refresh": onRefresh()
        case "action:detach":
            NotificationCenter.default.post(name: .hisingenOpenDetachedDashboard, object: nil)
        case "action:settings": onSettings()
        case "cmd:lock": onRemoteCommand(.lock)
        case "cmd:unlock": onRemoteCommand(.unlock)
        case "cmd:climate-start":
            onRemoteCommand(AutomationCommandPolicy.SavedClimate(preferences: preferences).startCommand)
        case "cmd:climate-stop": onRemoteCommand(.stopClimate)
        case "cmd:charge-now": onRemoteCommand(.startChargingOverride)
        case "cmd:honk": onRemoteCommand(.honkAndFlash)
        case "cmd:preclean": onRemoteCommand(.startPreCleaning)
        default:
            if item.id.hasPrefix("tab:custom:") {
                open(.custom(String(item.id.dropFirst("tab:custom:".count))))
            } else if item.id.hasPrefix("car:") {
                onSelectCar(String(item.id.dropFirst("car:".count)))
            }
        }
    }
}
