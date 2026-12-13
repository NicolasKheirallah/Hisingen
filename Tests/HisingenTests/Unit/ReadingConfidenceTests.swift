import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct ReadingConfidenceTests {
    private let now = Date(timeIntervalSince1970: 1_800_000_000)

    private func vehicle() -> VehicleState {
        VehicleState(
            energy: EnergyAndChargingSnapshot(batteryPercentage: 70),
            identity: VehicleIdentitySnapshot(availability: .unknown, modelName: "Polestar 2", vin: "TEST-AGES"),
            freshness: SnapshotFreshness(fetchedAt: now))
    }

    @Test func unknownTimesShareOneNoticeUntilReadingsDiffer() {
        var car = vehicle()
        #expect(NowInstrument.commonAge(in: car, now: now) == L10n.text("Reading time unknown"))
        car.freshness.readingDates[.locks] = now
        #expect(NowInstrument.commonAge(in: car, now: now) == nil)
        #expect(NowInstrument.readingAge(.locks, in: car, now: now) == nil)
        #expect(NowInstrument.readingAge(.range, in: car, now: now) == L10n.text("Reading time unknown"))
        car.freshness.readingDates[.locks] = now.addingTimeInterval(120)
        #expect(NowInstrument.readingAge(.locks, in: car, now: now) == L10n.text("Reading time unknown"))
    }

    @Test func cachedAndDelayedDomainsKeepTheirTimes() {
        var car = vehicle()
        for reading in VehicleReading.allCases { car.freshness.readingDates[reading] = now }
        car.freshness.isCached = true
        #expect(NowInstrument.commonAge(in: car, now: now) != nil)
        car.freshness.readingDates[.odometer] = now.addingTimeInterval(-7200)
        #expect(NowInstrument.commonAge(in: car, now: now) == nil)
    }

    @Test func departureIdentifiesMissingInputsAndUsesReportedCompletion() {
        var car = vehicle()
        let departure = now.addingTimeInterval(3600)
        func assessment() -> VehicleReadiness.DepartureAssessment {
            VehicleReadiness.assessDeparture(car, departure: departure, now: now)
        }
        #expect(assessment().missingInputs == [VehicleReading.battery.title, L10n.text("Charge target")])
        car.energy.targetPercentage = 90
        car.freshness.readingDates[.battery] = now
        car.energy.targetPercentageReportedAt = now.addingTimeInterval(-7200)
        #expect(assessment().missingInputs == [L10n.text("Charge target")])
        car.energy.targetPercentageReportedAt = now
        #expect(assessment().missingInputs == [VehicleReading.charging.title])
        car.freshness.readingDates[.charging] = now.addingTimeInterval(-60)
        car.energy.connection = .connected
        car.energy.chargingState = .charging
        car.energy.estimatedTimeToTargetMinutes = 30
        #expect(assessment().completion == now.addingTimeInterval(1740))
        car.freshness.isCached = true
        #expect(assessment().completion == nil)
    }

    @Test func mixedCachedReadingsAndInvalidValuesCannotEstablishReadiness() {
        var car = vehicle()
        car.energy.targetPercentage = 60
        car.energy.targetPercentageReportedAt = now
        car.freshness.readingDates[.battery] = now
        car.freshness.readingObservations = [.battery: .init(fetchedAt: now, source: .polestarGraphQL, isCached: true)]
        func missing() -> [String] {
            VehicleReadiness.assessDeparture(car, departure: now.addingTimeInterval(3600), now: now).missingInputs
        }
        #expect(!car.hasFreshReading(.battery, now: now))
        #expect(NowInstrument.readingAge(.battery, in: car, now: now) != nil)
        #expect(missing() == [VehicleReading.battery.title])
        car.freshness.readingObservations = nil
        car.freshness.commandObservations = [.chargeTarget: .init(fetchedAt: now, source: .polestarGraphQL, isCached: true)]
        #expect(missing() == [L10n.text("Charge target")])
        car.freshness.commandObservations = nil
        car.energy.targetPercentage = 0
        #expect(missing() == [L10n.text("Charge target")])
        car.energy.targetPercentage = 60
        car.energy.batteryPercentage = 101
        #expect(missing() == [VehicleReading.battery.title])
    }

    @Test func unconfirmedTargetsCannotEstablishReadiness() {
        var car = vehicle()
        car.energy.targetPercentage = 60
        car.freshness.readingDates[.battery] = now
        let departure = now.addingTimeInterval(3600)
        func missing() -> [String] {
            VehicleReadiness.assessDeparture(car, departure: departure, now: now).missingInputs
        }
        #expect(missing() == [L10n.text("Charge target")])
        car.freshness.commandObservations = [.chargeTarget: .init(fetchedAt: now, source: .polestarGraphQL)]
        #expect(missing().isEmpty)
        RemoteCommand.setChargeTarget(65).descriptor.optimisticPatch(&car, now, .polestar)
        #expect(missing() == [L10n.text("Charge target")])
    }

    @Test func partialWindowReportsNeverClaimClosure() {
        #expect(NowInstrument.windowSummary([.closed]) == L10n.text("Unknown"))
        #expect(NowInstrument.windowSummary([.closed, .unknown, .closed, .closed]) == L10n.text("Unknown"))
        #expect(NowInstrument.windowSummary([.ajar]) == L10n.text("Windows Open"))
        #expect(NowInstrument.windowSummary([.closed, .closed, .closed, .closed]) == L10n.text("Windows Closed"))
    }
}
