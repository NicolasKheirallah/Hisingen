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

        // Navigation
        items.append(CommandPaletteItem(id: "tab:now", title: L10n.text("Go to Now"), symbol: "gauge.with.dots.needle.67percent", category: .navigation, shortcutHint: "⌘1", keywords: ["now", "overview", "battery", "home"]))
        items.append(CommandPaletteItem(id: "tab:plan", title: L10n.text("Go to Plan"), symbol: "slider.horizontal.3", category: .navigation, shortcutHint: "⌘2", keywords: ["plan", "controls", "climate", "schedule", "charging"]))
        items.append(CommandPaletteItem(id: "tab:log", title: L10n.text("Go to Log"), symbol: "chart.xyaxis.line", category: .navigation, shortcutHint: "⌘3", keywords: ["log", "history", "trips", "sessions", "export"]))
        items.append(CommandPaletteItem(id: "tab:car", title: L10n.text("Go to Car"), symbol: "car.fill", category: .navigation, shortcutHint: "⌘4", keywords: ["car", "info", "specs", "tyres", "diagnostics"]))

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

        // Remote commands (dispatched through the standard capability & confirmation pipeline)
        if state != nil {
            items.append(CommandPaletteItem(id: "cmd:lock", title: L10n.text("Lock Vehicle"), symbol: "lock.fill", category: .command, keywords: ["lock", "doors", "security"]))
            items.append(CommandPaletteItem(id: "cmd:unlock", title: L10n.text("Unlock Vehicle"), symbol: "lock.open", category: .command, keywords: ["unlock", "doors", "security"]))
            items.append(CommandPaletteItem(id: "cmd:climate-start", title: L10n.text("Start Cabin Climate"), symbol: "fan", category: .command, keywords: ["climate", "heat", "cool", "precondition"]))
            items.append(CommandPaletteItem(id: "cmd:climate-stop", title: L10n.text("Stop Cabin Climate"), symbol: "fan.slash", category: .command, keywords: ["climate", "stop"]))
            items.append(CommandPaletteItem(id: "cmd:charge-now", title: L10n.text("Charge Now"), symbol: "bolt.fill", category: .command, keywords: ["charge", "override", "charging"]))
            items.append(CommandPaletteItem(id: "cmd:honk", title: L10n.text("Honk and Flash Vehicle"), symbol: "horn", category: .command, keywords: ["honk", "flash", "locate", "lights"]))
            items.append(CommandPaletteItem(id: "cmd:preclean", title: L10n.text("Start Cabin Pre-Cleaning"), symbol: "wind", category: .command, keywords: ["clean", "air", "purify"]))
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
            if item.id.hasPrefix("car:") {
                onSelectCar(String(item.id.dropFirst("car:".count)))
            }
        }
    }
}
