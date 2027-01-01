import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain

struct ButtonTokenTests {
    @Test(arguments: AppTheme.allCases)
    func buttonRoles(theme: AppTheme) {
        let palette = HisingenTheme.palette(for: theme)
        let primary = palette.primaryButton(enabled: true)
        #expect(primary.fill == palette.accent)
        #expect(primary.label == palette.canvas)
        #expect(primary.border == nil)
        #expect(primary.hover == palette.canvas.opacity(0.14))
        #expect(primary.pressed == palette.canvas.opacity(0.24))

        let secondary = palette.secondaryButton(enabled: true)
        #expect(secondary.label == palette.ink)
        #expect(secondary.border == palette.ink)
        #expect(secondary.fill == palette.canvas)
        #expect(secondary.hover == palette.ink.opacity(0.05))
        #expect(secondary.pressed == palette.ink.opacity(0.10))

        #expect(palette.primaryButton(enabled: true, fill: .red).fill == .red)
        let tinted = palette.secondaryButton(enabled: true, tint: .red)
        #expect(tinted.label == .red)
        #expect(tinted.border == .red)

        let disabled = palette.secondaryButton(enabled: false, tint: .red)
        #expect(disabled.border == palette.hairline)
        for tokens in [disabled, palette.primaryButton(enabled: false, fill: .red)] {
            #expect(tokens.label == palette.inkMuted)
            #expect(tokens.hover == .clear)
            #expect(tokens.pressed == .clear)
        }
    }
}
