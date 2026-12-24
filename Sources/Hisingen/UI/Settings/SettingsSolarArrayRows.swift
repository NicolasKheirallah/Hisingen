import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The reader's own solar panels, optional. With a size, tilt and direction the planner's solar
/// line also estimates output from the radiation on the panels. The size stays on this Mac; only
/// the tilt and direction go to Open-Meteo, to ask for the radiation on that plane.
@MainActor
struct SettingsSolarArrayRows: View {
    let binder: PreferenceBinder

    private var prefs: PreferencesStore { binder.preferences }

    @ViewBuilder
    var body: some View {
        SettingsGroupHeading(L10n.text("Solar panels"))
        SettingsNote(L10n.text("Optional. With your panel size and direction the solar forecast also estimates output from Open-Meteo's radiation on the panels. The size stays on this Mac; only the tilt and direction are sent."))
        SettingsFieldRow(
            L10n.text("Array size"), detail: L10n.text("Peak power in kWp. Leave empty to show radiation only."),
            placeholder: "0", unit: "kWp", width: 60, value: savedSize
        ) { text in
            guard let value = SolarSizeDraft(text: text).value else { return L10n.text("Enter a size between 0 and 100 kWp.") }
            if value != prefs.solarArrayKwp {
                prefs.solarArrayKwp = value
                binder.bump()
            }
            return nil
        }
        if prefs.solarArrayKwp > 0 {
            SettingsPickerRow(L10n.text("Panel tilt"), isDependent: true, selection: binder(\.solarArrayTiltDegrees),
                              options: Self.choices(0, 90, step: 5, including: prefs.solarArrayTiltDegrees)) {
                L10n.format("%@°", Format.number($0, decimals: 0))
            }
            SettingsPickerRow(L10n.text("Panel direction"), detail: L10n.text("0° is south, -90° east, 90° west."), isDependent: true,
                              selection: binder(\.solarArrayAzimuthDegrees),
                              options: Self.choices(-180, 180, step: 15, including: prefs.solarArrayAzimuthDegrees)) {
                L10n.format("%@°", Format.number($0, decimals: 0))
            }
        }
    }

    private static func choices(_ low: Double, _ high: Double, step: Double, including current: Double) -> [Double] {
        let values = Array(stride(from: low, through: high, by: step))
        return values.contains(current) ? values : (values + [current]).sorted()
    }

    private var savedSize: String {
        guard prefs.solarArrayKwp > 0 else { return "" }
        return prefs.solarArrayKwp.formatted(.number.locale(L10n.displayLocale).precision(.fractionLength(1...12)))
    }
}

struct SolarSizeDraft {
    var text: String?

    var value: Double? {
        guard let trimmed = text?.trimmingCharacters(in: .whitespacesAndNewlines) else { return nil }
        if trimmed.isEmpty { return 0 }
        guard !(trimmed.contains(",") && trimmed.contains(".")),
              let value = NumberParsing.decimal(from: trimmed),
              (0...SolarArray.maximumKwp).contains(value) else { return nil }
        return value
    }

    mutating func commit() -> Double? {
        guard let value else { return nil }
        text = nil
        return value
    }
}
