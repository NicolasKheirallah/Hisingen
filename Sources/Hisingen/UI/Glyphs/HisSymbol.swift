import AppKit
import HisingenGlyphs
import SwiftUI

/// An icon by symbol name, drawn in the Hisingen family where the family has it.
///
/// Call sites keep naming SF Symbols. ``HisGlyph/init(symbol:)`` decides which of those names have a
/// Hisingen drawing, so one subject has one icon on every surface, and a name without a drawing
/// falls through to the system symbol. The glyph takes its size from the font around it, like a
/// system symbol, so ``View/hisSymbolSize(_:relativeTo:weight:)`` and ``View/hisType(_:)`` both work.
struct HisSymbol: View {
    let name: String

    init(_ name: String) { self.name = name }

    var body: some View {
        if let glyph = HisGlyph(symbol: name) {
            Image(systemName: "square")
                .hidden()
                .overlay { HisGlyphShape(glyph).fill() }
                .id(glyph)
                .transition(.opacity)
        } else {
            Image(systemName: name)
        }
    }
}

extension HisGlyph {
    /// The glyph as an image, for system menus and the menu bar title, which draw images and ignore
    /// shapes. A template unless `tint` fixes its colour.
    func menuImage(side: CGFloat = 16, tint: NSColor? = nil) -> NSImage {
        let outline = outline.moved(0, 0, scale: side / 24)
        let image = NSImage(size: CGSize(width: side, height: side), flipped: true) { _ in
            guard let context = NSGraphicsContext.current?.cgContext else { return false }
            (tint ?? .black).setFill()
            context.addPath(outline)
            context.fillPath()
            return true
        }
        image.isTemplate = tint == nil
        return image
    }
}

extension Image {
    /// ``HisSymbol`` for a row in a system menu.
    init(menuSymbol name: String) {
        if let glyph = HisGlyph(symbol: name) {
            self.init(nsImage: glyph.menuImage())
        } else {
            self.init(systemName: name)
        }
    }
}

extension Label where Title == Text, Icon == HisSymbol {
    @MainActor init(_ title: String, hisSymbol: String) {
        self.init { Text(title) } icon: { HisSymbol(hisSymbol) }
    }
}
