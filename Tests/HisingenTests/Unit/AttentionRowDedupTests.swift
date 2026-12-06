import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// One fault, one row. The service flag and the health warnings list both report a service
/// warning, and the tyre list and the warnings list both report low pressure; the attention
/// card counted each of those twice.
@MainActor
@Suite("Needs Attention rows")
struct AttentionRowDedupTests {
    private let features = FeatureSelection(enabled: [.vehicleHealth, .tyreAndWarnings])

    private func rows(_ state: VehicleState) -> [KVRow] {
        ExceptionsCard.attentionRows(state: state, features: features, dismissedSoftwareEventIdentifier: nil)
    }

    @Test func theProvidersAvailabilityReasonLeadsTheRow() {
        // "asleep" or "subscription lapsed" is the actionable part; the status word alone gives
        // the reader nothing to do about it.
        let state = vehicle(availability: .unavailable(reason: "Car is asleep"))
        let row = ExceptionsCard.attentionRows(state: state,
                                              features: FeatureSelection(enabled: [.vehicleAvailability]),
                                              dismissedSoftwareEventIdentifier: nil).first
        #expect(row?.key == L10n.text("Cloud Connectivity"))
        #expect(row?.value == "Car is asleep")
    }

    @Test func withoutAReasonTheRowFallsBackToTheStatusWord() {
        let state = vehicle(availability: .unavailable(reason: nil))
        let row = ExceptionsCard.attentionRows(state: state,
                                              features: FeatureSelection(enabled: [.vehicleAvailability]),
                                              dismissedSoftwareEventIdentifier: nil).first
        #expect(row?.value == VehicleAvailability.unavailable(reason: nil).displayName)
    }

    @Test func serviceWarningReportedTwiceShowsOnce() {
        var state = vehicle(serviceWarning: true)
        state.maintenance.details = VehicleHealthDetails(tyres: [], warnings: [.service])
        let result = rows(state)
        #expect(result.count == 1)
        #expect(result.first?.key == L10n.text("Service Inspection Warning"))
    }

    @Test func tyreWarningReportedTwiceShowsOnce() {
        var state = vehicle()
        state.maintenance.details = VehicleHealthDetails(
            tyres: [TyrePressure(position: .frontLeft, kilopascals: 180, warning: .low)],
            warnings: [.tyrePressure]
        )
        let result = rows(state)
        #expect(result.count == 1)
        #expect(result.first?.key == L10n.text("Tyre Pressure"))
    }

    @Test func warningOnlyInHealthListStillShows() {
        var state = vehicle()
        state.maintenance.details = VehicleHealthDetails(tyres: [], warnings: [.service, .washerFluid])
        let keys = rows(state).map(\.key)
        #expect(keys == [VehicleWarning.service.displayName, VehicleWarning.washerFluid.displayName])
    }
}
