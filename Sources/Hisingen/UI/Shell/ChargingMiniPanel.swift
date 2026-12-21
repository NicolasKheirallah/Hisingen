import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Tiny always-on-top panel shown while the vehicle is charging. Non-activating, so it never
/// steals focus from the user's work; position is autosaved. Exists purely to answer
/// "how's the charge going" at a glance – it performs no actions and holds no state of its own.
@MainActor
final class ChargingMiniPanelController {
    private var panel: NSPanel?
    /// Kept alive across telemetry updates so SwiftUI diffs – and therefore
    /// cross-fades – new readings into place instead of the whole view being
    /// torn down and rebuilt on every refresh.
    private var host: NSHostingView<ChargingMiniPanelView>?
    private let preferences: PreferencesStore

    init(preferences: PreferencesStore) {
        self.preferences = preferences
    }

    private var isEnabled: Bool { preferences.floatingChargingPanelEnabled }

    func update(state: VehicleState?, homeCharging: HomeChargingModel?) {
        guard let state, isEnabled, state.isCharging else {
            close()
            return
        }
        if panel == nil { makePanel() }
        guard let panel else { return }

        let content = ChargingMiniPanelView(
            readout: VehicleChargingReadout(state: state),
            state: state,
            homeCharging: homeCharging,
            onClose: { [weak self] in self?.hidePanel() },
            onHeightChange: { [weak self] in self?.resizeVisiblePanel(height: $0) }
        )
        if let host {
            host.rootView = content
        } else {
            let host = NSHostingView(rootView: content)
            panel.contentView = host
            self.host = host
        }
        // Match the SwiftUI width so the frame never clips the content.
        let scaledWidth = ChargingMiniPanelView.width
        let fittedHeight = max(panel.contentView?.fittingSize.height ?? 0, 92)
        // Appearing and disappearing are the same transition in both directions: they used
        // different curves at different durations, so dismissal did not retrace appearance, and
        // neither consulted Reduce Motion in a file that checks it for the glyph twenty lines away.
        let reduceMotion = Motion.prefersReducedMotion
        if !panel.isVisible {
            panel.alphaValue = 0
            let size = NSSize(width: scaledWidth, height: fittedHeight)
            if panel.frameAutosaveName.isEmpty || !panel.setFrameUsingName("ChargingMiniPanel") {
                panel.setFrame(NSRect(origin: topRightPosition(for: size), size: size), display: true)
            } else if panel.frame.width != scaledWidth || panel.frame.height != fittedHeight {
                panel.setContentSize(size)
            }
            panel.orderFrontRegardless()
            NSAnimationContext.runAnimationGroup { context in
                context.duration = reduceMotion ? Motion.micro : Motion.standard
                context.timingFunction = reduceMotion
                    ? CAMediaTimingFunction(name: .linear)
                    : Motion.entranceTimingFunction
                panel.animator().alphaValue = 1
            }
        }
    }

    private func resizeVisiblePanel(height: CGFloat) {
        guard let panel, panel.isVisible else { return }
        let height = max(92, height.rounded(.up))
        guard abs(height - panel.frame.height) >= 1 else { return }
        var frame = panel.frame
        frame.origin.y = max(panel.screen?.visibleFrame.minY ?? -.infinity, frame.maxY - height)
        frame.size.height = height
        panel.setFrame(frame, display: true)
    }

    func close() {
        guard let panel, panel.isVisible else { return }
        let reduceMotion = Motion.prefersReducedMotion
        NSAnimationContext.runAnimationGroup({ context in
            context.duration = reduceMotion ? Motion.micro : Motion.standard
            // The same curve the appearance uses, so dismissal retraces it rather than
            // ease-in-easing-out over a different duration.
            context.timingFunction = reduceMotion
                ? CAMediaTimingFunction(name: .linear)
                : Motion.entranceTimingFunction
            panel.animator().alphaValue = 0
        }, completionHandler: { [weak self] in
            Task { @MainActor [weak self] in
                self?.finishClosingPanel()
            }
        })
    }

    /// Turns the floating panel off from the panel itself, which also flips the preference so it
    /// does not reappear on the next charge.
    private func hidePanel() {
        preferences.floatingChargingPanelEnabled = false
        close()
    }

    private func finishClosingPanel() {
        panel?.orderOut(nil)
        panel?.alphaValue = 1
        // Release the SwiftUI tree with the panel.
        //
        // `host` is retained across telemetry updates on purpose, so SwiftUI diffs readings
        // instead of rebuilding the view. But the charging breath is a `repeatForever` animation,
        // and ordering the panel out left it running against an off-screen window: a charge that
        // ended could leave a perpetual animation alive indefinitely. A closed panel has nothing
        // to show, and `update` rebuilds the host on the next charge.
        host?.removeFromSuperview()
        host = nil
    }

    private func makePanel() {
        let panel = ChargingReadoutPanel(
            contentRect: NSRect(x: 0, y: 0, width: 200, height: 120),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered, defer: false
        )
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.isMovable = true
        panel.isReleasedWhenClosed = false
        panel.hidesOnDeactivate = false
        panel.setFrameAutosaveName("ChargingMiniPanel")
        self.panel = panel
    }

    /// Default anchor: top-right with a comfortable margin from the menu bar corner.
    private func topRightPosition(for size: NSSize) -> NSPoint {
        guard let screen = NSScreen.main else { return NSPoint(x: 40, y: 40) }
        let visible = screen.visibleFrame
        return NSPoint(x: visible.maxX - size.width - 12,
                       y: visible.maxY - size.height - 8)
    }
}

private final class ChargingReadoutPanel: NSPanel {
    override var canBecomeKey: Bool { true }
}

private struct ChargingMiniPanelView: View {
    /// Wide enough for the figures at the reader's text size.
    static var width: CGFloat { (200 * PreferencesStore.shared.textSize.scale).rounded() }
    let readout: VehicleChargingReadout
    let state: VehicleState
    let homeCharging: HomeChargingModel?
    /// Dismisses the panel from the panel. Nil when the host has no way to turn it off.
    var onClose: (() -> Void)? = nil
    var onHeightChange: (CGFloat) -> Void

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text(L10n.text(readout.isLastKnown ? "Last known readings" : "Charging"))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                Spacer()
                // The panel floats above every window, on every Space, over full-screen apps, and
                // it holds no controls of its own: the only way to dismiss it was to know the
                // switch lived in Settings. A way out belongs where the thing appears.
                if let onClose {
                    Button(action: onClose) {
                        Image(systemName: "xmark")
                            .hisSymbolSize(10)
                            .foregroundStyle(HisingenTheme.inkMuted)
                            .frame(width: 24, height: 24)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.pressable)
                    .keyboardShortcut(.cancelAction)
                    .help(L10n.text("Hide this panel"))
                    .accessibilityLabel(L10n.text("Hide this panel"))
                }
            }
            HStack(alignment: .firstTextBaseline, spacing: 4) {
                if let battery = readout.batteryPercentage {
                    Text(String(format: "%.0f", locale: L10n.displayLocale, battery))
                        .hisType(size: 30, relativeTo: .title)
                        .monospacedDigit()
                        .hisTelemetryValue(battery, reduceMotion: reduceMotion)
                    Text("%")
                        .hisType(.subhead)
                        .foregroundStyle(HisingenTheme.inkMuted)
                    if let target = readout.targetPercentage, target < 100 {
                        Text(L10n.format("Target %d%%", target))
                            .hisType(.label)
                            .monospacedDigit()
                            .foregroundStyle(HisingenTheme.inkMuted)
                            .padding(.leading, 6)
                            .transition(.opacity)
                    }
                }
                Spacer(minLength: 0)
            }
            .foregroundStyle(HisingenTheme.ink)
            .hisAnimation(Motion.telemetry, value: readout.targetPercentage)
            HStack(spacing: 10) {
                if let watts = readout.powerWatts, watts > 0 {
                    Text(Format.kilowatts(watts: watts))
                        .hisTelemetryValue(watts, reduceMotion: reduceMotion)
                }
                if let minutes = readout.minutesRemaining, minutes > 0 {
                    Text(Format.shortDuration(minutes: minutes))
                        .hisTelemetryValue(minutes, reduceMotion: reduceMotion)
                }
                Spacer()
            }
            .hisType(.caption)
            .monospacedDigit()
            .foregroundStyle(HisingenTheme.inkMuted)
            EnergyLine(level: readout.batteryPercentage, target: nil, isCharging: readout.isLiveCharging)
                .accessibilityHidden(true)
            if let homeCharging {
                LiveChargingCostGlance(state: state, model: homeCharging)
            }
            ChargingBottleneckView(state: state, homeCharging: homeCharging)
        }
        .padding(12)
        .frame(width: Self.width)
        .hisTextSize(PreferencesStore.shared.textSize)
        .fixedSize(horizontal: false, vertical: true)
        .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { onHeightChange($0) }
        // Flat and square like the main panel: the canvas, a hairline edge, no material. The
        // NSPanel supplies the window shadow.
        .background(HisingenTheme.canvas)
        .overlay(Rectangle().strokeBorder(contrast == .increased
                                          ? HisingenTheme.cardBoundaryIncreased : HisingenTheme.hairline,
                                          lineWidth: 1))
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.text("Charging status"))
    }
}

@MainActor
private struct LiveChargingCostGlance: View {
    let state: VehicleState
    @ObservedObject var model: HomeChargingModel

    var body: some View {
        if let input = model.cardInput(for: state), let cost = HomeChargingCardModel.make(input).sessionCostLine {
            Text(cost)
                .hisType(.caption)
                .monospacedDigit()
                .foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}
