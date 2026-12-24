import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

@Suite struct PlanningToolsTests {
    private let now = Date(timeIntervalSince1970: 1_800_000_000)

    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm")!
        return calendar
    }

    private func session(_ id: String, day: Int, place: ChargingSessionPlace = .home,
                         source: ChargingSessionEnergySource = .observedPowerIntegration,
                         battery: Double = 9, wall: Double? = nil) -> HistoricalChargingSession {
        let start = now.addingTimeInterval(Double(day) * 86_400)
        let end = start.addingTimeInterval(7_200)
        var session = HistoricalChargingSession(
            id: id, vin: "SYNTHETIC", startedAt: start, endedAt: end, startSoc: 20, endSoc: 40,
            energyDeliveredKwh: battery, peakPowerKw: 7, averagePowerKw: 7, locationName: nil, createdAt: start,
            lifecycleState: .completed, completionReason: nil, energySource: source, confidence: .high,
            sampleCoverage: nil, usableCapacityKwh: 100, tariffPricePerKwh: nil, nightTariffEnabled: false,
            nightTariffPricePerKwh: nil, nightTariffStartHour: nil, nightTariffEndHour: nil, currencySymbol: nil,
            targetSoc: nil, lastObservedAt: nil, summaryVersion: 2, pendingStopCount: 0, estimatedCost: nil)
        session.place = place
        if let wall {
            session.wallbox = WallboxMeasurement(
                chargerID: "A", sessionKey: id, keyKind: "test", energyKwh: wall, energySource: "test",
                measuredAt: end, startedAt: start, endedAt: end, costAssumptions: [])
        }
        return session
    }

    /// 20 to 40 percent of a 100 kWh pack in `hours`.
    private func samples(_ session: HistoricalChargingSession, hours: Double) -> [HistoricalChargingSample] {
        (0...20).map { step in
            HistoricalChargingSample(
                id: Int64(step), sessionId: session.id, vin: session.vin,
                timestamp: session.startedAt.addingTimeInterval(Double(step) / 20 * hours * 3_600),
                soc: 20 + Double(step), powerKw: 10, voltageVolts: nil, currentAmps: nil, chargingType: nil)
        }
    }

    @Test func speedNeedsEnoughSessionsAndFallsBackWhenTheSetupChanges() {
        func history(_ hours: [Double]) -> ChargingSpeedHistory {
            ChargingSpeedHistory.measure(hours.enumerated().map { index, value in
                let item = session("s\(index)", day: index)
                return (item, samples(item, hours: value))
            }, capacityKwh: 100)
        }
        #expect(history([2, 2]).powerKw(battery: 20, target: 40, configuredKw: 11) == nil)
        let steady = history([2, 2, 2])
        #expect(abs((steady.powerKw(battery: 20, target: 40, configuredKw: 11) ?? 0) - 11) < 0.01)
        // 20 points at the measured 11 kW and 20 at the configured 22 kW.
        let mixed = steady.powerKw(battery: 40, target: 60, configuredKw: 22)
        #expect(mixed.map { $0 > 11 && $0 < 22 } == true)
        #expect(history([2, 2, 2, 4, 4]).powerKw(battery: 20, target: 40, configuredKw: 11) == nil)
    }

    @Test func publicSessionsDoNotTeachTheHomeSpeed() {
        let items = (0..<3).map { session("p\($0)", day: $0, place: .publicCharging) }
        let history = ChargingSpeedHistory.measure(items.map { ($0, samples($0, hours: 2)) }, capacityKwh: 100)
        #expect(history.bands.isEmpty)
    }

    @Test func lossesKeepEstimatesApartAndRejectBadCounters() {
        let summary = ChargingLossSummary.summarize([
            session("a", day: 0, wall: 10),
            session("b", day: 1, source: .socCapacityEstimate, wall: 10),
            session("c", day: 2, wall: 8),
            session("d", day: 3, wall: 20),
            session("e", day: 4),
        ])
        #expect(summary.measured.sessions == 1 && abs(summary.measured.lossKwh - 1) < 0.001)
        #expect(summary.estimated.sessions == 1)
        #expect(summary.rejected == 2)
    }

    @Test func roundTripUsesTripsAndRoundsUpWhenHistoryIsThin() throws {
        let trips = try #require(RoundTripEstimate.calculate(
            outwardKm: 100, returnKm: 100, reserveKm: 50, battery: 30, rangeKm: 120, capacityKwh: 75,
            consumptions: Array(repeating: 21, count: 10)))
        #expect(trips.requiredPercent == 70)
        #expect(abs(trips.addKwh - 0.4 * 75 * 1.1) < 0.001)
        let thin = try #require(RoundTripEstimate.calculate(
            outwardKm: 100, returnKm: 100, reserveKm: 13, battery: 50, rangeKm: 200, capacityKwh: 75, consumptions: []))
        #expect(thin.basis == .carRange && thin.requiredPercent == 55 && !thin.needsStop)
        #expect(RoundTripEstimate.calculate(outwardKm: 10, returnKm: 0, reserveKm: 0, battery: nil,
                                            rangeKm: 200, capacityKwh: 75, consumptions: []) == nil)
    }

    @Test func calendarDistanceMustBeStatedOnce() {
        #expect(CalendarTrip.distanceKm(in: ["Visit, 120 km"]) == 120)
        #expect(CalendarTrip.distanceKm(in: ["100 miles"]).map { Int($0.rounded()) } == 161)
        #expect(CalendarTrip.distanceKm(in: ["120 km", "or 140 km"]) == nil)
        #expect(CalendarTrip.distanceKm(in: ["Limit 80 km/h", "Room 120"]) == nil)
        let events = [
            CalendarTrip.Event(title: "Lunch", start: now.addingTimeInterval(60), text: []),
            CalendarTrip.Event(title: "Cabin 200 km", start: now.addingTimeInterval(120), text: []),
        ]
        #expect(CalendarTrip.next(events, after: now)?.distanceKm == 200)
    }

    @Test func sharedSupplyReportsEachCarAndTakesTurnsOnOnePlug() throws {
        let cars = [
            SharedSupply.Car(energyKwh: 22, deadline: now.addingTimeInterval(4 * 3_600), maximumKw: 11),
            SharedSupply.Car(energyKwh: 22, deadline: now.addingTimeInterval(3 * 3_600), maximumKw: 11),
        ]
        let shared = try #require(SharedSupply.simulate(cars, supplyKw: 11, sharedPlug: true, now: now))
        #expect(shared[1].start == now)
        #expect(shared[0].start == now.addingTimeInterval(2 * 3_600))
        #expect(shared.allSatisfy { $0.finish != nil })
        let tight = try #require(SharedSupply.simulate(cars, supplyKw: 7, sharedPlug: false, now: now))
        #expect(tight.contains { $0.shortfallKwh > 0 })
        #expect(SharedSupply.simulate(cars, supplyKw: 0, sharedPlug: false, now: now) == nil)
    }

    @Test func storageTrialComparesTheSameHours() {
        let hours = (0..<4).map { index in
            StorageTrial.Hour(start: now.addingTimeInterval(Double(index) * 3_600), solarKw: index < 2 ? 3 : 0,
                              houseKw: 1, carKw: 0, pricePerKwh: 1)
        }
        let outcomes = StorageTrial.run(hours, battery: .init(capacityKwh: 10, reservePercent: 20, powerKw: 5),
                                        importBudgetKw: 10)
        let grid = Dictionary(uniqueKeysWithValues: outcomes.map { ($0.scenario, $0.gridKwh) })
        #expect(grid[.neither] == 4)
        #expect(grid[.solar] == 2)
        #expect((grid[.both] ?? 9) < 0.001)
        #expect(outcomes.allSatisfy { $0.coverage == 1 })
        let limited = StorageTrial.run(hours, battery: .init(capacityKwh: 0, reservePercent: 0, powerKw: 0),
                                       importBudgetKw: 0.5)
        #expect(limited.first?.unmetKwh == 2)
    }

    @Test func priceOutlookNeedsFiveDaysAndScoresItself() throws {
        let first = calendar.date(from: DateComponents(year: 2026, month: 11, day: 1))!
        func days(_ count: Int) -> [ElectricityPricePoint] {
            (0..<count * 24).map { hour in
                let start = first.addingTimeInterval(Double(hour) * 3_600)
                return ElectricityPricePoint(startDate: start, endDate: start.addingTimeInterval(3_600),
                                             sekPerKwh: hour % 24 == 3 ? 0.5 : 1)
            }
        }
        #expect(PriceEstimate.estimate(days(4), calendar: calendar) == nil)
        let outlook = try #require(PriceEstimate.estimate(days(7), calendar: calendar))
        #expect(outlook.meanError == 0 && outlook.testedDays == 2)
        #expect(calendar.component(.hour, from: try #require(outlook.cheapest(hours: 1)).start) == 3)
        #expect(outlook.hours.first?.start == calendar.date(byAdding: .day, value: 7, to: first))
    }
}
