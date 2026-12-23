import AppKit
import Foundation
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenSupport

/// Settings → Privacy & Data → moving settings between Macs, and putting them back to how they came.
@MainActor
struct SettingsActionsCard: View {
    let binder: PreferenceBinder
    /// Settings the reader's other Mac shared, when they differ from the ones here.
    var offer: SettingsSync.Offer?
    var onOfferHandled: () -> Void = {}

    @State private var pending: PendingImport?
    @State private var showsReset = false
    @State private var feedback: (message: String, isError: Bool)?

    private var preferences: PreferencesStore { binder.preferences }

    struct PendingImport: Identifiable {
        let id = UUID()
        let data: Data
        let groups: [PreferencesStore.ImportPreviewGroup]
        var offer: SettingsSync.Offer?
    }

    var body: some View {
        SettingsCard(SettingsDestination.backup.title,
                     note: L10n.text("Left out of a file: accounts, keys, connected services, anything about one car, phone alerts, calendars, location history, solar panel details and charging that starts by itself. Automations are added to yours, switched off. Remote controls stay off until you turn them on.")) {
            SettingsActionRow(title: L10n.text("Save settings to a file"), button: L10n.text("Export…"), action: export)
            SettingsActionRow(title: L10n.text("Use settings from a file"),
                              detail: L10n.text("You see what would change before anything does."),
                              button: L10n.text("Import…"), action: chooseImport)
            SettingsSyncRows(preferences: preferences, offer: offer, onReview: review, onFolderChanged: onOfferHandled)
            SettingsActionRow(title: L10n.text("Reset Preferences"),
                              detail: L10n.text("Every setting returns to how Hisingen came. You can undo this until you quit."),
                              button: L10n.text("Reset…"), isDestructive: true) { showsReset = true }
            if let feedback { SettingsFeedbackLine(message: feedback.message, isError: feedback.isError) }
        }
        .sheet(item: $pending) { item in
            SettingsImportPreview(groups: item.groups, source: item.offer?.name) { apply(item, sections: $0) } onCancel: {
                markSeen(item.offer)
                pending = nil
            }
        }
        .confirmationDialog(L10n.text("Reset app preferences?"), isPresented: $showsReset, titleVisibility: .visible) {
            Button(L10n.text("Reset Preferences"), role: .destructive) {
                preferences.settingsHistory.replace(on: .backup) { preferences.resetAllSettings() }
                SettingsNotifier.everything(binder)
                feedback = (L10n.text("Preferences reset to defaults."), false)
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(L10n.text("Every page returns to its defaults, and your automations are removed. Kept: accounts, connected services, history, your themes and saved layouts, each car's name and details, and the Touch ID check for remote controls."))
        }
    }

    private func export() {
        do {
            let data = try preferences.exportSettingsPropertyList()
            FileExport.save(data, type: .propertyList, filename: "hisingen-settings.plist") { _, error in
                feedback = error.map { (L10n.format("Export failed: %@", $0.localizedDescription), true) }
                    ?? (L10n.text("Settings exported."), false)
            }
        } catch {
            feedback = (L10n.format("Export failed: %@", error.localizedDescription), true)
        }
    }

    private func chooseImport() {
        SettingsFilePicker.choose(.propertyList) { result in
            do {
                let data = try result.get()
                let groups = try preferences.previewSettingsImport(data)
                if groups.isEmpty {
                    feedback = (L10n.text("That file matches the settings you have. Nothing to change."), false)
                } else {
                    pending = PendingImport(data: data, groups: groups)
                }
            } catch {
                feedback = (L10n.format("Import failed: %@", error.localizedDescription), true)
            }
        }
    }

    private func review(_ offer: SettingsSync.Offer) {
        guard let groups = try? preferences.previewSettingsImport(offer.settings, source: .otherMac) else { return }
        pending = PendingImport(data: offer.settings, groups: groups, offer: offer)
    }

    private func markSeen(_ offer: SettingsSync.Offer?) {
        guard let offer else { return }
        SettingsSync.markSeen(offer, in: preferences.d)
        onOfferHandled()
    }

    private func apply(_ item: PendingImport, sections: Set<SettingsSection>) {
        pending = nil
        do {
            try preferences.settingsHistory.replace(on: .backup) {
                try preferences.importSettingsPropertyList(
                    item.data, source: item.offer == nil ? .file : .otherMac,
                    sections: sections.count == item.groups.count ? nil : sections)
            }
            markSeen(item.offer)
            SettingsNotifier.everything(binder)
            feedback = (L10n.text("Settings imported. You can undo this under Overview."), false)
        } catch {
            feedback = (L10n.format("Import failed: %@", error.localizedDescription), true)
        }
    }
}

/// Tells every part of the app that reads settings to read them again, after many changed at once.
@MainActor
enum SettingsNotifier {
    static let subsystems: [SettingsChange] = [
        .features, .notifications, .timeFormat, .presentation, .panelLayout, .launchAtLogin,
        .dockIcon, .updater, .automation, .reporting
    ]

    static func everything(_ binder: PreferenceBinder) {
        binder.bump()
        subsystems.forEach(binder.notify)
    }
}

/// What an import would change, page by page, before anything does.
@MainActor
struct SettingsImportPreview: View {
    let groups: [PreferencesStore.ImportPreviewGroup]
    /// The other Mac's name when the settings came through the shared folder.
    var source: String?
    let onApply: (Set<SettingsSection>) -> Void
    let onCancel: () -> Void

    @State private var left: Set<SettingsSection> = []

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(source.map { L10n.format("Use the settings from %@?", $0) } ?? L10n.text("Import these settings?"))
                .hisType(.title)
                .foregroundStyle(HisingenTheme.ink)
                .accessibilityAddTraits(.isHeader)
            SettingsNote(L10n.text("These settings would change. Untick a page to leave it as it is."))
            ScrollView {
                VStack(alignment: .leading, spacing: 0) {
                    ForEach(groups) { group in
                        Toggle(isOn: Binding(get: { !left.contains(group.section) }, set: { isOn in
                            if isOn { left.remove(group.section) } else { left.insert(group.section) }
                        })) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(group.section.title).hisType(.body, weight: .medium).foregroundStyle(HisingenTheme.ink)
                                Text(group.names.joined(separator: ", ")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            .padding(.leading, 4)
                        }
                        .toggleStyle(.checkbox)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.vertical, SettingsMetrics.rowPadding)
                        .overlay(alignment: .bottom) { PanelRule() }
                    }
                }
            }
            .frame(maxHeight: 320)
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel, action: onCancel)
                    .buttonStyle(.hisSecondary)
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("Use These Settings")) { onApply(Set(groups.map(\.section)).subtracting(left)) }
                    .disabled(left.count == groups.count)
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 440)
        .background(HisingenTheme.canvas)
    }
}

/// Sharing settings with the reader's other Macs through a folder they pick.
@MainActor
private struct SettingsSyncRows: View {
    let preferences: PreferencesStore
    var offer: SettingsSync.Offer?
    let onReview: (SettingsSync.Offer) -> Void
    let onFolderChanged: () -> Void

    @State private var revision = 0
    @ViewBuilder
    var body: some View {
        let _ = revision
        let folder = SettingsSync.folder(in: preferences.d)
        SettingsRow(L10n.text("Share settings between Macs"),
                    detail: folder.map { folder in
                        let path = (folder.path as NSString).abbreviatingWithTildeInPath
                        return SettingsSync.lastWritten(in: preferences.d).map {
                            L10n.format("%@ · %@", path, L10n.format("Saved %@", Format.dateTimeFormatter.string(from: $0)))
                        } ?? path
                    } ?? L10n.text("Pick the same iCloud Drive folder on each Mac. A Mac never takes over another's settings by itself.")) {
            HStack(spacing: 8) {
                if folder != nil {
                    Button(L10n.text("Turn Off")) {
                        SettingsSync.setFolder(nil, in: preferences.d)
                        revision += 1
                        onFolderChanged()
                    }
                }
                Button(folder == nil ? L10n.text("Choose Folder…") : L10n.text("Change Folder…"), action: choose)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }
        if SettingsSync.hasProblem(in: preferences.d) {
            InlineValidationLabel(message: L10n.text("The settings could not be saved in that folder. Choose another one."))
                .padding(.vertical, 6)
        }
        if folder != nil, let offer {
            SettingsNotice(symbol: "laptopcomputer", title: L10n.format("%@ has different settings", offer.name),
                           detail: L10n.format("Saved %@", Format.dateTimeFormatter.string(from: offer.saved)), tint: HisingenTheme.accent,
                           button: L10n.text("Review…")) { onReview(offer) }
                .padding(.vertical, 8)
        }
    }

    private func choose() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.directoryURL = SettingsSync.folder(in: preferences.d) ?? SettingsSync.suggestedFolder
        panel.prompt = L10n.text("Choose")
        panel.begin { response in
            MainActor.assumeIsolated {
                guard response == .OK, let folder = panel.url else { return }
                SettingsSync.setFolder(folder, in: preferences.d)
                Task {
                    // A failure is kept in the preferences and shown above.
                    try? await SettingsSync.write(preferences)
                    revision += 1
                    onFolderChanged()
                }
            }
        }
    }
}
