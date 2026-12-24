import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Plan's card for a car that cannot be reached: a command sent now may not be delivered.
@MainActor
struct VehicleOfflineNotice: View {
    let state: VehicleState

    private var isOffline: Bool {
        if case .unavailable = state.identity.availability { return true }
        return false
    }

    var body: some View {
        Group {
            if isOffline { notice }
        }
        .hisAnimation(Motion.entrance, value: isOffline)
    }

    private var notice: some View {
        HStack(spacing: 10) {
            Image(systemName: "wifi.slash")
                .hisType(.subhead)
                .foregroundStyle(HisingenTheme.semanticWarning)
            VStack(alignment: .leading, spacing: 2) {
                Text(L10n.text("Vehicle is offline"))
                    .hisType(.label, weight: .semibold)
                Text(L10n.text("Commands may not be delivered until it reconnects."))
                    .hisType(.micro)
                    .foregroundStyle(HisingenTheme.inkMuted)
            }
            Spacer()
        }
        .padding(10)
        .padding(.leading, 2)
        .hisNotice(HisingenTheme.semanticWarning)
        .transition(.hisDrop)
        .accessibilityElement(children: .combine)
    }
}

/// Which remote-control groups are switched on, as a footnote under Plan's controls. It explains a
/// missing control, so it speaks only when a group is off, and it sits after the controls rather
/// than above the schedule the reader opened the tab for.
@MainActor
struct RemoteControlsFootnote: View {
    let features: Set<AppFeature>
    let isBrandVolvo: Bool

    private var allEnabled: Bool {
        AppFeature.allCases.filter(\.isRemoteControl).allSatisfy { features.contains($0) }
    }

    var body: some View {
        if !allEnabled {
            let activeNames = AppFeature.allCases
                .filter { $0.isRemoteControl && features.contains($0) }
                .map(\.title)
            VStack(alignment: .leading, spacing: 2) {
                Text(isBrandVolvo ? L10n.text("Volvo Connected Vehicle API") : L10n.text("Polestar Remote Commands"))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.ink)
                Text(activeNames.isEmpty
                     ? L10n.text("No remote-control features are enabled.")
                     : L10n.format("Enabled: %@.", activeNames.joined(separator: ", ")))
                    .hisType(.caption)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.top, 12)
            .overlay(alignment: .top) { PanelRule() }
            .accessibilityElement(children: .combine)
        }
    }
}

@MainActor
struct ControlsReprobeButton: View {
    let onRefresh: () -> Void

    var body: some View {
        Button {
            NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
            onRefresh()
        } label: {
            HStack(spacing: 5) {
                Image(systemName: "arrow.triangle.2.circlepath")
                Text(L10n.text("Re-check what this vehicle supports"))
                    .hisType(.caption, weight: .medium)
            }
            .frame(maxWidth: .infinity, minHeight: 26)
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
        .help(L10n.text("Refreshes telemetry and re-probes the vehicle's capability set."))
        .transition(.hisDrop)
    }
}

extension ControlsCommandGate {
    @ViewBuilder
    func dimReason(_ availability: CommandAvailability) -> some View {
        if let reason = availability.shortReason {
            HStack(spacing: 5) {
                Image(systemName: "info.circle")
                    .hisType(.micro)
                Text(reason)
                    .hisType(.micro)
            }
            .foregroundStyle(HisingenTheme.inkMuted)
        }
    }

    @ViewBuilder
    func sendingOverlay(_ command: RemoteCommand) -> some View {
        // The animation lives on a container that survives the branch flip, so the
        // capsule's insertion and removal both get the acknowledge-then-settle pace
        // even though hosts toggle `isSending` outside any `withAnimation`.
        ZStack {
            if isSending(command) {
                HStack(spacing: 4) {
                    ProgressView().controlSize(.small).scaleEffect(0.7)
                    Text(L10n.text("Sending…")).hisType(.micro, weight: .medium)
                }
                .padding(.horizontal, 5)
                .padding(.vertical, 2)
                .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: 0))
                .transition(.hisPop)
            }
        }
        .hisAnimation(Motion.interaction, value: isSending(command))
    }
}
