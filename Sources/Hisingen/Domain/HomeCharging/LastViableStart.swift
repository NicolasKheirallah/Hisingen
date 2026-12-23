import Foundation
@testable import HisingenSupport

/// The last moment charging can begin and still reach the target by the ready-by time.
struct LastViableStart: Equatable, Sendable {
    let start: Date
    let deadline: Date
    let targetPercentage: Int
    let powerKw: Double

    /// How long before the last start the reader is warned.
    static let lead: TimeInterval = 30 * 60
    /// A last start that moves less than this is the same warning.
    static let materialChange: TimeInterval = 15 * 60

    init?(now: Date, deadline: Date, energyKwh: Double, powerKw: Double, targetPercentage: Int) {
        guard deadline > now, energyKwh.isFinite, energyKwh > 0, powerKw.isFinite, powerKw > 0 else { return nil }
        start = deadline.addingTimeInterval(-energyKwh / powerKw * 3_600)
        self.deadline = deadline
        self.targetPercentage = targetPercentage
        self.powerKw = powerKw
    }

    func isDue(at now: Date) -> Bool { now >= start.addingTimeInterval(-Self.lead) }

    /// What the reader was last told about.
    struct Warned: Equatable, Sendable {
        var deadline: Date
        var targetPercentage: Int
        var start: Date
        var tooLate: Bool
    }

    /// A new ready-by time or target, a last start that moved at least `materialChange` earlier, or the
    /// target passing out of reach.
    func shouldWarn(at now: Date, after warned: Warned?) -> Bool {
        guard isDue(at: now) else { return false }
        guard let warned, abs(warned.deadline.timeIntervalSince(deadline)) <= 60,
              warned.targetPercentage == targetPercentage else { return true }
        if now > start, !warned.tooLate { return true }
        return warned.start.timeIntervalSince(start) >= Self.materialChange
    }

    func record(at now: Date) -> Warned {
        Warned(deadline: deadline, targetPercentage: targetPercentage, start: start, tooLate: now > start)
    }

    /// The middle of the last few home charging rates the app measured, or `nil` with none.
    static func measuredPowerKw(_ averages: [Double]) -> Double? {
        let usable = averages.filter { $0.isFinite && $0 >= 1 && $0 <= 22 }.prefix(5).sorted()
        return usable.isEmpty ? nil : usable[usable.count / 2]
    }
}
