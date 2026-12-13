import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The reader's own solar panels, optional. With a size, tilt and direction the planner's solar
/// line also estimates output from the radiation on the panels. The size stays on this Mac; only
/// the tilt and direction go to Open-Meteo, to ask for the radiation on that plane.
@MainActor
struct SettingsSolarArrayRows: View {
    let binder: PreferenceBinder
    @State private var draft = SolarSizeDraft()
    @FocusState private var editingSize: Bool

    private var prefs: PreferencesStore { binder.preferences }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 5) {
                Text(L10n.text("Solar panels"))
                    .hisType(.body, weight: .medium)
                InformationButton(message: L10n.text("Optional. With your panel size and direction the solar forecast also estimates output from Open-Meteo's radiation on the panels. The size stays on this Mac; only the tilt and direction are sent."))
            }
            HStack {
                VStack(alignment: .leading, spacing: 1) {
                    Text(L10n.text("Array size"))
                        .hisType(.body)
                    Text(L10n.text("Peak power in kWp. Leave empty to show radiation only."))
                        .hisType(.caption)
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                HisTextField("0", text: Binding(
                    get: { draft.text ?? savedSize },
                    set: { draft.text = $0 }
                ))
                    .frame(width: 55)
                    .multilineTextAlignment(.trailing)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("Array size"))
                    .focused($editingSize)
                    .onSubmit { commitSize() }
                    .onChange(of: editingSize) { _, focused in
                        if !focused { commitSize() }
                    }
                Text(verbatim: "kWp")
                    .hisType(.label)
                    .foregroundStyle(.secondary)
            }
            if draft.text != nil && draft.value == nil {
                InlineValidationLabel(message: L10n.text("Enter a size between 0 and 100 kWp."))
            }
            if (draft.value ?? prefs.solarArrayKwp) > 0 {
                HStack {
                    Text(L10n.text("Panel tilt"))
                        .hisType(.body)
                    Spacer()
                    Stepper(value: binder(\.solarArrayTiltDegrees), in: 0...90, step: 5) {
                        Text(L10n.format("%@°", Format.number(prefs.solarArrayTiltDegrees, decimals: 0)))
                            .hisType(.label, design: .monospaced)
                    }
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("Panel tilt"))
                }
                HStack {
                    VStack(alignment: .leading, spacing: 1) {
                        Text(L10n.text("Panel direction"))
                            .hisType(.body)
                        Text(L10n.text("0° is south, -90° east, 90° west."))
                            .hisType(.caption)
                            .hisCaptionLeading()
                            .fixedSize(horizontal: false, vertical: true)
                            .foregroundStyle(.secondary)
                    }
                    Spacer()
                    Stepper(value: binder(\.solarArrayAzimuthDegrees), in: -180...180, step: 15) {
                        Text(L10n.format("%@°", Format.number(prefs.solarArrayAzimuthDegrees, decimals: 0)))
                            .hisType(.label, design: .monospaced)
                    }
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("Panel direction"))
                }
            }
        }
        .onDisappear { commitSize() }
    }

    private var savedSize: String {
        guard prefs.solarArrayKwp > 0 else { return "" }
        return prefs.solarArrayKwp.formatted(.number.locale(L10n.displayLocale).precision(.fractionLength(1...12)))
    }

    private func commitSize() {
        guard let value = draft.commit(), value != prefs.solarArrayKwp else { return }
        prefs.solarArrayKwp = value
        binder.bump()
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
