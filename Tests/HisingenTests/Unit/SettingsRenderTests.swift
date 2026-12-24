import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Renders every Settings section with sample data. Off unless `HISINGEN_SETTINGS_RENDERS` names an
/// output folder. `HISINGEN_SETTINGS_RENDER_LANGUAGE` picks the interface language.
@Suite(.serialized)
@MainActor
struct SettingsRenderTests {
    private struct Shot {
        let name: String
        var width: CGFloat = 1_020
        var dark = false
        var text: TextSize?
        var sections = SettingsSection.allCases
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_SETTINGS_RENDERS"] != nil))
    func everySection() async throws {
        let environment = ProcessInfo.processInfo.environment
        let output = URL(fileURLWithPath: try #require(environment["HISINGEN_SETTINGS_RENDERS"]))
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        let shots = [
            Shot(name: "light"),
            Shot(name: "dark", dark: true, sections: [.overview, .vehicles, .notifications, .tabsAndCards]),
            Shot(name: "narrow", width: 480, sections: [.overview, .vehicles, .electricity, .notifications]),
            Shot(name: "large-text", text: TextSize.allCases.max { $0.rawValue < $1.rawValue }, sections: [.overview, .notifications, .general])
        ]
        for shot in shots { try await render(shot, language: environment["HISINGEN_SETTINGS_RENDER_LANGUAGE"] ?? "en", to: output) }
    }

    private func render(_ shot: Shot, language: String, to output: URL) async throws {
        let scoped = ScopedPreferences(label: "SettingsRender-\(shot.name)")
        let preferences = scoped.store
        let database = VehicleDatabase.inMemory()
        let car = vehicle(vin: "YSMTEST", battery: 72, rangeKm: 310, target: 80)
        preferences.vin = "YSMTEST"
        preferences.setVehicleNickname("Winter car", for: "YSMTEST")
        preferences.appearanceMode = shot.dark ? .dark : .light
        if let text = shot.text { preferences.textSize = text }
        preferences.features = preferences.features.adding(AppFeature.remoteFeatures)
        preferences.scheduledCommands = [ScheduledCommand(hour: 7, minute: 15, weekdays: [2, 3, 4], command: .lock)]
        preferences.menuBarStyle = .custom
        preferences.settingsHistory.synchronize()
        preferences.quietHoursEnabled = true
        preferences.phoneAlertsEnabled = true
        preferences.settingsHistory.record(on: .notifications)
        let model = HomeChargingModel(preferences: preferences, database: database)
        let fleet = FleetSnapshot(configuredVINs: ["YSMTEST", "YV1TEST"], activeState: car)
        let window = NSWindow(contentRect: .zero, styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: shot.dark ? .darkAqua : .aqua)
        defer { window.close() }
        for section in shot.sections {
            guard let page = SettingsDestination.allCases.first(where: { $0.section == section }) else { continue }
            preferences.d.set(section.rawValue, forKey: "last_settings_section")
            let view = SettingsView(
                notificationPermission: .denied, state: car, fleet: fleet, database: database,
                imageCache: CarImageCache(database: database), showsHeaderBar: false,
                onSettingsChanged: { _ in }, onSignOut: { _ in },
                accountConnection: AccountConnectionModel(preferences: preferences, keychain: scoped.keychain, builtinCredentials: .init()),
                updateVersion: "9.9", request: SettingsPageRequest(page: page))
                .environment(\.preferencesStore, preferences)
                .environment(\.homeCharging, model)
                .environment(\.colorScheme, shot.dark ? .dark : .light)
                .environment(\.controlActiveState, .key)
                .defaultAppStorage(preferences.d)
            // The override lives on the thread, so nothing in here may suspend.
            try L10n.withInterfaceLanguageOverride(language) {
                let host = NSHostingView(rootView: view)
                window.contentView = host
                // Tall first, so a lazy column lays every card out; then cut to what it needs.
                let frame = NSRect(x: 0, y: 0, width: shot.width, height: 5_200)
                window.setContentSize(frame.size)
                host.frame = frame
                host.layoutSubtreeIfNeeded()
                RunLoop.main.run(until: Date().addingTimeInterval(0.35))
                host.layoutSubtreeIfNeeded()
                let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: frame))
                host.cacheDisplay(in: frame, to: bitmap)
                let png = try #require(bitmap.representation(using: .png, properties: [:]))
                try png.write(to: output.appendingPathComponent("\(shot.name)-\(section.rawValue).png"))
            }
        }
    }
}
