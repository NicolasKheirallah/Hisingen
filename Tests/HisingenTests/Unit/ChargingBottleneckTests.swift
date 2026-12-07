import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct ChargingBottleneckTests {
    private let now = Date(timeIntervalSince1970: 1_780_000_000)

    @Test
    func ranksMatchingLimitsBeforeMeterPhaseAndBatteryEvidence() {
        var state = chargingState()
        state.energy.diagnostics = diagnostics(cold: .cold)
        var charger = chargingCharger(limit: 15.5)
        charger.phases = .init(value: [
            HomeChargerPhase(volts: 230, amps: 15.5),
            HomeChargerPhase(volts: 230, amps: 0),
            HomeChargerPhase(volts: 230, amps: 0)
        ], timestamp: now)
        let house = ChargingBottleneck.HouseSupply(
            meter: .tibber, observedAt: now, mainFuseAmps: 16, phaseCurrentsAmps: [15.5, 7, 8]
        )

        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, house: house, now: now) == [
            .chargerLimit(15.5), .carLimit(16), .lowFuseHeadroom(availableAmps: 0.5, meter: .tibber),
            .singlePhase, .coldBattery(.cold)
        ])
    }

    @Test
    func atTheSameLimitTheCarComesFirst() {
        let reasons = ChargingBottleneck.evaluate(state: chargingState(), charger: chargingCharger(limit: 16), now: now)
        #expect(reasons == [.carLimit(16), .chargerLimit(16)])
    }

    @Test
    func loadBalancingRequiresTheChargersCurrentWaitingState() {
        var state = chargingState()
        state.energy.chargingState = .paused
        state.energy.powerWatts = nil
        var charger = HomeChargerTelemetry(status: .init(value: .waitingForPower, timestamp: now))
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, now: now) == [.loadBalancing])

        state.energy.chargingState = .scheduled
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, now: now).isEmpty)
        state.energy.chargingState = .paused
        charger.status?.timestamp = now.addingTimeInterval(-601)
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, now: now).isEmpty)
    }

    @Test
    func incompleteAndStaleReadingsDoNotBecomeExplanations() {
        var state = chargingState()
        state.energy.currentLimitReportedAt = now.addingTimeInterval(-601)
        state.energy.diagnostics = diagnostics(cold: .coldPredicted)
        var charger = chargingCharger(limit: 16)
        charger.currentLimitAmps?.timestamp = now.addingTimeInterval(-601)
        charger.phases = .init(value: [HomeChargerPhase(volts: 230, amps: 16)], timestamp: now)
        let house = ChargingBottleneck.HouseSupply(
            meter: .perific, observedAt: now.addingTimeInterval(-181), mainFuseAmps: 16, phaseCurrentsAmps: [16]
        )

        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, house: house, now: now).isEmpty)

        state = chargingState()
        state.freshness.retainedDataCategories = [.chargingDetails]
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, now: now).isEmpty)
        state = chargingState()
        state.freshness.isCached = true
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, now: now).isEmpty)
    }

    @Test
    func limitedFuseHeadroomRequiresCurrentPhaseReadingsAndAKnownFuse() {
        var state = chargingState()
        state.energy.currentLimitAmps = nil
        let charger = chargingCharger(limit: nil)
        let house = ChargingBottleneck.HouseSupply(
            meter: .perific, observedAt: now, mainFuseAmps: 16, phaseCurrentsAmps: [-17, 12]
        )
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, house: house, now: now) == [
            .lowFuseHeadroom(availableAmps: 0, meter: .perific)
        ])
        let missing = ChargingBottleneck.HouseSupply(
            meter: .tibber, observedAt: now, mainFuseAmps: 16, phaseCurrentsAmps: []
        )
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, house: missing, now: now).isEmpty)
        #expect(ChargingBottleneck.evaluate(state: state, house: house, now: now).isEmpty)
    }

    @Test
    func aReportedPhaseSettingIsEnoughWithoutPhaseTelemetry() {
        var state = chargingState()
        state.energy.currentLimitAmps = nil
        var charger = chargingCharger(limit: nil)
        charger.phaseMode = .init(value: .singlePhase, timestamp: now)
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, now: now) == [.singlePhase])
        charger.phaseMode?.timestamp = now.addingTimeInterval(-601)
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, now: now).isEmpty)
    }

    @Test
    func marksDcTaperAsPossibleAndDiscardsStaleBatteryEvidence() {
        var state = chargingState()
        state.energy.type = .dc
        state.energy.batteryPercentage = 84
        state.energy.diagnostics = diagnostics(cold: .coldAndLowSOC)
        let charger = chargingCharger(limit: 16)
        #expect(ChargingBottleneck.evaluate(state: state, charger: charger, now: now) == [
            .coldBattery(.coldAndLowSOC), .possibleDCTaper(batteryPercentage: 84)
        ])
        #expect(ChargingBottleneck.evaluate(state: state, allowsBatteryDiagnostics: false, now: now) == [
            .possibleDCTaper(batteryPercentage: 84)
        ])
        state.freshness.readingDates[.battery] = now.addingTimeInterval(-601)
        #expect(ChargingBottleneck.evaluate(state: state, now: now).isEmpty)
    }

    private func chargingState() -> VehicleState {
        var state = DemoMode.state(now: now)
        state.freshness.readingDates = [.charging: now, .battery: now]
        state.energy.currentLimitReportedAt = now
        return state
    }

    private func chargingCharger(limit: Double?) -> HomeChargerTelemetry {
        HomeChargerTelemetry(
            status: .init(value: .charging, timestamp: now),
            powerKw: .init(value: 3.6, timestamp: now),
            currentLimitAmps: limit.map { .init(value: $0, timestamp: now) }
        )
    }

    private func diagnostics(cold: ColdBatteryStatus) -> BatteryDiagnostics {
        BatteryDiagnostics(timeToTargetMinutes: nil, timeToMinimumSOCMinutes: nil, chargerPowerState: .unknown,
                           averageConsumption: nil, averageConsumptionSinceCharge: nil, energyUsedSinceChargeWh: nil,
                           coldBatteryStatus: cold)
    }
}
