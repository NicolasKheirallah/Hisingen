import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private let path = "/api/chargers/EH1/schedules"

/// Answers like the cloud: a write to `weekly` changes what the state endpoint returns.
private final class ScheduleCloud: @unchecked Sendable {
    private let lock = NSLock()
    private var enabled = "none"
    private var weekly: [String: Any]?
    let transport = MockHomeAssistantTransport()

    init(enabled: String = "none", weekly: [String: Any]? = nil, ignoresWrites: Bool = false) {
        self.enabled = enabled
        self.weekly = weekly
        transport.route({ $0.url?.path == path }, { _ in self.lock.withLock {
            var state: [String: Any] = ["enabled": self.enabled]
            state["weekly"] = self.weekly
            return .init(status: 200, body: (try? JSONSerialization.data(withJSONObject: state)) ?? Data())
        } })
        transport.route({ $0.url?.path == path + "/weekly" && $0.httpMethod == "POST" }, { request in self.lock.withLock {
            let body = request.httpBody.flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }
            if !ignoresWrites { self.weekly = body; self.enabled = "weekly" }
            return .json("{}")
        } })
        transport.route({ $0.url?.path == path + "/weekly/disable" }, { _ in self.lock.withLock {
            self.enabled = "none"
            return .json("", status: 204)
        } })
    }

    var provider: EaseeProvider {
        EaseeProvider(transport: transport) { _ in .init(value: "token", lifetime: 3_600) }
    }
}

@Suite("Easee night schedule")
struct EaseeNightScheduleTests {
    private var night: EaseeNightSchedule {
        EaseeNightSchedule(startMinute: 23 * 60 + 30, stopMinute: 6 * 60, maximumAmps: 16, timeZone: TimeZone(identifier: "Europe/Oslo") ?? .gmt)
    }

    @Test("Hours past midnight end on the next day, Sunday into Monday included")
    func body() throws {
        let periods = try #require(night.body["periods"] as? [[String: Any]])
        #expect(periods.count == 7)
        #expect(periods[6]["startDay"] as? String == "sunday")
        #expect(periods[6]["stopDay"] as? String == "monday")
        #expect(periods[0]["startTime"] as? String == "23:30:00")
        #expect(night.body["timezone"] as? String == "Europe/Oslo")
    }

    @Test("A saved schedule is read back, then switched off")
    func saveAndDisable() async throws {
        let cloud = ScheduleCloud()
        let provider = cloud.provider
        #expect(try await provider.nightSchedule(chargerID: "EH1") == nil)
        try await provider.saveNightSchedule(night, expected: nil, chargerID: "EH1", wait: { _ in }) { true }
        #expect(try await provider.nightSchedule(chargerID: "EH1") == night)
        try await provider.saveNightSchedule(nil, expected: night, chargerID: "EH1", wait: { _ in }) { true }
        #expect(try await provider.nightSchedule(chargerID: "EH1")?.enabled == false)
    }

    @Test("A write the charger does not show is reported as unconfirmed")
    func unconfirmed() async {
        let cloud = ScheduleCloud(ignoresWrites: true)
        await #expect(throws: EaseeScheduleError.unconfirmed) {
            try await cloud.provider.saveNightSchedule(night, expected: nil, chargerID: "EH1", wait: { _ in }) { true }
        }
    }

    @Test("A schedule made in the Easee app is never overwritten")
    func managedElsewhere() async {
        var single = night.body
        single["periods"] = (night.body["periods"] as? [[String: Any]]).map { Array($0.prefix(1)) }
        for cloud in [ScheduleCloud(enabled: "daily"), ScheduleCloud(enabled: "weekly", weekly: single)] {
            await #expect(throws: EaseeScheduleError.managedElsewhere) {
                try await cloud.provider.saveNightSchedule(night, expected: nil, chargerID: "EH1", wait: { _ in }) { true }
            }
            #expect(cloud.transport.requests.allSatisfy { $0.httpMethod == "GET" })
        }
    }

    @Test("A change made since the sheet opened stops the write")
    func changed() async {
        let cloud = ScheduleCloud(enabled: "weekly", weekly: night.body)
        await #expect(throws: EaseeScheduleError.changed) {
            try await cloud.provider.saveNightSchedule(nil, expected: nil, chargerID: "EH1", wait: { _ in }) { true }
        }
    }
}
