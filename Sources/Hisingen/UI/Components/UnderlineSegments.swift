import SwiftUI
@testable import HisingenSupport

/// A single-choice filter drawn as polestar.com draws its sub-navigation: plain labels on a
/// hairline, the chosen one in ink with a 2pt underline. Each option is a button with the
/// selected trait, so VoiceOver reads it as the same choice the segmented control offered.
struct UnderlineSegments<Value: Hashable>: View {
    let options: [(value: Value, title: String)]
    @Binding var selection: Value
    let accessibilityLabel: String

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Namespace private var underline

    var body: some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 20) {
                ForEach(options, id: \.value) { option in
                    segment(option)
                }
            }
            .fixedSize(horizontal: true, vertical: false)
            HStack(spacing: 12) {
                if let current = options.first(where: { $0.value == selection }) {
                    Text(current.title)
                        .hisType(.subhead, weight: .semibold)
                        .fixedSize(horizontal: false, vertical: true)
                        .accessibilityAddTraits(.isSelected)
                }
                Spacer(minLength: 0)
                Menu {
                    ForEach(options, id: \.value) { option in
                        Button {
                            select(option.value)
                        } label: {
                            if option.value == selection {
                                Label(option.title, systemImage: "checkmark")
                            } else {
                                Text(option.title)
                            }
                        }
                        .accessibilityAddTraits(option.value == selection ? .isSelected : [])
                    }
                } label: {
                    Text(L10n.text("More"))
                        .hisType(.subhead)
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .accessibilityLabel(accessibilityLabel)
                .accessibilityValue(options.first { $0.value == selection }?.title ?? "")
            }
            .frame(minHeight: 32)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(alignment: .bottom) { PanelRule() }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(accessibilityLabel)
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
