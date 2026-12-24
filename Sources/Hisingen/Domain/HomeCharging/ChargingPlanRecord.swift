import Foundation
@testable import HisingenSupport

/// One plan the planner committed to run by itself, and what became of it.
struct ChargingPlanRecord: Codable, Equatable, Identifiable, Sendable {
    enum State: String, Codable, Sendable {
        case active
        /// A newer revision took over before this one was due.
        case superseded
        /// The reader turned the planner or Auto-Start off.
        case cancelled
        case finished
    }

    enum Outcome: String, Codable, Sendable {
        case reached
        case short
        /// No reading from after the charge says how far it got.
        case unknown
    }

    enum WindowStatus: String, Codable, Sendable {
        case waiting
        case started
        case startUnconfirmed
        /// The car was charging already, so nothing had to be sent.
        case alreadyCharging
        case macAsleep
        case appNotRunning
        case noReading
        case notPluggedIn
        case commandFailed
        case noPrices
        /// The battery was at the target already.
        case targetReached

        /// The planner did nothing in the window, for a reason that lies with the Mac.
        var missedOnMac: Bool { self == .macAsleep || self == .appNotRunning }
        var missed: Bool {
            switch self {
            case .macAsleep, .appNotRunning, .noReading, .notPluggedIn, .commandFailed, .noPrices: return true
            case .waiting, .started, .startUnconfirmed, .alreadyCharging, .targetReached: return false
            }
        }
    }

    struct Window: Codable, Equatable, Sendable {
        var start: Date
        var end: Date
        var status: WindowStatus = .waiting
        /// What stood in the way at the latest check inside the window.
        var obstacle: WindowStatus?

        var interval: DateInterval { DateInterval(start: start, end: max(start, end)) }
    }

    var id = UUID()
    var vin: String
    var createdAt: Date
    var revision: Int
    var targetPercentage: Int
    /// The reader's ready-by time, or the end of the last window when none is set.
    var deadline: Date
    var hasReadyBy: Bool
    var executor: String
    var windows: [Window]
    var startPercentage: Double?
    /// The charging power the windows were sized with. `nil` in records from before this was kept.
    var powerKw: Double?
    var state: State = .active
    var outcome: Outcome?
    var observedPercentage: Double?
    var observedAt: Date?
    /// What checks saw while the plan ran, oldest first. `nil` in records from before this was kept.
    var events: [Event]?
    /// The car was charging at the latest check, so a later check can tell that it stopped.
    var wasCharging: Bool?

    struct Event: Codable, Equatable, Sendable {
        enum Kind: String, Codable, Sendable {
            case chargingStopped
            case chargingResumed
            /// `percentage` is the car's charge limit, set below the plan's target.
            case limitBelowTarget
            case unplugged
            /// No reading from the car for a long time while a window was open. `at` is when the last one was made.
            case readingsStale
            /// The strict household cap left less time than the charge needs.
            case cappedByHousehold
        }

        var at: Date
        var kind: Kind
        var percentage: Int?
    }

    static let maximumEvents = 30
    /// A charging reading older than this inside a window says nothing about what the car did.
    static let staleReadingAge: TimeInterval = 30 * 60

    /// A result needs a reading no later than this after the deadline; the car may have left by then.
    static let resultGrace: TimeInterval = 30 * 60
    /// Windows that move less than this are the same plan. The estimate shifts with every battery percent.
    static let sameWindowTolerance: TimeInterval = 5 * 60

    var chargingEnd: Date { windows.map(\.end).max() ?? deadline }
}

/// Everything a check can know when it looks at a plan.
struct ChargingPlanObservation: Sendable {
    var now: Date
    var battery: Double?
    /// When the car reported `battery`. A level without a time proves nothing about the charge.
    var batteryAt: Date?
    var sleep: [DateInterval] = []
    var isCharging: Bool?
    var isPluggedIn: Bool?
    /// When the car reported `isCharging` and `isPluggedIn`.
    var chargingAt: Date?
    var chargeLimit: Int?
}

extension ChargingPlanRecord {
    /// Whether `other`, computed later for the same car, is a different plan rather than this one redrawn.
    func isReplaced(by other: ChargingPlanRecord, now: Date) -> Bool {
        guard now < deadline else { return false }
        if targetPercentage != other.targetPercentage || executor != other.executor { return true }
        if hasReadyBy != other.hasReadyBy { return true }
        if hasReadyBy, abs(deadline.timeIntervalSince(other.deadline)) > 60 { return true }
        // A window that is due stays as it was planned. Only one still ahead, or a plan with nothing left, moves.
        guard let first = windows.first(where: { $0.end > now }) else { return true }
        guard now < first.start else { return false }
        let ahead = windows.filter { $0.end > now }
        guard ahead.count == other.windows.count else { return true }
        return zip(ahead, other.windows).contains {
            abs($0.start.timeIntervalSince($1.start)) > Self.sameWindowTolerance
                || abs($0.end.timeIntervalSince($1.end)) > Self.sameWindowTolerance
        }
    }

    /// Notes what a check inside the current window found. Later checks overwrite it.
    mutating func note(_ obstacle: WindowStatus?, now: Date) {
        guard let index = windows.firstIndex(where: { $0.status == .waiting && now >= $0.start && now < $0.end }) else { return }
        windows[index].obstacle = obstacle
    }

    mutating func markStart(_ status: WindowStatus, now: Date) {
        guard let index = windows.firstIndex(where: { $0.status == .waiting && now >= $0.start.addingTimeInterval(-60) && now < $0.end }) else { return }
        windows[index].status = status
    }

    /// Closes windows that have passed and, once it can be known, the plan itself.
    mutating func settle(_ seen: ChargingPlanObservation) {
        guard state == .active else { return }
        observe(seen)
        for index in windows.indices where windows[index].status == .waiting && seen.now >= windows[index].end {
            let window = windows[index].interval
            if let obstacle = windows[index].obstacle {
                windows[index].status = obstacle
            } else if seen.sleep.contains(where: { ($0.intersection(with: window)?.duration ?? 0) > 0 }) {
                windows[index].status = .macAsleep
            } else {
                windows[index].status = .appNotRunning
            }
        }

        let reading: (level: Double, at: Date)? = {
            guard let level = seen.battery, let at = seen.batteryAt, at >= createdAt,
                  at <= deadline.addingTimeInterval(Self.resultGrace) else { return nil }
            return (level, at)
        }()
        if let reading, reading.level >= Double(targetPercentage) {
            finish(.reached, reading)
        } else if seen.now >= deadline {
            if let reading, reading.at >= min(chargingEnd, deadline).addingTimeInterval(-60) {
                finish(.short, reading)
            } else if seen.now > deadline.addingTimeInterval(Self.resultGrace) {
                finish(.unknown, nil)
            }
        }
    }

    mutating func addEvent(_ kind: Event.Kind, at: Date, percentage: Int? = nil) {
        var list = events ?? []
        // The same thing seen again in a row is one event.
        if list.last(where: { $0.kind == kind })?.percentage == percentage, list.last?.kind == kind { return }
        guard list.count < Self.maximumEvents else { return }
        list.append(Event(at: at, kind: kind, percentage: percentage))
        events = list
    }

    /// Adds what this check can show. A reading from before the plan was made says nothing about it.
    private mutating func observe(_ seen: ChargingPlanObservation) {
        if let limit = seen.chargeLimit, limit < targetPercentage, !(events ?? []).contains(where: { $0.kind == .limitBelowTarget && $0.percentage == limit }) {
            addEvent(.limitBelowTarget, at: seen.now, percentage: limit)
        }
        let open = windows.contains { seen.now >= $0.start && seen.now < $0.end }
        guard let at = seen.chargingAt, at >= createdAt else {
            if open, seen.now.timeIntervalSince(createdAt) > Self.staleReadingAge {
                addEvent(.readingsStale, at: seen.chargingAt ?? createdAt)
            }
            return
        }
        if open, seen.now.timeIntervalSince(at) > Self.staleReadingAge { addEvent(.readingsStale, at: at) }
        if seen.isPluggedIn == false, at < deadline { addEvent(.unplugged, at: at) }
        guard let charging = seen.isCharging else { return }
        let reached = seen.battery.map { $0 >= Double(targetPercentage) } ?? false
        if wasCharging == true, !charging, !reached, at < deadline {
            addEvent(.chargingStopped, at: at, percentage: seen.battery.map { Int($0) })
        } else if wasCharging == false, charging, (events ?? []).contains(where: { $0.kind == .chargingStopped }) {
            addEvent(.chargingResumed, at: at)
        }
        wasCharging = charging
    }

    private mutating func finish(_ outcome: Outcome, _ reading: (level: Double, at: Date)?) {
        self.outcome = outcome
        state = .finished
        observedPercentage = reading?.level
        observedAt = reading?.at
    }

    // MARK: Text

    var resultText: String {
        switch state {
        case .active: return L10n.text("Waiting for a result")
        case .superseded: return L10n.text("Replaced by a newer plan")
        case .cancelled: return L10n.text("Cancelled")
        case .finished:
            switch outcome {
            case .reached: return L10n.format("Reached %@", Format.percent(Double(targetPercentage)))
            case .short:
                return L10n.format("%@ of %@", Format.percent(observedPercentage ?? 0), Format.percent(Double(targetPercentage)))
            case .unknown, nil: return L10n.text("Result unknown. No reading after the charge.")
            }
        }
    }

    static func text(for status: WindowStatus) -> String? {
        switch status {
        case .waiting, .started, .targetReached: return nil
        case .noPrices: return L10n.text("Prices were missing, so no start was sent.")
        case .startUnconfirmed: return L10n.text("The start was not confirmed.")
        case .alreadyCharging: return L10n.text("The car was already charging.")
        case .macAsleep: return L10n.text("This Mac was asleep. Nothing was sent.")
        case .appNotRunning: return L10n.text("Hisingen was not running. Nothing was sent.")
        case .noReading: return L10n.text("The car sent no current reading, so no start was sent.")
        case .notPluggedIn: return L10n.text("The car was not plugged in.")
        case .commandFailed: return L10n.text("The start command failed.")
        }
    }
}
