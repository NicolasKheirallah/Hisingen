import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SavedLayoutsView: View {
    let binder: PreferenceBinder
    @State private var includeProfile = false
    @State private var name = ""
    @State private var deleting: SavedLayout?
    private var store: PreferencesStore { binder.preferences }

    var body: some View {
        DisclosureGroup(L10n.text("Saved layouts")) {
            VStack(alignment: .leading, spacing: 10) {
                Toggle(L10n.text("Include units, menu bar and quiet hours"), isOn: $includeProfile)
                    .toggleStyle(.checkbox)
                    .fixedSize(horizontal: false, vertical: true)
                HStack {
                    TextField(L10n.text("Name"), text: $name)
                    Button(L10n.text("Save")) {
                        if store.saveLayout(named: name, includeProfile: includeProfile) {
                            name = ""
                            binder.bump()
                        }
                    }
                    .disabled(name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ||
                              store.savedLayouts.contains { $0.name.localizedCaseInsensitiveCompare(
                                name.trimmingCharacters(in: .whitespacesAndNewlines)) == .orderedSame })
                }
                ForEach(store.savedLayouts) { layout in
                    DisclosureGroup(layout.name) {
                        VStack(alignment: .leading, spacing: 8) {
                            Text(layout.width.title)
                            if let profile = layout.profile {
                                KVRow(L10n.text("Menu Bar"), profile.menu.title)
                                KVRow(L10n.text("Distance unit"), profile.distance.title)
                                KVRow(L10n.text("Temperature unit"), profile.temperature?.title ?? L10n.text("Automatic"))
                                KVRow(L10n.text("Tyre pressure unit"), profile.pressure?.title ?? L10n.text("Automatic"))
                                KVRow(L10n.text("Fuel volume unit"), profile.volume.title)
                                KVRow(L10n.text("Fuel economy unit"), profile.economy.title)
                                KVRow(L10n.text("Electric consumption unit"), profile.consumption?.title ?? L10n.text("Automatic"))
                                KVRow(L10n.text("Quiet Hours"), profile.quiet
                                      ? L10n.format("%@ to %@", Format.clockTime(hour: profile.start), Format.clockTime(hour: profile.end))
                                      : L10n.text("Off"))
                            }
                            if layout.compactSummary == true { Text(L10n.text("Compact summary")) }
                            ForEach(layout.tabs.visibleTabs(), id: \.self) { tab in
                                Text(layout.tabs.title(for: tab)).hisType(.body, weight: .medium)
                                Text(layout.tabs.visibleItems(for: tab).map { TabItemCatalog.title($0) }.joined(separator: ", "))
                                    .foregroundStyle(HisingenTheme.inkMuted)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            Text(L10n.text("Controls on Now"))
                            Text(layout.controls.compactMap { NowQuickControl(rawValue: $0)?.title }.joined(separator: ", "))
                            HStack {
                                Button(L10n.text("Apply")) {
                                    store.applyLayout(layout)
                                    binder.bump()
                                    binder.notify(.presentation)
                                    binder.notify(.panelLayout)
                                }
                                Button(L10n.text("Delete"), role: .destructive) { deleting = layout }
                            }
                        }
                    }
                }
            }
            .padding(.vertical, 6)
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
}
