import SwiftUI
@testable import HisingenSupport

/// A group of cards the reader looks up rather than checks, folded to one row on a long page. The
/// row names what is inside, so nothing has to be opened to find out.
struct ReferenceSection<Content: View>: View {
    let title: String
    let contents: [String]
    @Binding var isExpanded: Bool
    @ViewBuilder let content: () -> Content

    private var summary: String? {
        contents == [title] || contents.isEmpty ? nil : contents.joined(separator: ", ")
    }

    var body: some View {
        DisclosureGroup(isExpanded: $isExpanded) {
            VStack(spacing: HisingenTheme.sectionSpacing) { content() }
                .padding(.top, 8)
                // The cards inside bring their own padding.
                .padding(.horizontal, -HisingenTheme.cardPadding)
        } label: {
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                    .hisType(.heading, weight: .semibold)
                    .foregroundStyle(HisingenTheme.ink)
                if let summary {
                    Text(summary)
                        .hisType(.label)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .multilineTextAlignment(.leading)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .padding(.vertical, 6)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .padding(.horizontal, HisingenTheme.cardPadding)
    }
}

/// An icon-only button's drawing in a page header: one size and one baseline for all of them.
struct HeaderIcon: View {
    let symbol: String

    var body: some View {
        Image(systemName: symbol)
            .hisSymbolSize(14)
            .foregroundStyle(HisingenTheme.ink)
            .frame(width: 28, height: 32)
            .contentShape(Rectangle())
    }
}
