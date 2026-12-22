import SwiftUI

struct SpinningFanView: View {
    let isSpinning: Bool
    var size: CGFloat = 13
    var color: Color = HisingenTheme.semanticWarning

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.ambientMotionAllowed) private var ambientMotionAllowed
    private var shouldSpin: Bool { isSpinning && !reduceMotion && ambientMotionAllowed }

    var body: some View {
        Image(systemName: "fan")
            .hisSymbolSize(size)
            .foregroundStyle(color)
            // The system's own rotation: it turns the blades about their hub, runs without a
            // timer, and finishes the turn it is on when climate stops.
            .symbolEffect(.rotate, options: .repeat(.continuous), isActive: shouldSpin)
            .accessibilityHidden(true)
    }
}
