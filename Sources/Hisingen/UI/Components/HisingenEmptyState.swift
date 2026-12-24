import SwiftUI

/// The shared presentation for an empty data surface.
///
/// Set in the panel's own type, so it follows the reader's text size like the cards around it.
/// Callers own the symbol and copy because an empty search, an unread vehicle reading and a date
/// range with no samples need different explanations and recovery paths.
struct HisingenEmptyState<Actions: View>: View {
    let symbol: String
    let title: String
    let message: String?
    @ViewBuilder let actions: Actions

    init(
        symbol: String,
        title: String,
        message: String? = nil,
        @ViewBuilder actions: () -> Actions
    ) {
        self.symbol = symbol
        self.title = title
        self.message = message
        self.actions = actions()
    }

    var body: some View {
        VStack(spacing: 8) {
            HisSymbol(symbol)
                .hisSymbolSize(26)
                .foregroundStyle(HisingenTheme.inkMuted)
                .accessibilityHidden(true)
            VStack(spacing: 4) {
                Text(title)
                    .hisType(.heading, weight: .semibold)
                    .foregroundStyle(HisingenTheme.ink)
                    .accessibilityAddTraits(.isHeader)
                if let message {
                    Text(message)
                        .hisType(.label)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
            }
            .multilineTextAlignment(.center)
            .fixedSize(horizontal: false, vertical: true)
            actions
                .padding(.top, 4)
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 16)
    }
}

extension HisingenEmptyState where Actions == EmptyView {
    init(symbol: String, title: String, message: String? = nil) {
        self.init(symbol: symbol, title: title, message: message) { EmptyView() }
    }
}
