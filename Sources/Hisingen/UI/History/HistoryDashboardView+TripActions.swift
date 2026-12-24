import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – what a reader can do to trips beyond opening one: classify many at once
// and name the places they start and end at.

extension HistoryDashboardView {
    // MARK: - Setup for this car

    func updateLogSettings(_ edit: (inout LogSettings) -> Void) {
        edit(&logSettings)
        preferences.setLogSettings(logSettings, for: state.identity.vin)
    }

    /// The reader's own places first, then the charge locations saved on the car.
    var knownPlaces: [NamedPlace] {
        snapshot.namedPlaces + state.chargeLocations.compactMap { location in
            guard location.isSavedLocation, !location.alias.isEmpty,
                  let latitude = location.latitude, let longitude = location.longitude else { return nil }
            return NamedPlace(id: "saved-\(location.id)", name: location.alias, latitude: latitude, longitude: longitude,
                              radiusMeters: ChargeLocationPresence.matchRadiusMeters)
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

    /// Energy at what charging cost that month, plus tolls and parking paid in the same currency.
    func tripCostText(_ trip: TripHistoryEntry) -> String? {
        let expense = snapshot.tripExtras.filter {
            $0.tripID == trip.id && isSameSessionCurrency(session: preferences.currencySymbol, series: $0.currencyCode)
        }.reduce(0) { $0 + $1.amount }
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
        updateLogSettings { settings in
            settings.ruleMadePurposes[trip.id] = nil
            if purpose == nil, !settings.rules.isEmpty { settings.ruleExemptTripIDs.insert(trip.id) }
        }
    }

    /// Classifies the trips the rules cover. Written to the log like a choice made by hand, so the
    /// mileage log and the reports agree with the list.
    func applyTripRules() {
        let found = logSettings.rulePurposes(for: snapshot.reportTrips, classified: snapshot.tripPurposes,
                                             details: tripDetails, places: knownPlaces)
        let stored = found.filter { history.setTripPurpose($0.value, tripID: $0.key, vin: state.identity.vin) }
        guard !stored.isEmpty else { return }
        snapshot.tripPurposes.merge(stored) { _, new in new }
        updateLogSettings { $0.ruleMadePurposes.merge(stored) { _, new in new } }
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
                    Button(L10n.text("Name the start…")) { placesRequest = PlacesSheet.Request(latitude: latitude, longitude: longitude) }
                }
                if ends.end == nil, let latitude = trip.endLatitude, let longitude = trip.endLongitude {
                    Button(L10n.text("Name the destination…")) { placesRequest = PlacesSheet.Request(latitude: latitude, longitude: longitude) }
                }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }
    }
}
