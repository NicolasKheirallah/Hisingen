import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Data & Controls: a filterable list of what the selected car can do, with CSV export.
@MainActor
struct SettingsCapabilityMatrixCard: View {
    let state: VehicleState?
    @Environment(\.preferencesStore) private var preferences
    @State private var capabilityFilter = CapabilityFilter.all
    /// The list is a reference, not something to set, so the page opens on the count.
    @State private var isListed = false
    @State private var exportFeedback: (message: String, isError: Bool)?

    @ViewBuilder
    var body: some View {
        if let state {
            card(state)
        } else {
            SettingsCard(L10n.text("What Your Car Supports"), note: L10n.text("Choose a car or sign in first. The list is read from the car itself.")) {}
        }
    }

    private func card(_ state: VehicleState) -> some View {
        let profile = state.capabilityProfile
        let items = VehicleCapability.displayed.filter { capabilityFilter.matches(profile.support(for: $0)) }
        let supported = VehicleCapability.displayed.filter { profile.support(for: $0) != .unavailable }.count
        return SettingsCard(L10n.text("What Your Car Supports"), accessory: {
            HStack(spacing: 8) {
                Button(L10n.text("Copy owner report")) { copyOwnerReport(state) }
                Button(L10n.text("Export…")) { exportCapabilities(state: state) }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }, content: {
            // The VIN goes through the privacy setting: this page is likely to be screenshotted.
            Text(L10n.format("%@ (%@)", state.identity.modelName ?? L10n.text("Vehicle"), preferences.displayVIN(state.identity.vin)))
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
                .privacySensitive(preferences.privacyRedactionEnabled)
            if let exportFeedback {
                SettingsFeedbackLine(message: exportFeedback.message, isError: exportFeedback.isError)
            }
            // The cached snapshot keeps little telemetry, so quiet cards would otherwise look unsupported.
            if state.freshness.isCached {
                SettingsNotice(symbol: "internaldrive", title: L10n.text("Showing the last saved snapshot. Most live telemetry is unavailable until the next successful refresh."))
                    .padding(.vertical, 8)
            } else if !state.freshness.unavailableFeatures.isEmpty {
                SettingsNotice(symbol: "exclamationmark.arrow.triangle.2.circlepath", title: L10n.format(
                    "The last refresh could not read: %@",
                    state.freshness.unavailableFeatures.map(\.title).sorted().joined(separator: ", ")))
                    .padding(.vertical, 8)
            }
            DisclosureGroup(isExpanded: $isListed) {
                list(items, profile)
                reportedCommands(state)
                SettingsNote(L10n.text("\"Direct tyre-pressure values\" means numeric kPa readings. Many vehicles report a warning level per tyre instead (indirect TPMS); those warnings still appear on the vehicle overview and in notifications."))
                    .padding(.top, 12)
            } label: {
                Text(L10n.format("%d of %d supported", supported, VehicleCapability.displayed.count))
                    .hisType(.body)
                    .foregroundStyle(HisingenTheme.ink)
                    .padding(.vertical, SettingsMetrics.rowPadding)
            }
            .overlay(alignment: .bottom) { if !isListed { PanelRule() } }
        })
    }

    @ViewBuilder
    private func list(_ items: [VehicleCapability], _ profile: VehicleCapabilityProfile) -> some View {
        SettingsPickerRow(L10n.text("Show"), selection: $capabilityFilter, options: CapabilityFilter.allCases) { $0.title }
        ForEach(items, id: \.self) { capability in
            let support = profile.support(for: capability)
            SettingsRow(capability.title) {
                Label(support.displayName, systemImage: support.symbolName)
                    .hisType(.label)
                    .foregroundStyle(color(support))
            }
            .accessibilityElement(children: .combine)
        }
        if items.isEmpty {
            SettingsNote(L10n.text("No capabilities match this filter.")).padding(.vertical, 10)
        }
    }

    private func color(_ support: VehicleCapabilitySupport) -> Color {
        switch support {
        case .supported: HisingenTheme.semanticGood
        case .vehicleManaged, .backendDependent: HisingenTheme.inkMuted
        case .unavailable: HisingenTheme.semanticWarning
        }
    }

    /// Volvo answers a list of commands per car. Hisingen sends only the ones in its own catalog, so
    /// this names what the car offers beyond that.
    @ViewBuilder
    private func reportedCommands(_ state: VehicleState) -> some View {
        let reported = state.probedCapabilities?.reportedCommandNames ?? []
        let isStale = state.probedCapabilities?.commandListIsStale == true
        if !reported.isEmpty || isStale {
            SettingsGroupHeading(L10n.text("Commands Reported by the Vehicle"))
            if !reported.isEmpty {
                SettingsNote(reported.joined(separator: ", ")).textSelection(.enabled)
            }
            if isStale {
                SettingsNote(L10n.text("The vehicle's command list could not be refreshed. Capability answers may be out of date."))
            }
        }
    }

    private func copyOwnerReport(_ state: VehicleState) {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(
            CompatibilityReport.text(state: state, appVersion: version ?? "development"), forType: .string)
        exportFeedback = (L10n.text("Compatibility report copied. It has no VIN, plate, name or position."), false)
    }

    private func exportCapabilities(state: VehicleState) {
        let rows = VehicleCapability.displayed.map { capability in
            "\(csvCell(capability.title)),\(csvCell(state.capabilityProfile.support(for: capability).displayName))"
        }
        let csv = (["capability,support"] + rows).joined(separator: "\n") + "\n"
        FileExport.save(csv, type: .commaSeparatedText,
                        filename: "capabilities_\(preferences.exportVINComponent(state.identity.vin)).csv") { _, error in
            if let error {
                exportFeedback = (L10n.format("Export failed: %@", error.localizedDescription), true)
            } else {
                exportFeedback = (L10n.text("List exported."), false)
            }
        }
    }

    private func csvCell(_ value: String) -> String {
        "\"\(value.replacingOccurrences(of: "\"", with: "\"\""))\""
    }
}
