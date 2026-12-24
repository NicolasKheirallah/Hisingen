import SwiftUI
@testable import HisingenSupport

/// A short list the reader puts in order, by dragging or with the buttons, and optionally takes
/// items out of.
@MainActor
struct SettingsReorderList<Item: Hashable>: View {
    /// Tells two lists on one page apart, so a row cannot be dropped into the wrong one.
    let id: String
    let items: [Item]
    let title: (Item) -> String
    var onRemove: ((Item) -> Void)?
    let onReorder: ([Item]) -> Void

    @State private var target: Item?

    var body: some View {
        VStack(spacing: 0) {
            ForEach(Array(items.enumerated()), id: \.element) { index, item in row(item, at: index) }
        }
    }

    private func row(_ item: Item, at index: Int) -> some View {
        let name = title(item)
        return HStack(spacing: 8) {
            Image(systemName: "line.3.horizontal")
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
                .help(L10n.text("Drag to reorder"))
                .accessibilityHidden(true)
            Text(name).hisType(.body).foregroundStyle(HisingenTheme.ink)
            Spacer(minLength: 8)
            button("arrow.up", L10n.format("Move %@ up", name)) { move(index, by: -1) }
                .disabled(index == 0).opacity(index == 0 ? 0.25 : 1)
            button("arrow.down", L10n.format("Move %@ down", name)) { move(index, by: 1) }
                .disabled(index == items.count - 1).opacity(index == items.count - 1 ? 0.25 : 1)
            if let onRemove {
                button("xmark", L10n.format("Remove %@", name)) { onRemove(item) }
            }
        }
        .frame(minHeight: 34)
        .overlay(alignment: .bottom) { PanelRule() }
        .overlay(alignment: .top) {
            if target == item { Rectangle().fill(HisingenTheme.ink).frame(height: 2).accessibilityHidden(true) }
        }
        .contentShape(Rectangle())
        .draggable("\(id)|\(index)")
        .dropDestination(for: String.self) { payload, _ in
            guard let parts = payload.first?.split(separator: "|"), parts.count == 2, parts[0] == id,
                  let from = Int(parts[1]), items.indices.contains(from), from != index else { return false }
            var updated = items
            updated.insert(updated.remove(at: from), at: index)
            onReorder(updated)
            return true
        } isTargeted: { target = $0 ? item : (target == item ? nil : target) }
    }

    private func button(_ symbol: String, _ label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .hisType(.label)
                .frame(width: 24, height: 24)
                .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .help(label)
        .accessibilityLabel(label)
    }

    private func move(_ index: Int, by offset: Int) {
        guard items.indices.contains(index + offset) else { return }
        var updated = items
        updated.swapAt(index, index + offset)
        withAnimation(Motion.resolve(Motion.layout)) { onReorder(updated) }
    }
}
