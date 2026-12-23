import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Mac plans in Home Assistant")
struct HomeMacPlanTests {
    private let now = Date(timeIntervalSince1970: 1_800_000_000)

    private var request: HomeChargingPlanRequest {
        HomeChargingPlanRequest(
            planID: "plan-1", chargerID: "NX1", entities: HomeChargerEntityMap(chargingSwitch: "switch.nx1"),
            target: HomePlanTarget(kind: .addKwh, value: 14.8), deadline: now.addingTimeInterval(36_000),
            timeZoneIdentifier: "Europe/Stockholm", vehicleName: "Garage", usableCapacityKwh: 0,
            chargingLossFactor: 1, tibberHome: nil, networkFeeOrePerKwh: 0, rateHintKw: 7.4,
            fixedWindows: [DateInterval(start: now.addingTimeInterval(3_600), duration: 3_600),
                           DateInterval(start: now.addingTimeInterval(14_400), duration: 3_600)],
            minimumPercent: 30)
    }

    private func status(minimum: Double = 30, windows: [DateInterval]) -> HomeChargingPlanStatus? {
        HomeChargingPlanStatus(entity: HAEntityState(
            entityID: "sensor.plan", state: "scheduled",
            attributes: [
                "plan_id": .string("plan-1"), "deadline": .string(HATimestamp.format(request.deadline)),
                "minimum_percent": .number(minimum),
                "windows": .array(windows.map {
                    .object(["start": .string(HATimestamp.format($0.start)), "end": .string(HATimestamp.format($0.end))])
                })
            ]))
    }

    @Test func aSplitPlanCarriesItsTimesMinimumAndDeadline() throws {
        let data = try #require(request.actionData.objectValue)
        #expect(data["windows"]?.arrayValue?.count == 2)
        #expect(data["minimum_percent"]?.doubleValue == 30)
        #expect(data["deadline"]?.stringValue == HATimestamp.format(request.deadline))
    }

    @Test func onlyTheSamePlanReadBackCountsAsHeld() throws {
        let sent = request
        #expect(sent.isHeld(by: try #require(status(windows: sent.fixedWindows)), now: now))
        #expect(!sent.isHeld(by: try #require(status(windows: [sent.fixedWindows[0]])), now: now))
        #expect(!sent.isHeld(by: try #require(status(minimum: 20, windows: sent.fixedWindows)), now: now))
    }
}
