import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Values the car's service does not supply: the warranty start and the figures from its data sheet.
@MainActor
struct SettingsVehicleReferencesCard: View {
    let state: VehicleState?
    let vin: String
    let binder: PreferenceBinder

    private static let capacityRange = 5.0...200.0
    private static let rangeKmRange = 50.0...1_200.0

    private var prefs: PreferencesStore { binder.preferences }
    private var reference: VehicleSpecificationOverride? { prefs.vehicleSpecificationOverride(for: vin) }

    var body: some View {
        if vin.isEmpty {
            UnavailableFeatureCard(
                symbol: "car",
                title: L10n.text("Vehicle References"),
                color: HisingenTheme.semanticActive,
                badge: L10n.text("No vehicle selected"),
                message: L10n.text("Connect an account and choose a vehicle to edit its references."),
                state: .unavailable
            )
        } else {
            let hasBattery = state?.powertrain.hasElectricRange == true
            let needsWarranty = state?.maintenance.warranty == nil
            SettingsCard(L10n.text("Vehicle References"), accessory: {
                if reference != nil {
                    Button(L10n.text("Reset")) { save(nil) }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                }
            }, content: {
                if needsWarranty { warranty }
                if hasBattery { specification }
                if !needsWarranty, !hasBattery {
                    SettingsNote(L10n.text("This vehicle has no editable warranty or battery references."))
                }
            })
            .id(vin)
        }
    }

    // MARK: Warranty

    @ViewBuilder
    private var warranty: some View {
        let date = prefs.warrantyInServiceDate(for: vin)
        SettingsToggleRow(
            L10n.text("Warranty in-service date"),
            detail: L10n.text("The car does not report it. Use the delivery date in your warranty papers."),
            isOn: Binding(get: { date != nil }, set: { saveWarranty($0 ? Date() : nil) }))
        if let date {
            SettingsRow(L10n.text("In-service date"), isDependent: true) {
                DatePicker("", selection: Binding(get: { date }, set: { saveWarranty($0) }), in: ...Date(), displayedComponents: .date)
                    .labelsHidden()
                    .datePickerStyle(.compact)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("In-service date"))
            }
            .transition(.hisDrop)
        }
    }

    private func saveWarranty(_ date: Date?) {
        withAnimation(Motion.resolve(Motion.layout)) {
            prefs.setWarrantyInServiceDate(date, for: vin)
            binder.bump()
        }
        binder.notify(.presentation)
    }

    // MARK: Data sheet

    @ViewBuilder
    private var specification: some View {
        let unit = prefs.distanceUnit
        SettingsGroupHeading(L10n.text("From the data sheet"))
        SettingsNote(L10n.text("Used for range and battery health instead of the figures for the whole model family."))
        SettingsFieldRow(
            L10n.text("Usable battery capacity"), placeholder: L10n.text("Automatic"), unit: L10n.text("kWh"),
            value: reference?.usableBatteryCapacityKwh.map { Format.number($0, decimals: 1) } ?? ""
        ) { text in
            guard let value = Self.parse(text, in: Self.capacityRange) else {
                return L10n.text("Usable battery capacity must be between 5 and 200 kWh.")
            }
            save(VehicleSpecificationOverride(usableBatteryCapacityKwh: value.number, wltpRangeKm: reference?.wltpRangeKm))
            return nil
        }
        SettingsFieldRow(
            L10n.text("WLTP reference range"), placeholder: L10n.text("Automatic"), unit: unit.suffix,
            value: reference?.wltpRangeKm.map { Format.number(unit.convert(km: $0), decimals: 0) } ?? ""
        ) { text in
            let factor = unit.convert(km: 1.0)
            let bounds = (Self.rangeKmRange.lowerBound * factor)...(Self.rangeKmRange.upperBound * factor)
            guard let value = Self.parse(text, in: bounds) else {
                return L10n.format("WLTP reference range must be between %@ and %@.",
                                   Format.distance(km: Int(Self.rangeKmRange.lowerBound), unit: unit),
                                   Format.distance(km: Int(Self.rangeKmRange.upperBound), grouped: true, unit: unit))
            }
            save(VehicleSpecificationOverride(usableBatteryCapacityKwh: reference?.usableBatteryCapacityKwh,
                                              wltpRangeKm: value.number.map { $0 / factor }))
            return nil
        }
    }

    struct Entry: Equatable {
        /// Nil is "automatic".
        let number: Double?
    }

    /// An empty field means "automatic", which is an answer; nil means the text is not one.
    static func parse(_ text: String, in range: ClosedRange<Double>) -> Entry? {
        if text.isEmpty { return Entry(number: nil) }
        guard let value = NumberParsing.decimal(from: text), range.contains(value) else { return nil }
        return Entry(number: value)
    }

    private func save(_ value: VehicleSpecificationOverride?) {
        prefs.setVehicleSpecificationOverride(value?.isEmpty == false ? value : nil, for: vin)
        binder.bump()
        binder.notify(.presentation)
    }
}
