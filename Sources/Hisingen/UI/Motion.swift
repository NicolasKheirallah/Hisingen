import AppKit
import SwiftUI

/// Central motion-token namespace – the animation counterpart of ``HisingenTheme``.
///
/// Every animated surface resolves its timing from here instead of spelling a
/// duration or spring inline, so "the same concept animates the same way" holds
/// across the whole app. Tokens are grouped by *why* the animation runs:
///
/// - **Interaction** – a direct response to the user (press, hover, navigation,
///   toggle). Short and immediate: the control acknowledges input first.
/// - **State** – the vehicle changed (charging started, doors unlocked, climate
///   on). Slightly more expressive; a critically-damped spring, never a bounce.
/// - **Ambient** – an ongoing condition (charging, climate running). Very quiet,
///   very slow, and cheap enough to run for hours.
///
/// Reduce Motion is honoured in one place: ``resolve(_:)`` returns `nil` – or a
/// short cross-fade – when the system setting (or the test override on
/// ``VehicleMotionPreference``) asks for less movement.
enum Motion {

    // MARK: - Durations (seconds)

    /// Barely-there press / status-dot acknowledgement.
    static let micro: TimeInterval = 0.11
    /// Interaction default: navigation, toggles, hover.
    static let fast: TimeInterval = 0.2
    /// The workhorse: card content changes, cross-fades, most transitions.
    static let standard: TimeInterval = 0.32
    /// Larger moves: panel height, page-level swaps.
    static let large: TimeInterval = 0.5
    /// Deliberate, meant to be noticed: the shortest time a refresh is shown as working.
    static let deliberate: TimeInterval = 0.66

    /// How long a completed acknowledgement (a copied tick, a finished export) holds before it
    /// starts to leave.
    static let pulseDwell: TimeInterval = 0.26

    // MARK: - Interaction animations

    /// A control reacting to the pointer or a click. Quick, no overshoot.
    static var interaction: Animation { .easeOut(duration: fast) }
    /// The press itself. Faster than its release: the control has to be down before the finger
    /// thinks about lifting.
    static var press: Animation { .easeOut(duration: 0.08) }
    /// A value the reader is changing with a control. The figure has to keep up with the hand,
    /// so this is far shorter than ``telemetry``, which paces readings that arrive on their own.
    static var adjust: Animation { .snappy(duration: 0.18, extraBounce: 0) }
    /// A tab opened by click or shortcut.
    static var tabChange: Animation { .easeOut(duration: 0.22) }
    /// Selection indicators that slide rather than teleport (tab underline, chips).
    ///
    /// Critically damped. This was `dampingFraction: 0.86`, which overshoots — the same value
    /// `cardChange` carried. Overshoot is only justified when the *gesture itself* carried momentum:
    /// a card you flicked should settle with a little bounce, a tab underline that merely changed
    /// state should not. The gesture layer that earns the sub-1.0 ratio now exists — pull-to-refresh,
    /// tab swipes and card reordering — so ``flick`` carries it, and it is the *only* place: a
    /// state change with no velocity behind it stays critically damped.
    static var selection: Animation { .spring(response: 0.30, dampingFraction: 1.0) }
    /// The one under-damped spring in the app. Reserved for motion a pointer gesture *threw*:
    /// a tab swipe whose landing page was projected from release velocity, a card released
    /// mid-reorder. Using it anywhere else is the bug the ``selection`` note describes.
    static var flick: Animation { flick(velocity: 0, from: 1, to: 0) }

    /// ``flick`` started at the speed the pointer was moving when it let go, so the settle
    /// continues the gesture. `velocity` is in points per second along the same axis as `from`
    /// and `to`.
    static func flick(velocity: CGFloat, from: CGFloat, to: CGFloat) -> Animation {
        let response = 0.34, damping = 0.86
        return .interpolatingSpring(
            mass: 1,
            stiffness: pow(2 * .pi / response, 2),
            damping: 4 * .pi * damping / response,
            initialVelocity: relativeVelocity(velocity, from: from, to: to)
        )
    }

    /// Springs take velocity as a share of the remaining distance per second. Bounded, because a
    /// release a point or two from its target would otherwise ask for a violent overshoot.
    static func relativeVelocity(_ velocity: CGFloat, from: CGFloat, to: CGFloat) -> Double {
        let distance = to - from
        guard abs(distance) > 1, velocity.isFinite else { return 0 }
        return Double(min(max(velocity / distance, -6), 14))
    }
    /// Theme / appearance cross-fades: colors and materials soften, nothing moves.
    static var theme: Animation { .easeInOut(duration: fast) }

    // MARK: - State-change animations

    /// The vehicle's state changed. Expressive but critically damped – it
    /// settles once and stops, it never rings.
    static var stateChange: Animation { .spring(response: 0.36, dampingFraction: 1.0) }
    /// Cards entering or leaving a stack. Critically damped for the same reason as ``selection``:
    /// a card that moved because the data changed has no velocity to carry.
    static var cardChange: Animation { .spring(response: 0.34, dampingFraction: 1.0) }
    /// Height / layout settling with no visible ringing.
    static var layout: Animation { .spring(response: 0.36, dampingFraction: 1.0) }

    /// The panel changing size. AppKit owns the window and SwiftUI owns the content, so both
    /// take this one bezier; a spring on one side and a curve on the other drifted apart.
    static let resizeControlPoints: (x1: Double, y1: Double, x2: Double, y2: Double) = (0.3, 0, 0.1, 1)
    static let resizeDuration: TimeInterval = 0.38
    static var resize: Animation {
        .timingCurve(resizeControlPoints.x1, resizeControlPoints.y1,
                     resizeControlPoints.x2, resizeControlPoints.y2, duration: resizeDuration)
    }
    static var resizeTimingFunction: CAMediaTimingFunction {
        CAMediaTimingFunction(controlPoints: Float(resizeControlPoints.x1), Float(resizeControlPoints.y1),
                              Float(resizeControlPoints.x2), Float(resizeControlPoints.y2))
    }

    // MARK: - Entrance / exit

    /// The entrance deceleration's control points: quick off the mark, long gentle
    /// tail. One definition, because three surfaces build this curve – the SwiftUI
    /// ``entrance`` token, the vehicle roll-in's own sampler, and the AppKit mini
    /// panel's `CAMediaTimingFunction` – and retuning one of them silently desynced
    /// the other two.
    static let entranceControlPoints: (x1: Double, y1: Double, x2: Double, y2: Double) =
        (0.16, 0.72, 0.20, 1.0)

    /// The same curve for Core Animation surfaces, which cannot take a SwiftUI
    /// `Animation`.
    static var entranceTimingFunction: CAMediaTimingFunction {
        CAMediaTimingFunction(
            controlPoints: Float(entranceControlPoints.x1),
            Float(entranceControlPoints.y1),
            Float(entranceControlPoints.x2),
            Float(entranceControlPoints.y2)
        )
    }

    /// Quick off the mark, long gentle tail – the same deceleration the vehicle
    /// roll-in ends on, sampled from `VehicleMotion`'s braking profile in
    /// ``VehiclePresentationView`` and in the AppKit mini panel, reused so every
    /// entrance in the app reads as one system. The doc pointer here used to name
    /// `VehicleTransitionMotion`, which holds only fractions and two `.easeOut`
    /// durations and never contained this curve.
    static var entrance: Animation {
        .timingCurve(
            entranceControlPoints.x1,
            entranceControlPoints.y1,
            entranceControlPoints.x2,
            entranceControlPoints.y2,
            duration: standard
        )
    }

    /// The panel's own fade. Shorter than ``entrance`` because the panel opens many times a day
    /// and everything inside it waits behind this.
    static var panelArrival: Animation { .easeOut(duration: 0.18) }
    /// How long a surface takes to leave. Leaving is quicker than arriving: the reader has
    /// already decided.
    static let exitDuration: TimeInterval = 0.18

    // MARK: - Telemetry values

    /// Cross-fade between two provider readings – 61 % settling to 62 %. Slow
    /// enough to read as a settle rather than a flicker, and never implying
    /// Hisingen samples the car faster than it does.
    static var telemetry: Animation { .easeInOut(duration: 0.55) }
    /// A chart or a meter moving toward a new set of values.
    static var progress: Animation { .easeInOut(duration: 0.55) }
    // MARK: - Ambient (long-running, subtle, resource-frugal)

    /// One full breath, dim and back. Drive two close visual states (opacity 0.55 and 1), never
    /// a large move. At 3.4 s it stays clear of the slow band around one cycle in five seconds
    /// that motion guidance asks to avoid.
    static let breathCycle: TimeInterval = 3.4
    static var breath: Animation {
        .easeInOut(duration: breathCycle / 2).repeatForever(autoreverses: true)
    }
    /// One full beat of a "live" dot.
    static let livePulseCycle: TimeInterval = 2.4
    static var livePulse: Animation {
        .easeInOut(duration: livePulseCycle / 2).repeatForever(autoreverses: true)
    }
    /// The ring that leaves a live chart point. It travels outward only: autoreversing it drew
    /// the ring being sucked back in.
    static var liveRing: Animation {
        .easeOut(duration: livePulseCycle).repeatForever(autoreverses: false)
    }
    /// The light that runs along the charge line: one pass, then a rest before the next.
    static let chargeSweepTravel: TimeInterval = 1.5
    static let chargeSweepCycle: TimeInterval = 2.8

    // MARK: - Menu-bar / tray ambient

    /// One breath of the menu-bar charging glyph. Longer than the in-panel
    /// breath because the icon is in view for hours and must never nag.
    static let menuBarBreathCycle: TimeInterval = 3.6
    /// Frames the menu-bar breath is sampled into. 18 frames over 3.6 s is a
    /// 5 fps redraw of a 16-pt glyph – visually smooth, effectively free.
    static let menuBarBreathFrames = 18
    /// The remote-operation shimmer: quicker than the charging breath because
    /// it answers a command the user just issued, and it only ever lives for
    /// the seconds until the receipt resolves.
    static let menuBarRemoteOpCycle: TimeInterval = 1.2
    static let menuBarRemoteOpFrames = 12
    /// How long the icon dwells on its "charge complete" acknowledgement before
    /// settling back to the resting plugged-in glyph.
    static let menuBarCompletionDwell: TimeInterval = 4.0

    // MARK: - Reduce Motion

    /// The single source of truth, shared with the AppKit vehicle-motion code
    /// and hookable from tests via ``VehicleMotionPreference/reduceMotionOverride``.
    static var prefersReducedMotion: Bool { VehicleMotionPreference.prefersReducedMotion }

    /// The animation to actually use: `animation` normally, `nil` when the user
    /// asked for less motion. For code that reads the flag itself (AppKit,
    /// `TimelineView` drivers, plain models).
    ///
    /// This reads `NSWorkspace` through ``prefersReducedMotion`` while the SwiftUI views read the
    /// environment, so an override set on the environment is honoured by the animation and ignored
    /// by this function, or the reverse. Views should use ``hisAnimation(_:value:)``, which resolves
    /// the same way they observe; this exists for the AppKit and driver paths that have no
    /// environment to read.
    static func resolve(_ animation: Animation?) -> Animation? {
        prefersReducedMotion ? nil : animation
    }

    /// Like ``resolve(_:)`` but keeps a short opacity cross-fade under Reduce
    /// Motion, so a state change is still *noticed* – just not moved.
    static func resolveCrossfade(_ animation: Animation?) -> Animation? {
        prefersReducedMotion ? .linear(duration: micro) : animation
    }
}

// MARK: - Ambient motion gate

/// Whether perpetual ambient motion is allowed right now.
///
/// The app offers a keep-open panel, so it can sit behind another window for hours with a light
/// running along the charge line, a breathing symbol and a spinning fan. `occlusionState`
/// appeared nowhere in the sources and nothing observed app deactivation, so ambient motion ran
/// whether or not anyone could see it. Each ambient view reads this and stops; the default is
/// `true` so a view used outside the panel behaves as before.
private struct AmbientMotionAllowedKey: EnvironmentKey {
    static let defaultValue = true
}

extension EnvironmentValues {
    var ambientMotionAllowed: Bool {
        get { self[AmbientMotionAllowedKey.self] }
        set { self[AmbientMotionAllowedKey.self] = newValue }
    }
}

// MARK: - View helpers

extension View {
    /// Standard treatment for a numeric telemetry label that should glide
    /// between provider readings instead of snapping. Pairs `.numericText()`
    /// with ``Motion/telemetry`` and collapses to a short cross-fade under Reduce
    /// Motion.
    ///
    /// `.monospacedDigit()` is part of the contract, not an extra: `.numericText()`
    /// rolls the glyphs, and a proportional face re-lays-out the string on every
    /// digit that changes width, so the value shudders as it updates. Tabular
    /// figures are what make the roll read as the number settling.
    ///
    /// Replaces the `.contentTransition(…) + .animation(…)` pair that was
    /// copy-pasted across the battery, range and charging labels.
    /// Relaxed leading for small text that wraps.
    ///
    /// The app had exactly one leading — SwiftUI's ≈1.19× default — for a 40pt hero number and a
    /// 9.5pt explanatory paragraph alike, because `.lineSpacing(` appeared nowhere in the sources.
    /// The damage is at the small end and in a localized app, where Swedish and German strings carry
    /// taller ascenders and descenders than English at the same point size. Applied wherever a view
    /// already declares that it wraps (`.fixedSize(horizontal: false, vertical: true)`), which is
    /// exactly the set of sites that can be affected.
    func hisCaptionLeading() -> some View {
        lineSpacing(HisingenTheme.captionLineSpacing)
    }

    /// Animates on a change of `value`, resolving Reduce Motion through ``Motion/resolveCrossfade``
    /// rather than ``Motion/resolve``.
    ///
    /// One intent retyped at every site drifts: the pair `animation(Motion.resolveCrossfade(x),
    /// value: y)` appeared more than fifty times and had already gone three ways, with some sites
    /// using `resolve` (a hard cut under Reduce Motion where a crossfade was meant) and others the
    /// raw token (no Reduce Motion at all). Naming the intent once is what makes the rule hold.
    func hisAnimation<V: Equatable>(_ animation: Animation?, value: V) -> some View {
        self.animation(Motion.resolveCrossfade(animation), value: value)
    }

    func hisTelemetryValue<V: Equatable>(_ value: V, reduceMotion: Bool) -> some View {
        contentTransition(Self.rolling(value, reduceMotion: reduceMotion))
            .monospacedDigit()
            .hisAnimation(Motion.telemetry, value: value)
    }

    /// The same roll for a value the reader is changing by hand, at ``Motion/adjust`` pace.
    func hisAdjustedValue<V: Equatable>(_ value: V, reduceMotion: Bool) -> some View {
        contentTransition(Self.rolling(value, reduceMotion: reduceMotion))
            .monospacedDigit()
            .hisAnimation(Motion.adjust, value: value)
    }

    /// A number rolls up when it grows and down when it falls. Text has no direction to give.
    private static func rolling<V>(_ value: V, reduceMotion: Bool) -> ContentTransition {
        if reduceMotion { return .opacity }
        switch value {
        case let number as Double: return .numericText(value: number)
        case let number as Int: return .numericText(value: Double(number))
        default: return .numericText()
        }
    }

}

// MARK: - Pressable button style

/// Small, immediate compression plus a slight dim while a control is held – the
/// "every interactive control acknowledges input" primitive. Honours Reduce
/// Motion (drops the scale, keeps a faint opacity change).
struct PressableButtonStyle: ButtonStyle {
    var scale: CGFloat = 0.97
    var pressedOpacity: Double = 0.82
    /// Frames the control when it has keyboard focus instead of underlining it. The selected tab
    /// already carries a 2pt ink underline, so an underline focus mark on it changes nothing.
    var focusOutline = false

    func makeBody(configuration: Configuration) -> some View {
        PressableButtonBody(
            configuration: configuration, scale: scale, pressedOpacity: pressedOpacity,
            focusOutline: focusOutline)
    }
}

/// The rendered body for ``PressableButtonStyle``. A separate `View` so it can
/// read `\.accessibilityReduceMotion` and `\.isFocused` from the environment (a
/// `ButtonStyle` type cannot). Not `private` because it becomes the style's `Body`
/// associated type.
struct PressableButtonBody: View {
    let configuration: ButtonStyleConfiguration
    let scale: CGFloat
    let pressedOpacity: Double
    var focusOutline = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.isFocused) private var isFocused
    @State private var hovered = false

    /// The smallest comfortable target. The style used to leave the hit area entirely to the
    /// label, so the receipt dismiss button and both pager chevrons had ~9pt targets — below the
    /// 24pt the platform asks for and hard to hit with a trackpad. Baking it into the style fixes
    /// all 61 `.pressable` sites at once, which is the same reason the style exists.
    private static let minimumTarget: CGFloat = 24

    /// The pointer-over answer. Press dims to ``pressedOpacity``; hover takes a lighter step of
    /// the same device, so every pressable acknowledges the pointer before the click the way
    /// system buttons do. Chips that lift their fill through `HoverChipFill` get this on top:
    /// fill and dim read as one response, not two.
    private static let hoveredOpacity: Double = 0.9

    var body: some View {
        configuration.label
            .frame(minWidth: Self.minimumTarget, minHeight: Self.minimumTarget)
            .contentShape(Rectangle())
            .scaleEffect((reduceMotion || !configuration.isPressed) ? 1 : scale)
            .opacity(configuration.isPressed ? pressedOpacity : (hovered ? Self.hoveredOpacity : 1))
            .onHover { hovered = $0 }
            // Keyboard focus stays visible without a ring around every control: a 2pt rule across
            // the control's full width. A 12pt stub read as a rendering fault, and on the selected
            // tab it vanished into the tab's own underline, so tabs take an outline instead.
            .overlay(alignment: .bottom) {
                if !focusOutline {
                    Rectangle()
                        .fill(HisingenTheme.focusIndicator)
                        .frame(maxWidth: .infinity)
                        .frame(height: HisingenTheme.focusIndicatorHeight)
                        .opacity(isFocused ? 1 : 0)
                        .allowsHitTesting(false)
                }
            }
            .overlay {
                if focusOutline {
                    Rectangle()
                        .strokeBorder(HisingenTheme.focusIndicator, lineWidth: HisingenTheme.focusIndicatorHeight)
                        .opacity(isFocused ? 1 : 0)
                        .allowsHitTesting(false)
                }
            }
            .animation(reduceMotion ? .linear(duration: Motion.micro)
                                    : (configuration.isPressed ? Motion.press : Motion.selection),
                       value: configuration.isPressed)
            .animation(reduceMotion ? .linear(duration: Motion.micro) : Motion.interaction,
                       value: isFocused)
            .animation(reduceMotion ? .linear(duration: Motion.micro) : Motion.interaction,
                       value: hovered)
    }
}

extension ButtonStyle where Self == PressableButtonStyle {
    /// A press that compresses slightly and dims, then springs back.
    static var pressable: PressableButtonStyle { PressableButtonStyle() }
    /// `pressable` with an outline as its keyboard-focus mark, for controls that already draw an
    /// underline of their own when selected.
    static var pressableOutlined: PressableButtonStyle { PressableButtonStyle(focusOutline: true) }
}
