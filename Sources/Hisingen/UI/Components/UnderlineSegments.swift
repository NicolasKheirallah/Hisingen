import SwiftUI
@testable import HisingenSupport

/// A single-choice filter drawn as polestar.com draws its sub-navigation: plain labels on a
/// hairline, the chosen one in ink with a 2pt underline. When they do not all fit, as many as fit
/// stay on the row and the rest go under More. Each option is a button with the
/// selected trait, so VoiceOver reads it as the same choice the segmented control offered.
struct UnderlineSegments<Value: Hashable>: View {
    let options: [(value: Value, title: String)]
    @Binding var selection: Value
    let accessibilityLabel: String

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Namespace private var underline

    var body: some View {
        ViewThatFits(in: .horizontal) {
            row(options.map(\.value), overflow: [])
                .fixedSize(horizontal: true, vertical: false)
            ForEach(Array((1..<max(options.count, 2)).reversed()), id: \.self) { count in
                let split = Self.split(options.map(\.value), selection: selection, showing: count)
                row(split.shown, overflow: split.overflow)
                    .fixedSize(horizontal: count > 1, vertical: false)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(alignment: .bottom) { PanelRule() }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(accessibilityLabel)
    }

    /// The options a narrow row draws and the ones it puts under More, in their given order. The
    /// chosen option is always drawn, so it takes the last place when it would have been left out.
    static func split(_ values: [Value], selection: Value, showing count: Int) -> (shown: [Value], overflow: [Value]) {
        var shown = Array(values.prefix(count))
        if values.contains(selection), !shown.contains(selection), !shown.isEmpty {
            shown[shown.count - 1] = selection
        }
        return (shown, values.filter { !shown.contains($0) })
    }

    private func row(_ shown: [Value], overflow: [Value]) -> some View {
        HStack(spacing: 20) {
            ForEach(options.filter { shown.contains($0.value) }, id: \.value) { segment($0) }
            if !overflow.isEmpty {
                Menu {
                    ForEach(options.filter { overflow.contains($0.value) }, id: \.value) { option in
                        Button(option.title) { select(option.value) }
                    }
                } label: {
                    HStack(spacing: 4) {
                        Text(L10n.text("More")).hisType(.subhead)
                        Image(systemName: "chevron.down").hisType(.micro)
                    }
                    .foregroundStyle(HisingenTheme.inkMuted)
                }
                .menuStyle(.button)
                .buttonStyle(.pressable)
                .menuIndicator(.hidden)
                .fixedSize()
                .frame(minHeight: 32)
                .accessibilityLabel(L10n.format("%@ · %@", accessibilityLabel, L10n.text("More")))
            }
        }
    }

    private func select(_ value: Value) {
        withAnimation(reduceMotion ? nil : Motion.selection) { selection = value }
    }

    private func segment(_ option: (value: Value, title: String)) -> some View {
        let selected = option.value == selection
        return Button {
            select(option.value)
        } label: {
            Text(option.title)
                .hisType(.subhead)
                .lineLimit(1)
                .foregroundStyle(selected ? HisingenTheme.ink : HisingenTheme.inkMuted)
                .frame(minHeight: 32)
                .overlay(alignment: .bottom) {
                    if selected {
                        Rectangle()
                            .fill(HisingenTheme.ink)
                            .frame(height: 2)
                            .matchedGeometryEffect(id: "segment", in: underline)
                    }
                }
                .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}
