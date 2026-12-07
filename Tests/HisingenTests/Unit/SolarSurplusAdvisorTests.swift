import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct SolarSurplusAdvisorTests {
    private let hour = Date(timeIntervalSince1970: 1_800_000_000)
    private var now: Date { hour.addingTimeInterval(15 * 60) }
    private let array = SolarArray(kwp: 10, tiltDegrees: 30, azimuthDegrees: 0)!

    private func battery(percent: Double? = 55, target: Double? = 80, age: TimeInterval = 20,
                         cached: Bool = false, charging: Bool = false) -> SolarSurplusAdvisor.Battery {
        .init(percent: percent, targetPercent: target, reportedAt: now.addingTimeInterval(-age),
              isCached: cached, isCharging: charging)
    }

    private func forecast(_ values: [Double?], age: TimeInterval = 20) -> SolarForecast {
        let points = values.enumerated().map { index, value in
            SolarForecastPoint(start: hour.addingTimeInterval(Double(index) * 3_600),
                               wattsPerSquareMeter: 800, tiltedWattsPerSquareMeter: value)
        }
        return SolarForecast(points: points, fetchedAt: now.addingTimeInterval(-age))
    }

    @Test
    func freshTibberExportUsesBothDirectionsFromOneFrame() {
        let tibber = TibberLiveMeasurement(observedAt: now, powerW: 500, productionW: 4_500)
        let perific = HouseMeterReading(observedAt: now, phases: [.init(amps: -20, volts: 240)])
        #expect(SolarSurplusAdvisor.gridExport(tibber: tibber, perific: perific, now: now)
                == .init(kw: 4, source: .tibber))
    }

    @Test
    func absentOrStaleTibberExportFallsBackToOneFreshPerificPacket() {
        let perific = HouseMeterReading(observedAt: now, phases: [.init(amps: -20, volts: 240),
                                                                 .init(amps: 5, volts: 240)])
        let withoutProduction = TibberLiveMeasurement(observedAt: now, powerW: 0, productionW: nil)
        let future = TibberLiveMeasurement(observedAt: now.addingTimeInterval(30), powerW: 0, productionW: 6_000)
        let stale = TibberLiveMeasurement(observedAt: now.addingTimeInterval(-181), powerW: 0, productionW: 6_000)
        for reading in [withoutProduction, future, stale] {
            #expect(SolarSurplusAdvisor.gridExport(tibber: reading, perific: perific, now: now)
                    == .init(kw: 3.6, source: .perific))
            #expect(SolarSurplusAdvisor.gridExport(tibber: reading, perific: nil, now: now) == nil)
        }
        let importing = TibberLiveMeasurement(observedAt: now, powerW: 500, productionW: 0)
        #expect(SolarSurplusAdvisor.gridExport(tibber: importing, perific: perific, now: now)
                == .init(kw: 0, source: .tibber))
    }

    @Test
    func adviceNeedsCurrentBatteryReadingAndForecast() {
        let grid = SolarSurplusAdvisor.GridExport(kw: 6, source: .tibber)
        for reading in [battery(age: 3_601), battery(cached: true), battery(target: nil), battery(age: -30),
                        battery(age: 901, charging: true)] {
            #expect(SolarSurplusAdvisor.evaluate(battery: reading, drawKw: 5, grid: grid, array: array,
                                                forecast: forecast([800]), now: now) == .needsBattery)
        }
        #expect(SolarSurplusAdvisor.evaluate(battery: battery(percent: 80), drawKw: 5, grid: grid, array: array,
                                            forecast: forecast([800]), now: now) == .chargeLimitReached)
        #expect(SolarSurplusAdvisor.evaluate(battery: battery(), drawKw: 5, grid: nil, array: array,
                                            forecast: forecast([800]), now: now) == .needsGridExport)
        for oldOrIncomplete in [forecast([800], age: 3_601), forecast([nil, 800]), forecast([])] {
            #expect(SolarSurplusAdvisor.evaluate(battery: battery(), drawKw: 5, grid: grid, array: array,
                                                forecast: oldOrIncomplete, now: now) == .needsForecast)
        }
    }

    @Test
    func plannedDrawNeedsBothLiveSurplusAndEnoughEstimatedOutput() {
        let grid = SolarSurplusAdvisor.GridExport(kw: 6, source: .tibber)
        let cloudyThenSunny = forecast([400, 800])
        #expect(SolarSurplusAdvisor.evaluate(battery: battery(), drawKw: 5, grid: grid, array: array,
                                            forecast: cloudyThenSunny, now: now)
                == .available(grid, .init(start: hour, kw: 3.2), .belowPlannedDraw,
                              nextStrongerHour: .init(start: hour.addingTimeInterval(3_600), kw: 6.4)))
        #expect(SolarSurplusAdvisor.evaluate(battery: battery(), drawKw: 5, grid: grid, array: array,
                                            forecast: forecast([800]), now: now)
                == .available(grid, .init(start: hour, kw: 6.4), .coversPlannedDraw, nextStrongerHour: nil))
        #expect(SolarSurplusAdvisor.evaluate(battery: battery(charging: true), drawKw: 5, grid: grid, array: array,
                                            forecast: forecast([800]), now: now)
                == .available(grid, .init(start: hour, kw: 6.4), .alreadyCharging, nextStrongerHour: nil))
    }

    @Test
    func forecastPlaceMustMatchThePairedCharger() {
        let home = ChargeLocationSnapshot(id: "home", alias: "Home", latitude: 57.7, longitude: 11.9,
                                          ampLimit: 0, minimumSoc: 0, optimisedChargingEnabled: false,
                                          optimisedChargingMode: 0, kind: 2)
        #expect(SolarSurplusAdvisor.matches(.saved(id: "home", alias: "Home", latitude: 57.7, longitude: 11.9), home: home))
        #expect(!SolarSurplusAdvisor.matches(.saved(id: "another", alias: "Another", latitude: 57.7, longitude: 11.9), home: home))
        #expect(SolarSurplusAdvisor.matches(.vehicle(latitude: 57.7001, longitude: 11.9001), home: home))
        #expect(!SolarSurplusAdvisor.matches(.vehicle(latitude: 57.71, longitude: 11.9), home: home))
    }
}
