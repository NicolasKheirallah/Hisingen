import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

struct MileageClaimsView: View {
    let history: HistoryWorkspace
    let context: OwnershipContext

    @Environment(\.preferencesStore) private var preferences
    @State private var rates: [ReimbursementRate] = []
    @State private var submissions: [ClaimSubmission] = []
    @State private var purposes: [String: TripPurpose] = [:]
    @State private var period = Calendar.current.dateInterval(of: .month, for: Date())?.start ?? Date()
    @State private var effective = Date()
    @State private var rate = ""
    @State private var currency = ""
    @State private var message: String?

    private var unit: DistanceUnit { preferences.distanceUnit }

    private var months: [Date] {
        let calendar = Calendar.current
        let found = context.trips.compactMap { calendar.dateInterval(of: .month, for: $0.startedAt)?.start }
        return Array(Set(found + [period])).sorted(by: >)
    }

    private var pending: Reimbursement.Pending {
        let business = context.trips.filter {
            purposes[$0.id] == .business && Calendar.current.isDate($0.startedAt, equalTo: period, toGranularity: .month)
        }
        return Reimbursement.pending(trips: business, rates: rates, submissions: submissions, period: period)
    }

    var body: some View {
        ForEach(rates.sorted { $0.effectiveFrom < $1.effectiveFrom }) { item in
            HStack {
                Text(L10n.format("From %@: %@ per %@", Format.shortDate(date: item.effectiveFrom),
                                 TripExtra.format(item.ratePerUnit, currencyCode: item.currencyCode),
                                 item.distanceUnit.suffix))
                    .hisType(.micro)
                Spacer()
                Button(L10n.text("Delete"), role: .destructive) {
                    history.database.deleteOwnershipRecord(kind: .reimbursementRate, id: item.id, vin: context.vin)
                    reload()
                }
                .buttonStyle(.pressable)
                .accessibilityLabel(L10n.format("Delete rate from %@", Format.shortDate(date: item.effectiveFrom)))
            }
        }
        DatePicker(L10n.text("Rate applies from"), selection: $effective, displayedComponents: .date)
        HistoryDashboardView.LabeledField(title: L10n.format("Rate per %@", unit.suffix), text: $rate)
        HistoryDashboardView.LabeledField(title: L10n.text("Currency code"), text: $currency)
        Button(L10n.text("Add rate")) { addRate() }
            .buttonStyle(.hisSecondary)
            .disabled((OwnershipInput.number(rate) ?? 0) <= 0 || TripExtra.normalizedCurrency(currency) == nil)
            .task(id: "\(context.vin)/\(context.trips.count)") { reload() }

        Picker(L10n.text("Month"), selection: $period) {
            ForEach(months, id: \.self) { month in
                Text(month.formatted(.dateTime.month(.wide).year().locale(L10n.displayLocale))).tag(month)
            }
        }
        let pending = pending
        let isCorrection = submissions.contains { $0.periodStart == period }
        Text(isCorrection ? L10n.format("%d corrections since the last submission.", pending.rows.count)
                          : L10n.format("%d business trips to file.", pending.rows.count))
            .ownershipNote()
        ForEach(pending.amountByCurrency.sorted { $0.key < $1.key }, id: \.key) { total in
            KVRow(isCorrection ? L10n.text("Change in amount") : L10n.text("Amount"),
                  TripExtra.format(total.value, currencyCode: total.key))
        }
        if pending.unrated > 0 {
            Text(L10n.format("%d trips have no rate for their date and are left out.", pending.unrated))
                .ownershipNote()
        }
        Button(L10n.text("Submit and export CSV")) { submit(pending, correction: isCorrection) }
            .buttonStyle(.hisSecondary)
            .disabled(pending.rows.isEmpty)
        if let message { Text(message).ownershipNote() }
    }

    private func addRate() {
        guard let value = OwnershipInput.number(rate), value > 0,
              let code = TripExtra.normalizedCurrency(currency) else { return }
        let item = ReimbursementRate(effectiveFrom: Calendar.current.startOfDay(for: effective),
                                     ratePerUnit: value, unit: unit.rawValue, currencyCode: code)
        history.database.saveOwnershipRecord(item, kind: .reimbursementRate, id: item.id, vin: context.vin)
        rate = ""
        reload()
    }

    private func submit(_ pending: Reimbursement.Pending, correction: Bool) {
        let submission = ClaimSubmission(submittedAt: Date(), periodStart: period, rows: pending.rows)
        let name = "Hisingen-claim-\(period.formatted(.iso8601.year().month()))\(correction ? "-correction" : "").csv"
        // Rows are frozen only once the file exists, so a cancelled save files nothing.
        FileExport.save(Reimbursement.csv(submission.rows, correction: correction),
                        type: .commaSeparatedText, filename: name) { url, error in
            if let error {
                message = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            } else if history.database.saveOwnershipRecord(submission, kind: .claimSubmission,
                                                           id: submission.id, vin: context.vin) {
                reload()
            } else {
                message = L10n.text("The entry could not be saved.")
            }
        }
    }

    private func reload() {
        rates = history.database.ownershipRecords(ReimbursementRate.self, kind: .reimbursementRate, vin: context.vin)
        submissions = history.database.ownershipRecords(ClaimSubmission.self, kind: .claimSubmission, vin: context.vin)
        purposes = history.tripPurposes(for: context.vin)
    }
}

struct PurposeSuggestionsView: View {
    let history: HistoryWorkspace
    let context: OwnershipContext

    @Environment(\.preferencesStore) private var preferences
    @State private var enabled = false
    @State private var excluded: Set<String> = []
    @State private var places: [NamedPlace] = []
    @State private var rules: [PurposeRule] = []

    var body: some View {
        Toggle(L10n.text("Suggest business trips from saved places"), isOn: Binding(
            get: { enabled },
            set: { preferences.tripPurposeSuggestionsEnabled = $0; reload() }))
            .toggleStyle(.checkbox)
            .task(id: "\(context.vin)/\(context.trips.count)") { reload() }
        if enabled {
            Text(L10n.text("Worked out on this Mac from trips you already classified. Nothing is classified, or counted in a claim, until you accept it."))
                .ownershipNote()
            ForEach(places) { place in
                Toggle(L10n.format("Never suggest trips at %@", place.name), isOn: Binding(
                    get: { excluded.contains(place.id) },
                    set: { exclude in
                        var updated = excluded
                        if exclude { updated.insert(place.id) } else { updated.remove(place.id) }
                        preferences.tripSuggestionExcludedPlaces = updated
                        reload()
                    }))
                    .toggleStyle(.checkbox)
            }
            if rules.isEmpty {
                Text(L10n.text("No route has two business trips and unclassified ones to suggest.")).ownershipNote()
            }
            ForEach(rules) { rule in
                Text(L10n.format("%@ to %@: business %d times before", rule.from.name, rule.to.name, rule.decisions))
                    .hisType(.caption, weight: .semibold)
                ForEach(rule.matches) { trip in
                    HStack {
                        Text(Format.shortDate(date: trip.startedAt) + " · " + Format.distance(
                            km: trip.distanceKm, decimals: 1, unit: preferences.distanceUnit))
                            .hisType(.micro)
                        Spacer()
                        Button(L10n.text("Mark as Business")) {
                            _ = history.setTripPurpose(.business, tripID: trip.id, vin: context.vin)
                            reload()
                        }
                        .buttonStyle(.pressable)
                    }
                }
            }
        }
    }

    private func reload() {
        enabled = preferences.tripPurposeSuggestionsEnabled
        excluded = preferences.tripSuggestionExcludedPlaces
        places = history.namedPlaces()
        guard enabled else { return rules = [] }
        let settings = preferences.logSettings(for: context.vin)
        let purposes = history.tripPurposes(for: context.vin)
        // Trips a rule covers but the Log has not loaded yet belong to the rule as well.
        let ruled = settings.rulePurposes(for: context.trips, classified: purposes,
                                          details: history.database.history.tripDetails(for: context.vin), places: places)
        rules = PurposeRule.rules(
            trips: context.trips, purposes: purposes, places: places, excludedPlaceIDs: excluded,
            ruleMadeTripIDs: settings.ruleMadeTripIDs(among: purposes).union(ruled.keys),
            exemptTripIDs: settings.ruleExemptTripIDs)
    }
}

struct TripEnergyView: View {
    let history: HistoryWorkspace
    let context: OwnershipContext

    @Environment(\.preferencesStore) private var preferences
    @State private var rows: [(trip: TripHistoryEntry, energy: TripEnergy)] = []

    var body: some View {
        ForEach(rows, id: \.trip.id) { row in
            KVRow(Format.shortDate(date: row.trip.startedAt) + " · " + Format.distance(
                km: row.trip.distanceKm, decimals: 1, unit: preferences.distanceUnit), text(row.energy))
        }
        Text(L10n.text("Uses the car's energy counter around each trip, or the figure from an imported Journey Log. Averages are never used."))
            .ownershipNote()
            .task(id: "\(context.vin)/\(context.trips.count)") { reload() }
    }

    private func text(_ energy: TripEnergy) -> String {
        switch energy {
        case .measured(let kwh): return L10n.format("%@ kWh, car counter", Format.number(kwh, decimals: 1))
        case .imported(let kwh): return L10n.format("%@ kWh, Journey Log", Format.number(kwh, decimals: 1))
        case .noReadings: return L10n.text("No reading close enough")
        case .counterReset: return L10n.text("Counter was reset")
        case .chargedBetween: return L10n.text("Charged between readings")
        }
    }

    private func reload() {
        let trips = Array(context.trips.sorted { $0.startedAt > $1.startedAt }.prefix(10))
        guard let oldest = trips.last?.startedAt.addingTimeInterval(-TripEnergy.tolerance) else {
            rows = []
            return
        }
        let samples = history.database.history.metrics(for: context.vin, metric: .energySinceCharge, since: oldest)
            .compactMap { record in record.value.map { TripEnergy.Sample(date: record.timestamp, wattHours: $0) } }
        let charging = history.database.charging.finishedSessions()
            .filter { $0.vin.normalizedVIN == context.vin.normalizedVIN }
            .compactMap { session in session.endedAt.map { session.startedAt...max($0, session.startedAt) } }
        let imported = Dictionary(
            history.database.history.loggedTrips(for: context.vin, since: oldest)
                .filter { $0.source == .journeyLog }
                .compactMap { trip in trip.averageConsumption.map { (trip.id, $0) } },
            uniquingKeysWith: { first, _ in first })
        rows = trips.map {
            ($0, TripEnergy.of($0, importedConsumption: imported[$0.id], samples: samples, charging: charging))
        }
    }
}

struct RangeAccuracyView: View {
    let history: HistoryWorkspace
    let context: OwnershipContext

    @Environment(\.preferencesStore) private var preferences
    @State private var accuracy: RangeForecastAccuracy?

    var body: some View {
        if let accuracy {
            Text(L10n.format("%d of %d saved estimates have a trip within two hours of departure.",
                             accuracy.matched, accuracy.saved))
                .ownershipNote()
            ForEach(accuracy.groups) { group in
                KVRow(L10n.format("%@ · %@", Format.temperature(celsius: Double(group.temperature),
                                  unit: preferences.temperatureUnit, decimals: 0), band(group.distanceBand)),
                      L10n.format("%@ more energy than estimated (%d trips)",
                                  (group.meanErrorPercent > 0 ? "+" : "") + Format.number(group.meanErrorPercent, decimals: 0) + "%", group.samples))
            }
            if accuracy.suppressed > 0 {
                Text(L10n.format("%d groups with fewer than %d trips are hidden.", accuracy.suppressed,
                                 RangeForecastAccuracy.minimumSamples))
                    .ownershipNote()
            }
        }
        Text(L10n.text("An estimate is saved when the range for a coming departure differs noticeably from now."))
            .ownershipNote()
            .task(id: "\(context.vin)/\(context.trips.count)") {
                accuracy = RangeForecastAccuracy.compare(
                    history.database.ownershipRecords(SavedRangeEstimate.self, kind: .rangeEstimate, vin: context.vin),
                    trips: context.trips)
            }
    }

    private func band(_ band: Int) -> String {
        let unit = preferences.distanceUnit
        let low = Format.distance(km: 10, decimals: 0, unit: unit)
        let high = Format.distance(km: 30, decimals: 0, unit: unit)
        switch band {
        case 0: return L10n.format("under %@", low)
        case 1: return L10n.format("%@ to %@", low, high)
        default: return L10n.format("over %@", high)
        }
    }
}
