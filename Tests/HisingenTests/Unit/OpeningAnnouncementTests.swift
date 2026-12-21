import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Test func openingAnnouncementsDistinguishUnknownAndAjar() {
    let hood = OpeningReading(opening: .hood, state: .unknown)
    let door = OpeningReading(opening: .frontRightDoor, state: .ajar)
    #expect(hood.announcedState == L10n.text("Unknown"))
    #expect(door.announcedState == L10n.text("Ajar"))
    #expect(door.announcement.contains(VehicleOpening.frontRightDoor.displayName))
}
