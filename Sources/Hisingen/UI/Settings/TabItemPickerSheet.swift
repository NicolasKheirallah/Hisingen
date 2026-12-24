import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Picks cards to place on a tab.
///
/// The catalog is grouped by the tab each card was designed for, which is the only grouping a
/// reader can predict: they know where they saw the card, not what category the code filed it
/// under. Anything already on the tab is listed as such rather than hidden, so "why isn't this
/// here?" has an answer on screen.
@MainActor
struct TabItemPickerSheet: View {
    @Environment(\.colorSchemeContrast) private var contrast
    let tab: TabRef
    let composition: TabComposition
    /// A tab the reader built only draws cards that stand on their own. On a shipped tab the
    /// full catalog is offered, because that tab gives its own cards the state they need.
    var isCustomTab = false
    /// The Home charger card reads a service that needs a saved login, so it is offered only with one.
    var homeChargerSignedIn = false
    /// Called once per card the reader adds, so the caller can persist each one as it happens.
    let onAdd: (TabItemID) -> Void
    let onDone: () -> Void

    @State private var searchText = ""
    @State private var selected: Set<TabItemID> = []
    @State private var filter: Filter = .everything

    enum Filter: String, CaseIterable, Identifiable {
        case everything, notOnThisTab, hidden
        var id: String { rawValue }
        var title: String {
            switch self {
            case .everything: return L10n.text("Everything")
            case .notOnThisTab: return L10n.text("Not on this tab")
            case .hidden: return L10n.text("Hidden")
            }
        }
    }

    private var placed: Set<TabItemID> { Set(composition.renderableItems(for: tab)) }

    private var matches: [TabItem] {
        return TabItemCatalog.all.filter { entry in
            // A shipped tab draws only the cards it was built from. A tab of the reader's own
            // takes the items that can stand alone; the rest need the tab that gives them state.
            guard TabItemCatalog.canRender(entry.id, on: tab) else { return false }
            if isCustomTab, !TabItemCatalog.isStandalone(entry.id) { return false }
            if entry.id == .vehicleHomeCharger, !homeChargerSignedIn { return false }
            switch filter {
            case .everything: break
            case .notOnThisTab: if placed.contains(entry.id) { return false }
            case .hidden: if !composition.isHidden(entry.id, on: tab) { return false }
            }
            return SettingsDestination.matches(entry, query: searchText)
        }
    }

    private func group(_ source: BuiltInTab) -> [TabItem] {
        matches.filter { $0.sourceTab == source }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text(L10n.format("Add cards to %@", composition.title(for: tab)))
                    .hisType(.displaySmall)
                    .foregroundStyle(HisingenTheme.ink)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
            }
            Text(L10n.text("Pick cards from any tab. They keep working exactly as they do where they came from."))
                .hisType(.caption)
                .foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)

            HStack(spacing: 6) {
                Image(systemName: "magnifyingglass").hisType(.micro).foregroundStyle(.secondary)
                TextField(L10n.text("Search cards"), text: $searchText)
                    .textFieldStyle(.plain)
                    .hisType(.caption)
                if !searchText.isEmpty {
                    Button { searchText = "" } label: {
                        Image(systemName: "xmark.circle.fill").hisType(.micro).foregroundStyle(.secondary)
                    }
                    .buttonStyle(.pressable)
                    .accessibilityLabel(L10n.text("Clear Search"))
                }
            }
            .padding(.horizontal, 7)
            .padding(.vertical, 5)
            .background(Color.primary.opacity(HisingenTheme.tintedWashOpacity(0.04, increasedContrast: contrast == .increased)), in: RoundedRectangle(cornerRadius: 0, style: .continuous))

            UnderlineSegments(options: Filter.allCases.map { (value: $0, title: $0.title) },
                              selection: $filter, accessibilityLabel: L10n.text("Card filter"))

            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    ForEach(BuiltInTab.allCases) { source in
                        let entries = group(source)
                        if !entries.isEmpty {
                            VStack(alignment: .leading, spacing: 3) {
                                Text(source.title)
                                    .hisType(.heading)
                                    .foregroundStyle(HisingenTheme.ink)
                                    .accessibilityAddTraits(.isHeader)
                                ForEach(entries) { entry in
                                    row(entry)
                                }
                            }
                        }
                    }
                    if matches.isEmpty {
                        Text(L10n.text("No cards match this filter."))
                            .hisType(.micro)
                            .foregroundStyle(.secondary)
                            .padding(.vertical, 12)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(minHeight: 220, maxHeight: 340)

            HStack {
                Text(L10n.format("%d selected", selected.count))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                Spacer()
                Button(L10n.text("Close"), action: onDone)
                    .buttonStyle(.hisSecondary)
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("Add Selected")) {
                    for item in selected.sorted(by: { $0.rawValue < $1.rawValue }) { onAdd(item) }
                    selected.removeAll()
                }
                .buttonStyle(.hisProminent)
                .keyboardShortcut(.defaultAction)
                .disabled(selected.isEmpty)
            }
        }
        .padding(20)
        .frame(width: 420)
        .background(HisingenTheme.canvas)
    }

    private func row(_ entry: TabItem) -> some View {
        let isPlaced = placed.contains(entry.id)
        let isHidden = composition.isHidden(entry.id, on: tab)
        return Button {
            if selected.contains(entry.id) { selected.remove(entry.id) } else { selected.insert(entry.id) }
        } label: {
            HStack(spacing: 8) {
                Image(systemName: selected.contains(entry.id) ? "checkmark.square.fill" : "square")
                    .hisType(.body)
                    .foregroundStyle(selected.contains(entry.id) ? AnyShapeStyle(HisingenTheme.accent) : AnyShapeStyle(.tertiary))
                HisSymbol(entry.symbol)
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                    .frame(width: 16)
                VStack(alignment: .leading, spacing: 1) {
                    HStack(spacing: 4) {
                        Text(entry.title)
                            .hisType(.label, weight: .medium)
                        if entry.kind == .header {
                            tag(L10n.text("Header"))
                        }
                        if isPlaced {
                            tag(L10n.text("On this tab"))
                        } else if isHidden {
                            tag(L10n.text("Hidden"))
                        }
                    }
                    Text(entry.detail)
                        .hisType(.caption)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .lineLimit(2)
                }
                Spacer(minLength: 0)
            }
            .padding(.vertical, 2)
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .accessibilityAddTraits(selected.contains(entry.id) ? .isSelected : [])
        .help(entry.detail)
    }

    private func tag(_ text: String) -> some View {
        Text(text)
            .hisType(.micro, weight: .semibold)
            .padding(.horizontal, 4)
            .padding(.vertical, 1)
            .background(Color.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 0))
            .foregroundStyle(.secondary)
    }
}
