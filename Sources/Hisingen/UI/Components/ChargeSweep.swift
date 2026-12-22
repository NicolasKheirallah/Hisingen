import AppKit
import SwiftUI

/// A light running along the filled part of the charge line toward its leading edge.
///
/// Core Animation repeats it in the render server. A charge lasts hours, and the same loop in
/// SwiftUI would redraw the panel's content on every frame of it.
struct ChargeSweep: NSViewRepresentable {
    let color: Color
    @Environment(\.self) private var environment

    func makeNSView(context: Context) -> ChargeSweepView { ChargeSweepView() }

    func updateNSView(_ view: ChargeSweepView, context: Context) {
        view.color = color.resolve(in: environment).cgColor
    }
}

final class ChargeSweepView: NSView {
    private static let animationKey = "sweep"
    private static let glintWidth: CGFloat = 56

    private let glint = CAGradientLayer()
    private var animatedWidth: CGFloat = 0

    var color: CGColor = .black {
        didSet {
            guard color != oldValue else { return }
            applyColor()
        }
    }

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        layer?.masksToBounds = true
        glint.startPoint = CGPoint(x: 0, y: 0.5)
        glint.endPoint = CGPoint(x: 1, y: 0.5)
        glint.locations = [0, 0.75, 1]
        glint.actions = ["position": NSNull(), "bounds": NSNull(), "colors": NSNull()]
        layer?.addSublayer(glint)
        applyColor()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        // Core Animation drops a layer's animations when it leaves its window.
        animatedWidth = 0
        needsLayout = true
    }

    override func layout() {
        super.layout()
        guard window != nil, bounds.width > 1 else {
            glint.removeAnimation(forKey: Self.animationKey)
            animatedWidth = 0
            return
        }
        glint.bounds = CGRect(x: 0, y: 0, width: Self.glintWidth, height: bounds.height)
        glint.position = CGPoint(x: -Self.glintWidth, y: bounds.midY)
        // The line grows a point at a time during a charge; restarting for each would stutter.
        guard abs(bounds.width - animatedWidth) > 4 || glint.animation(forKey: Self.animationKey) == nil else { return }
        animatedWidth = bounds.width

        let travel = CABasicAnimation(keyPath: "position.x")
        travel.fromValue = -Self.glintWidth / 2
        travel.toValue = bounds.width + Self.glintWidth / 2
        travel.duration = Motion.chargeSweepTravel
        travel.timingFunction = CAMediaTimingFunction(controlPoints: 0.45, 0, 0.35, 1)

        let cycle = CAAnimationGroup()
        cycle.animations = [travel]
        cycle.duration = Motion.chargeSweepCycle
        cycle.repeatCount = .infinity
        glint.add(cycle, forKey: Self.animationKey)
    }

    private func applyColor() {
        let clear = color.copy(alpha: 0) ?? color
        glint.colors = [clear, color, clear]
    }
}
