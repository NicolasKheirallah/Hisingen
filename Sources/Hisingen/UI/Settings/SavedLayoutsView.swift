import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SavedLayoutsView: View {
    let binder: PreferenceBinder
    @State private var includeProfile = false
    @State private var name = ""
    @State private var isNaming = false
    @State private var deleting: SavedLayout?
    @State private var feedback: (message: String, isError: Bool)?
    private var store: PreferencesStore { binder.preferences }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            SettingsRow(L10n.text("Saved layouts"), detail: L10n.text("Keep an arrangement and switch back to it later, or let a macOS Focus choose it.")) {
                HStack(spacing: 8) {
                    Button(L10n.text("Import…"), action: importLayout)
                    Button(L10n.text("Save Current…")) { isNaming = true }
                        .popover(isPresented: $isNaming, arrowEdge: .bottom) { naming }
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            }
            if let feedback { SettingsFeedbackLine(message: feedback.message, isError: feedback.isError) }
            ForEach(store.savedLayouts) { row($0) }
        }
        .confirmationDialog(deleting?.name ?? "", isPresented: Binding(
            get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
            titleVisibility: .visible, presenting: deleting
        ) { layout in
            Button(L10n.text("Delete"), role: .destructive) {
                store.deleteLayout(layout.id)
                binder.bump()
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        }
    }

    private func row(_ layout: SavedLayout) -> some View {
        SettingsRow(layout.name, detail: Self.summary(layout), isDependent: true) {
            HStack(spacing: 8) {
                Button(L10n.text("Apply")) {
                    store.settingsHistory.replace(on: .tabLayout) { store.applyLayout(layout) }
                    binder.bump()
                    for change in [SettingsChange.presentation, .panelLayout, .notifications] { binder.notify(change) }
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                SettingsMenu(L10n.text("More"), name: L10n.format("%@ · %@", layout.name, L10n.text("More"))) {
                    Button(L10n.text("Export…")) { export(layout) }
                    Button(L10n.text("Delete"), role: .destructive) { deleting = layout }
                }
            }
        }
    }

    /// What applying it would bring: the tabs, and the units, menu bar and quiet hours it carries.
    static func summary(_ layout: SavedLayout) -> String {
        var parts = [layout.tabs.visibleTabs().map { layout.tabs.title(for: $0) }.joined(separator: ", ")]
        if let profile = layout.profile {
            parts.append(L10n.format("menu bar: %@", profile.menu.title))
            parts.append(profile.distance.title)
            let start = profile.startMinute ?? profile.start * 60, end = profile.endMinute ?? profile.end * 60
            parts.append(profile.quiet
                ? L10n.format("quiet hours %@ to %@", Format.clockTime(hour: start / 60, minute: start % 60),
                              Format.clockTime(hour: end / 60, minute: end % 60))
                : L10n.text("quiet hours off"))
        }
        return parts.joined(separator: " · ")
    }

    private var trimmedName: String { name.trimmingCharacters(in: .whitespacesAndNewlines) }
    private var isTaken: Bool { store.savedLayout(named: trimmedName) != nil }

    private var naming: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Save This Layout")).hisType(.subhead).foregroundStyle(HisingenTheme.ink)
            HisTextField(L10n.text("Name"), text: $name).onSubmit(save)
            if isTaken { InlineValidationLabel(message: L10n.text("A saved layout with that name already exists.")) }
            Toggle(L10n.text("Include units, menu bar and quiet hours"), isOn: $includeProfile)
                .toggleStyle(.checkbox)
                .hisType(.label)
                .fixedSize(horizontal: false, vertical: true)
            Button(L10n.text("Save"), action: save)
                .buttonStyle(.hisProminent)
                .controlSize(.small)
                .disabled(trimmedName.isEmpty || isTaken)
        }
        .padding(16)
        .frame(width: 280)
        .background(HisingenTheme.canvas)
    }

    private func save() {
        guard store.saveLayout(named: name, includeProfile: includeProfile) else { return }
        name = ""
        isNaming = false
        binder.bump()
    }

    private func export(_ layout: SavedLayout) {
        guard let data = try? SharedSettingsFile.data(for: layout) else { return }
        FileExport.save(data, type: .json, filename: SharedSettingsFile.filename(layout.name)) { _, error in
            feedback = error.map { (L10n.format("Export failed: %@", $0.localizedDescription), true) }
                ?? (L10n.format("Exported %@.", layout.name), false)
        }
    }

    private func importLayout() {
        SettingsFilePicker.choose(.json) { result in
            do {
                guard case .layout(let layout) = try SharedSettingsFile.read(try result.get()) else {
                    throw SharedSettingsFile.Failure.unreadable
                }
                guard store.addSharedLayout(layout) else { throw SharedSettingsFile.Failure.duplicateName }
                binder.bump()
                feedback = (L10n.format("Added %@. Choose Apply to use it.", layout.name), false)
            } catch {
                feedback = (L10n.format("Import failed: %@", error.localizedDescription), true)
            }
        }
    }
}
