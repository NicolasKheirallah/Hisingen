import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct VehicleSoftwareCard: View {
    let state: VehicleState
    let software: VehicleSoftwareInfo
    let preferences: PreferencesStore
    @Binding var dismissedSoftwareEventIdentifier: String?

    static func make(state: VehicleState, features: FeatureSelection, preferences: PreferencesStore, dismissedSoftwareEventIdentifier: Binding<String?>) -> AnyView? {
        guard features.contains(.softwareUpdates) else { return nil }
        guard let software = state.softwareInfo else {
            guard !state.isVolvo else { return nil }
            // A car that says it never reports update status is not a failed read, so it
            // should not look like one.
            let statusNotReported = state.otaCapabilities?.supportsUpdateStatus == false
            return AnyView(Card {
                VStack(alignment: .leading, spacing: 10) {
                    CardHeader(symbol: "gearshape.2", title: L10n.text("Vehicle Software"), color: HisingenTheme.semanticActive)
                    if statusNotReported {
                        KVRow(L10n.text("Update Status"), L10n.text("Not reported by this vehicle"),
                              symbol: "arrow.triangle.2.circlepath")
                    } else {
                        CapabilityBadge(title: L10n.text("Software status"), state: .unavailable)
                    }
                }
            })
        }
        return AnyView(Self(state: state, software: software, preferences: preferences, dismissedSoftwareEventIdentifier: dismissedSoftwareEventIdentifier))
    }

    private var eventDismissed: Bool { dismissedSoftwareEventIdentifier == software.eventIdentifier }

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var cardChangeAnimation: Animation? { reduceMotion ? nil : Motion.cardChange }
    /// Reduce Motion keeps the fade and drops the movement.
    private var cardTransition: AnyTransition {
        reduceMotion ? .opacity : .opacity.combined(with: .move(edge: .top))
    }

    private var rows: [KVRow] {
        var rows: [KVRow] = []
        if let installed = software.installedVersion {
            rows.append(KVRow(L10n.text("Backend-Reported Version"), installed, symbol: "checkmark.seal.fill", info: L10n.text("Reported by an undocumented Polestar backend field. Treat as unverified until it matches the version shown in the vehicle.")))
        }
        if let latest = software.latestAvailableVersion {
            rows.append(KVRow(software.rawState == .updateAvailable ? L10n.text("Announced Version") : L10n.text("Update Version"), latest, symbol: "shippingbox"))
        }
        if let title = software.title { rows.append(KVRow(L10n.text("Release"), title, symbol: "doc.text")) }
        if let summary = software.shortDescription?.trimmingCharacters(in: .whitespacesAndNewlines), !summary.isEmpty, summary != software.title { rows.append(KVRow(L10n.text("Summary"), summary, symbol: "doc.plaintext")) }
        if let minutes = software.scheduleRelativeMinutes, minutes > 0 { rows.append(KVRow(L10n.text("Installs In"), L10n.format("%d min", minutes), symbol: "hourglass")) }
        let status = software.state == .failed && !software.hasActionableFailure() ? L10n.text("Past event: no current action required") : software.statusDisplayName
        rows.append(KVRow(L10n.text("Update Status"), status, symbol: "arrow.triangle.2.circlepath", valueWarning: software.hasActionableFailure() && !eventDismissed))
        if let scheduled = software.scheduledAt {
            rows.append(KVRow(L10n.text("Installation Scheduled"), Format.dateTimeFormatter.string(from: scheduled), symbol: "calendar.badge.clock"))
            if let setter = software.scheduleSetBy, setter != .unknown { rows.append(KVRow(L10n.text("Scheduled By"), setter.displayName, symbol: "person.crop.circle")) }
        }
        if let updated = software.updatedAt { rows.append(KVRow(L10n.text("Last Updated"), Format.dateTimeFormatter.string(from: updated), symbol: "clock.arrow.circlepath")) }
        if let duration = software.estimatedInstallDurationSeconds, duration / 60 > 0 { rows.append(KVRow(L10n.text("Install Duration"), L10n.format("%d min", duration / 60), symbol: "timer")) }
        return rows
    }

    private var updateInstallable: Bool {
        software.rawState?.isInstallable ?? (software.state == .downloaded || software.state == .deferred || software.state == .scheduled)
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "gearshape.2", title: L10n.text("Vehicle Software"), color: HisingenTheme.semanticActive)
                VStack(spacing: 6) { ForEach(rows.indices, id: \.self) { rows[$0] } }
                if updateInstallable {
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    HStack {
                        Image(systemName: "arrow.down.circle").foregroundStyle(HisingenTheme.accent)
                        Text(L10n.format("Version %@ is ready to install in Controls.", software.latestAvailableVersion ?? software.version ?? "–"))
                            .hisType(.caption, weight: .medium).foregroundStyle(HisingenTheme.ink)
                    }
                    .transition(cardTransition)
                }
                if software.state == .failed { failedEventControls }
                if software.rawState == .updateAvailable { waitingForAuthorization }
                if let notes = software.longDescription?.trimmingCharacters(in: .whitespacesAndNewlines), !notes.isEmpty {
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    VStack(alignment: .leading, spacing: 4) {
                        Text(L10n.text("Release notes")).hisType(.caption, weight: .semibold).foregroundStyle(HisingenTheme.ink)
                        Text(Self.strippedReleaseNotes(notes)).hisType(.caption).foregroundStyle(.secondary)
                    }
                    .transition(cardTransition)
                }
                if let code = software.qbCode?.trimmingCharacters(in: .whitespacesAndNewlines), !code.isEmpty,
                   code.lowercased() != software.latestAvailableVersion?.lowercased(), code.lowercased() != software.installedVersion?.lowercased() {
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    Text(L10n.format("Build code: %@", code)).hisType(.caption).foregroundStyle(.secondary)
                    .transition(cardTransition)
                }
                if let originator = software.originator?.trimmingCharacters(in: .whitespacesAndNewlines), !originator.isEmpty {
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    Text(L10n.format("Schedule originator: %@", originator)).hisType(.caption).foregroundStyle(.secondary)
                    .transition(cardTransition)
                }
            }
            // The conditional blocks live and die with the software state and
            // the local dismissal, so those are the keys the swaps ride.
            .animation(cardChangeAnimation, value: software.state)
            .animation(cardChangeAnimation, value: eventDismissed)
        }
    }

    private var failedEventControls: some View {
        Group {
            Divider().opacity(HisingenTheme.dividerOpacity)
            Button {
                let identifier = eventDismissed ? nil : software.eventIdentifier
                preferences.setDismissedSoftwareEventIdentifier(identifier, for: state.identity.vin)
                dismissedSoftwareEventIdentifier = identifier
            } label: {
                Label(eventDismissed ? L10n.text("Restore software event") : L10n.text("Dismiss software event"), systemImage: eventDismissed ? "arrow.uturn.backward.circle" : "xmark.circle")
                    .hisType(.caption, weight: .medium)
                    .contentTransition(reduceMotion ? .identity : .symbolEffect(.replace))
            }
            .buttonStyle(.pressable)
            Text(eventDismissed ? L10n.text("This event is hidden from Needs Attention on this Mac.") : L10n.text("Dismissal is local and does not alter vehicle or Polestar backend data."))
                .hisType(.micro).foregroundStyle(.secondary)
        }
        .transition(cardTransition)
    }

    private var waitingForAuthorization: some View {
        Group {
            Divider().opacity(HisingenTheme.dividerOpacity)
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 4) {
                    Image(systemName: "clock.badge.exclamationmark").foregroundStyle(HisingenTheme.semanticWarning).hisType(.caption)
                    Text(L10n.text("Waiting for backend authorization")).hisType(.caption, weight: .medium).foregroundStyle(HisingenTheme.semanticWarning)
                }
                Text(L10n.text("The update has been announced but not yet authorized for download. Polestar releases major updates in batches. Your VIN may not be in the current cohort. The car downloads it automatically once the backend authorizes it."))
                    .hisType(.caption).foregroundStyle(.secondary)
                if let updated = software.updatedAt { Text(L10n.format("Announced: %@", Format.dateTimeFormatter.string(from: updated))).hisType(.caption).foregroundStyle(.secondary) }
                Text(state.otaCapabilities?.supportsCloudBasedOtaDownloadConsent == false
                    ? L10n.text("This vehicle does not support cloud-based download consent. The update can only be downloaded when the car checks in with the backend autonomously. A Polestar service appointment can apply it directly.")
                    : L10n.text("If the update has been waiting for a long time, contact Polestar Support or book a service appointment. Workshops can apply it directly."))
                    .hisType(.caption).foregroundStyle(.secondary)
            }
        }
        .transition(cardTransition)
    }

    nonisolated static func strippedReleaseNotes(_ html: String) -> String {
        var text = html
        if let open = text.range(of: "<textblock>"), let close = text.range(of: "</textblock>"), open.lowerBound < close.lowerBound {
            text = String(text[open.upperBound..<close.lowerBound])
        }
        text = text.replacingOccurrences(of: "<[^>]+>", with: " ", options: .regularExpression)
        return text.replacingOccurrences(of: "  ", with: " ").trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
