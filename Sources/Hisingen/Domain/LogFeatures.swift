import Foundation
@testable import HisingenSupport

/// The totals of one stretch of time, for a sentence and for a comparison with the stretch before it.
struct LogPeriodTotals: Equatable, Sendable {
    var distanceKm = 0.0
    var tripCount = 0
    var energyKwh = 0.0
    var sessionCount = 0

    init(trips: [TripHistoryEntry], sessions: [HistoricalChargingSession], in window: Range<Date>) {
        for trip in trips where window.contains(trip.endedAt) {
            distanceKm += trip.distanceKm
            if !trip.isReconciledGap { tripCount += 1 }
        }
        for session in sessions where window.contains(session.startedAt) {
            energyKwh += session.energyDeliveredKwh
            sessionCount += 1
        }
    }

    /// The stretch of the same length that ended when this one began.
    static func previousWindow(of range: ClosedRange<Date>) -> Range<Date> {
        range.lowerBound.addingTimeInterval(-range.upperBound.timeIntervalSince(range.lowerBound))..<range.lowerBound
    }

    /// Nil unless something was recorded before the earlier stretch began: a log that started halfway
    /// through it would make every comparison an increase.
    static func previous(of range: ClosedRange<Date>, trips: [TripHistoryEntry],
                         sessions: [HistoricalChargingSession], recordedSince: Date?) -> LogPeriodTotals? {
        let window = previousWindow(of: range)
        guard let recordedSince, recordedSince <= window.lowerBound else { return nil }
        let totals = LogPeriodTotals(trips: trips, sessions: sessions, in: window)
        return totals.distanceKm > 0 || totals.energyKwh > 0 ? totals : nil
    }

    /// Percent change, when the earlier figure can carry one: against less than a fifth of today's
    /// figure, a percentage says how little there was before and nothing about the change.
    static func change(_ now: Double, from before: Double) -> Double? {
        before > 0 && before * 5 >= now ? (now - before) / before * 100 : nil
    }
}

/// Charging money spent this month against what the reader wants to spend.
struct BudgetStatus: Equatable, Sendable {
    let budget: Double
    let spent: Double
    /// Where the month ends at this pace. Nil in its first three days.
    let forecast: Double?

    var fractionUsed: Double { budget > 0 ? spent / budget : 0 }
    var isOver: Bool { spent > budget }
    var headsOver: Bool { (forecast ?? spent) > budget }

    init?(budget: Double?, spent: Double, now: Date = Date(), calendar: Calendar = .current) {
        guard let budget, budget > 0, spent.isFinite, spent >= 0 else { return nil }
        self.budget = budget
        self.spent = spent
        forecast = HistoryInsights.monthEndProjection(monthToDate: spent, now: now, calendar: calendar)
    }
}

/// How far a car has come on its lease, against an even pace.
struct LeaseProgress: Equatable, Sendable {
    let drivenKm: Double
    /// What an even pace allows by today.
    let expectedKm: Double
    let allowedKm: Double
    /// Where the lease ends at the pace so far. Nil in its first month.
    let projectedKm: Double?
    /// What each remaining day may hold to end on the limit.
    let kmPerDayLeft: Double?
    let excessCost: Double?

    var aheadKm: Double { drivenKm - expectedKm }

    init?(_ terms: LeaseTerms?, odometerKm: Double?, now: Date = Date()) {
        guard let terms, terms.isValid, let odometerKm, odometerKm >= terms.startOdometerKm, now > terms.startDate else { return nil }
        let total = terms.endDate.timeIntervalSince(terms.startDate)
        let elapsed = min(now.timeIntervalSince(terms.startDate), total)
        let daysLeft = max(0, terms.endDate.timeIntervalSince(now)) / 86_400
        drivenKm = odometerKm - terms.startOdometerKm
        allowedKm = terms.allowedKm
        expectedKm = terms.allowedKm * elapsed / total
        let projection = elapsed >= 30 * 86_400 ? drivenKm / elapsed * total : nil
        projectedKm = projection
        kmPerDayLeft = daysLeft >= 1 ? max(0, terms.allowedKm - drivenKm) / daysLeft : nil
        excessCost = terms.excessPricePerKm.flatMap { price in
            projection.map { max(0, $0 - terms.allowedKm) * price }
        }.flatMap { $0 > 0 ? $0 : nil }
    }
}

/// What a public charging plan saved in a stretch of time, after its fees.
struct PublicChargingPlanResult: Equatable, Identifiable, Sendable {
    let plan: PublicChargingPlan
    let energyKwh: Double
    let sessionCount: Int
    let months: Double

    var id: String { plan.id }
    var fees: Double { plan.monthlyFee * months }
    var saved: Double? { plan.regularPricePerKwh.map { ($0 - plan.pricePerKwh) * energyKwh - fees } }
    /// Energy a month has to hold before the fee is earned back.
    var breakEvenKwhPerMonth: Double? {
        guard let regular = plan.regularPricePerKwh, regular > plan.pricePerKwh else { return nil }
        return plan.monthlyFee / (regular - plan.pricePerKwh)
    }

    static func build(_ plans: [PublicChargingPlan], sessions: [HistoricalChargingSession], days: Double) -> [PublicChargingPlanResult] {
        plans.map { plan in
            let network = plan.network.lowercased()
            let matching = sessions.filter { !network.isEmpty && ($0.locationName ?? "").lowercased().contains(network) }
            return PublicChargingPlanResult(plan: plan, energyKwh: matching.reduce(0) { $0 + $1.energyDeliveredKwh },
                                      sessionCount: matching.count, months: max(0, days) / 30.44)
        }
    }
}

/// The same kilometres in a petrol car.
struct PetrolComparison: Equatable, Sendable {
    let petrolCost: Double
    let electricCost: Double
    var saved: Double { petrolCost - electricCost }

    init?(distanceKm: Double, electricCost: Double?, pricePerLitre: Double?, litresPer100Km: Double?) {
        guard distanceKm > 0, let electricCost, electricCost > 0, let pricePerLitre, pricePerLitre > 0,
              let litresPer100Km, litresPer100Km > 0 else { return nil }
        petrolCost = distanceKm / 100 * litresPer100Km * pricePerLitre
        self.electricCost = electricCost
    }
}

/// Something in the period worth a look, with the section that shows it.
struct LogFinding: Equatable, Identifiable, Sendable {
    enum Kind: Equatable, Sendable {
        /// A drive that used this many percent more than the usual one of its length.
        case thirstyTrip(id: String, date: Date, percentMore: Double)
        case slowCharges(count: Int)
        case parkedLoss(percentPerDay: Double)
        case slowLeak(TyrePosition, dropKilopascals: Double)
    }

    let kind: Kind
    let section: String

    var id: String { section + "|" + String(describing: kind) }

    static let thirstyThreshold = 40.0
    static let parkedLossThreshold = 2.0

    static func find(trips: [TripHistoryEntry], slowCharges: Int, parkedLossPerDay: Double?,
                     tyres: [TyrePressureRecord]) -> [LogFinding] {
        var found: [LogFinding] = []
        if let leak = TyrePressureTrend.slowLeak(in: tyres) {
            found.append(LogFinding(kind: .slowLeak(leak.position, dropKilopascals: leak.dropKilopascals), section: "tyre-pressure"))
        }
        if let trip = thirstiest(in: trips) { found.append(LogFinding(kind: trip, section: "trips")) }
        if slowCharges > 0 { found.append(LogFinding(kind: .slowCharges(count: slowCharges), section: "charging-sessions")) }
        if let parkedLossPerDay, parkedLossPerDay >= parkedLossThreshold {
            found.append(LogFinding(kind: .parkedLoss(percentPerDay: parkedLossPerDay), section: "battery-health"))
        }
        return found
    }

    /// Short trips always use more, so a drive is held against others of at least half and at most
    /// twice its length, and needs eight of them.
    private static func thirstiest(in trips: [TripHistoryEntry]) -> Kind? {
        let measured = trips.compactMap { trip -> (trip: TripHistoryEntry, use: Double)? in
            guard !trip.isReconciledGap, trip.distanceKm >= 10, let use = trip.averageConsumption,
                  HistoryInsights.efficiencyBounds.contains(use) else { return nil }
            return (trip, use)
        }
        guard measured.count > 8 else { return nil }
        let worst = measured.compactMap { item -> (trip: TripHistoryEntry, percent: Double)? in
            let peers = measured.filter {
                $0.trip.id != item.trip.id && (item.trip.distanceKm / 2...item.trip.distanceKm * 2).contains($0.trip.distanceKm)
            }
            guard peers.count >= 8, let usual = Statistics.median(peers.map(\.use)), usual > 0 else { return nil }
            let percent = (item.use - usual) / usual * 100
            return percent >= thirstyThreshold ? (item.trip, percent) : nil
        }.max { $0.percent < $1.percent }
        return worst.map { .thirstyTrip(id: $0.trip.id, date: $0.trip.startedAt, percentMore: $0.percent) }
    }
}

/// A drive the car makes again and again, between the same two places.
struct RepeatedRoute: Equatable, Identifiable, Sendable {
    let id: String
    let start: String?
    let end: String?
    let count: Int
    let averageKm: Double
    let averageMinutes: Double
    let averageConsumption: Double?
    let lastDriven: Date

    /// Trips grouped by where they began and ended, at least `minimum` of each. Places without a
    /// name still group, by position.
    static func build(from trips: [TripHistoryEntry], details: [String: TripDetails], places: [NamedPlace],
                      minimum: Int = 3) -> [RepeatedRoute] {
        var anchors: [NamedPlace] = []
        func key(_ typed: String?, _ latitude: Double?, _ longitude: Double?) -> (key: String, name: String?)? {
            if let typed, !typed.isEmpty { return ("name:" + typed.lowercased(), typed) }
            guard let latitude, let longitude else { return nil }
            if let known = NamedPlace.nearest(latitude: latitude, longitude: longitude, in: places) {
                return ("name:" + known.name.lowercased(), known.name)
            }
            if let anchor = NamedPlace.nearest(latitude: latitude, longitude: longitude, in: anchors) { return (anchor.id, nil) }
            let anchor = NamedPlace(name: "", latitude: latitude, longitude: longitude)
            anchors.append(anchor)
            return (anchor.id, nil)
        }
        var groups: [String: (start: String?, end: String?, trips: [TripHistoryEntry])] = [:]
        for trip in trips where !trip.isReconciledGap {
            let detail = details[trip.id]
            guard let from = key(detail?.startPlace, trip.startLatitude, trip.startLongitude),
                  let to = key(detail?.endPlace, trip.endLatitude, trip.endLongitude), from.key != to.key else { continue }
            groups["\(from.key)>\(to.key)", default: (from.name, to.name, [])].trips.append(trip)
        }
        return groups.compactMap { id, group in
            let trips = group.trips
            guard trips.count >= minimum, let last = trips.map(\.startedAt).max() else { return nil }
            let count = Double(trips.count)
            let use = trips.compactMap(\.averageConsumption).filter(HistoryInsights.efficiencyBounds.contains)
            return RepeatedRoute(id: id, start: group.start, end: group.end, count: trips.count,
                                 averageKm: trips.reduce(0) { $0 + $1.distanceKm } / count,
                                 averageMinutes: trips.reduce(0) { $0 + $1.duration } / count / 60,
                                 averageConsumption: use.isEmpty ? nil : use.reduce(0, +) / Double(use.count), lastDriven: last)
        }
        .sorted { $0.count == $1.count ? $0.lastDriven > $1.lastDriven : $0.count > $1.count }
    }
}

/// A charge against earlier ones like it: the same kind of charger and about the same starting level.
struct SessionPeers: Equatable, Sendable {
    let count: Int
    let averagePowerKw: Double
    let percentFaster: Double

    static let fastChargeKw = 40.0

    init?(_ session: HistoricalChargingSession, among sessions: [HistoricalChargingSession]) {
        guard session.averagePowerKw > 0, session.peakPowerKw > 0, session.startSoc >= 0 else { return nil }
        let isFast = session.peakPowerKw >= Self.fastChargeKw
        let peers = sessions.filter {
            $0.id != session.id && $0.startedAt < session.startedAt && $0.averagePowerKw > 0 && $0.startSoc >= 0
                && ($0.peakPowerKw >= Self.fastChargeKw) == isFast && abs($0.startSoc - session.startSoc) <= 15
        }
        guard peers.count >= 3, let usual = Statistics.median(peers.map(\.averagePowerKw)), usual > 0 else { return nil }
        count = peers.count
        averagePowerKw = usual
        percentFaster = (session.averagePowerKw - usual) / usual * 100
    }
}

/// Charge lost while parked, by how warm it was.
struct ParkedLossByTemperature: Equatable, Identifiable, Sendable {
    enum Band: Int, CaseIterable, Sendable {
        case freezing, cold, mild, warm

        init(celsius: Double) {
            self = celsius < 0 ? .freezing : celsius < 10 ? .cold : celsius < 20 ? .mild : .warm
        }

        /// The band's edges in Celsius; nil is open.
        var bounds: (low: Double?, high: Double?) {
            switch self {
            case .freezing: (nil, 0)
            case .cold: (0, 10)
            case .mild: (10, 20)
            case .warm: (20, nil)
            }
        }
    }

    let band: Band
    let percentPerDay: Double
    let hours: Double
    var id: Int { band.rawValue }

    /// Days with a temperature reading, each put in the band of its average.
    static func build(days: [HistoryInsights.ParkedDrainDay], temperatures: [(date: Date, celsius: Double)],
                      calendar: Calendar = .current) -> [ParkedLossByTemperature] {
        let byDay = Dictionary(grouping: temperatures) { calendar.startOfDay(for: $0.date) }
            .mapValues { values in values.reduce(0) { $0 + $1.celsius } / Double(values.count) }
        var totals: [Band: (lost: Double, hours: Double)] = [:]
        for day in days {
            guard let celsius = byDay[day.day] else { continue }
            let sum = totals[Band(celsius: celsius)] ?? (0, 0)
            totals[Band(celsius: celsius)] = (sum.lost + day.percentLost, sum.hours + day.hours)
        }
        return Band.allCases.compactMap { band in
            guard let total = totals[band], total.hours >= 24 else { return nil }
            return ParkedLossByTemperature(band: band, percentPerDay: total.lost / total.hours * 24, hours: total.hours)
        }
    }
}

/// One calendar year of the log.
struct YearReview: Equatable, Sendable {
    let year: Int
    let distanceKm: Double
    let tripCount: Int
    let drivingTime: TimeInterval
    let energyKwh: Double
    let sessionCount: Int
    let longestTrip: TripHistoryEntry?
    let busiestDay: (day: Date, km: Double)?
    let coldestTrip: TripHistoryEntry?
    /// Weighted by distance, over the drives that reported or were given a consumption.
    let averageConsumption: Double?
    /// Kilometres for each day something was driven.
    let kmByDay: [Date: Double]

    init?(year: Int, trips: [TripHistoryEntry], sessions: [HistoricalChargingSession], calendar: Calendar = .current) {
        let trips = trips.filter { calendar.component(.year, from: $0.endedAt) == year }
        let sessions = sessions.filter { calendar.component(.year, from: $0.startedAt) == year }
        guard !trips.isEmpty || !sessions.isEmpty else { return nil }
        self.year = year
        distanceKm = trips.reduce(0) { $0 + $1.distanceKm }
        tripCount = trips.observed.count
        drivingTime = trips.drivingTime
        energyKwh = sessions.reduce(0) { $0 + $1.energyDeliveredKwh }
        sessionCount = sessions.count
        let measured = trips.compactMap { trip in
            trip.averageConsumption.flatMap { HistoryInsights.efficiencyBounds.contains($0) ? (km: trip.distanceKm, use: $0) : nil }
        }
        let measuredKm = measured.reduce(0) { $0 + $1.km }
        averageConsumption = measuredKm > 0 ? measured.reduce(0) { $0 + $1.km * $1.use } / measuredKm : nil
        longestTrip = HistoryInsights.longestTrip(from: trips)
        let days = Dictionary(grouping: trips) { calendar.startOfDay(for: $0.endedAt) }
            .mapValues { $0.reduce(0) { $0 + $1.distanceKm } }
        kmByDay = days
        // Kilometres from a stretch nobody recorded land on the day it ended, which is not a day's driving.
        let driven = Dictionary(grouping: trips.observed) { calendar.startOfDay(for: $0.endedAt) }
            .mapValues { $0.reduce(0) { $0 + $1.distanceKm } }
        busiestDay = driven.max { $0.value < $1.value }.map { ($0.key, $0.value) }
        coldestTrip = trips.observed.filter { $0.ambientTemperatureCelsius != nil }
            .min { ($0.ambientTemperatureCelsius ?? 0) < ($1.ambientTemperatureCelsius ?? 0) }
    }

    static func == (left: YearReview, right: YearReview) -> Bool {
        left.year == right.year && left.distanceKm == right.distanceKm && left.kmByDay == right.kmByDay
            && left.energyKwh == right.energyKwh && left.sessionCount == right.sessionCount
    }
}
