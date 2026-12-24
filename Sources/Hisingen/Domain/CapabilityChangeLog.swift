import Foundation

/// What the car itself said it can do, and when an answer changed. Only an explicit answer counts:
/// a refresh that did not ask, failed or served an old list changes nothing, so a gap in the data
/// never reads as a lost feature.
struct CapabilityChangeLog: Codable, Equatable, Sendable {
    struct Change: Codable, Equatable, Identifiable, Sendable {
        let capability: VehicleCapability
        let isAvailable: Bool
        let at: Date

        var id: String { "\(capability.rawValue)-\(at.timeIntervalSince1970)" }
    }

    static let maximumChanges = 12

    /// The account the answers belong to. Another account can hold other rights to the same car.
    var account: String?
    var answers: [VehicleCapability: Bool] = [:]
    /// Newest first.
    var changes: [Change] = []

    static func updating(_ previous: CapabilityChangeLog?, with state: VehicleState, account: String?,
                         at date: Date) -> CapabilityChangeLog? {
        var log = previous?.account == account ? previous ?? .init(account: account) : .init(account: account)
        guard !state.freshness.isCached else { return previous }
        for (capability, isAvailable) in explicitAnswers(state).sorted(by: { $0.key.rawValue < $1.key.rawValue }) {
            if let known = log.answers[capability], known != isAvailable {
                log.changes.insert(Change(capability: capability, isAvailable: isAvailable, at: date), at: 0)
            }
            log.answers[capability] = isAvailable
        }
        log.changes = Array(log.changes.prefix(maximumChanges))
        return log.answers.isEmpty ? previous : log
    }

    private static func explicitAnswers(_ state: VehicleState) -> [VehicleCapability: Bool] {
        var answers = state.otaCapabilities?.advertisedCapabilities ?? [:]
        guard let probed = state.probedCapabilities, !probed.isStale, probed.commandListIsStale != true else { return answers }
        for (capability, support) in probed.resultsMap where answers[capability] != false {
            switch support {
            case .supported: answers[capability] = true
            case .unavailable: answers[capability] = false
            case .vehicleManaged, .backendDependent: break
            }
        }
        return answers
    }

    /// Features the car lost and has not regained.
    var lost: [Change] {
        var seen: Set<VehicleCapability> = []
        return changes.filter { seen.insert($0.capability).inserted && !$0.isAvailable }
    }
}

extension CommandRoutine {
    func uses(_ capability: VehicleCapability) -> Bool {
        steps.contains { $0.requiredCapability == capability }
    }
}
