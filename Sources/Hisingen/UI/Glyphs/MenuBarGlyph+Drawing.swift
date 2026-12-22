import CoreGraphics
import HisingenGlyphs

/// How each menu-bar state is drawn, on a 22 by 16 point canvas, y down.
///
/// The roofline and the charge line never move. At rest the car is closed and standing on its
/// wheels; when it has something to say, the wheels give way to one solid mark under the roof.
extension MenuBarGlyph {
    static let canvas = CGSize(width: 22, height: 16)

    /// The charge line, on whole points so its edges stay sharp on a 1x display.
    static let chargeLine = CGRect(x: 0.5, y: 14, width: 21, height: 2)
    static let trackAlpha: CGFloat = 0.32

    /// The filled part of the charge line. Empty while offline: a level nobody can confirm is not drawn.
    func filledLine(level: Double?) -> CGRect {
        guard self != .offline, let level else { return .zero }
        var line = Self.chargeLine
        line.size.width *= CGFloat(min(max(level, 0), 100) / 100)
        return line
    }

    /// Everything above the charge line.
    var outline: CGPath {
        let roofline = Roofline(x: 0.5, y: 0.8, length: 21, stroke: 1.5)
        var pen = GlyphPen()
        switch self {
        case .normal, .offline: pen.solid(roofline.car(ground: 12, wheel: 2.15, sill: self == .normal))
        default: pen.solid(roofline.roof())
        }
        switch self {
        case .normal: break
        case .charging: pen.solid(Self.mark(.charge, scale: 0.46, y: 8.2))
        case .pluggedIn: pen.solid(Self.mark(.plug, scale: 0.44, y: 8.3))
        case .climateActive: pen.solid(Self.mark(.climate, scale: 0.41, y: 8.1))
        case .fullyCharged: pen.stroke(Draw.d("M6.7 8 L9.4 10.7 L13.8 5.6"), 1.8, join: .miter)
        case .warning:
            pen.solid(Draw.rect(9.7, 4, 1.8, 5))
            pen.solid(Draw.rect(9.7, 10.4, 1.8, 1.8))
        case .offline:
            let slash = Draw.d("M4.6 0.2 L14.6 13").copy(strokingWithWidth: 1.5, lineCap: .butt, lineJoin: .miter, miterLimit: 4)
            pen.cut(slash, margin: 1.1)
            pen.solid(slash)
            pen.clip(CGRect(origin: .zero, size: Self.canvas))
        }
        return pen.outline
    }

    /// A glyph from the main family, scaled and centred under the highest part of the roof.
    private static func mark(_ glyph: HisGlyph, scale: CGFloat, y: CGFloat) -> CGPath {
        glyph.outline.moved(10.6 - 12 * scale, y - 12 * scale, scale: scale)
    }
}
