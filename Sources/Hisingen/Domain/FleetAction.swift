import Foundation
@testable import HisingenSupport

/// A named set of the reader's cars.
struct VehicleGroup: Codable, Equatable, Identifiable, Sendable {
    var id = UUID()
    var name: String
    var vins: [String]
}

/// What one group command would do, as the reader sees it before approving. Only the cars listed
/// as eligible are ever sent to, so a car added to the group afterwards is not included.
struct FleetActionPlan: Equatable, Sendable {
    struct Car: Equatable, Sendable, Identifiable {
        let vin: String
        let name: String
        var id: String { vin }
    }

    struct Exclusion: Equatable, Sendable, Identifiable {
        let car: Car
        let reason: String
        var id: String { car.vin }
    }

    let command: RemoteCommand
    var eligible: [Car] = []
    var excluded: [Exclusion] = []

    var approvedVINs: Set<String> { Set(eligible.map(\.vin)) }

    /// `reason` returns why a car cannot take the command, or nil when it can.
    static func make(command: RemoteCommand, cars: [Car], members: [String]?,
                     reason: (Car) -> String?) -> FleetActionPlan {
        let wanted = members.map { Set($0.map(\.normalizedVIN)) }
        var plan = FleetActionPlan(command: command)
        for car in cars where wanted?.contains(car.vin.normalizedVIN) ?? true {
            if let why = reason(car) {
                plan.excluded.append(Exclusion(car: car, reason: why))
            } else {
                plan.eligible.append(car)
            }
        }
        return plan
    }
}

/// One group send, kept so each car's result can still be read after switching cars.
struct FleetRun: Codable, Equatable, Identifiable, Sendable {
    enum Outcome: String, Codable, Sendable {
        case sent
        /// The send failed but the command may have reached the car. It is never sent again.
        case unknown
        case notSent
    }

    struct Entry: Codable, Equatable, Identifiable, Sendable {
        let vin: String
        let name: String
        let outcome: Outcome
        let reason: String?
        var id: String { vin }
    }

    enum Status: Equatable, Sendable {
        case waiting
        case accepted
        case confirmed
        case expired
        case unknown
        case notSent
    }

    var id = UUID()
    let startedAt: Date
    let commandIdentifier: String
    let title: String
    var entries: [Entry]

    /// Reads the car's own audit rows, so a result confirmed after switching cars shows up.
    func status(of entry: Entry, audits: [RemoteCommandAuditRecord], now: Date,
                window: TimeInterval = CommandReceipt.maximumConfirmationDuration) -> Status {
        switch entry.outcome {
        case .unknown: return .unknown
        case .notSent: return .notSent
        case .sent: break
        }
        let audit = audits
            .filter { $0.vin.normalizedVIN == entry.vin.normalizedVIN && $0.command == commandIdentifier
                && $0.executedAt >= startedAt.addingTimeInterval(-1) }
            .min { $0.executedAt < $1.executedAt }
        switch audit?.status {
        case "confirmed", "completed": return .confirmed
        case "acknowledged": return .accepted
        case "confirmation_timed_out": return .expired
        default:
            return now.timeIntervalSince(audit?.executedAt ?? startedAt) > window ? .expired : .waiting
        }
    }
}
