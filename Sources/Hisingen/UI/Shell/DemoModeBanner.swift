import SwiftUI
@testable import HisingenSupport

/// Says that every figure on screen is sample data, and offers the way out.
struct DemoModeBanner: View {
    let onExit: () -> Void

    var body: some View {
        HStack(spacing: 10) {
            Text(L10n.text("Demo mode: sample data, not your car."))
                .hisType(.label)
                .foregroundStyle(HisingenTheme.ink)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 6)
            Button(L10n.text("Exit demo"), action: onExit)
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .help(L10n.text("Hisingen restarts and removes the sample data."))
        }
        .padding(.horizontal, HisingenTheme.cardPadding)
        .padding(.vertical, 8)
        .overlay(alignment: .bottom) { PanelRule() }
    }
}
