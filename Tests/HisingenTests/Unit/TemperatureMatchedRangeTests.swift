import Foundation
import Testing
@testable import Hisingen

struct TemperatureMatchedRangeTests {
    private let start = Date(timeIntervalSince1970: 1_780_000_000)

    @Test
    func plotsTheMostSampledTemperatureBandAndRetainsReportedDistances() throws {
        let observations = [
            try reading("warm-3", days: 80, km: 417, celsius: 14.9),
            try reading("cold-1", days: 1, km: 320, celsius: -3),
            try reading("warm-2", days: 32, km: 418, celsius: 11),
            try reading("warm-1", days: 0, km: 420, celsius: 10),
            try reading("cold-2", days: 40, km: 312, celsius: -4),
            try reading("warm-4", days: 60, km: 419, celsius: 14),
            try reading("cold-3", days: 95, km: 315, celsius: -1),
            try reading("close-but-outside", days: 45, km: 455, celsius: 15),
        ]
        let trend = try #require(TemperatureMatchedRange.make(from: observations))
        #expect(trend.lowerCelsius == 10)
        #expect(trend.upperCelsius == 15)
        #expect(trend.observations.map(\.rangeKm) == [420, 418, 419, 417])
        let health = trend.estimatedStateOfHealth(referenceRangeKm: 500)
        #expect(health.map(\.id) == ["warm-1", "warm-2", "warm-4", "warm-3"])
        #expect(health.map(\.percent) == [84, 83.6, 83.8, 83.4])
        #expect(trend.estimatedStateOfHealth(referenceRangeKm: 400).map(\.percent) == [100, 100, 100, 100])
        #expect(trend.estimatedStateOfHealth(referenceRangeKm: 0).isEmpty)
        #expect(trend.estimatedStateOfHealth(referenceRangeKm: .infinity).isEmpty)
    }

    @Test
    func requiresThreeDistinctSessionsAcrossAtLeastThirtyDays() throws {
        let first = try reading("first", days: 0, km: 420, celsius: -4.5)
        let second = try reading("second", days: 10, km: 417, celsius: -3)
        let tooSoon = try reading("third", days: 29, km: 418, celsius: -1)
        let sameSession = try reading("second", days: 38, km: 417, celsius: -3)
        let final = try reading("third", days: 30, km: 418, celsius: -1)

        #expect(TemperatureMatchedRange.make(from: [first, second, tooSoon]) == nil)
        #expect(TemperatureMatchedRange.make(from: [first, second, sameSession]) == nil)
        let trend = try #require(TemperatureMatchedRange.make(from: [first, second, final]))
        #expect(trend.lowerCelsius == -5)
        #expect(trend.upperCelsius == 0)
    }

    @Test
    func acceptsOnlyCurrentFullChargeReportsWithContemporaneousWeather() {
        let full = state(at: start)
        #expect(FullChargeRangeObservation(state: full, sessionID: "session")?.rangeKm == 410)

        var partial = full
        partial.energy.batteryPercentage = 99.9
        #expect(FullChargeRangeObservation(state: partial, sessionID: "session") == nil)

        var stale = full
        stale.freshness.readingDates[.range] = start.addingTimeInterval(-601)
        #expect(FullChargeRangeObservation(state: stale, sessionID: "session") == nil)

        var retained = full
        retained.freshness.retainedDataCategories = [.vehicleWeather]
        #expect(FullChargeRangeObservation(state: retained, sessionID: "session") == nil)

        var noWeather = full
        noWeather.weather = nil
        #expect(FullChargeRangeObservation(state: noWeather, sessionID: "session") == nil)
        noWeather.weather = VehicleWeather(temperatureCelsius: 12, timestamp: start.addingTimeInterval(-46 * 60))
        #expect(FullChargeRangeObservation(state: noWeather, sessionID: "session") == nil)
    }

    @Test @MainActor
    func recorderKeepsOneRangePerChargeAndRespectsChargingHistoryPreference() async throws {
        let scoped = ScopedPreferences(label: "temperature-matched-range")
        scoped.store.storeChargingHistory = true
        let database = VehicleDatabase.inMemory()
        let recorder = VehicleHistoryRecorder(database: database, preferences: scoped.store)
        var charging = state(at: start)
        charging.energy.batteryPercentage = 95
        recorder.record(charging)
        recorder.record(state(at: start.addingTimeInterval(300), chargingState: .complete))
        recorder.record(state(at: start.addingTimeInterval(600), chargingState: .complete))
        await recorder.drain()

        let observations = database.history.fullChargeRanges(for: charging.identity.vin)
        try #require(observations.count == 1)
        #expect(observations[0].rangeKm == 410)
        #expect(observations[0].ambientCelsius == 12)
        #expect(database.history.fullChargeRanges(for: "OTHER-VEHICLE").isEmpty)
        #expect(database.history.lifetime(vin: charging.identity.vin, hasCombustionEngine: false).hasFullChargeRanges)

        scoped.store.storeChargingHistory = false
        var unrecorded = state(at: start.addingTimeInterval(3_600))
        unrecorded.identity.vin = "OTHER-VEHICLE"
        recorder.record(unrecorded)
        await recorder.drain()
        #expect(database.history.fullChargeRanges(for: unrecorded.identity.vin).isEmpty)
    }

    private func reading(_ id: String, days: Double, km: Double, celsius: Double) throws -> FullChargeRangeObservation {
        try #require(FullChargeRangeObservation(sessionID: id, timestamp: start.addingTimeInterval(days * 86_400),
                                                rangeKm: km, ambientCelsius: celsius))
    }

    private func state(at date: Date, chargingState: ChargingState = .charging) -> VehicleState {
        var state = DemoMode.state(now: date)
        state.energy.batteryPercentage = 100
        state.energy.targetPercentage = 100
        state.energy.rangeKm = 410
        state.energy.chargingState = chargingState
        state.freshness.readingDates = [.battery: date, .range: date]
        state.weather = VehicleWeather(temperatureCelsius: 12, timestamp: date)
        return state
    }
}
