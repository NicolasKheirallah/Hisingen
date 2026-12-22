import SwiftUI

/// The angle of the refresh arrow over one refresh.
///
/// It turns at a steady speed while the work runs. When the work ends it slows from that speed to
/// rest at a whole turn, so it never stops askew and never jumps.
struct RefreshSpin: Equatable {
    static let secondsPerTurn: TimeInterval = 0.7
    /// With less than this left of a turn the arrow would stop dead, so it takes one more.
    private static let shortestGlide = 0.25

    let began: Date
    private(set) var ended: Date?

    init(began: Date) { self.began = began }

    mutating func end(at date: Date) { if ended == nil { ended = max(date, began) } }

    private var turnsAtEnd: Double { (ended ?? began).timeIntervalSince(began) / Self.secondsPerTurn }

    private var glide: Double {
        let left = turnsAtEnd.rounded(.down) + 1 - turnsAtEnd
        return left < Self.shortestGlide ? left + 1 : left
    }

    /// When the arrow is at rest again. Slowing evenly to nothing covers a distance in twice the
    /// time the full speed would.
    var rests: Date? { ended.map { $0.addingTimeInterval(2 * glide * Self.secondsPerTurn) } }

    func turns(at date: Date) -> Double {
        guard let ended, date > ended else {
            return max(0, date.timeIntervalSince(began)) / Self.secondsPerTurn
        }
        let share = min(date.timeIntervalSince(ended) / (2 * glide * Self.secondsPerTurn), 1)
        return turnsAtEnd + glide * share * (2 - share)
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
    @State private var spin: RefreshSpin?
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
        if isRefreshing || requested, spin == nil || spin?.ended != nil { spin = RefreshSpin(began: Date()) }
        guard spin != nil, !isRefreshing else { return }
        spin?.end(at: Date())
        guard let rests = spin?.rests else { return }
        try? await Task.sleep(for: .seconds(max(0, rests.timeIntervalSinceNow)))
        guard !Task.isCancelled else { return }
        spin = nil
    }
}
