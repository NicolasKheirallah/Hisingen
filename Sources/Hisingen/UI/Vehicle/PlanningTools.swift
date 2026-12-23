import EventKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The charging speed seen at each home charger beside the configured power.
struct ChargingSpeedRows: View {
    let speeds: ChargingSpeedHistory
    let configuredKw: Double
    let learnedKw: Double?
    let capacityKwh: Double

    var body: some View {
        if !speeds.bands.isEmpty {
            DisclosureGroup(L10n.text("Charging speed at your chargers")) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(learnedKw.map { L10n.format("The plan uses %@ measured at this charger.", Format.powerKw($0)) }
                         ?? L10n.format("The plan uses the %@ set in Settings.", Format.powerKw(configuredKw)))
                        .hisCaptionLeading()
                    ForEach(speeds.bands) { band in
                        KVRow(title(band), Format.powerKw(band.powerKw), info: detail(band))
                    }
                }
                .padding(.top, 4)
            }
            .hisType(.caption)
        }
    }

    private func title(_ band: ChargingSpeedHistory.Band) -> String {
        let range = ChargingSpeedHistory.bands[band.band]
        let charger = band.charger == ChargingSpeedHistory.homeKey ? L10n.text("Home") : band.charger
        return L10n.format("%@, %@ to %@", charger, Format.percent(range.lowerBound), Format.percent(range.upperBound))
    }

    private func detail(_ band: ChargingSpeedHistory.Band) -> String {
        let count = L10n.format("Sessions measured: %d.", band.sessions)
        if band.setupChanged {
            return count + " " + L10n.text("The latest sessions differ a lot, so the configured power is used.")
        }
        guard band.isUsable else { return count + " " + L10n.text("Too few to use yet.") }
        let points = ChargingSpeedHistory.bands[band.band]
        let span = points.upperBound - points.lowerBound
        return count + " " + L10n.format("This band takes %@ at the measured speed and %@ at the configured power.",
                                         duration(span, kw: band.powerKw), duration(span, kw: configuredKw))
    }

    private func duration(_ points: Double, kw: Double) -> String {
        Format.shortDuration(minutes: Int((points / 100 * capacityKwh * ChargingPlannerSupport.chargingLossFactor / kw * 60).rounded()))
    }
}

/// Round trip, two cars, storage and price outlook. None of them sends a command by itself.
struct PlanningToolsView: View {
    let state: VehicleState
    let capacityKwh: Double
    let chargerKw: Double
    let energyKwh: Double
    let plan: ChargingPlan?
    let prices: [ElectricityPricePoint]
    let solar: DepartureScenario.SolarInput?
    let currency: String
    /// The Swedish spot zone the plan reads, or `nil` at a fixed price.
    let zone: ElspotZone?
    let onChange: () -> Void

    @Environment(\.preferencesStore) private var preferences

    var body: some View {
        if preferences.showsCardSection(.roundTrip) {
            RoundTripTool(state: state, capacityKwh: capacityKwh, onChange: onChange)
        }
        if preferences.showsCardSection(.sharedSupply) {
            SharedSupplyTool(energyKwh: energyKwh, chargerKw: chargerKw)
        }
        if preferences.showsCardSection(.solarTrial) {
            StorageTrialTool(chargerKw: chargerKw, plan: plan, prices: prices, solar: solar, currency: currency)
        }
        if let zone, preferences.showsCardSection(.priceOutlook) {
            PriceOutlookTool(zone: zone, energyKwh: energyKwh, chargerKw: chargerKw, currency: currency)
        }
    }
}

private struct NumberRow: View {
    let title: String
    @Binding var value: Double

    var body: some View {
        HStack {
            Text(title).hisType(.body)
            Spacer()
            TextField(title, value: $value, format: .number.precision(.fractionLength(0...1)))
                .textFieldStyle(.roundedBorder)
                .multilineTextAlignment(.trailing)
                .labelsHidden()
                .accessibilityLabel(title)
                .frame(width: 80)
        }
    }
}

private struct RoundTripTool: View {
    let state: VehicleState
    let capacityKwh: Double
    let onChange: () -> Void

    @Environment(\.preferencesStore) private var preferences
    @Environment(\.historyWorkspace) private var history
    @State private var outward = 0.0
    @State private var back = 0.0
    @State private var reserve = 50.0
    @State private var departure = Date().addingTimeInterval(24 * 3_600)
    @State private var consumptions: [Double] = []
    @State private var calendarNote: String?

    private var unitKm: Double { preferences.distanceUnit == .miles ? 1.609344 : 1 }
    private var unit: String { preferences.distanceUnit == .miles ? "mi" : "km" }

    private var estimate: RoundTripEstimate? {
        RoundTripEstimate.calculate(
            outwardKm: outward * unitKm, returnKm: back * unitKm, reserveKm: reserve * unitKm,
            battery: state.energy.batteryPercentage, rangeKm: state.energy.rangeKm,
            capacityKwh: capacityKwh, consumptions: consumptions)
    }

    var body: some View {
        DisclosureGroup(L10n.text("Round trip")) {
            VStack(alignment: .leading, spacing: 6) {
                NumberRow(title: L10n.format("Outward distance (%@)", unit), value: $outward)
                NumberRow(title: L10n.format("Return distance (%@)", unit), value: $back)
                NumberRow(title: L10n.format("Reserve on return (%@)", unit), value: $reserve)
                Button(L10n.text("Fill from my calendar")) { Task { await readCalendar() } }
                    .buttonStyle(.hisSecondary)
                if let calendarNote { Text(calendarNote).hisCaptionLeading() }
                if let estimate { result(estimate) }
            }
            .padding(.top, 4)
            .task {
                guard let history else { return }
                consumptions = await history.tripHistory(vin: state.identity.vin).compactMap(\.averageConsumption)
            }
        }
        .hisType(.caption)
    }

    @ViewBuilder
    private func result(_ estimate: RoundTripEstimate) -> some View {
        if estimate.needsStop {
            Text(L10n.text("A full battery does not cover this trip with your reserve. Plan a charging stop."))
                .hisCaptionLeading()
        } else {
            KVRow(L10n.text("Leave with at least"), Format.percent(Double(estimate.requiredPercent)))
            KVRow(L10n.text("Charge to add"), Format.energyKwh(estimate.addKwh))
        }
        Group {
            switch estimate.basis {
            case .trips(let consumption, let count):
                Text(L10n.format("Based on %@ kWh/100 km, the middle of %d recorded trips.",
                                 Format.number(consumption, decimals: 1), count))
            case .carRange:
                Text(L10n.text("Rough figure from the range the car reports, because there are too few recorded trips."))
            }
            Text(L10n.text("Route, elevation and weather are not included."))
        }
        .hisCaptionLeading()
        .fixedSize(horizontal: false, vertical: true)
        tripButton(estimate)
    }

    /// The same one-off departure the trip row saves, with the limit chosen from the estimate.
    @ViewBuilder
    private func tripButton(_ estimate: RoundTripEstimate) -> some View {
        let vin = state.identity.vin
        if !estimate.needsStop, preferences.chargeLimitOverride(for: vin) == nil {
            DatePicker(L10n.text("Departure"), selection: $departure, in: Date()...,
                       displayedComponents: [.date, .hourAndMinute])
            let setsLimit = state.capabilityProfile.permits(.chargeTarget) && preferences.features.contains(.remoteCharging)
            let usual = state.energy.targetPercentage ?? 0
            let raised = setsLimit && estimate.requiredPercent > usual
                ? [80, 90, 100].first { $0 >= estimate.requiredPercent } : nil
            if let raised {
                Text(L10n.format("Saving raises the charge limit to %@ for this departure.", Format.percent(Double(raised))))
                    .hisCaptionLeading()
            }
            Button(L10n.text("Save trip")) {
                guard departure > Date() else { return }
                preferences.setChargeLimitOverride(
                    ChargeLimitOverride(kind: .trip, until: departure, target: raised), for: vin)
                onChange()
            }
            .buttonStyle(.hisSecondary)
        }
    }

    /// Fills the form only. A refusal or an unclear distance changes nothing.
    private func readCalendar() async {
        let store = EKEventStore()
        guard (try? await store.requestFullAccessToEvents()) == true else {
            calendarNote = L10n.text("Calendar access is off. Nothing was changed.")
            return
        }
        let now = Date()
        let events = store.events(matching: store.predicateForEvents(
            withStart: now, end: now.addingTimeInterval(7 * 86_400), calendars: nil))
            .filter { !$0.isAllDay }
            .map { CalendarTrip.Event(title: $0.title ?? "", start: $0.startDate,
                                      text: [$0.location, $0.notes].compactMap { $0 }) }
        guard let proposal = CalendarTrip.next(events, after: now) else {
            calendarNote = L10n.text("No event in the next week states one clear distance, such as 120 km. Nothing was changed.")
            return
        }
        outward = (proposal.distanceKm / unitKm).rounded()
        back = outward
        departure = proposal.start
        calendarNote = L10n.format("Filled from “%@” on %@. The return is assumed to be as long; check before saving.",
                                   proposal.title, Format.dateTimeFormatter.string(from: proposal.start))
    }
}

private struct SharedSupplyTool: View {
    let energyKwh: Double
    let chargerKw: Double

    @State private var supply = 11.0
    @State private var firstEnergy: Double?
    @State private var firstHours = 10.0
    @State private var secondEnergy = 20.0
    @State private var secondHours = 12.0
    @State private var secondKw = 11.0
    @State private var sharedPlug = false

    var body: some View {
        DisclosureGroup(L10n.text("Two cars on one supply")) {
            VStack(alignment: .leading, spacing: 6) {
                NumberRow(title: L10n.text("Shared supply limit (kW)"), value: $supply)
                NumberRow(title: L10n.text("This car needs (kWh)"),
                          value: Binding(get: { firstEnergy ?? energyKwh.rounded() }, set: { firstEnergy = $0 }))
                NumberRow(title: L10n.text("This car leaves in (hours)"), value: $firstHours)
                NumberRow(title: L10n.text("Other car needs (kWh)"), value: $secondEnergy)
                NumberRow(title: L10n.text("Other car leaves in (hours)"), value: $secondHours)
                NumberRow(title: L10n.text("Other car charges at up to (kW)"), value: $secondKw)
                Toggle(L10n.text("Both cars use the same plug"), isOn: $sharedPlug)
                results
                Text(L10n.text("A simulation only. Nothing is sent to a car or charger, and it does not protect your fuse."))
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.top, 4)
        }
        .hisType(.caption)
    }

    @ViewBuilder
    private var results: some View {
        let now = Date()
        let cars = [
            SharedSupply.Car(energyKwh: firstEnergy ?? energyKwh.rounded(),
                             deadline: now.addingTimeInterval(firstHours * 3_600), maximumKw: chargerKw),
            SharedSupply.Car(energyKwh: secondEnergy,
                             deadline: now.addingTimeInterval(secondHours * 3_600), maximumKw: secondKw),
        ]
        if let answer = SharedSupply.simulate(cars, supplyKw: supply, sharedPlug: sharedPlug, now: now) {
            ForEach(answer.indices, id: \.self) { index in
                let result = answer[index]
                let name = index == 0 ? L10n.text("This car") : L10n.text("Other car")
                if let finish = result.finish {
                    KVRow(name, L10n.format("Done %@", Format.shortTime(date: finish)))
                } else {
                    KVRow(name, L10n.format("%@ short at departure", Format.energyKwh(result.shortfallKwh)),
                          valueWarning: true)
                }
                if sharedPlug, let start = result.start, start > now {
                    Text(index == 0
                         ? L10n.format("Move the cable to this car at %@.", Format.shortTime(date: start))
                         : L10n.format("Move the cable to the other car at %@.", Format.shortTime(date: start)))
                        .hisCaptionLeading()
                }
            }
        }
    }
}

private struct StorageTrialTool: View {
    let chargerKw: Double
    let plan: ChargingPlan?
    let prices: [ElectricityPricePoint]
    let solar: DepartureScenario.SolarInput?
    let currency: String

    @State private var capacity = 10.0
    @State private var reserve = 20.0
    @State private var power = 5.0
    @State private var importBudget = 11.0
    @State private var house = 0.5
    @State private var equipmentCost = 0.0

    private var hours: [StorageTrial.Hour] {
        let first = Date(timeIntervalSince1970: (Date().timeIntervalSince1970 / 3_600).rounded(.up) * 3_600)
        let windows = plan?.chargingWindows ?? []
        return (0..<24).map { offset in
            let start = first.addingTimeInterval(Double(offset) * 3_600)
            let hour = DateInterval(start: start, duration: 3_600)
            let charging = windows.compactMap { $0.intersection(with: hour)?.duration }.reduce(0, +) / 3_600
            let point = solar?.forecast.points.first { $0.start == start }
            let solarKw = point?.tiltedWattsPerSquareMeter.flatMap { watts in
                solar?.array.estimatedKw(tiltedWattsPerSquareMeter: watts)
            } ?? 0
            let price = prices.first { $0.startDate <= start && $0.endDate > start }?.sekPerKwh
            return StorageTrial.Hour(start: start, solarKw: solarKw, houseKw: house,
                                     carKw: chargerKw * charging, pricePerKwh: price)
        }
    }

    var body: some View {
        DisclosureGroup(L10n.text("Solar and storage trial")) {
            VStack(alignment: .leading, spacing: 6) {
                NumberRow(title: L10n.text("Home battery (kWh)"), value: $capacity)
                NumberRow(title: L10n.text("Battery reserve (%)"), value: $reserve)
                NumberRow(title: L10n.text("Battery power (kW)"), value: $power)
                NumberRow(title: L10n.text("Grid import limit (kW)"), value: $importBudget)
                NumberRow(title: L10n.text("Other household load (kW)"), value: $house)
                NumberRow(title: L10n.format("Equipment cost (%@)", currency), value: $equipmentCost)
                results
                Text(L10n.text("The next 24 hours with the planned car charging. Assumes 90% battery efficiency. Read only."))
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                if solar == nil {
                    Text(L10n.text("No solar forecast, so solar counts as zero. Set up your panels to include it."))
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .padding(.top, 4)
        }
        .hisType(.caption)
    }

    @ViewBuilder
    private var results: some View {
        let outcomes = StorageTrial.run(
            hours, battery: .init(capacityKwh: capacity, reservePercent: reserve, powerKw: power),
            importBudgetKw: importBudget)
        let baseline = outcomes.first?.cost
        ForEach(outcomes, id: \.scenario) { outcome in
            KVRow(name(outcome.scenario),
                  outcome.cost.map { Format.currency($0, symbol: currency) } ?? Format.energyKwh(outcome.gridKwh),
                  valueWarning: outcome.unmetKwh > 0.05,
                  info: L10n.format("Grid import %@. Load covered %@.", Format.energyKwh(outcome.gridKwh),
                                    Format.percent(outcome.coverage * 100)))
        }
        if let baseline, let both = outcomes.last?.cost, equipmentCost > 0 {
            Text(L10n.format("Solar and storage save %@ over these hours against an equipment cost of %@.",
                             Format.currency(baseline - both, symbol: currency),
                             Format.currency(equipmentCost, symbol: currency)))
                .hisCaptionLeading()
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func name(_ scenario: StorageTrial.Scenario) -> String {
        switch scenario {
        case .neither: return L10n.text("Grid only")
        case .solar: return L10n.text("Solar alone")
        case .storage: return L10n.text("Storage alone")
        case .both: return L10n.text("Solar and storage")
        }
    }
}

private struct PriceOutlookTool: View {
    let zone: ElspotZone
    let energyKwh: Double
    let chargerKw: Double
    let currency: String

    @State private var outlook: PriceEstimate?
    @State private var loaded = false

    var body: some View {
        DisclosureGroup(L10n.text("Price outlook")) {
            VStack(alignment: .leading, spacing: 6) {
                if let outlook {
                    content(outlook)
                } else {
                    Text(loaded ? L10n.text("Needs five complete days of stored prices.") : L10n.text("Loading prices…"))
                        .hisCaptionLeading()
                }
            }
            .padding(.top, 4)
            .task(id: zone) {
                outlook = nil
                loaded = false
                let service = ElectricityPriceService.shared
                let calendar = ElectricityPriceService.stockholmCalendar
                var points = await service.cachedPoints(for: zone)
                for back in 1...7 {
                    guard !Task.isCancelled, let day = calendar.date(byAdding: .day, value: -back, to: Date()) else { return }
                    points = await service.historicalPrices(zone: zone, day: day)
                }
                outlook = PriceEstimate.estimate(points, calendar: calendar)
                loaded = true
            }
        }
        .hisType(.caption)
    }

    @ViewBuilder
    private func content(_ outlook: PriceEstimate) -> some View {
        if let first = outlook.hours.first {
            Text(L10n.format("Estimate for %@, not a published price.", Format.shortDate(date: first.start)))
                .hisType(.label, weight: .semibold)
        }
        let length = max(1, min(12, Int((energyKwh / max(chargerKw, 0.1)).rounded(.up))))
        if let best = outlook.cheapest(hours: length) {
            KVRow(L10n.text("Likely cheapest hours"),
                  "\(Format.shortTime(date: best.start))–\(Format.shortTime(date: best.end))")
            KVRow(L10n.text("Estimated market price"),
                  L10n.format("%@/kWh", Format.currency(best.average, symbol: currency, decimals: 2)))
        }
        Text(L10n.format("From the same hours of the last %d days, without taxes or fees.", outlook.days))
            .hisCaptionLeading()
        if let error = outlook.meanError {
            Text(L10n.format("Checked against %d published days: off by %@ per kWh on average.",
                             outlook.testedDays, Format.currency(error, symbol: currency, decimals: 2)))
                .hisCaptionLeading()
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}
