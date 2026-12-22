import SwiftUI

struct SpinningFanView: View {
    let isSpinning: Bool
    var size: CGFloat = 13
    var color: Color = HisingenTheme.semanticWarning

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.ambientMotionAllowed) private var ambientMotionAllowed

    @State private var spin: SteadySpin?

    private var shouldSpin: Bool { isSpinning && !reduceMotion && ambientMotionAllowed }

    var body: some View {
        TimelineView(.animation(paused: spin == nil)) { context in
            HisSymbol("fan")
                .hisSymbolSize(size)
                .foregroundStyle(color)
                .rotationEffect(.degrees(reduceMotion ? 0 : (spin?.turns(at: context.date) ?? 0) * 360))
        }
        .task(id: shouldSpin) { await follow() }
        .accessibilityHidden(true)
    }

    private func follow() async {
        if shouldSpin {
            // Four blades, so every quarter turn is a place it can rest.
            if spin == nil { spin = SteadySpin(began: Date(), secondsPerTurn: 2.4, symmetry: 4) }
            spin?.resume(at: Date())
            return
        }
        spin?.end(at: Date())
        guard let rests = spin?.rests else { return }
        try? await Task.sleep(for: .seconds(max(0, rests.timeIntervalSinceNow)))
        guard !Task.isCancelled else { return }
        spin = nil
    }
}
