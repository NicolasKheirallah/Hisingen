import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct DepartureScenarioView: View {
    let state: VehicleState
    @Binding var departure: Date
    let prices: [ElectricityPricePoint]
    let currency: String
    var solar: DepartureScenario.SolarInput?
    /// A household cap applies to this car now, so the cap-constrained plan is listed too.
    var hasCap = false
    var fits: (DateInterval, Double) -> Bool = { _, _ in true }
    @Environment(\.preferencesStore) private var preferences
    @State private var target: Int?
    @State private var expanded = false

    private var percentage: Int {
        target ?? state.energy.targetPercentage.flatMap { (1...100).contains($0) ? $0 : nil } ?? 80
    }

    var body: some View {
        DisclosureGroup(L10n.text("Compare charging times"), isExpanded: $expanded) {
            VStack(alignment: .leading, spacing: 10) {
                DatePicker(L10n.text("Departure"), selection: $departure, in: Date()...,
                           displayedComponents: [.date, .hourAndMinute])
                    .datePickerStyle(.stepperField)
                Stepper(value: Binding(get: { percentage }, set: { target = $0 }), in: 1...100) {
                    KVRow(L10n.text("Target"), Format.percent(Double(percentage)))
                }
                TimelineView(.periodic(from: .now, by: 60)) { context in
                    estimate(now: context.date)
                }
                Text(L10n.text("Preview only. Assumes steady power, 10% extra energy and range proportional to charge."))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.top, 8)
        }
    }

    @ViewBuilder
    private func estimate(now: Date) -> some View {
        let capacity = state.configuredCapacityReference(
            specification: preferences.vehicleSpecificationOverride(for: state.identity.vin))
        let power = ChargingPlannerSupport.powerKw(
            liveWatts: state.energy.powerWatts, isCharging: fresh(.charging, now) && state.isCharging,
            configuredKw: preferences.electricityChargerPowerKw)
        if departure <= now {
            Text(L10n.text("That departure time has passed. Pick a new one to check readiness."))
        } else if !fresh(.battery, now) || state.energy.batteryPercentage == nil {
            Text(L10n.text("Battery not reported"))
        } else if let battery = state.energy.batteryPercentage,
                  let result = DepartureScenario.calculate(
                    now: now, departure: departure, battery: battery,
                    rangeKm: fresh(.range, now) ? state.energy.rangeKm : nil, target: percentage,
                    capacityKwh: capacity.kwh, powerKw: power, prices: prices, solar: solar, fits: { fits($0, power) }) {
            KVRow(L10n.text("Battery Capacity"), Format.energyKwh(capacity.kwh))
            KVRow(L10n.text("Charger power"), Format.powerKw(power))
            KVRow(L10n.text("Energy"), Format.energyKwh(result.requiredKwh))
            if let level = result.reachablePercent {
                KVRow(L10n.text("Battery at departure"), Format.percent(level, decimals: 1))
            }
            if let km = result.estimatedRangeKm {
                KVRow(L10n.text("Estimated Range"), Format.distance(km: km, unit: preferences.distanceUnit))
            }
            if result.requiredKwh > 0 {
                if result.unpricedSeconds > 60 {
                    Text(L10n.format("Prices are missing for %@ of the time before departure.",
                                     duration(result.unpricedSeconds)))
                        .hisCaptionLeading()
                }
                if result.immediate == nil && result.latest == nil && result.cheapest == nil && result.mostSolar == nil {
                    Text(L10n.text("No charging window found before the deadline."))
                } else {
                    option(L10n.text("Start now"), result.immediate, energy: result.requiredKwh)
                    option(L10n.text("Lowest cost"), result.cheapest, energy: result.requiredKwh)
                    if hasCap { option(L10n.text("Cheapest within household cap"), result.capped, energy: result.requiredKwh) }
                    option(L10n.text("Finish at departure"), result.latest, energy: result.requiredKwh)
                    if let mostSolar = result.mostSolar {
                        option(L10n.text("Most solar"), mostSolar, energy: result.requiredKwh)
                    }
                    if solar != nil {
                        Text(L10n.text("Costs assume grid power. Solar coverage excludes other household loads."))
                            .hisCaptionLeading()
                    }
                    if let savings = result.savings, savings >= 0.01 {
                        Text(L10n.format("Saves %@", Format.currency(savings, symbol: currency)))
                            .hisType(.body, weight: .medium)
                    }
                }
            }
        } else {
            Text(L10n.text("Data unavailable"))
        }
    }

    private func duration(_ seconds: TimeInterval) -> String {
        let total = Int((seconds / 60).rounded())
        return total < 60 ? L10n.format("%d min", total) : L10n.format("%d h %d min", total / 60, total % 60)
    }

    private func fresh(_ reading: VehicleReading, _ now: Date) -> Bool {
        state.hasFreshReading(reading, now: now)
    }

    private func option(_ title: String, _ option: DepartureScenario.Option?, energy: Double) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            KVRow(title, option?.cost.map { Format.currency($0, symbol: currency) } ?? L10n.text("Not available"))
            if let cost = option?.cost {
                Text(L10n.format("%@/kWh", Format.currency(cost / energy, symbol: currency, decimals: 3)))
                    .hisCaptionLeading()
            }
            if let fraction = option?.solarFraction {
                KVRow(L10n.text("Solar forecast"), L10n.format("%@ · %@", Format.energyKwh(fraction * energy),
                                                               Format.percent(fraction * 100)))
            }
            if let window = option?.window {
                Text(L10n.format("%@ to %@", Format.dateTimeFormatter.string(from: window.start),
                                 Format.dateTimeFormatter.string(from: window.end)))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if let option, option.unpricedSeconds > 60 {
                Text(L10n.format("No price for %@ of this window.", duration(option.unpricedSeconds)))
                    .hisCaptionLeading()
            }
            if hasCap, option?.exceedsCap == true {
                Text(L10n.text("Above your household cap")).hisCaptionLeading()
            }
        }
        .accessibilityElement(children: .combine)
    }
}
