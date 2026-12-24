import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → General → Language & Units.
@MainActor
struct SettingsDisplayCard: View {
    let binder: PreferenceBinder

    var body: some View {
        SettingsCard(L10n.text("Language & Units"), accessory: {
            Button(L10n.text("Reset Units")) {
                binder.preferences.resetMeasurementUnits()
                binder.bump()
                binder.notify(.presentation)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }, content: {
            SettingsPickerRow(L10n.text("Language"), selection: binder(\.interfaceLanguage, .presentation),
                              options: InterfaceLanguage.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Time Format"), selection: binder(\.timeFormat, .timeFormat),
                              options: AppTimeFormat.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Distance unit"), selection: binder(\.distanceUnit, .presentation),
                              options: DistanceUnit.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Temperature unit"), selection: binder(\.temperatureUnit, .presentation),
                              options: TemperatureUnit.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Tyre pressure unit"), selection: binder(\.pressureUnit, .presentation),
                              options: PressureUnit.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Electric consumption unit"), selection: binder(\.energyConsumptionUnit, .presentation),
                              options: EnergyConsumptionUnit.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Fuel volume unit"), selection: binder(\.fuelVolumeUnit, .presentation),
                              options: FuelVolumeUnit.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Fuel economy unit"), selection: binder(\.fuelEconomyUnit, .presentation),
                              options: FuelEconomyUnit.allCases) { $0.title }
        })
    }
}

/// Settings → General → Startup & Dock.
@MainActor
struct SettingsStartupCard: View {
    let binder: PreferenceBinder

    var body: some View {
        let showsDockIcon = binder.preferences.showDockIcon
        SettingsCard(L10n.text("Startup & Dock")) {
            SettingsToggleRow(L10n.text("Launch at login"), detail: L10n.text("Automatically start Hisingen on macOS startup"),
                              isOn: binder(\.launchAtLogin, .launchAtLogin))
            SettingsToggleRow(L10n.text("Dock icon"),
                              detail: L10n.text("Show Hisingen in the Dock and the app switcher"),
                              isOn: binder(\.showDockIcon, .dockIcon))
            // The badge is drawn on the Dock tile, so it has nowhere to appear without one.
            SettingsToggleRow(L10n.text("Warning badge"),
                              detail: showsDockIcon
                                ? L10n.text("Show a dock badge while any vehicle reports warnings or an alarm")
                                : L10n.text("Needs the Dock icon."),
                              isDependent: true, isAvailable: showsDockIcon,
                              isOn: binder(\.showWarningBadge, .notifications))
        }
    }
}
