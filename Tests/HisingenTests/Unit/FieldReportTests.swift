import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Every identifier here is synthetic.
@Suite("Field report")
struct FieldReportTests {
    private let vin = "YV1ABCDEF12345678"

    private func entry(_ payload: String, at seconds: Double = 1_790_000_000) -> APILogEntry {
        APILogEntry(timestamp: Date(timeIntervalSince1970: seconds), provider: .volvo, method: "GET",
                    endpoint: "https://api.example.test/vehicles/\(vin)", operation: "vehicle \(vin) doors",
                    statusCode: 200, responseBytes: 10, responsePayloadJSON: payload,
                    durationMilliseconds: 5, errorType: nil)
    }

    @Test func onlyFieldNamesAndTypesAreWritten() throws {
        let payload = """
        {"home":{"street":"Testgatan 12","position":[57.70887,11.97456]},"token":"abc-secret-token",
         "locked":true,"odometer":{"value":48213},"\(vin)":{"name":"Testbilen"},
         "owner@example.test":1,"Testgatan 12":2,"note":null,"items":[]}
        """
        let data = try FieldReport.make(
            meta: ["appVersion": "test", "timezone": "Europe/Stockholm", "locale": "sv_SE"],
            partitions: [APILogPartition(key: .account, entries: [entry(payload)])])
        let text = String(decoding: data, as: UTF8.self)
        for secret in [vin, "Testgatan", "57.7", "11.97", "abc-secret", "48213", "Testbilen", "owner@", "Stockholm", "sv_SE"] {
            #expect(!text.contains(secret), "\(secret) reached the report")
        }
        for field in ["home.street: text", "home.position[]: number", "locked: boolean", "odometer.value: number",
                      "<name>.name: text", "note: null", "items[]: empty", "\"appVersion\""] {
            #expect(text.contains(field), "\(field) is missing")
        }
    }

    @Test func theTimeRangeDropsOlderRequests() {
        let partitions = [APILogPartition(key: .account, entries: [entry("{}", at: 100), entry("{}", at: 200)])]
        let kept = DiagnosticLogExporter.limited(partitions, since: Date(timeIntervalSince1970: 200))
        #expect(kept.first?.entries.map(\.timestamp.timeIntervalSince1970) == [200])
    }
}
