import Foundation
import Testing
@testable import HisingenDomain

struct DepartureScenarioTests {
    private let start = Date(timeIntervalSince1970: 1_800_000_000)
    private func time(_ hours: Double) -> Date { start.addingTimeInterval(hours * 3600) }
    private func prices(_ rates: [Double]) -> [ElectricityPricePoint] {
        rates.enumerated().map { index, rate in
            ElectricityPricePoint(startDate: time(Double(index)), endDate: time(Double(index + 1)), sekPerKwh: rate)
        }
    }

    @Test
    func immediateCostUsesEverySlotAndSavingsUseTheSameEnergy() throws {
        let result = try #require(DepartureScenario.calculate(
            now: start, departure: time(4), battery: 40, rangeKm: 160, target: 60,
            capacityKwh: 75, powerKw: 11, prices: prices([4, 2, -1, 5])))
        #expect(result.immediate?.cost == 55)
        #expect(result.cheapest?.window.start == time(1.5))
        #expect(result.cheapest?.cost == 0)
        #expect(result.savings == 55)
        #expect(result.latest?.window.end == time(4))
        #expect(result.estimatedRangeKm == 240)
    }

    @Test
    func gapsOrOverlapsNeverProduceABestPrice() throws {
        for slots in [Array(prices([1, 3]).prefix(1)), prices([1, 3]) + prices([2])] {
            let result = try #require(DepartureScenario.calculate(
                now: start, departure: time(2), battery: 60, rangeKm: nil, target: 70,
                capacityKwh: 50, powerKw: 11, prices: slots))
            #expect(result.cheapest == nil)
            #expect(result.savings == nil)
            #expect(result.estimatedRangeKm == nil)
        }
    }

    @Test
    func tightDeadlineShowsOnlyTheReachableLevel() throws {
        let result = try #require(DepartureScenario.calculate(
            now: start, departure: time(1), battery: 20, rangeKm: 80, target: 90,
            capacityKwh: 100, powerKw: 11, prices: prices([1])))
        #expect(result.reachablePercent == 30)
        #expect(result.estimatedRangeKm == 120)
        #expect(result.immediate == nil)
        #expect(result.cheapest == nil)
    }

    @Test
    func rejectedWindowsDoNotPromiseReadiness() throws {
        let result = try #require(DepartureScenario.calculate(
            now: start, departure: time(2), battery: 60, rangeKm: 120, target: 70,
            capacityKwh: 50, powerKw: 11, prices: prices([1, 3]), fits: { _ in false }))
        #expect(result.reachablePercent == nil)
        #expect(result.cheapest?.exceedsCap == true)
        #expect(result.capped == nil)
        #expect(result.estimatedRangeKm == nil)
        #expect(DepartureScenario.calculate(now: start, departure: time(2), battery: .nan, rangeKm: nil,
                                            target: 80, capacityKwh: 75, powerKw: 11, prices: []) == nil)
    }

    private func comparison(_ radiation: [Double?], rates: [Double] = [],
                            fits: (DateInterval) -> Bool = { _ in true }) throws -> DepartureScenario {
        let points = radiation.enumerated().map { index, value in
            SolarForecastPoint(start: time(Double(index)), wattsPerSquareMeter: 300, tiltedWattsPerSquareMeter: value)
        }
        let array = try #require(SolarArray(kwp: 10, tiltDegrees: 35, azimuthDegrees: 0))
        let forecast = SolarForecast(points: points, timeZone: .gmt)
        let result = DepartureScenario.calculate(
            now: start, departure: time(3), battery: 40, rangeKm: nil, target: 50,
            capacityKwh: 50, powerKw: 5.5, prices: prices(rates),
            solar: .init(forecast: forecast, array: array), fits: fits)
        return try #require(result)
    }

    @Test
    func solarDoesNotRequirePricesOrChangeTheGridEstimate() throws {
        let result = try comparison([0, 1000, 0])
        #expect(result.immediate?.solarFraction == 0)
        #expect(result.mostSolar?.window.start == time(1))
        #expect(result.mostSolar?.solarFraction == 1)
        #expect(result.mostSolar?.cost == nil)
        #expect(result.cheapest == nil)
        let priced = try comparison([0, 1000, 1000], rates: [-2, 3, 1])
        #expect(priced.cheapest?.cost == -11)
        #expect(priced.mostSolar?.cost == 5.5)
        #expect(priced.mostSolar?.window.start == time(2))
    }

    @Test
    func missingSunAndConstraintsCannotProduceFalseWinners() throws {
        for values: [Double?] in [[0, 0, 0], [1000, nil, 0], [1000, 0], [0, .nan, 300], [0, -1, 200]] {
            let result = try comparison(values)
            #expect(result.mostSolar == nil)
        }
        let result = try comparison([0, 1000, 0]) { $0.start != time(1) }
        #expect(result.mostSolar == nil)
    }

    @Test
    func overlappingForecastHoursCannotMaskAGap() throws {
        let point = SolarForecastPoint(start: start, wattsPerSquareMeter: 300, tiltedWattsPerSquareMeter: 500)
        let forecast = SolarForecast(points: [point, point], timeZone: .gmt)
        let array = try #require(SolarArray(kwp: 5, tiltDegrees: 35, azimuthDegrees: 0))
        #expect(SolarCoverage.fraction(forecast: forecast, array: array,
                                       window: DateInterval(start: start, end: time(2)),
                                       chargerKw: 5, energyKwh: 10) == nil)
    }
}

struct DepartureStrategyTests {
    private let start = Date(timeIntervalSince1970: 1_800_000_000)
    private func time(_ hours: Double) -> Date { start.addingTimeInterval(hours * 3600) }
    private func prices(_ rates: [Double]) -> [ElectricityPricePoint] {
        rates.enumerated().map { .init(startDate: time(Double($0.offset)), endDate: time(Double($0.offset + 1)), sekPerKwh: $0.element) }
    }

    @Test
    func theCapConstrainedPlanIsListedBesideTheUnconstrainedOnes() throws {
        let result = try #require(DepartureScenario.calculate(
            now: start, departure: time(3), battery: 40, rangeKm: nil, target: 50,
            capacityKwh: 50, powerKw: 5.5, prices: prices([3, 1, 2]), fits: { $0.start >= time(2) }))
        #expect(result.immediate?.exceedsCap == true)
        #expect(result.cheapest?.window.start == time(1))
        #expect(result.cheapest?.exceedsCap == true)
        #expect(result.capped?.window.start == time(2))
        #expect(result.capped?.cost == 11)
        #expect(result.unpricedSeconds == 0)
    }

    @Test
    func missingPricesAreCountedAndNothingIsCalledCheapest() throws {
        let result = try #require(DepartureScenario.calculate(
            now: start, departure: time(3), battery: 40, rangeKm: nil, target: 50,
            capacityKwh: 50, powerKw: 5.5, prices: prices([3])))
        #expect(result.cheapest == nil)
        #expect(result.capped == nil)
        #expect(result.immediate?.cost == 16.5)
        #expect(result.latest?.cost == nil)
        #expect(result.latest?.unpricedSeconds == 3600)
        #expect(result.unpricedSeconds == 7200)
    }
}
