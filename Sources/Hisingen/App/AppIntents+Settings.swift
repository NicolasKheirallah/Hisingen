import AppIntents
import AppKit
@testable import HisingenDomain
@testable import HisingenSupport

/// The Settings pages a shortcut can open. The titles are fixed text because the system reads them
/// from the app's metadata without running it.
enum SettingsPageOption: String, AppEnum {
    case overview, accounts, vehicles, features, appearance, menuBarPanel, tabsAndCards, general
    case electricity, automations, notifications, privacyData, updates

    static let typeDisplayRepresentation: TypeDisplayRepresentation = TypeDisplayRepresentation(name: "Settings Page")
    static let caseDisplayRepresentations: [SettingsPageOption: DisplayRepresentation] = [
        .overview: DisplayRepresentation(title: "Overview"),
        .accounts: DisplayRepresentation(title: "Connections"),
        .vehicles: DisplayRepresentation(title: "Vehicles"),
        .features: DisplayRepresentation(title: "Data & Controls"),
        .appearance: DisplayRepresentation(title: "Appearance"),
        .menuBarPanel: DisplayRepresentation(title: "Menu Bar & Panel"),
        .tabsAndCards: DisplayRepresentation(title: "Tabs & Cards"),
        .general: DisplayRepresentation(title: "General"),
        .electricity: DisplayRepresentation(title: "Electricity"),
        .automations: DisplayRepresentation(title: "Automations"),
        .notifications: DisplayRepresentation(title: "Notifications"),
        .privacyData: DisplayRepresentation(title: "Privacy & Data"),
        .updates: DisplayRepresentation(title: "About & Updates")
    ]

    var destination: SettingsDestination? { SettingsDestination(linkName: rawValue) }
}

struct OpenSettingsPageIntent: AppIntent {
    static let title: LocalizedStringResource = "Open Settings Page"
    static let description = IntentDescription("Opens Hisingen's settings on the page you choose.")
    static let openAppWhenRun = true

    @Parameter(title: "Page", default: .overview)
    var page: SettingsPageOption

    @MainActor
    func perform() async throws -> some IntentResult {
        (NSApp.delegate as? AppDelegate)?.showSettingsWindow(destination: page.destination)
        return .result()
    }
}
