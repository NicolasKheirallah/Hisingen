import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The answer to the last remote command, under the tab bar on every tab. It stays outside the scroll
/// view, so it is seen without moving the reader away from the control they pressed.
@MainActor
struct CommandResultNotice: View {
    let state: VehicleState
    let feedback: RemoteCommandFeedback?
    /// Held by the panel: a result closed on one tab stays closed on the next.
    @Binding var dismissedID: UUID?
    /// A refused command can name the authorization it needs. The button for it belongs beside the refusal.
    let onAuthorizeRemoteCommands: () -> Void
    /// Sends the retry or undo through the normal path, so the gate and authorization run again.
    let onFollowUp: (RemoteCommand) -> Void

    @State private var now = Date()
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    static func visible(
        _ feedback: RemoteCommandFeedback?, for state: VehicleState, dismissedID: UUID?, now: Date
    ) -> RemoteCommandFeedback? {
        guard let feedback, feedback.id != dismissedID,
              feedback.targetVIN.map({ $0.normalizedVIN == state.identity.vin.normalizedVIN }) ?? true,
              now.timeIntervalSince(feedback.issuedAt) < 45 else { return nil }
        return feedback
    }

    var body: some View {
        let shown = Self.visible(feedback, for: state, dismissedID: dismissedID, now: now)
        VStack(spacing: 0) {
            if let shown {
                notice(shown)
                    .padding([.horizontal, .top], HisingenTheme.sectionSpacing)
                    // The expiry needs a clock, not a render, and only while a result is up.
                    .onReceive(Timer.publish(every: 5, on: .main, in: .common).autoconnect()) { now = $0 }
            }
        }
        .onChange(of: feedback?.id, initial: true) { now = Date() }
        .hisAnimation(Motion.entrance, value: shown?.id)
    }

    private func notice(_ feedback: RemoteCommandFeedback) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: feedback.success ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                .hisType(.title)
                .foregroundStyle(feedback.success ? HisingenTheme.semanticGood : HisingenTheme.semanticWarning)
                .contentTransition(reduceMotion ? .opacity : .symbolEffect(.replace))
                .hisAnimation(Motion.stateChange, value: feedback.success)
            VStack(alignment: .leading, spacing: 2) {
                Text(feedback.title)
                    .hisType(.label, weight: .semibold)
                    .foregroundStyle(HisingenTheme.ink)
                Text(feedback.message)
                    .hisType(.caption)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 4)
            if feedback.remedy == .authorizeRemoteCommands {
                Button {
                    withAnimation(Motion.resolve(Motion.cardChange)) { dismissedID = feedback.id }
                    onAuthorizeRemoteCommands()
                } label: {
                    Text(L10n.text("Authorize…"))
                        .hisType(.caption, weight: .semibold)
                }
                .buttonStyle(.hisProminent)
                .controlSize(.small)
                .fixedSize()
            }
            // Only for the vehicle the banner describes. After the reader switches cars, a retry or
            // undo for the previous one would act on the wrong vehicle.
            if let followUp = feedback.followUp, followUp.targetVIN == state.identity.vin {
                Button {
                    withAnimation(Motion.resolve(Motion.cardChange)) { dismissedID = feedback.id }
                    onFollowUp(followUp.command)
                } label: {
                    Text(followUp.kind == .retry ? L10n.text("Retry") : L10n.text("Undo"))
                        .hisType(.caption, weight: .semibold)
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .fixedSize()
            }
            DismissButton {
                withAnimation(Motion.resolve(Motion.cardChange)) { dismissedID = feedback.id }
            }
        }
        .padding(10)
        .padding(.leading, 2)
        .hisNotice(feedback.success ? HisingenTheme.semanticGood : HisingenTheme.semanticWarning)
        .transition(.hisDrop)
        .accessibilityElement(children: .contain)
        .task(id: feedback.id) {
            guard feedback.success else { return }
            // An undo is only useful while the reader can still act on the result they just saw.
            let window: Double = feedback.followUp?.kind == .undo ? 30 : 6
            try? await Task.sleep(for: .seconds(window))
            guard !Task.isCancelled else { return }
            withAnimation(Motion.resolve(Motion.cardChange)) { dismissedID = feedback.id }
        }
    }
}
