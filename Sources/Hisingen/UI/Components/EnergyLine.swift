import SwiftUI
@testable import HisingenSupport

/// Reported charge on a straight scale. Missing readings leave the track empty.
///
/// The fill travels to a new level at the pace ``CountingFigure`` counts to it, so the figure above
/// and the line below arrive together. While energy is arriving a light runs along the fill
/// toward its leading edge; when the charge finishes the whole fill lights once.
struct EnergyLine: View {
    /// Reported state of charge, 0–100. `nil` draws the track only.
    let level: Double?
    /// The charge target, 0–100, drawn as an ink tick. `nil` draws no tick.
    var target: Double? = nil
    /// While charging, the stretch between `level` and `target` is drawn as a fainter segment:
    /// where the charge is heading, not where it is.
    var isCharging: Bool = false
    var isHistorical: Bool = false
    var isComplete: Bool = false
    var thickness: CGFloat = 2
    /// Names this line so it can start from the level the reader last saw. See ``SeenFigureLedger``.
    var figure: SeenFigure?
    var onComplete: (() -> Void)?

    private struct Session: Equatable {
        let level: Double?
        let isCharging: Bool
        let isComplete: Bool
    }

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.ambientMotionAllowed) private var ambientMotionAllowed
    @State private var drawn: Double?
    @State private var hasArrived = false
    @State private var completionLit = 0

    init(level: Double?, target: Double? = nil, isCharging: Bool = false, isHistorical: Bool = false,
         isComplete: Bool = false, thickness: CGFloat = 2, figure: SeenFigure? = nil,
         onComplete: (() -> Void)? = nil) {
        self.level = level
        self.target = target
        self.isCharging = isCharging
        self.isHistorical = isHistorical
        self.isComplete = isComplete
        self.thickness = thickness
        self.figure = figure
        self.onComplete = onComplete
        _drawn = State(initialValue: CountingFigure.opening(level, figure: figure))
    }

    var body: some View {
        VStack(spacing: 3) {
            scale
                .frame(height: thickness + 10)
            if let target, target.isFinite {
                TargetCaptionLayout(fraction: Self.fraction(target)) {
                    Text(L10n.format("Target %d%%", Int(target.rounded())))
                        .hisType(.label)
                        .monospacedDigit()
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
                .accessibilityHidden(true)
            }
        }
        .environment(\.layoutDirection, .leftToRight)
        .hisAnimation(Motion.telemetry, value: target)
        .hisAnimation(Motion.stateChange, value: isCharging)
        .task(id: level) { await fill() }
        .onChange(of: Session(level: level, isCharging: isCharging, isComplete: isComplete)) { old, new in
            // Lowering the target below the current level also completes it, with no charge to finish.
            guard old.isCharging, !old.isComplete, new.isComplete else { return }
            // The last reading and the finish usually arrive together; the line fills first.
            let wait = reduceMotion ? 0 : CountPace.duration(from: old.level ?? 0, to: new.level ?? old.level ?? 0)
            Task {
                try? await Task.sleep(for: .seconds(wait))
                completionLit += 1
            }
            onComplete?()
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(L10n.text("Battery"))
        .accessibilityValue(accessibilityValue)
    }

    private func fill() async {
        let opening = !hasArrived
        hasArrived = true
        if let level, let figure { SeenFigureLedger.shared.record(level, for: figure) }
        guard drawn != level else { return }
        guard let from = drawn, let level, !reduceMotion else {
            withAnimation(Motion.resolveCrossfade(Motion.telemetry)) { drawn = level }
            return
        }
        if opening {
            try? await Task.sleep(for: .seconds(CountingDelay.afterPanelArrival))
            guard !Task.isCancelled else { return }
        }
        withAnimation(CountPace.animation(from: from, to: level)) { drawn = level }
    }

    private var scale: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let fill = Self.fraction(drawn) * width
            VStack(spacing: 4) {
                ZStack(alignment: .leading) {
                    Rectangle()
                        .fill(HisingenTheme.hairline)
                    if isCharging, let target, Self.fraction(target) > Self.fraction(drawn) {
                        Rectangle()
                            .fill(HisingenTheme.liveSignal.opacity(0.28))
                            .frame(width: Self.fraction(target) * width)
                            .transition(.opacity)
                    }
                    if fill > 0 {
                        Rectangle()
                            .fill(isHistorical ? HisingenTheme.inkMuted
                                  : (isCharging ? HisingenTheme.liveSignal : HisingenTheme.accent))
                            .overlay {
                                if isCharging, ambientMotionAllowed, !reduceMotion {
                                    ChargeSweep(color: HisingenTheme.ink.opacity(0.6))
                                        .transition(.opacity)
                                }
                            }
                            .overlay { completionLight }
                            .frame(width: fill)
                    }
                }
                .frame(height: thickness)
                .overlay(alignment: .leading) {
                    if let target {
                        let markerWidth: CGFloat = 2
                        Rectangle()
                            .fill(HisingenTheme.ink)
                            .frame(width: markerWidth, height: thickness + 6)
                            .offset(x: min(max(Self.fraction(target) * width - markerWidth / 2, 0),
                                           max(width - markerWidth, 0)))
                    }
                }
                .padding(.top, 3)

                Path { ticks in
                    for fraction in [0.0, 0.25, 0.5, 0.75, 1.0] {
                        let x = max(0.5, min(width - 0.5, fraction * width))
                        ticks.move(to: CGPoint(x: x, y: 0))
                        ticks.addLine(to: CGPoint(x: x, y: 3))
                    }
                }
                .stroke(HisingenTheme.inkMuted, lineWidth: 1)
                .frame(height: 3)
            }
        }
    }

    /// One pass of light over the finished fill. Opacity only, so Reduce Motion keeps it.
    private var completionLight: some View {
        // Whichever of the two colours the fill is not, so the light shows on both.
        (isCharging ? HisingenTheme.ink : HisingenTheme.liveSignal)
            .keyframeAnimator(initialValue: 0.0, trigger: completionLit) { view, opacity in
                view.opacity(opacity)
            } keyframes: { _ in
                CubicKeyframe(1, duration: 0.25)
                LinearKeyframe(1, duration: 0.35)
                CubicKeyframe(0, duration: 0.7)
            }
            .allowsHitTesting(false)
    }

    private var accessibilityValue: String {
        let percent = level.map { String(format: "%.0f%%", locale: L10n.displayLocale, $0) }
            ?? L10n.text("Unavailable")
        guard let target else { return percent }
        return L10n.format("%@, target %@", percent,
                           String(format: "%.0f%%", locale: L10n.displayLocale, target))
    }

    nonisolated static func fraction(_ value: Double?) -> CGFloat {
        guard let value, value.isFinite else { return 0 }
        return CGFloat(min(max(value, 0), 100) / 100)
    }
}

private struct TargetCaptionLayout: Layout {
    let fraction: CGFloat

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        guard let caption = subviews.first else { return .zero }
        let size = caption.sizeThatFits(ProposedViewSize(width: proposal.width, height: nil))
        return CGSize(width: proposal.width ?? size.width, height: size.height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        guard let caption = subviews.first else { return }
        let size = caption.sizeThatFits(ProposedViewSize(width: bounds.width, height: nil))
        let ideal = bounds.width * fraction - size.width / 2
        let x = min(max(ideal, 0), max(bounds.width - size.width, 0))
        caption.place(at: CGPoint(x: bounds.minX + x, y: bounds.minY), anchor: .topLeading,
                      proposal: ProposedViewSize(size))
    }
}
