import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension InfoTabView {
    var awardVehiclePassport: some View {
        let identity = state.identity
        let model = state.model
        let capacity = state.measuredCapacityReference(
            specification: preferences.vehicleSpecificationOverride(for: identity.vin)
        )?.kwh
        let title = identity.modelName.flatMap { $0.isEmpty ? nil : $0 } ?? model.displayName
        let redacted = preferences.privacyRedactionEnabled
        let stacked = passportTypeSize.isAccessibilitySize || HisingenTheme.readingWidth < 540

        return VStack(alignment: .leading, spacing: 16) {
            VStack(alignment: .leading, spacing: 4) {
                Text(title)
                    .hisType(.display)
                    .foregroundStyle(HisingenTheme.ink)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityAddTraits(.isHeader)
                if let year = identity.modelYear {
                    Text(year)
                        .hisType(.subhead)
                        .monospacedDigit()
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
            }
            // Straight on the canvas, as on Now.
            InstrumentVehicleProfile(state: state, imageCache: imageCache, height: stacked ? 128 : 168, fillsWidth: true)
                .padding(.vertical, 6)
                .frame(maxWidth: .infinity)

            VStack(alignment: .leading, spacing: 14) {
                let entries = [state.odometerKm != nil, capacity != nil, model.connectorSpec != nil].filter { $0 }.count
                // Where every entry fits on one line they share the width, so the rules span the card.
                let columns = stacked
                    ? [GridItem(.adaptive(minimum: passportTypeSize.isAccessibilitySize ? 280 : 130), spacing: 14, alignment: .topLeading)]
                    : Array(repeating: GridItem(.flexible(), spacing: 14, alignment: .topLeading), count: max(entries, 1))
                LazyVGrid(columns: columns,
                          alignment: .leading, spacing: 13) {
                    if let odometer = state.odometerKm {
                        plateEntry(label: L10n.text("Odometer"),
                                   value: Format.distance(km: Double(odometer), decimals: 0, unit: preferences.distanceUnit, grouped: true))
                    }
                    if let capacity {
                        plateEntry(label: L10n.text("Battery Capacity"), value: Format.energyKwh(capacity))
                    }
                    if let connector = model.connectorSpec?.connector {
                        plateEntry(label: L10n.text("Charging Connectors"), value: connector)
                    }
                }
                if !redacted && (!identity.vin.isEmpty || identity.registrationNo?.isEmpty == false) {
                    DisclosureGroup(L10n.text("Vehicle References")) {
                        if !identity.vin.isEmpty {
                            plateEntry(label: L10n.text("VIN"), value: identity.vin)
                        }
                        if let registration = identity.registrationNo, !registration.isEmpty {
                            plateEntry(label: L10n.text("Registration"), value: registration.uppercased())
                        }
                    }
                    .id(identity.vin)
                }
            }
        }
        .padding(.horizontal, HisingenTheme.cardPadding)
        .padding(.vertical, 10)
        .accessibilityElement(children: .contain)
    }

    private func plateEntry(label: String, value: String) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            PanelRule()
            Text(value)
                .hisType(.title)
                .monospacedDigit()
                .foregroundStyle(HisingenTheme.ink)
                .fixedSize(horizontal: false, vertical: true)
                .textSelection(.enabled)
            Text(label)
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
        }
        // Drawn value-first, spoken label-first.
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(label)
        .accessibilityValue(value)
    }
}
