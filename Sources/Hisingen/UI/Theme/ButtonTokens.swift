import SwiftUI

struct ButtonTokens {
    let label: Color
    let fill: Color
    let border: Color?
    let hover: Color
    let pressed: Color
}

extension Palette {
    func primaryButton(enabled: Bool, fill: Color? = nil) -> ButtonTokens {
        ButtonTokens(
            label: enabled ? canvas : inkMuted,
            fill: enabled ? (fill ?? accent) : chipFill,
            border: nil,
            hover: enabled ? canvas.opacity(0.14) : .clear,
            pressed: enabled ? canvas.opacity(0.24) : .clear
        )
    }

    func secondaryButton(enabled: Bool, tint: Color? = nil) -> ButtonTokens {
        let foreground = tint ?? ink
        return ButtonTokens(
            label: enabled ? foreground : inkMuted,
            fill: canvas,
            border: enabled ? foreground : hairline,
            hover: enabled ? ink.opacity(0.05) : .clear,
            pressed: enabled ? ink.opacity(0.10) : .clear
        )
    }
}
