import SwiftUI

/// How a row, a banner or a chip arrives and leaves.
///
/// Reduce Motion is answered here, so a call site cannot forget it: the surface still fades, and
/// nothing travels or scales. The travel is a fixed few points because `.move(edge:)` moves a
/// view by its own height, which threw a tall settings group across the rows above it.
struct ArrivalTransition: Transition {
    var travel: CGFloat = 0
    var scale: CGFloat = 1

    func body(content: Content, phase: TransitionPhase) -> some View {
        content.modifier(ArrivalEffect(isSettled: phase.isIdentity, travel: travel, scale: scale))
    }
}

private struct ArrivalEffect: ViewModifier {
    let isSettled: Bool
    let travel: CGFloat
    let scale: CGFloat
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func body(content: Content) -> some View {
        let moves = !isSettled && !reduceMotion
        content
            .scaleEffect(moves ? scale : 1)
            .offset(y: moves ? travel : 0)
            .opacity(isSettled ? 1 : 0)
    }
}

extension AnyTransition {
    /// Content revealed under a header: it settles down out of the row that opened it.
    static var hisDrop: AnyTransition { AnyTransition(ArrivalTransition(travel: -8)) }
    /// A chip or badge appearing in place.
    static var hisPop: AnyTransition { AnyTransition(ArrivalTransition(scale: 0.94)) }
}

/// Which way the panel's content is travelling between two tabs.
///
/// A reference rather than view state: SwiftUI hands a leaving view the transition from the last
/// time it was drawn, so a direction stored as a value reaches the outgoing page one change late.
/// The phases below read this at the moment they run.
@MainActor
final class TabTravel {
    /// Points the arriving page starts from; positive arrives from the trailing side.
    private(set) var distance: CGFloat = 0
    private(set) var animation: Animation = Motion.tabChange
    /// The pages sit side by side and move together, as a swipe carries them. A click moves a
    /// page only a few points, so there the pages have to fade past each other.
    private(set) var isPush = false
    private var generation = 0

    func prepare(distance: CGFloat, animation: Animation, isPush: Bool = false) {
        self.distance = distance
        self.isPush = isPush
        self.animation = animation
        generation += 1
        let current = generation
        // A page that is replaced for any other reason, such as a different car, must not
        // inherit the last tab change's direction.
        Task { [weak self] in
            try? await Task.sleep(for: .seconds(0.6))
            guard let self, self.generation == current else { return }
            self.distance = 0
            self.isPush = false
            self.animation = Motion.tabChange
        }
    }

    var transition: AnyTransition { AnyTransition(TabTravelTransition(travel: self)) }
}

private struct TabTravelTransition: Transition {
    let travel: TabTravel

    func body(content: Content, phase: TransitionPhase) -> some View {
        content
            .offset(x: offset(phase))
            .animation(fade(phase)) { $0.opacity(phase.isIdentity || travel.isPush ? 1 : 0) }
    }

    /// The old page is gone before the new one is readable, so two texts never overlap.
    private func fade(_ phase: TransitionPhase) -> Animation {
        phase == .didDisappear ? .easeOut(duration: 0.08) : .easeOut(duration: 0.16).delay(0.05)
    }

    private func offset(_ phase: TransitionPhase) -> CGFloat {
        switch phase {
        case .willAppear: return travel.distance
        case .identity: return 0
        case .didDisappear: return -travel.distance
        }
    }
}
