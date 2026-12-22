import CoreGraphics
import Foundation

/// Builds one glyph on a 24-unit grid, y down, and hands back a single filled outline.
///
/// Strokes are expanded into outlines and cut-outs are subtracted here, so every renderer (SwiftUI,
/// the menu bar's `NSImage`, the app-icon script) fills one path in one colour.
package struct GlyphPen {
    /// The family's line weight, matched to SF Symbols' light cut so both can share a row.
    package static let line: CGFloat = 1.3

    package private(set) var outline: CGPath = CGMutablePath()

    package init() {}

    /// Ends are cut square. That, and mitred corners where a drawing has them, is what keeps the
    /// family on the panel's square geometry.
    package mutating func stroke(_ path: CGPath, _ width: CGFloat = GlyphPen.line, join: CGLineJoin = .round) {
        add(path.copy(strokingWithWidth: width, lineCap: .butt, lineJoin: join, miterLimit: 6))
    }

    package mutating func solid(_ path: CGPath) { add(path) }

    /// Removes `path`, widened by `margin`, from everything drawn so far.
    package mutating func cut(_ path: CGPath, margin: CGFloat = 0) {
        var hole = path
        if margin > 0 {
            hole = hole.union(path.copy(strokingWithWidth: margin * 2, lineCap: .butt, lineJoin: .miter, miterLimit: 6),
                              using: .winding)
        }
        outline = outline.subtracting(hole, using: .winding)
    }

    /// Keeps only what falls inside `rect`, which is how an end gets a true horizontal or vertical cut.
    package mutating func clip(_ rect: CGRect) {
        outline = outline.intersection(CGPath(rect: rect, transform: nil), using: .winding)
    }

    package mutating func shift(_ x: CGFloat, _ y: CGFloat) { outline = outline.moved(x, y) }

    private mutating func add(_ path: CGPath) {
        outline = outline.isEmpty ? path.normalized(using: .winding) : outline.union(path, using: .winding)
    }
}

/// Path shorthand for the glyph tables.
package enum Draw {
    /// Absolute SVG path data: M, L, H, V, C, Q and Z.
    package static func d(_ data: String) -> CGPath {
        let path = CGMutablePath()
        let scanner = Scanner(string: data)
        scanner.charactersToBeSkipped = CharacterSet(charactersIn: " ,\n")
        var verb: Character = "M"
        func number() -> CGFloat { CGFloat(scanner.scanDouble() ?? 0) }
        func point() -> CGPoint { let x = number(); return CGPoint(x: x, y: number()) }
        while !scanner.isAtEnd {
            if let next = scanner.scanCharacters(from: .letters)?.first { verb = next }
            switch verb {
            case "M": path.move(to: point()); verb = "L"
            case "L": path.addLine(to: point())
            case "H": path.addLine(to: CGPoint(x: number(), y: path.currentPoint.y))
            case "V": path.addLine(to: CGPoint(x: path.currentPoint.x, y: number()))
            case "C": let a = point(), b = point(); path.addCurve(to: point(), control1: a, control2: b)
            case "Q": let a = point(); path.addQuadCurve(to: point(), control: a)
            default: path.closeSubpath()
            }
        }
        return path
    }

    package static func rect(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat, r: CGFloat = 0) -> CGPath {
        CGPath(roundedRect: CGRect(x: x, y: y, width: w, height: h), cornerWidth: r, cornerHeight: r, transform: nil)
    }

    package static func dot(_ x: CGFloat, _ y: CGFloat, _ r: CGFloat) -> CGPath {
        CGPath(ellipseIn: CGRect(x: x - r, y: y - r, width: 2 * r, height: 2 * r), transform: nil)
    }
    /// Degrees clockwise from twelve o'clock.
    package static func arc(_ x: CGFloat, _ y: CGFloat, _ r: CGFloat, _ from: CGFloat, _ to: CGFloat) -> CGPath {
        let path = CGMutablePath()
        path.addArc(center: CGPoint(x: x, y: y), radius: r, startAngle: (from - 90) * .pi / 180,
                    endAngle: (to - 90) * .pi / 180, clockwise: false)
        return path
    }

    package static func polar(_ r: CGFloat, _ degrees: CGFloat) -> CGPoint {
        let a = (degrees - 90) * .pi / 180
        return CGPoint(x: 12 + r * cos(a), y: 12 + r * sin(a))
    }
}

extension CGPath {
    package func moved(_ x: CGFloat, _ y: CGFloat, scale: CGFloat = 1) -> CGPath {
        var t = CGAffineTransform(translationX: x, y: y).scaledBy(x: scale, y: scale)
        return copy(using: &t) ?? self
    }

    package func turned(_ degrees: CGFloat, about x: CGFloat = 12, _ y: CGFloat = 12) -> CGPath {
        var t = CGAffineTransform(translationX: x, y: y).rotated(by: degrees * .pi / 180).translatedBy(x: -x, y: -y)
        return copy(using: &t) ?? self
    }
}
