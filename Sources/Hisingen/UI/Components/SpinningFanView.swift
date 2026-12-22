import SwiftUI

struct SpinningFanView: View {
    let isSpinning: Bool
    var size: CGFloat = 13
    var color: Color = HisingenTheme.semanticWarning

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.ambientMotionAllowed) private var ambientMotionAllowed

    @State private var angle: Double = 0

    private static let secondsPerTurn: TimeInterval = 2.4

    private var shouldSpin: Bool { isSpinning && !reduceMotion && ambientMotionAllowed }

    var body: some View {
        HisSymbol("fan")
            .hisSymbolSize(size)
            .foregroundStyle(color)
            .rotationEffect(.degrees(angle))
            // The four blades repeat every quarter turn, so a quarter on a loop reads as a steady
            // spin. Stopping aims one quarter further on, so the fan coasts to rest going forward.
            .task(id: shouldSpin) {
                if shouldSpin {
                    withAnimation(.linear(duration: Self.secondsPerTurn / 4).repeatForever(autoreverses: false)) {
                        angle += 90
                    }
                } else if angle != 0 {
                    withAnimation(reduceMotion ? nil : .easeOut(duration: Self.secondsPerTurn / 4)) { angle += 90 }
                }
            }
            .accessibilityHidden(true)
    }
}
