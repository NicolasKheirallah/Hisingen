import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – what a reader can do to trips beyond opening one: classify many at once,
// name a place, join two trips that were one drive, and split one that was two.

extension HistoryDashboardView {
    // MARK: - Setup for this car

    func updateLogSettings(_ edit: (inout LogSettings) -> Void) {
        edit(&logSettings)
        preferences.setLogSettings(logSettings, for: state.identity.vin)
    }

    /// The reader's own places first, then the charge locations saved on the car.
    var knownPlaces: [NamedPlace] {
        logSettings.places + state.chargeLocations.compactMap { location in
            guard location.isSavedLocation, !location.alias.isEmpty,
                  let latitude = location.latitude, let longitude = location.longitude else { return nil }
            return NamedPlace(name: location.alias, latitude: latitude, longitude: longitude)
        }
    }

    func tripEnds(_ trip: TripHistoryEntry) -> TripEnds {
        TripEnds(trip, details: tripDetails[trip.id], places: knownPlaces)
    }

    // MARK: - Figures

    func tripEnergyKwh(_ trip: TripHistoryEntry) -> Double? {
        guard state.powertrain.hasElectricRange else { return nil }
        return TripCost.energyKwh(distanceKm: trip.distanceKm, consumptionKwhPer100Km: trip.averageConsumption)
    }

    /// Energy at what charging cost that month, plus what the reader paid on the way.
    func tripCostText(_ trip: TripHistoryEntry) -> String? {
        let expense = logSettings.tripExpenses[trip.id] ?? 0
        let energy = TripCost.cost(energyKwh: tripEnergyKwh(trip),
                                   pricePerKwh: logDerived.paidPrices.price(at: trip.endedAt) ?? effectiveLifetimePricePerKwh())
        guard energy != nil || expense > 0 else { return nil }
        let amount = Format.currency((energy ?? 0) + expense, symbol: preferences.currencySymbol)
        return energy == nil ? amount : "≈ " + amount
    }

    // MARK: - Purpose

    func setPurpose(_ purpose: TripPurpose?, for trip: TripHistoryEntry) {
        guard history.setTripPurpose(purpose, tripID: trip.id, vin: trip.vin) else {
            failedTripEdit = (trip.vin, trip.id, purpose)
            return
        }
        failedTripEdit = nil
        snapshot.tripPurposes[trip.id] = purpose
        if purpose == nil, !logSettings.rules.isEmpty { updateLogSettings { $0.ruleExemptTripIDs.insert(trip.id) } }
    }

    /// Classifies the trips the rules cover. Written to the log like a choice made by hand, so the
    /// mileage log and the reports agree with the list.
    func applyTripRules() {
        let found = logSettings.rulePurposes(for: snapshot.reportTrips, classified: snapshot.tripPurposes,
                                             details: tripDetails, places: knownPlaces)
        for (id, purpose) in found where history.setTripPurpose(purpose, tripID: id, vin: state.identity.vin) {
            snapshot.tripPurposes[id] = purpose
        }
    }

    var unclassifiedShownTrips: [TripHistoryEntry] { trips.filter { snapshot.tripPurposes[$0.id] == nil } }

    func classifyShownTrips(as purpose: TripPurpose) {
        let changed = unclassifiedShownTrips.filter { history.setTripPurpose(purpose, tripID: $0.id, vin: $0.vin) }.map(\.id)
        for id in changed { snapshot.tripPurposes[id] = purpose }
        bulkClassified = changed.isEmpty ? nil : (changed, purpose)
    }

    func undoBulkClassification() {
        guard let bulkClassified else { return }
        for id in bulkClassified.ids where history.setTripPurpose(nil, tripID: id, vin: state.identity.vin) {
            snapshot.tripPurposes[id] = nil
        }
        self.bulkClassified = nil
    }

    @ViewBuilder
    var bulkClassificationRow: some View {
        if let bulkClassified {
            HStack(spacing: 8) {
                Text(L10n.format("%@ · %d trips", bulkClassified.purpose.displayName, bulkClassified.ids.count))
                    .hisType(.label)
                Button(L10n.text("Undo")) { undoBulkClassification() }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                Spacer()
            }
        }
    }

    // MARK: - Places

    /// Offers a name for each end the car has a position for and nobody has named.
    @ViewBuilder
    func namePlaceButtons(_ trip: TripHistoryEntry) -> some View {
        if !preferences.privacyRedactionEnabled {
            let ends = tripEnds(trip)
            HStack(spacing: 8) {
                if ends.start == nil, let latitude = trip.startLatitude, let longitude = trip.startLongitude {
                    Button(L10n.text("Name the start…")) { beginNamingPlace(latitude, longitude) }
                }
                if ends.end == nil, let latitude = trip.endLatitude, let longitude = trip.endLongitude {
                    Button(L10n.text("Name the destination…")) { beginNamingPlace(latitude, longitude) }
                }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }
    }

    private func beginNamingPlace(_ latitude: Double, _ longitude: Double) {
        placeDraft = ""
        placeBeingNamed = NamedPlace(name: "", latitude: latitude, longitude: longitude)
    }

    func saveNamedPlace() {
        guard var place = placeBeingNamed else { return }
        place.name = placeDraft.trimmingCharacters(in: .whitespacesAndNewlines)
        placeBeingNamed = nil
        guard !place.name.isEmpty else { return }
        updateLogSettings { $0.places.append(place) }
        applyTripRules()
        refreshSearchLabels()
    }

    // MARK: - Joining and splitting

    /// The drive before this one, when the two are close enough to have been one trip with a stop.
    func earlierNeighbour(of trip: TripHistoryEntry) -> TripHistoryEntry? {
        guard !trip.isReconciledGap else { return nil }
        let earlier = snapshot.trips
            .filter { $0.id != trip.id && !$0.isReconciledGap && $0.endedAt <= trip.startedAt && !isHidden($0) }
            .max { $0.endedAt < $1.endedAt }
        guard let earlier, trip.startedAt.timeIntervalSince(earlier.endedAt) <= 3 * 3_600 else { return nil }
        return earlier
    }

    private func isHidden(_ trip: TripHistoryEntry) -> Bool {
        !restoredTripIDs.contains(trip.id) && preferences.hiddenTripIDs(for: state.identity.vin).contains(trip.id)
    }

    /// Saves one trip over both and hides the two it replaces, so restoring them undoes it.
    func join(_ earlier: TripHistoryEntry, with later: TripHistoryEntry) {
        let distance = earlier.distanceKm + later.distanceKm
        let energy = [earlier, later].compactMap { trip in trip.averageConsumption.map { $0 * trip.distanceKm } }
        var joined = LoggedTrip(id: LoggedTrip.idPrefix + UUID().uuidString, vin: later.vin,
                                startedAt: earlier.startedAt, endedAt: later.endedAt, distanceKm: distance)
        joined.averageConsumption = energy.count == 2 && distance > 0 ? energy.reduce(0, +) / distance : nil
        (joined.startLatitude, joined.startLongitude) = (earlier.startLatitude, earlier.startLongitude)
        (joined.endLatitude, joined.endLongitude) = (later.endLatitude, later.endLongitude)
        let first = tripDetails[earlier.id] ?? TripDetails(), second = tripDetails[later.id] ?? TripDetails()
        let notes = [first.note, second.note].filter { !$0.isEmpty }.joined(separator: " · ")
        let purposes = Set([earlier, later].map { snapshot.tripPurposes[$0.id] })
        guard history.saveLoggedTrip(joined, details: TripDetails(startPlace: first.startPlace, endPlace: second.endPlace, note: notes),
                                     purpose: purposes.count == 1 ? purposes.first ?? nil : nil) else {
            failedTripEdit = (later.vin, later.id, snapshot.tripPurposes[later.id])
            return
        }
        for trip in [earlier, later] {
            preferences.setTripHidden(true, id: trip.id, for: state.identity.vin)
            restoredTripIDs.remove(trip.id)
        }
        bumpRefresh()
    }

    /// Two trips in place of one. A detected trip comes back when both are deleted, because the
    /// logged kilometres are taken off it.
    func split(_ trip: TripHistoryEntry, at time: Date, firstKm: Double) -> Bool {
        guard time > trip.startedAt, time < trip.endedAt, firstKm > 0, firstKm < trip.distanceKm else { return false }
        let details = tripDetails[trip.id] ?? TripDetails()
        let purpose = snapshot.tripPurposes[trip.id]
        var first = LoggedTrip(id: LoggedTrip.idPrefix + UUID().uuidString, vin: trip.vin,
                               startedAt: trip.startedAt, endedAt: time, distanceKm: firstKm)
        var second = LoggedTrip(id: LoggedTrip.idPrefix + UUID().uuidString, vin: trip.vin,
                                startedAt: time, endedAt: trip.endedAt, distanceKm: trip.distanceKm - firstKm)
        (first.averageConsumption, second.averageConsumption) = (trip.averageConsumption, trip.averageConsumption)
        (first.startLatitude, first.startLongitude) = (trip.startLatitude, trip.startLongitude)
        (second.endLatitude, second.endLongitude) = (trip.endLatitude, trip.endLongitude)
        guard history.saveLoggedTrip(first, details: TripDetails(startPlace: details.startPlace, note: details.note), purpose: purpose),
              history.saveLoggedTrip(second, details: TripDetails(endPlace: details.endPlace), purpose: purpose) else { return false }
        if trip.isLogged { _ = history.deleteLoggedTrip(id: trip.id, vin: trip.vin) }
        bumpRefresh()
        return true
    }
}

/// Asks where one trip became two.
@MainActor
struct TripSplitSheet: View {
    let trip: TripHistoryEntry
    let unit: DistanceUnit
    let split: (Date, Double) -> Bool

    @Environment(\.dismiss) private var dismiss
    @State private var time: Date
    @State private var firstKm: Double
    @State private var failed = false

    init(trip: TripHistoryEntry, unit: DistanceUnit, split: @escaping (Date, Double) -> Bool) {
        self.trip = trip
        self.unit = unit
        self.split = split
        _time = State(initialValue: trip.startedAt.addingTimeInterval(trip.duration / 2))
        _firstKm = State(initialValue: trip.distanceKm / 2)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Split Trip")).hisType(.heading, weight: .semibold)
            DatePicker(L10n.text("Second trip started"), selection: $time, in: trip.startedAt...trip.endedAt,
                       displayedComponents: [.date, .hourAndMinute])
            Text(L10n.text("Distance of the first trip")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            Slider(value: $firstKm, in: 0...max(trip.distanceKm, 0.1))
                .accessibilityLabel(L10n.text("Distance of the first trip"))
                .accessibilityValue(Format.distance(km: firstKm, decimals: 1, unit: unit))
            HStack {
                Text(Format.distance(km: firstKm, decimals: 1, unit: unit))
                Spacer()
                Text(Format.distance(km: trip.distanceKm - firstKm, decimals: 1, unit: unit))
            }
            .hisType(.body, weight: .medium)
            .monospacedDigit()
            Text(L10n.text("Both halves are saved as trips of their own. Delete them to get the original back."))
                .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
            if failed {
                Text(L10n.text("The entry could not be saved."))
                    .hisType(.label, weight: .semibold).foregroundStyle(HisingenTheme.semanticCritical)
            }
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { dismiss() }
                Button(L10n.text("Split")) {
                    if split(time, firstKm) { dismiss() } else { failed = true }
                }
                .buttonStyle(.hisProminent)
                .keyboardShortcut(.defaultAction)
                .disabled(time <= trip.startedAt || time >= trip.endedAt || firstKm <= 0 || firstKm >= trip.distanceKm)
            }
        }
        .padding(16)
        .frame(width: 340)
    }
}
