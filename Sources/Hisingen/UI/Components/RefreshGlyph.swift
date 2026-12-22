import SwiftUI

/// The angle of something that turns while work runs.
///
/// It turns at a steady speed. When the work ends it slows from that speed to rest at an angle that
/// looks like the one it started from, so it never stops askew and never jumps.
struct SteadySpin: Equatable {
    /// With less than this left of a step the turn would stop dead, so it takes one more.
    private static let shortestGlide = 0.25

    let secondsPerTurn: TimeInterval
    /// How many times in one turn the shape looks the same. It can rest at any of them.
    let symmetry: Double
    private(set) var began: Date
    private(set) var ended: Date?

    init(began: Date, secondsPerTurn: TimeInterval, symmetry: Double = 1) {
        self.began = began
        self.secondsPerTurn = secondsPerTurn
        self.symmetry = symmetry
    }

    mutating func end(at date: Date) { if ended == nil { ended = max(date, began) } }

    /// Work that starts again while the turn is slowing carries on from the angle it had reached.
    mutating func resume(at date: Date) {
        guard ended != nil else { return }
        began = date.addingTimeInterval(-turns(at: date) * secondsPerTurn)
        ended = nil
    }

    private var secondsPerStep: TimeInterval { secondsPerTurn / symmetry }

    private var stepsAtEnd: Double { (ended ?? began).timeIntervalSince(began) / secondsPerStep }

    private var glide: Double {
        let left = stepsAtEnd.rounded(.down) + 1 - stepsAtEnd
        return left < Self.shortestGlide ? left + 1 : left
    }

    /// When it is at rest again. Slowing evenly to nothing covers a distance in twice the time the
    /// full speed would.
    var rests: Date? { ended.map { $0.addingTimeInterval(2 * glide * secondsPerStep) } }

    func turns(at date: Date) -> Double {
        guard let ended, date > ended else {
            return max(0, date.timeIntervalSince(began)) / secondsPerTurn
        }
        let share = min(date.timeIntervalSince(ended) / (2 * glide * secondsPerStep), 1)
        return (stepsAtEnd + glide * share * (2 - share)) / symmetry
    }
}

/// The refresh arrow. It turns from the click until the refresh it started has finished, so it
/// reports the work instead of acknowledging the button.
struct RefreshGlyph: View {
    let isRefreshing: Bool
    /// Changes once per request, so the arrow answers before the refresh is reported as running.
    let request: Int

    private struct Phase: Equatable {
        let isRefreshing: Bool
        let request: Int
    }

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    nonisolated static let secondsPerTurn: TimeInterval = 0.7

    @State private var spin: SteadySpin?
    @State private var answered: Int?

    var body: some View {
        TimelineView(.animation(paused: spin == nil || reduceMotion)) { context in
            Image(systemName: "arrow.clockwise")
                .rotationEffect(.degrees(reduceMotion ? 0 : (spin?.turns(at: context.date) ?? 0) * 360))
        }
        .symbolEffect(.pulse, isActive: spin != nil && reduceMotion)
        .task(id: Phase(isRefreshing: isRefreshing, request: request)) { await follow() }
    }

    private func follow() async {
        let requested = answered != nil && answered != request
        answered = request
        if isRefreshing || requested {
            if spin == nil { spin = SteadySpin(began: Date(), secondsPerTurn: Self.secondsPerTurn) }
            spin?.resume(at: Date())
        }
        guard spin != nil, !isRefreshing else { return }
        spin?.end(at: Date())
        guard let rests = spin?.rests else { return }
        try? await Task.sleep(for: .seconds(max(0, rests.timeIntervalSinceNow)))
        guard !Task.isCancelled else { return }
        spin = nil
    }
}
