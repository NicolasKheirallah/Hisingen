import Foundation
@testable import HisingenSupport

/// Why a plan fell short, or has no result: what was seen, in time order, and apart from it what may
/// have caused it. A possible cause is never stated as a fact.
struct ChargingPlanExplanation: Equatable, Sendable {
    struct Evidence: Equatable, Sendable {
        var at: Date
        var text: String
    }

    var evidence: [Evidence]
    var possibleCauses: [String]

    /// `nil` for a plan that reached its target, was replaced or cancelled, or is still running.
    init?(_ record: ChargingPlanRecord) {
        guard record.state == .finished, record.outcome != .reached else { return nil }
        var seen: [Evidence] = []
        if let start = record.startPercentage {
            seen.append(Evidence(at: record.createdAt, text: L10n.format(
                "Planned from %@ to %@", Format.percent(start), Format.percent(Double(record.targetPercentage)))))
        }
        for window in record.windows {
            switch window.status {
            case .started:
                seen.append(Evidence(at: window.start, text: L10n.text("A start was sent.")))
            case .waiting, .targetReached: break
            default:
                if let text = ChargingPlanRecord.text(for: window.status) {
                    seen.append(Evidence(at: window.start, text: text))
                }
            }
        }
        let events = record.events ?? []
        for event in events {
            let text: String
            switch event.kind {
            case .chargingStopped:
                text = event.percentage.map { L10n.format("Charging stopped at %@.", Format.percent(Double($0))) }
                    ?? L10n.text("Charging stopped.")
            case .chargingResumed: text = L10n.text("Charging started again.")
            case .limitBelowTarget:
                text = L10n.format("The car's charge limit was %@, below the target.", Format.percent(Double(event.percentage ?? 0)))
            case .unplugged: text = L10n.text("The car reported that it was unplugged.")
            case .readingsStale: text = L10n.text("No newer reading from the car arrived after this.")
            case .cappedByHousehold: text = L10n.text("The strict household cap shortened the plan.")
            }
            seen.append(Evidence(at: event.at, text: text))
        }
        if let level = record.observedPercentage, let at = record.observedAt {
            seen.append(Evidence(at: at, text: L10n.format("The car reported %@.", Format.percent(level))))
        }
        evidence = seen.enumerated()
            .sorted { $0.element.at == $1.element.at ? $0.offset < $1.offset : $0.element.at < $1.element.at }
            .map(\.element)

        var causes: [String] = []
        let kinds = Set(events.map(\.kind))
        if kinds.contains(.limitBelowTarget) { causes.append(L10n.text("The car may have stopped at its charge limit.")) }
        if kinds.contains(.cappedByHousehold) { causes.append(L10n.text("The household cap may have left too little time.")) }
        if record.windows.contains(where: { $0.status.missed }) { causes.append(L10n.text("A missed window left less time to charge.")) }
        if kinds.contains(.unplugged) { causes.append(L10n.text("The cable may have been removed early.")) }
        if kinds.contains(.chargingStopped), !kinds.contains(.unplugged), !kinds.contains(.limitBelowTarget) {
            causes.append(L10n.text("The car, the charger or a schedule may have paused charging."))
        }
        if record.outcome == .unknown || kinds.contains(.readingsStale) {
            causes.append(L10n.text("Readings were missing, so what happened in between is unknown."))
        }
        if causes.isEmpty { causes.append(L10n.text("Charging may have been slower than planned.")) }
        possibleCauses = causes
    }
}
