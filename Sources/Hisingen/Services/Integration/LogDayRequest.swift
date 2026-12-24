import Foundation
import Observation

/// A day something outside the Log asked it to open. The Log takes the request when it is on screen.
@MainActor
@Observable
final class LogDayRequest {
    struct Target: Equatable, Sendable {
        let vin: String
        let date: Date
    }

    static let shared = LogDayRequest()
    var target: Target?
}
