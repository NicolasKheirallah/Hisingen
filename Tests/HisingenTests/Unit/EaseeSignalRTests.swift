import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

struct EaseeSignalRTests {
    @Test func powerDoesNotRefreshStatus() {
        let baseline = Date(timeIntervalSince1970: 100)
        let changed = baseline.addingTimeInterval(30)
        let telemetry = EaseeProvider.telemetry(values: [109: "3", 120: "3.5"], now: baseline, changes: [120: changed])
        #expect(telemetry.status?.timestamp == baseline)
        #expect(telemetry.powerKw?.timestamp == changed)
        #expect(telemetry.powerKw?.value == 3.5)
    }

    @Test func subscriptionAndUpdates() throws {
        var stream = EaseeSignalR(serial: "ABC")
        let separator = "\u{1e}"
        #expect(try stream.receive("{").isEmpty)
        #expect(try stream.receive("}" + separator) == [.subscribe])
        let message = try stream.subscription()
        #expect(message.hasSuffix(separator))
        let payload = try #require(JSONSerialization.jsonObject(with: Data(message.dropLast().utf8)) as? [String: Any])
        #expect(payload["target"] as? String == "SubscribeWithCurrentState")
        let arguments = try #require(payload["arguments"] as? [Any])
        #expect(arguments.first as? String == "ABC")
        #expect(arguments.last as? Bool == true)

        let frame = #"{"type":1,"target":"ProductUpdate","arguments":[{"mid":"ABC","id":120,"timestamp":"2026-01-02T00:00:00.000Z","value":"3.5"}]}"# + separator
        let other = frame.replacingOccurrences(of: "ABC", with: "DEF")
        let older = frame.replacingOccurrences(of: "01-02", with: "01-01")
        let events = try stream.receive(other + frame + frame + older + #"{"type":6}"# + separator)
        let date = try Date("2026-01-02T00:00:00Z", strategy: .iso8601)
        #expect(events == [.update(120, "3.5", date)])
        #expect(throws: URLError.self) { try stream.receive(#"{"type":3,"error":"denied"}"# + separator) }
        #expect(throws: URLError.self) { try stream.receive(#"{"type":7}"# + separator) }
    }
}
