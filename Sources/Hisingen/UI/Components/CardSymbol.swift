import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The symbol on a Now control card, with the one motion its state earns.
///
/// - `spin`: the fan while climate runs.
/// - `breathe`: a slow opacity swell while a charge or an air-cleaning session is live.
/// - `still`: everything else.
///
/// Two motions apply to every card. A symbol that changes (lock to unlock) crossfades rather than
/// swapping, and while a command waits for the car the symbol breathes, so control latency stays
/// visible. Ambient motion stops under Reduce Motion and while the panel is hidden.
struct CardSymbol: View {
    nonisolated static let size: CGFloat = 12

    enum Kind: Equatable { case still, spin, breathe }

    let name: String
    var kind: Kind = .still
    var waiting = false
    let color: Color

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.ambientMotionAllowed) private var ambientMotionAllowed
    @State private var dimmed = false

    private var breathing: Bool { (kind == .breathe || waiting) && !reduceMotion && ambientMotionAllowed }

    var body: some View {
        Group {
            if kind == .spin {
                SpinningFanView(isSpinning: true, size: Self.size, color: color)
                    .transition(.opacity)
            } else {
                HisSymbol(name)
                    .hisSymbolSize(Self.size)
                    .foregroundStyle(color)
                    .opacity(dimmed ? 0.55 : 1)
                    .hisAnimation(breathing ? Motion.breath : Motion.interaction, value: dimmed)
                    .task(id: breathing) { dimmed = breathing }
                    .transition(.opacity)
            }
        }
        .hisAnimation(Motion.stateChange, value: name)
        .hisAnimation(Motion.stateChange, value: kind)
        .accessibilityHidden(true)
    }
}

/// "18 min remaining", counted down from the car's own report and redrawn once a minute, on the
/// minute the count changes. Draws nothing once the count reaches zero.
struct CardCountdown: View {
    let minutes: Int
    let reportedAt: Date
    let color: Color

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        TimelineView(.periodic(from: reportedAt, by: 60)) { context in
            if let left = ClimateCountdown.minutesRemaining(reported: minutes, at: reportedAt, now: context.date) {
                Text(L10n.format("%d min remaining", left))
                    .hisType(.label)
                    .foregroundStyle(color)
                    .hisTelemetryValue(left, reduceMotion: reduceMotion)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

/// The measures the control cards on Now share.
enum ControlCardMetrics {
    static let gap: CGFloat = 8
    static let padding: CGFloat = 12
    static let headSpacing: CGFloat = 4
    static let headGap: CGFloat = 2

    /// The line a card's name has beside its symbol.
    static func nameWidth(row: CGFloat, columns: Int) -> CGFloat {
        let card = (row - CGFloat(columns - 1) * gap) / CGFloat(columns)
        return card - 2 * padding - CardSymbol.size - 2 * headSpacing - headGap
    }
}
