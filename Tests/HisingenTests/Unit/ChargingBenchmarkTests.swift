import Foundation
import Testing
@testable import HisingenDomain

struct ChargingBenchmarkTests {
    private func session(_ energy: Double, _ cost: Double?, _ code: String = "SEK",
                         place: ChargingSessionPlace = .home, source: ChargingSessionEnergySource = .manualEntry,
                         state: ChargingSessionLifecycleState = .completed) -> HistoricalChargingSession {
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        return HistoricalChargingSession(id: "\(energy)", vin: "TEST", startedAt: start, endedAt: start.addingTimeInterval(3600),
            startSoc: 0, endSoc: 50, energyDeliveredKwh: energy, peakPowerKw: energy, averagePowerKw: energy,
            locationName: nil, createdAt: start, lifecycleState: state, energySource: source,
            currencySymbol: code, estimatedCost: cost, place: place, costManuallyEdited: cost != nil)
    }

    @Test
    func reportsDoNotTreatUnpricedMeterReadingsAsFreeOrMergeKronor() {
        var meter = session(0, nil, source: .wallboxOnly)
        meter.wallbox = WallboxMeasurement(
            chargerID: "test", sessionKey: "test", keyKind: "test", energyKwh: 14, energySource: "meter",
            measuredAt: meter.startedAt, costAssumptions: [])
        let reading = PeriodReportCharge.recorded(meter, policy: .fixed, currency: "kr", market: .sweden)
        #expect(reading.energyKwh == 14 && reading.cost == nil)
        let other = PeriodReportCharge.recorded(session(2, 5, "NOK"), policy: .fixed, currency: "kr", market: .sweden)
        #expect(other.cost == nil)
        let free = PeriodReportCharge.recorded(session(2, 0), policy: .fixed, currency: "kr", market: .sweden)
        #expect(free.cost == 0)
    }

    @Test
    func weightedPriceUsesOnlyCoveredEnergy() throws {
        let report = ChargingBenchmark(sessions: [
            session(10, 0), session(30, 60), session(40, nil), session(50, 100, state: .active),
            session(8, 24, place: .publicCharging), session(7, 14, source: .socCapacityEstimate)
        ], policy: .fixed)
        let home = try #require(report.samples[.home]?[.receipt])
        #expect(home.count == 3 && home.pricedCount == 2)
        #expect(home.energy == 80 && home.averageRate == 1.5)
        #expect(report.samples[.publicCharging]?[.receipt]?.averageRate == 3)
        #expect(report.samples[.home]?[.vehicle]?.averageRate == 2)
    }

    @Test
    func mixedKronorAndUnknownCostsCannotProduceRates() {
        let report = ChargingBenchmark(sessions: [
            session(10, 10), session(8, 3, "NOK"), session(11, 12, "", place: .publicCharging)
        ], policy: .fixed)
        #expect(report.samples[.home]?[.receipt]?.mixedCurrencies == true)
        #expect(report.samples[.home]?[.receipt]?.averageRate == nil)
        #expect(report.samples[.publicCharging]?[.receipt]?.pricedCount == 0)
    }
}
