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
                items.append(CommandPaletteItem(id: "tab:now", title: L10n.text("Go to Now"), symbol: BuiltInTab.vehicle.symbol, category: .navigation, shortcutHint: hint, keywords: words(["now", "overview", "battery", "home"], "Overview", "Battery", "Range")))
            case .builtIn(.controls):
                items.append(CommandPaletteItem(id: "tab:plan", title: L10n.text("Go to Plan"), symbol: BuiltInTab.controls.symbol, category: .navigation, shortcutHint: hint, keywords: words(["plan", "controls", "climate", "schedule", "charging"], "Climate", "Charging", "Schedules", "Routines")))
            case .builtIn(.history):
                items.append(CommandPaletteItem(id: "tab:log", title: L10n.text("Go to Log"), symbol: BuiltInTab.history.symbol, category: .navigation, shortcutHint: hint, keywords: words(["log", "history", "trips", "sessions", "export"], "History", "Trips", "Charging Sessions", "Export")))
            case .builtIn(.info):
                items.append(CommandPaletteItem(id: "tab:car", title: L10n.text("Go to Car"), symbol: BuiltInTab.info.symbol, category: .navigation, shortcutHint: hint, keywords: words(["car", "info", "specs", "tyres", "diagnostics"], "Vehicle", "Tyres", "Software", "Location")))
            case .builtIn(.settings):
                break
            case .custom(let id):
                if let custom = composition.customTab(id) {
                    items.append(CommandPaletteItem(id: "tab:custom:\(id)", title: custom.name, symbol: custom.symbol, category: .navigation, shortcutHint: hint, keywords: [custom.name]))
                }
            }
        }

        // Window & App
        items.append(CommandPaletteItem(id: "action:refresh", title: L10n.text("Refresh Telemetry"), symbol: "arrow.clockwise", category: .window, shortcutHint: "⌘R", keywords: words(["refresh", "sync", "update"], "Refresh")))
        items.append(CommandPaletteItem(id: "action:detach", title: L10n.text("Open Dashboard Window"), symbol: "macwindow.on.rectangle", category: .window, shortcutHint: hotkeys.detachDashboard.displayLabel, keywords: words(["window", "detach", "dashboard", "history"], "Window", "Dashboard", "History")))
        items.append(CommandPaletteItem(id: "action:settings", title: L10n.text("Open Settings"), symbol: "gearshape", category: .window, shortcutHint: "⌘,", keywords: words(["settings", "preferences", "account", "hotkeys"], "Settings", "Account", "Keyboard Shortcuts")))

        // Settings pages, found by the names of the settings on them.
        for page in SettingsDestination.allCases where page != .overview {
            items.append(CommandPaletteItem(
                id: "settings:\(page.rawValue)", title: page.title, subtitle: L10n.text("Settings"), symbol: "gearshape",
                category: .window, keywords: ["settings"] + page.controlLabels))
        }

        // Vehicles in garage
        for (index, vin) in fleet.vehicles.enumerated() {
            let name = VehicleMenuEntry.name(vin: vin, fleet: fleet, preferences: preferences)
            let hint = index < 9 ? "⌃⌥\(index + 1)" : nil
            items.append(CommandPaletteItem(
                id: "car:\(vin)",
                title: name,
                subtitle: vin == activeVin ? L10n.text("Active vehicle") : L10n.text("Switch vehicle"),
                symbol: "car.2",
                category: .vehicle,
                shortcutHint: hint,
                keywords: words(["switch", "car", "vehicle", name], "Vehicle")
            ))
        }

        if let state { items += CommandPaletteCommands(gate: cardContext(state).gate).offers().map(\.item) }
        return items
    }

    /// English search words plus what the interface calls the same things.
    private func words(_ english: [String], _ keys: String...) -> [String] {
        english + keys.map { L10n.text($0) }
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
        default:
            if item.category == .command {
                guard let state else { return }
                let gate = cardContext(state).gate
                CommandPaletteCommands(gate: gate).command(for: item.id).map(gate.send)
            } else if item.id.hasPrefix("tab:custom:") {
                open(.custom(String(item.id.dropFirst("tab:custom:".count))))
            } else if item.id.hasPrefix("car:") {
                onSelectCar(String(item.id.dropFirst("car:".count)))
            } else if item.id.hasPrefix("settings:"),
                      let page = SettingsDestination(rawValue: String(item.id.dropFirst("settings:".count))) {
                navigateToSettings(page)
            }
        }
    }
}
