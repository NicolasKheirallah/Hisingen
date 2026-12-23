import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// A place where drives ended, for the map.
struct LogMapPlace: Identifiable, Equatable, Sendable {
    let id: String
    let name: String?
    let latitude: Double
    let longitude: Double
    let count: Int

    /// Trip ends gathered into places, the most visited first.
    static func build(from trips: [TripHistoryEntry], places: [NamedPlace], limit: Int = 40) -> [LogMapPlace] {
        var anchors: [(place: NamedPlace, count: Int)] = []
        for trip in trips where !trip.isReconciledGap {
            guard let latitude = trip.endLatitude, let longitude = trip.endLongitude else { continue }
            if let near = NamedPlace.nearest(latitude: latitude, longitude: longitude, in: anchors.map(\.place)),
               let index = anchors.firstIndex(where: { $0.place == near }) {
                anchors[index].count += 1
            } else {
                let known = NamedPlace.nearest(latitude: latitude, longitude: longitude, in: places)
                anchors.append((known ?? NamedPlace(name: "", latitude: latitude, longitude: longitude), 1))
            }
        }
        return anchors.sorted { $0.count > $1.count }.prefix(limit).map {
            LogMapPlace(id: $0.place.id, name: $0.place.name.isEmpty ? nil : $0.place.name,
                        latitude: $0.place.latitude, longitude: $0.place.longitude, count: $0.count)
        }
    }
}

/// Everything the Log works out from a loaded period, built once off the main actor.
struct LogDerived: Sendable {
    var days: [LogDay] = []
    /// The same stretch of time before the period, when the log covers it.
    var previous: LogPeriodTotals?
    var current = LogPeriodTotals(trips: [], sessions: [], in: Date.distantPast..<Date.distantFuture)
    var findings: [LogFinding] = []
    var routes: [RepeatedRoute] = []
    var mapPlaces: [LogMapPlace] = []
    var parkedLoss: [ParkedLossByTemperature] = []
    /// This year and the one before it, newest first.
    var years: [YearReview] = []
    /// What charging cost in each month, for pricing trips, and on average this year.
    var paidPrices = PaidEnergyPrices()
    var paidPriceThisYear: Double?

    struct Input: Sendable {
        var snapshot: VehicleHistoryLedger.DashboardSnapshot
        var hiddenTripIDs: Set<String>
        var hiddenSessionID: String?
        var range: ClosedRange<Date>?
        var places: [NamedPlace]
        var details: [String: TripDetails]
        var rates: ElectricityRatePolicy = .fixed
        var currency = ""
        var market: MarketCountry = .sweden
    }

    static func build(_ input: Input, now: Date = Date(), calendar: Calendar = .current) -> LogDerived {
        let source = input.snapshot
        let trips = source.trips.filter { !input.hiddenTripIDs.contains($0.id) }
        let allTrips = source.reportTrips.filter { !input.hiddenTripIDs.contains($0.id) }
        let sessions = source.chargingSessions.filter { $0.id != input.hiddenSessionID }
        let allSessions = source.reportSessions.filter { $0.id != input.hiddenSessionID }

        var result = LogDerived()
        result.days = LogDay.build(trips: trips, sessions: sessions, warnings: source.warningEvents,
                                   changes: source.activities, commands: source.commands, calendar: calendar)
        if let range = input.range {
            result.current = LogPeriodTotals(trips: trips, sessions: sessions, in: range.lowerBound..<range.upperBound)
            result.previous = LogPeriodTotals.previous(of: range, trips: allTrips, sessions: allSessions,
                                                       recordedSince: source.recordedSince)
        }
        let drain = HistoryInsights.parkedDrain(levels: source.batteryLevels, trips: source.reportTrips)
        result.findings = LogFinding.find(
            trips: trips, slowCharges: sessions.filter { source.anomalousSessionIDs.contains($0.id) }.count,
            parkedLossPerDay: drain.percentPerDay, tyres: source.tyrePressureRecords)
        result.routes = RepeatedRoute.build(from: trips, details: input.details, places: input.places)
        result.mapPlaces = LogMapPlace.build(from: trips, places: input.places)
        result.parkedLoss = ParkedLossByTemperature.build(
            days: drain.days,
            temperatures: trips.compactMap { trip in trip.ambientTemperatureCelsius.map { (trip.startedAt, $0) } },
            calendar: calendar)
        let year = calendar.component(.year, from: now)
        result.years = [year, year - 1].compactMap {
            YearReview(year: $0, trips: allTrips, sessions: allSessions, calendar: calendar)
        }
        let charges = allSessions.map {
            PeriodReportCharge.recorded($0, policy: input.rates, currency: input.currency, market: input.market)
        }
        result.paidPrices = PaidEnergyPrices(charges, calendar: calendar)
        result.paidPriceThisYear = PaidEnergyPrices.average(
            charges.filter { calendar.component(.year, from: $0.startedAt) == year })
        return result
    }
}
