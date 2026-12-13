import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsDisplayCard: View {
    let binder: PreferenceBinder

    @State private var confirmingReset = false

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 12) {
                CardHeader(symbol: "gearshape", title: L10n.text("Language & Units"), color: HisingenTheme.semanticActive)
                languageRow.settingsMatch(L10n.text("Language"))
                HStack {
                    Text(L10n.text("Time Format")).hisType(.body)
                    Spacer()
                    Picker(L10n.text("Time Format"), selection: binder(\.timeFormat, .timeFormat)) {
                        ForEach(AppTimeFormat.allCases, id: \.self) { format in
                            Text(format.title).tag(format)
                        }
                    }
                    .labelsHidden()
                    .controlSize(.small)
                }
                .settingsMatch(L10n.text("Time Format"))
                unitsSection
                Divider().opacity(HisingenTheme.dividerOpacity)
                launchAtLoginRow.settingsMatch(L10n.text("Launch at login"))
                Divider().opacity(HisingenTheme.dividerOpacity)
                SettingsHotkeysSection(binder: binder).settingsMatch(L10n.text("Keyboard Shortcuts"))
            }
        }
        .confirmationDialog(L10n.text("Reset measurement units?"), isPresented: $confirmingReset,
                            titleVisibility: .visible) {
            Button(L10n.text("Reset"), role: .destructive) {
                binder.preferences.resetMeasurementUnits()
                binder.bump()
                binder.notify(.presentation)
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        }
    }

    private var languageRow: some View {
        HStack {
            Text(L10n.text("Language"))
                .hisType(.body)
            Spacer()
            Picker("", selection: binder(\.interfaceLanguage, .presentation)) {
                ForEach(InterfaceLanguage.allCases, id: \.self) { language in
                    Text(language.title).tag(language)
                }
            }
            .labelsHidden()
            .accessibilityLabel(L10n.text("Language"))
            .controlSize(.small)
            .frame(maxWidth: 160)
        }
    }

    private var launchAtLoginRow: some View {
        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Launch at login"))
                    .hisType(.body, weight: .medium)
                Text(L10n.text("Automatically start Hisingen on macOS startup"))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Toggle("", isOn: binder.toggle(\.launchAtLogin, .launchAtLogin))
                .labelsHidden()
                .accessibilityLabel(L10n.text("Launch at login"))
                .toggleStyle(.switch)
                .controlSize(.small)
        }
    }

    @ViewBuilder
    private var unitsSection: some View {
        HStack {
            settingsGroupHeader("Units")
            Button(L10n.text("Reset")) { confirmingReset = true }
                .accessibilityLabel(L10n.text("Reset measurement units?"))
        }

        unitRow("Distance unit", selection: binder(\.distanceUnit, .presentation),
                options: DistanceUnit.allCases, label: \.title)
        Divider().opacity(HisingenTheme.dividerOpacity)
        unitRow("Temperature unit", selection: binder(\.temperatureUnit, .presentation),
                options: TemperatureUnit.allCases, label: \.title)
        Divider().opacity(HisingenTheme.dividerOpacity)
        unitRow("Tyre pressure unit", selection: binder(\.pressureUnit, .presentation),
                options: PressureUnit.allCases, label: \.title)
        Divider().opacity(HisingenTheme.dividerOpacity)
        unitRow("Fuel volume unit", selection: binder(\.fuelVolumeUnit, .presentation),
                options: FuelVolumeUnit.allCases, label: \.title)
        Divider().opacity(HisingenTheme.dividerOpacity)
        unitRow("Fuel economy unit", selection: binder(\.fuelEconomyUnit, .presentation),
                options: FuelEconomyUnit.allCases, label: \.title)
        Divider().opacity(HisingenTheme.dividerOpacity)
        unitRow("Electric consumption unit", selection: binder(\.energyConsumptionUnit, .presentation),
                options: EnergyConsumptionUnit.allCases, label: \.title)
    }

    private func unitRow<Unit: Hashable>(
        _ title: String,
        selection: Binding<Unit>,
        options: [Unit],
        label: @escaping (Unit) -> String
    ) -> some View {
        HStack {
            Text(L10n.text(title))
                .hisType(.body)
            Spacer()
            Picker("", selection: selection) {
                ForEach(options, id: \.self) { unit in
                    Text(label(unit)).tag(unit)
                }
            }
            .labelsHidden()
            .controlSize(.small)
            .frame(maxWidth: 160)
            .accessibilityLabel(L10n.text(title))
        }
        .settingsMatch(L10n.text(title))
    }

    private func settingsGroupHeader(_ title: String) -> some View {
        Text(L10n.text(title))
            .hisType(.micro, weight: .semibold)
            .textCase(.uppercase)
            .foregroundStyle(HisingenTheme.inkMuted)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.top, 4)
            .accessibilityAddTraits(.isHeader)
    }
}
