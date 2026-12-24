import Foundation
import Testing
import UserNotifications
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
private final class FakeDueCenter: DueReminderCenter {
    var requests: [String: UNNotificationRequest] = [:]
    func pendingIdentifiers() async -> [String] { Array(requests.keys) }
    func add(_ request: UNNotificationRequest) async throws { requests[request.identifier] = request }
    func remove(identifiers: [String]) { identifiers.forEach { requests[$0] = nil } }
}

private var utc: Calendar {
    var calendar = Calendar(identifier: .gregorian)
    calendar.timeZone = TimeZone(identifier: "UTC") ?? .gmt
    return calendar
}

private func day(_ year: Int, _ month: Int, _ day: Int, hour: Int = 0) -> Date {
    utc.date(from: DateComponents(year: year, month: month, day: day, hour: hour)) ?? .distantPast
}

private let vin = "YSTEST00000000001"

struct ParkingMapStateTests {
    private let location = VehicleLocation(latitude: 57.7, longitude: 11.9, timestamp: day(2026, 1, 1))

    @Test func showsTheLastPositionWithItsAge() {
        #expect(ParkingMapState(location: location, privacyMode: false)
            == .map(latitude: 57.7, longitude: 11.9, observedAt: day(2026, 1, 1)))
        #expect(ParkingMapView.ageText(day(2026, 1, 1), now: day(2026, 1, 1, hour: 3)).contains("3"))
    }

    @Test func privacyModeKeepsOnlyTheAge() {
        #expect(ParkingMapState(location: location, privacyMode: true) == .hidden(observedAt: day(2026, 1, 1)))
    }

    @Test func missingOrImpossiblePositionsAreUnavailable() {
        for bad in [nil, VehicleLocation(latitude: 0, longitude: 0), VehicleLocation(latitude: 91, longitude: 1),
                    VehicleLocation(latitude: nil, longitude: 1)] {
            #expect(ParkingMapState(location: bad, privacyMode: false) == .unavailable)
        }
    }
}

@MainActor
struct DueDateTests {
    private func due(_ date: Date, kind: DueDateKind = .inspection) -> VehicleDueDate {
        VehicleDueDate(vin: vin, kind: kind, dueDate: date)
    }

    @Test func changingRenewingAndCancellingKeepOneReminderPerDate() async {
        let database = VehicleDatabase.inMemory()
        let center = FakeDueCenter()
        let now = day(2026, 1, 1, hour: 12)
        func sync() async {
            await DueDateReminders.sync(database.dueDates(for: vin), enabled: true, center: center,
                                        now: now, calendar: utc)
        }
        let first = due(day(2026, 3, 1))
        #expect(database.saveDueDate(first))
        await sync()
        await sync()
        #expect(center.requests.count == 1)

        let moved = due(day(2026, 5, 1))
        #expect(database.saveDueDate(moved))
        await sync()
        #expect(database.dueDates(for: vin) == [moved])
        #expect(center.requests.count == 1)

        let renewed = moved.renewed(calendar: utc)
        #expect(renewed.dueDate == day(2027, 5, 1))
        #expect(database.saveDueDate(renewed))
        await sync()
        let trigger = center.requests[moved.id]?.trigger as? UNCalendarNotificationTrigger
        #expect(trigger?.dateComponents.year == 2027)
        #expect(trigger?.dateComponents.day == 17)

        #expect(database.deleteDueDate(vin: vin, kind: .inspection))
        await sync()
        #expect(center.requests.isEmpty)
    }

    @Test func remindsInsideTheLastTwoWeeksAndNeverAfterwards() {
        let date = due(day(2026, 3, 10))
        #expect(date.reminderDate(now: day(2026, 3, 1, hour: 12), calendar: utc) == day(2026, 3, 2, hour: 9))
        #expect(date.reminderDate(now: day(2026, 3, 10, hour: 12), calendar: utc) == nil)
        #expect(date.reminderDate(now: day(2026, 4, 1), calendar: utc) == nil)
    }

    @Test func switchingNotificationsOffRemovesOnlyDueReminders() async {
        let center = FakeDueCenter()
        center.requests["other"] = UNNotificationRequest(identifier: "other", content: .init(), trigger: nil)
        let now = day(2026, 1, 1)
        await DueDateReminders.sync([due(day(2026, 6, 1))], enabled: true, center: center, now: now, calendar: utc)
        await DueDateReminders.sync([due(day(2026, 6, 1))], enabled: false, center: center, now: now, calendar: utc)
        #expect(Array(center.requests.keys) == ["other"])
    }
}

struct TripExtraTests {
    private func extra(_ kind: TripExtraKind, _ amount: Double, _ currency: String,
                       trip: String = "t1") -> TripExtra {
        TripExtra(vin: vin, tripID: trip, tripDate: day(2026, 2, 3), kind: kind,
                  amount: amount, currencyCode: currency)
    }

    @Test func aTripHoldsEachExtraOnceAndKeepsItsCurrency() {
        let database = VehicleDatabase.inMemory()
        let saved = [database.saveTripExtra(extra(.toll, 20, "NOK")),
                     database.saveTripExtra(extra(.toll, 35, "NOK")),
                     database.saveTripExtra(extra(.parking, 10, "EUR"))]
        #expect(saved == [true, true, true])
        let stored = database.tripExtras(for: vin)
        #expect(stored.count == 2)
        let totals = TripExtra.totals(stored + stored)
        #expect(totals.map(\.currencyCode) == ["EUR", "NOK"])
        #expect(totals.map(\.amount) == [10, 35])
    }

    @Test func rejectsBadAmountsAndCurrencies() {
        let database = VehicleDatabase.inMemory()
        let saved = [database.saveTripExtra(extra(.toll, -1, "SEK")),
                     database.saveTripExtra(extra(.toll, 5, "kr"))]
        #expect(saved == [false, false])
        #expect(TripExtra.normalizedCurrency(" sek ") == "SEK")
    }

    @Test func reportsCarryTheOriginalCurrency() {
        let input = PeriodReportInput(
            vehicleName: "Test", vin: vin,
            period: ReportPeriod(cadence: .monthly, start: day(2026, 2, 1), end: day(2026, 3, 1)),
            trips: [], charges: [], maintenance: [], odometerStartKm: nil, odometerEndKm: nil,
            depreciation: nil, depreciationBasis: nil, currencySymbol: "kr", distanceUnit: .kilometers,
            generatedAt: day(2026, 2, 10), redacted: false,
            extras: [extra(.congestion, 45, "SEK"), extra(.parking, 3, "EUR", trip: "t2")])
        #expect(!input.isEmpty)
        let csv = VehiclePeriodReport.csv(input)
        #expect(csv.contains("trip_extra") && csv.contains("45.00,SEK,congestion") && csv.contains("3.00,EUR,parking"))
        #expect(VehiclePeriodReport.text(input).contains("EUR"))
    }

    @Test func eraseRemovesExtrasAndDueDates() throws {
        let database = VehicleDatabase.inMemory()
        #expect(database.saveTripExtra(extra(.toll, 5, "SEK")))
        #expect(database.saveDueDate(VehicleDueDate(vin: vin, kind: .tax, dueDate: day(2026, 6, 1))))
        try database.wipeVehicleOrThrow(for: vin)
        #expect(database.tripExtras().isEmpty)
        #expect(database.dueDates().isEmpty)
    }
}

struct ParkedLossTrendTests {
    private func level(_ hour: Int, _ value: Double, _ text: String = "parked") -> VehicleMetricRecord {
        VehicleMetricRecord(id: Int64(hour), vin: vin, timestamp: day(2026, 1, 5, hour: hour),
                            metric: VehicleMetric.batteryLevel.rawValue, value: value, text: text, ref: nil)
    }

    @Test func reportsDurationCoverageAndWeeksWithoutChargingOrGaps() {
        // Hours 0 to 8 parked, plugged in after that, then a long silent stretch.
        let levels = [level(0, 80), level(4, 79), level(8, 78), level(10, 90, "plugged"), level(40, 70)]
        let drain = HistoryInsights.parkedDrain(
            levels: levels, trips: [],
            temperatures: [.init(timestamp: day(2026, 1, 5, hour: 1), celsius: -3)], calendar: utc)
        #expect(drain.observedHours == 8)
        #expect(drain.temperatureCoverage == 0.5)
        #expect(drain.temperatureRange == -3...(-3))
        #expect(drain.weeks.map(\.hours) == [8])
        #expect(drain.weeks.first?.percentPerDay == 6)
    }
}

@MainActor
struct DemoIsolationTests {
    @Test func relaunchWaitsForTheOldProcessBeforeOpening() {
        let arguments = AppRelaunch.arguments(
            bundleURL: URL(fileURLWithPath: "/Applications/Hisingen.app"), executableURL: nil, pid: 42)
        #expect(arguments.last == "42")
        #expect(arguments[1].contains("kill -0") && arguments[1].contains("open"))
    }

    @Test func theSampleCarIsNeverOneOfTheReadersCars() {
        let scoped = ScopedPreferences(label: "demo-isolation")
        scoped.store.rememberKnownVINs([DemoMode.vin], for: .polestar)
        #expect(scoped.store.knownVINs(for: .polestar).isEmpty)
    }
}

struct CompatibilityReportTests {
    @Test func theOwnerReportCarriesNoIdentifyingValue() {
        let state = DemoMode.state()
        let report = CompatibilityReport.text(state: state, appVersion: "1.0")
        #expect(report.contains("Owner report (not verified"))
        #expect(report.contains("Model: Polestar 2"))
        for secret in [DemoMode.vin, "DEMO 001", "Demo driver", "Midnight", "18420", "18,420"] {
            #expect(!report.contains(secret))
        }
    }
}

struct ChargingMapDataTests {
    private func row(_ name: String, _ currency: String?, _ cost: Double?) -> HistoryInsights.LocationCostRow {
        .init(name: name, currency: currency, sessionCount: 1, energyKwh: 10, totalCost: cost)
    }

    @Test func groupsByPlaceKeepsCurrenciesApartAndDropsPrivatePlaces() {
        let data = ChargingMapData(
            rows: [row("Work", "SEK", 20), row("Work", "NOK", 30), row("Home", "SEK", 5),
                   row("57.70000°, 11.90000°", nil, nil), row("Somewhere", "SEK", 1)],
            savedLocations: [], namedPlaces: [NamedPlace(id: "1", name: "Work", latitude: 57, longitude: 12)],
            privatePlaces: ["home"])
        #expect(data.privateNames == ["Home"])
        #expect(!data.places.contains { $0.name == "Home" })
        #expect(data.places.first?.name == "Work")
        #expect(data.places.first?.rows.map(\.currency) == ["NOK", "SEK"])
        #expect(data.places.first { $0.name.hasSuffix("°") }?.latitude == 57.7)
        #expect(data.places.first { $0.name == "Somewhere" }?.latitude == nil)
    }
}

struct TripMapDataTests {
    private func record(_ hour: Int, _ latitude: Double?) -> HistoricalTelemetryRecord {
        HistoricalTelemetryRecord(
            id: Int64(hour), vin: vin, timestamp: day(2026, 1, 1, hour: hour), odometerKm: nil, tripManualKm: nil,
            tripAutomaticKm: nil, averageConsumption: nil, averageConsumptionUnit: nil,
            ambientTemperatureCelsius: nil, latitude: latitude, longitude: latitude.map { _ in 12 })
    }

    @Test func onlyRecordedPositionsInsideTheTripAreDrawn() {
        let trip = TripHistoryEntry(
            id: "t", vin: vin, startedAt: day(2026, 1, 1, hour: 1), endedAt: day(2026, 1, 1, hour: 5),
            distanceKm: 10, averageConsumption: nil, ambientTemperatureCelsius: nil,
            startLatitude: 57, startLongitude: 12, endLatitude: 58, endLongitude: 12)
        let data = TripMapData(trip: trip, records: [
            record(0, 56), record(1, 57), record(3, 57.5), record(4, 57.5), record(2, nil), record(9, 59)])
        #expect(data.recorded == [.init(latitude: 57.5, longitude: 12)])
        #expect(data.start == .init(latitude: 57, longitude: 12))
    }
}

struct RangeCircleTests {
    @Test func theReserveShortensTheRadius() {
        #expect(RangeCircle.radiusKm(rangeKm: 300, batteryPercent: 60, reservePercent: 0) == 300)
        #expect(RangeCircle.radiusKm(rangeKm: 300, batteryPercent: 60, reservePercent: 15) == 225)
        #expect(RangeCircle.radiusKm(rangeKm: 300, batteryPercent: 10, reservePercent: 10) == nil)
        #expect(RangeCircle.radiusKm(rangeKm: nil, batteryPercent: 60, reservePercent: 10) == nil)
    }
}

struct BatteryHealthTemperatureTests {
    private func record(_ index: Int, _ health: Double) -> BatteryHealthRecord {
        BatteryHealthRecord(id: Int64(index), vin: vin, timestamp: day(2026, 1, index), odometerKm: 100,
                            stateOfHealthPct: health, degradationPct: 100 - health, effectiveUsableKwh: 70)
    }

    @Test func restatesTheLatestReadingOnlyWithEnoughComparableRecords() {
        // Health rises 0.1 points per degree; the newest reading was taken at 0 degrees.
        let celsius: [Double] = [25, 20, 15, 10, 5, 2, 1, 0]
        let records = celsius.enumerated().map { record($0.offset + 1, 90 + $0.element * 0.1) }
        let temperatures = celsius.enumerated().map { (day(2026, 1, $0.offset + 1), $0.element) }
        guard case .adjusted(let value) = BatteryHealthTemperature.adjust(records: records, temperatures: temperatures)
        else { Issue.record("expected an adjustment"); return }
        #expect(value.rawPercent == 90)
        #expect(abs(value.adjustedPercent - 92) < 0.001)

        #expect(BatteryHealthTemperature.adjust(records: Array(records.prefix(7)), temperatures: temperatures)
            == .withheld(comparable: 7))
        #expect(BatteryHealthTemperature.adjust(records: records, temperatures: temperatures.map { ($0.0, 5) })
            == .withheld(comparable: 8))
    }
}

struct ConsumptionAlertTests {
    private func trips(_ range: Range<Int>, use: Double, celsius: Double, km: Double = 25) -> [TripHistoryEntry] {
        range.map { index in
            let end = day(2026, 1, 1).addingTimeInterval(Double(index) * 86_400)
            return TripHistoryEntry(
                id: "c\(index)", vin: vin, startedAt: end.addingTimeInterval(-3_600), endedAt: end, distanceKm: km,
                averageConsumption: use, ambientTemperatureCelsius: celsius,
                startLatitude: nil, startLongitude: nil, endLatitude: nil, endLongitude: nil)
        }
    }

    @Test func comparesOnlySimilarTemperatures() {
        let summer = trips(0..<6, use: 16, celsius: 20)
        // A winter rise is not an alert when there is no earlier winter driving.
        #expect(ConsumptionAlert.evaluate(summer + trips(6..<11, use: 22, celsius: -5)) == nil)
        let winter = trips(20..<26, use: 22, celsius: -5)
        #expect(ConsumptionAlert.evaluate(summer + winter + trips(30..<35, use: 22, celsius: -4)) == nil)
        let alert = ConsumptionAlert.evaluate(summer + winter + trips(30..<35, use: 27, celsius: -4))
        #expect(alert?.recentTripCount == 5)
        #expect(alert?.earlierTripCount == 6)
    }

    @Test func needsFiveTripsAndAHundredKilometres() {
        let earlier = trips(0..<6, use: 16, celsius: 10)
        #expect(ConsumptionAlert.evaluate(trips(10..<14, use: 30, celsius: 10, km: 100)) == nil)
        #expect(ConsumptionAlert.evaluate(earlier + trips(10..<15, use: 30, celsius: 10, km: 10)) == nil)
    }
}

struct VehicleConditionTrendTests {
    private func wheels(hour: Int, leaking: Double) -> [TyrePressureRecord] {
        TyrePosition.allCases.map { position in
            TyrePressureRecord(id: Int64(hour * 10 + position.hashValue % 10), vin: vin,
                               timestamp: day(2026, 1, 1).addingTimeInterval(Double(hour) * 3_600),
                               position: position, kilopascals: position == .frontLeft ? leaking : 250, referenceKilopascals: nil)
        }
    }

    @Test func projectsOnlyASteadyLeak() {
        // 3 kPa lower every 12 hours: 35 kPa low now, 15 kPa left to a 20% gap at 6 kPa a day.
        let steady = (0...6).flatMap { wheels(hour: $0 * 12, leaking: 233 - Double($0) * 3) }
        #expect(TyrePressureTrend.projectedDays(for: .frontLeft, in: steady) == 3)
        let erratic: [Double] = [249, 248, 247, 246, 236, 226, 216]
        let unstable = erratic.enumerated().flatMap { wheels(hour: $0.offset * 12, leaking: $0.element) }
        #expect(TyrePressureTrend.projectedDays(for: .frontLeft, in: unstable) == nil)
    }

    @Test func gapsAreNotCountedAsTimeInABand() {
        let start = day(2026, 1, 1)
        var readings = (0...48).map { (date: start.addingTimeInterval(Double($0) * 1_800), percent: 90.0) }
        readings.append((start.addingTimeInterval(10 * 86_400), 10))
        let bands = ChargeBandTime(readings: readings)
        #expect(bands?.high == 86_400)
        #expect(bands?.low == 0)
        #expect(bands?.coverage == 0.1)
        #expect(ChargeBandTime(readings: Array(readings.prefix(10))) == nil)
    }

    @Test func fastChargesCompareOnlySharedBands() {
        func point(_ soc: Double, _ kw: Double) -> HistoryInsights.ChargingCurvePoint {
            .init(id: Int64(soc), timestamp: day(2026, 1, 1), soc: soc, powerKw: kw,
                  voltageVolts: nil, currentAmps: nil)
        }
        let bands = FastChargeComparison.bands(current: [point(12, 150), point(22, 140), point(28, 120)],
                                               previous: [point(25, 100), point(45, 90)])
        #expect(bands == [.init(lowerPercent: 20, currentKw: 130, previousKw: 100)])
    }
}
