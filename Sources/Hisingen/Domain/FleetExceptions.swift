import Foundation
@testable import HisingenSupport

/// What needs a look across every car: warnings, plans that stalled and readings that stopped arriving.
struct FleetExceptions: Equatable, Sendable {
    struct Input: Sendable {
        var vin: String
        var name: String
        var hasReading = true
        /// Whether the car reported any of the readings warnings come from.
        var warningsKnown = true
        var warnings: [String] = []
        var staleDetail: String?
        var stalledPlan: String?
    }

    struct Item: Equatable, Sendable {
        enum Kind: Equatable, Sendable { case warning, newWarning, clearedWarning, stalledPlan, stale, unknown }
        var kind: Kind
        var text: String
    }

    struct Car: Equatable, Sendable {
        var vin: String
        var name: String
        var items: [Item]
    }

    enum Status: Equatable, Sendable {
        case allClear
        case attention(Int)
        /// Nothing is reported as wrong, but at least one car could not be checked.
        case unknown
    }

    var cars: [Car]
    var status: Status

    /// `seen` holds each car's warnings from the last time the reader marked them as seen.
    init(inputs: [Input], seen: [String: [String]]) {
        cars = inputs.compactMap { input in
            var items: [Item] = []
            if !input.hasReading {
                items.append(Item(kind: .unknown, text: ""))
            } else {
                let before = Set(seen[input.vin] ?? [])
                items += input.warnings.map { Item(kind: before.contains($0) ? .warning : .newWarning, text: $0) }
                // A warning only counts as cleared when the car reports fresh warning readings without it.
                if input.warningsKnown, input.staleDetail == nil {
                    items += before.subtracting(input.warnings).sorted().map { Item(kind: .clearedWarning, text: $0) }
                } else if !input.warningsKnown {
                    items.append(Item(kind: .unknown, text: ""))
                }
                if let plan = input.stalledPlan { items.append(Item(kind: .stalledPlan, text: plan)) }
                if let stale = input.staleDetail { items.append(Item(kind: .stale, text: stale)) }
            }
            return items.isEmpty ? nil : Car(vin: input.vin, name: input.name, items: items)
        }
        let all = cars.flatMap(\.items)
        let open = all.filter { $0.kind != .clearedWarning && $0.kind != .unknown }.count
        if open > 0 {
            status = .attention(open)
        } else if inputs.isEmpty || all.contains(where: { $0.kind == .unknown }) {
            status = .unknown
        } else {
            status = .allClear
        }
    }

    /// The warnings to remember once the reader has seen this list. A car that could not be checked
    /// keeps what it had, so its warnings are not announced as new when it answers again.
    static func seen(after inputs: [Input], previous: [String: [String]]) -> [String: [String]] {
        var result = previous
        for input in inputs where input.hasReading && input.warningsKnown && input.staleDetail == nil {
            result[input.vin] = input.warnings.sorted()
        }
        return result
    }
}

extension ChargingPlanRecord {
    /// Why this plan is not getting on, or nil while it is on track or long over.
    func stallText(now: Date) -> String? {
        switch state {
        case .superseded, .cancelled:
            return nil
        case .active:
            if now > deadline.addingTimeInterval(Self.resultGrace) { return L10n.text("Result unknown. No reading after the charge.") }
            return windows.lazy.compactMap { window -> String? in
                let status = window.status == .waiting ? window.obstacle : window.status
                guard let status, status.missed || status == .startUnconfirmed else { return nil }
                return Self.text(for: status)
            }.first
        case .finished:
            guard outcome == .short, now.timeIntervalSince(deadline) < 86_400 else { return nil }
            return resultText
        }
    }
}
