import SwiftUI

/// The dot beside something happening right now: an engine running, a session still recording.
///
/// It eases between two opacities while the panel is in front, and holds still, fully lit, under
/// Reduce Motion or once the app is in the background. `ring` adds a wave leaving the dot, for a
/// point on a chart that is still growing.
struct LiveDot: View {
    let color: Color
    var size: CGFloat = 5
    var ring = false

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.ambientMotionAllowed) private var ambientMotionAllowed
    @State private var dimmed = false

    private var active: Bool { !reduceMotion && ambientMotionAllowed }

    var body: some View {
        Circle()
            .fill(color)
            .frame(width: size, height: size)
            // With a ring the dot is the steady point the wave leaves from.
            .opacity(dimmed && !ring ? 0.45 : 1)
            .hisAnimation(active ? Motion.livePulse : Motion.interaction, value: dimmed)
            .background { if ring, active { LiveRing(color: color, size: size) } }
            .task(id: active) { dimmed = active }
            .accessibilityHidden(true)
    }
}

private struct LiveRing: View {
    let color: Color
    let size: CGFloat
    @State private var spread = false

    var body: some View {
        Circle()
            .stroke(color, lineWidth: 1.5)
            .frame(width: size, height: size)
            .scaleEffect(spread ? 3 : 1)
            .opacity(spread ? 0 : 0.6)
            .hisAnimation(Motion.liveRing, value: spread)
            .task { spread = true }
    }
}
