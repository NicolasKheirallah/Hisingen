import AppKit
import SwiftUI

/// Turns a two-finger scroll into a page swipe or a pull to refresh, or leaves it to the scroll view.
///
/// Pure, so the rule can be tested without a trackpad. The axis is decided once per gesture: a
/// vertical scroll that drifts sideways stays a scroll, and a pull is one only when it starts with
/// the page at its top.
struct TrackpadSwipeTracker {
    enum Phase { case began, changed, ended, cancelled, momentum }

    enum Outcome: Equatable {
        /// Neither. The scroll view keeps the event.
        case ignored
        case swiped(CGFloat)
        case swipeEnded(translation: CGFloat, velocity: CGFloat)
        case pulled(CGFloat)
        case pullEnded(translation: CGFloat, velocity: CGFloat)
        /// The tail of a gesture that has already been answered.
        case absorbed
    }

    private enum Course { case undecided, swipe, pull, scroll }

    private static let latchDistance: CGFloat = 8
    private static let dominance: CGFloat = 1.4
    /// Only the last moments before release say how fast the hand was going.
    private static let velocityWindow: TimeInterval = 0.08

    private var course = Course.scroll
    private var travel = CGSize.zero
    private var maySwipe = false
    private var mayPull = false
    private var samples: [(time: TimeInterval, travel: CGSize)] = []

    /// `maySwipe` and `mayPull` are read when the gesture begins and hold until it ends.
    mutating func handle(_ phase: Phase, dx: CGFloat, dy: CGFloat, time: TimeInterval,
                         maySwipe: Bool = false, mayPull: Bool = false) -> Outcome {
        switch phase {
        case .began:
            course = maySwipe || mayPull ? .undecided : .scroll
            self.maySwipe = maySwipe
            self.mayPull = mayPull
            travel = .zero
            samples = []
            return track(dx: dx, dy: dy, time: time)
        case .changed:
            return track(dx: dx, dy: dy, time: time)
        case .ended:
            let velocity = releaseVelocity(at: time)
            switch course {
            case .swipe: return .swipeEnded(translation: travel.width, velocity: velocity.width)
            case .pull: return .pullEnded(translation: travel.height, velocity: velocity.height)
            case .undecided, .scroll: return .ignored
            }
        case .cancelled:
            // Interrupted, not let go: the page returns and nothing is chosen.
            switch course {
            case .swipe: return .swipeEnded(translation: 0, velocity: 0)
            case .pull: return .pullEnded(translation: 0, velocity: 0)
            case .undecided, .scroll: return .ignored
            }
        case .momentum:
            return course == .swipe || course == .pull ? .absorbed : .ignored
        }
    }

    private mutating func track(dx: CGFloat, dy: CGFloat, time: TimeInterval) -> Outcome {
        travel.width += dx
        travel.height += dy
        samples.append((time, travel))
        samples.removeAll { time - $0.time > Self.velocityWindow }
        if course == .undecided {
            let x = abs(travel.width), y = abs(travel.height)
            guard max(x, y) >= Self.latchDistance else { return .ignored }
            if maySwipe, x > y * Self.dominance {
                course = .swipe
            } else if mayPull, travel.height > x * Self.dominance {
                course = .pull
            } else {
                course = .scroll
            }
        }
        switch course {
        case .swipe: return .swiped(travel.width)
        case .pull: return .pulled(travel.height)
        case .undecided, .scroll: return .ignored
        }
    }

    private func releaseVelocity(at time: TimeInterval) -> CGSize {
        let recent = samples.filter { time - $0.time <= Self.velocityWindow }
        guard let first = recent.first, let last = recent.last, last.time - first.time > 0.004 else { return .zero }
        let seconds = last.time - first.time
        return CGSize(width: (last.travel.width - first.travel.width) / seconds,
                      height: (last.travel.height - first.travel.height) / seconds)
    }
}

/// Watches the scroll events over the panel's content. SwiftUI's `DragGesture` only sees a held
/// mouse button, so without this a trackpad reader had neither gesture.
struct TrackpadSwipeReader: NSViewRepresentable {
    let isEnabled: Bool
    let canPull: () -> Bool
    let onSwipe: (CGFloat) -> Void
    let onSwipeEnd: (_ translation: CGFloat, _ velocity: CGFloat) -> Void
    let onPull: (CGFloat) -> Void
    let onPullEnd: (_ translation: CGFloat, _ velocity: CGFloat) -> Void

    func makeNSView(context: Context) -> TrackpadSwipeView { TrackpadSwipeView() }

    func updateNSView(_ view: TrackpadSwipeView, context: Context) {
        view.actions = self
    }

    static func dismantleNSView(_ view: TrackpadSwipeView, coordinator: ()) { view.stop() }
}

@MainActor
final class TrackpadSwipeView: NSView {
    var actions: TrackpadSwipeReader?

    private var tracker = TrackpadSwipeTracker()
    private var monitor: Any?

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        stop()
        guard window != nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { [weak self] event in
            guard let self else { return event }
            return MainActor.assumeIsolated { self.handle(event) } ? nil : event
        }
    }

    func stop() {
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
    }

    /// Returns whether the event was used up.
    func handle(_ event: NSEvent) -> Bool {
        guard let actions, event.window === window, let phase = Self.phase(of: event) else { return false }
        let begins = phase == .began && actions.isEnabled
            && bounds.contains(convert(event.locationInWindow, from: nil))
        switch tracker.handle(phase, dx: event.scrollingDeltaX, dy: event.scrollingDeltaY, time: event.timestamp,
                              maySwipe: begins && canSwipe(from: event), mayPull: begins && canPull(from: event)) {
        case .ignored:
            return false
        case .swiped(let translation):
            actions.onSwipe(translation)
            return true
        case .pulled(let translation):
            actions.onPull(translation)
            return true
        // The scroll view saw this gesture begin, so it has to see it end.
        case .swipeEnded(let translation, let velocity):
            actions.onSwipeEnd(translation, velocity)
            return false
        case .pullEnded(let translation, let velocity):
            actions.onPullEnd(translation, velocity)
            return false
        case .absorbed:
            return true
        }
    }

    private static func phase(of event: NSEvent) -> TrackpadSwipeTracker.Phase? {
        guard event.hasPreciseScrollingDeltas else { return nil }
        if !event.momentumPhase.isEmpty { return .momentum }
        if event.phase.contains(.began) { return .began }
        if event.phase.contains(.changed) { return .changed }
        if event.phase.contains(.ended) { return .ended }
        if event.phase.contains(.cancelled) { return .cancelled }
        return nil
    }

    private func canSwipe(from event: NSEvent) -> Bool {
        // The reader's own "Swipe between pages" setting decides whether this gesture exists.
        guard NSEvent.isSwipeTrackingFromScrollEventsEnabled else { return false }
        // A strip that scrolls sideways under the pointer keeps its own scroll.
        return !scrollers(under: event).contains { scroller in
            (scroller.documentView?.frame.width ?? 0) > scroller.contentView.bounds.width + 1
        }
    }

    private func canPull(from event: NSEvent) -> Bool {
        // A list scrolling inside the page is pulled to its own top first.
        guard actions?.canPull() == true else { return false }
        return !scrollers(under: event).contains { $0.contentView.bounds.minY > 0.5 }
    }

    private func scrollers(under event: NSEvent) -> [NSScrollView] {
        var found: [NSScrollView] = []
        var view = window?.contentView?.superview?.hitTest(event.locationInWindow)
        while let current = view {
            if let scroller = current as? NSScrollView { found.append(scroller) }
            view = current.superview
        }
        return found
    }
}
