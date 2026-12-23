import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Live connection status and connection checkup")
@MainActor
struct ConnectionStatusTests {
    private var charging: LiveConnectionStatus.Inputs {
        .init(isEnabled: true, isOffered: true, isConnected: false, networkAvailable: true, isMacAsleep: false,
              needsAuthorization: false, isCarAsleep: false, isWanted: true, drop: nil, retryAt: nil)
    }

    @Test func eachReasonForAClosedConnectionIsNamed() {
        let retry = Date(timeIntervalSince1970: 1_790_000_000)
        func status(_ change: (inout LiveConnectionStatus.Inputs) -> Void) -> LiveConnectionStatus {
            var inputs = charging
            change(&inputs)
            return LiveConnectionStatus(inputs)
        }
        #expect(status { _ in } == .connecting)
        #expect(status { $0.isConnected = true } == .connected)
        #expect(status { $0.isEnabled = false } == .off)
        #expect(status { $0.isOffered = false } == .notOffered)
        #expect(status { $0.networkAvailable = false } == .offline)
        #expect(status { $0.isMacAsleep = true } == .macAsleep)
        #expect(status { $0.needsAuthorization = true } == .signInRequired)
        #expect(status { $0.isWanted = false } == .notNeeded)
        #expect(status { $0.isWanted = false; $0.isCarAsleep = true } == .carAsleep)
        let dropped = status { $0.drop = .repeatedFailures; $0.retryAt = retry }
        #expect(dropped == .dropped(.repeatedFailures, retryAt: retry))
        #expect(dropped.retryAt == retry)
    }

    @Test func onlyAFailureTheOwnerCanRepairOffersARepair() {
        func fix(_ kind: SignInFailureKind?) -> ConnectionCheckup.Fix? {
            ConnectionCheckup.account(.volvo, result: ConnectionCheck(success: false, message: "x", failureKind: kind)).fix
        }
        #expect(fix(.sessionExpired) == .signIn(.volvo))
        #expect(fix(.transient) == .wait)
        #expect(ConnectionCheckup.account(.volvo, result: ConnectionCheck(success: true, message: "ok", failureKind: nil)).fix == nil)

        let items = ConnectionCheckup.services([
            ProviderServiceFailure(feature: .tyreAndWarnings, service: "tyres", label: "Doors", cause: .missingPermission),
            ProviderServiceFailure(feature: .vehicleHealth, service: "diagnostics", label: "Brakes", cause: .notFound),
        ], brand: .volvo)
        #expect(items.first { $0.id == "services-missingPermission" }?.fix == .signIn(.volvo))
        #expect(items.first { $0.id == "services-notFound" }?.fix == .wait)
    }

    @Test func chargerMeterAndPricesPointAtTheirOwnSettings() {
        let now = Date(timeIntervalSince1970: 1_790_000_000)
        #expect(ConnectionCheckup.charger(.notConfigured, status: "") == nil)
        #expect(ConnectionCheckup.charger(.live, status: "")?.fix == nil)
        #expect(ConnectionCheckup.charger(.unauthorized, status: "")?.fix == .homeCharging)
        #expect(ConnectionCheckup.meter(.meterMissing, status: "")?.fix == .houseMeter)
        let point = ElectricityPricePoint(startDate: now, endDate: now.addingTimeInterval(3_600), sekPerKwh: 1)
        #expect(ConnectionCheckup.prices(PlannerPrices(points: [point], origin: .elpriser, tibberConnected: false), now: now).fix == nil)
        #expect(ConnectionCheckup.prices(PlannerPrices(points: [], origin: .elpriser, tibberConnected: false), now: now).fix == .electricityRate)
        #expect(ConnectionCheckup.prices(PlannerPrices(points: [point], origin: .elpriser, tibberConnected: true, tibberProblem: "No"), now: now).fix == .electricitySupplier)
    }
}
