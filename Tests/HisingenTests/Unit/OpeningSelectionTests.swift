import Testing
@testable import Hisingen
@testable import HisingenDomain

@MainActor
@Test func openingSelectionPrefersReportedActiveMember() {
    let left = OpeningReading(opening: .frontLeftDoor, state: .closed)
    let right = OpeningReading(opening: .frontRightDoor, state: .ajar)
    let fuel = OpeningReading(opening: .fuelFlap, state: .open)
    #expect(VehicleSideProfileDoorsView.preferredOpening(in: [left, right]) == .frontRightDoor)
    #expect(VehicleSideProfileDoorsView.preferredOpening(in: [right]) == .frontRightDoor)
    #expect(VehicleSideProfileDoorsView.preferredOpening(in: [fuel]) == .fuelFlap)
    #expect(VehicleSideProfileDoorsView.preferredOpening(in: []) == nil)
}
