import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsVehicleDataCard: View {
    let state: VehicleState?
    let binder: PreferenceBinder

    private var prefs: PreferencesStore { binder.preferences }

    private func row(_ feature: AppFeature, title: String, detail: String,
                     isSupported: Bool = true, badgeText: String? = nil) -> SettingsFeatureToggleRow {
        SettingsFeatureToggleRow(binder: binder, feature: feature, title: title,
                                 detail: detail, isSupported: isSupported, badgeText: badgeText)
    }

    var body: some View {
        let brand = prefs.activeBrand
        let isVolvo = brand == .volvo
        let brandName = brand.displayName
        SettingsCard(L10n.text("Vehicle Data"), note: L10n.text("Choose what Hisingen reads from the car and shows.")) {
            SettingsGroupHeading(L10n.text("Vehicle & Identity"))
            row(.vehicleIdentity, title: "Vehicle Identity", detail: "Model, year, license plate & VIN")
            row(.ownerGreeting, title: "Owner Greeting", detail: L10n.format("Show the %@ ID first name", brandName), isSupported: !isVolvo, badgeText: isVolvo ? "N/A on Volvo" : nil)
            row(.vehicleImage, title: "Studio Vehicle Image", detail: L10n.format("Render high-resolution %@ visual", brandName))
            row(.vehicleAvailability, title: "Vehicle Availability", detail: "Show connection status and available commands")

            SettingsGroupHeading(L10n.text("Charging & Energy"))
            row(.chargingDetails, title: "Charging Telemetry", detail: "Power, voltage, current & completion time")
            row(.chargingSchedule, title: "Charging Schedules", detail: "Show charging windows and departure times", isSupported: !isVolvo, badgeText: isVolvo ? "Deprecated in API v2" : nil)
            row(.chargeLocations, title: "Saved charge locations", detail: "Places saved on the car, with their schedules and current limits", isSupported: !isVolvo, badgeText: isVolvo ? "N/A on Volvo" : nil)
            row(.batteryDiagnostics, title: "Battery diagnostics", detail: "Battery status, module health and energy use")

            SettingsGroupHeading(L10n.text("Status & Security"))
            row(.exteriorStatus, title: "Exterior Doors & Windows", detail: "Open doors, windows, trunk & lock alerts")
            row(.tyreAndWarnings, title: "Tyre Pressures & Warnings", detail: "Pressure monitoring and system alerts")
            row(.vehicleHealth, title: "Odometer & Service", detail: "Mileage, service intervals & fluid levels")

            SettingsGroupHeading(L10n.text("Climate & Air"))
            row(.climateStatus, title: "Climate Status & Timers", detail: "Live interior status and scheduled timers")
            row(.airQuality, title: "Cabin Air Quality", detail: "AQI & particulate matter sensors", isSupported: !isVolvo, badgeText: isVolvo ? "In-Car Only" : nil)

            SettingsGroupHeading(L10n.text("Location & Weather"))
            row(.vehicleLocation, title: "Vehicle Location & Maps", detail: "Parking GPS coordinates and Apple Maps")
            row(.vehicleWeather, title: "Vehicle Weather", detail: "Ambient weather at vehicle GPS location. Sends vehicle coordinates to Open-Meteo")

            SettingsGroupHeading(L10n.text("Advanced Diagnostics"))
            row(.tripMeters, title: "Trip Meters", detail: "Manual and automatic trip computers")
            row(.connectivityDiagnostics, title: "Connectivity", detail: "Vehicle network & signal diagnostics", isSupported: !isVolvo, badgeText: isVolvo ? "Enterprise Only" : nil)
            row(.softwareUpdates, title: "Vehicle software & OTA", detail: L10n.format("%@ software version and update status", brandName))

            SettingsGroupHeading(L10n.text("App Integration"))
            row(.multipleVehicles, title: "Vehicle Switcher", detail: "Show controls for moving between vehicles on the same account")
            row(.realTimeUpdates, title: "Real-Time Updates", detail: "Use live server streaming when supported, with polling as fallback", isSupported: !isVolvo, badgeText: isVolvo ? "Polling Only" : nil)
        }
    }
}
