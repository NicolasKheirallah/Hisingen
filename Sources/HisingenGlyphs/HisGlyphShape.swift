import SwiftUI

/// A glyph as a shape, centred on `rect` and slightly larger than it: the 24-unit grid carries its
/// own margin, and the overhang brings the drawing up to the optical size of the system symbols
/// that share its rows.
package struct HisGlyphShape: Shape {
    package let glyph: HisGlyph
    private static let optical: CGFloat = 1.16

    package init(_ glyph: HisGlyph) { self.glyph = glyph }

    package func path(in rect: CGRect) -> Path {
        let side = min(rect.width, rect.height) * Self.optical, unit = side / 24
        return Path(glyph.outline).applying(CGAffineTransform(
            translationX: rect.midX - side / 2, y: rect.midY - side / 2).scaledBy(x: unit, y: unit))
    }
}
