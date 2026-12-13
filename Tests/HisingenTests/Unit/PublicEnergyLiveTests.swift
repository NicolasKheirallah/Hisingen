import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Public electricity and solar feeds")
struct PublicEnergyLiveTests {
    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_LIVE_PUBLIC_ENERGY"] == "1"))
    @MainActor
    func stockholmFeedsSupportDepartureComparison() async throws {
        let service = ElectricityPriceService(database: VehicleDatabase.inMemory())
        let array = try #require(SolarArray(kwp: 9, tiltDegrees: 30, azimuthDegrees: 0))
        let prices = await service.prices(for: .se3)
        let response = await SolarForecastClient().forecast(latitude: 59.33, longitude: 18.07, array: array)
        let forecast = try #require(response)
        let now = Date()
        let current = try #require(ChargingPlanner.currentPrice(prices: prices, at: now))
        #expect(current.isFinite)

        let comparison = DepartureScenario.calculate(
            now: now, departure: now.addingTimeInterval(6 * 3_600), battery: 60, rangeKm: 220,
            target: 70, capacityKwh: 75, powerKw: 11, prices: prices,
            solar: .init(forecast: forecast, array: array))
        let result = try #require(comparison)
        let cost = try #require(result.cheapest?.cost)
        let immediate = try #require(result.immediate?.cost)
        #expect(cost.isFinite && cost <= immediate + 0.000001)
        for option in [result.immediate, result.cheapest, result.latest] {
            let share = try #require(option?.solarFraction)
            #expect((0...1).contains(share))
        }
    }
}
