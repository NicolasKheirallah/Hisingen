import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Keyboard-driven Command Palette (⌘K) for jumping between tabs, switching vehicles,
/// opening Settings or the detached window, and running vehicle actions.
@MainActor
struct CommandPaletteView: View {
    let items: [CommandPaletteItem]
    let onSelect: (CommandPaletteItem) -> Void
    let onDismiss: () -> Void

    @State private var query = ""
    @State private var selectedIndex = 0
    @FocusState private var searchFocused: Bool

    private var filtered: [CommandPaletteItem] {
        CommandPaletteSearch.filter(items, query: query)
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Image(systemName: "magnifyingglass")
                    .foregroundStyle(HisingenTheme.inkMuted)
                TextField(L10n.text("Type a command or vehicle…"), text: $query)
                    .textFieldStyle(.plain)
                    .hisType(.body)
                    .focused($searchFocused)
                    .onSubmit { triggerSelected() }
                if !query.isEmpty {
                    Button {
                        query = ""
                    } label: {
                        Image(systemName: "xmark.circle.fill")
                            .foregroundStyle(HisingenTheme.inkMuted)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(L10n.text("Clear Search"))
                }
                Button("Esc") { onDismiss() }
                    .buttonStyle(.plain)
                    .hisType(.caption, weight: .medium, design: .monospaced)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .padding(.horizontal, 5)
                    .padding(.vertical, 2)
                    .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: 4))
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 10)

            Divider().opacity(HisingenTheme.dividerOpacity)

            if filtered.isEmpty {
                Text(L10n.text("No matching commands"))
                    .hisType(.caption)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .frame(maxWidth: .infinity, minHeight: 72)
            } else {
                ScrollView {
                    LazyVStack(spacing: 2) {
                        ForEach(Array(filtered.enumerated()), id: \.element.id) { index, item in
                            Button {
                                onSelect(item)
                            } label: {
                                HStack(spacing: 8) {
                                    Image(systemName: item.symbol)
                                        .frame(width: 16)
                                        .foregroundStyle(index == selectedIndex ? HisingenTheme.accent : HisingenTheme.inkMuted)
                                    VStack(alignment: .leading, spacing: 1) {
                                        Text(item.title)
                                            .hisType(.body, weight: .medium)
                                            .foregroundStyle(HisingenTheme.ink)
                                        if let subtitle = item.subtitle, !subtitle.isEmpty {
                                            Text(subtitle)
                                                .hisType(.caption)
                                                .foregroundStyle(HisingenTheme.inkMuted)
                                        }
                                    }
                                    Spacer()
                                    if let hint = item.shortcutHint, !hint.isEmpty {
                                        Text(hint)
                                            .hisType(.caption, weight: .medium, design: .monospaced)
                                            .foregroundStyle(HisingenTheme.inkMuted)
                                    }
                                }
                                .padding(.horizontal, 10)
                                .padding(.vertical, 6)
                                .background(
                                    index == selectedIndex ? HisingenTheme.accent.opacity(0.14) : Color.clear,
                                    in: RoundedRectangle(cornerRadius: 6)
                                )
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(6)
                }
                .frame(maxHeight: 280)
            }
        }
        .background(HisingenTheme.popoverSurface.clipShape(RoundedRectangle(cornerRadius: 10)))
        .overlay(
            RoundedRectangle(cornerRadius: 10)
                .stroke(HisingenTheme.hairline, lineWidth: 1)
        )
        .shadow(color: HisingenTheme.shadowTint(0.22), radius: 16, y: 8)
        .onAppear {
            selectedIndex = 0
            searchFocused = true
        }
        .onChange(of: query) { _, _ in
            selectedIndex = 0
        }
        .onKeyPress(.upArrow) {
            guard !filtered.isEmpty else { return .ignored }
            selectedIndex = (selectedIndex - 1 + filtered.count) % filtered.count
            return .handled
        }
        .onKeyPress(.downArrow) {
            guard !filtered.isEmpty else { return .ignored }
            selectedIndex = (selectedIndex + 1) % filtered.count
            return .handled
        }
        .onKeyPress(.escape) {
            onDismiss()
            return .handled
        }
    }

    private func triggerSelected() {
        guard filtered.indices.contains(selectedIndex) else { return }
        onSelect(filtered[selectedIndex])
    }
}
