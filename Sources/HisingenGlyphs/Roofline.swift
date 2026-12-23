import CoreGraphics

/// The signature: one fastback roof, tail at the left and nose at the right, as in the app's car renders.
///
/// Every place the brand draws a car takes the roof from here, so the app icon, the menu bar and the
/// side-view glyphs stay the same car. The curve is in fractions of the car's length.
package struct Roofline: Sendable {
    /// Left edge, top edge and overall length of the finished drawing.
    let x: CGFloat, y: CGFloat, length: CGFloat
    let stroke: CGFloat

    package init(x: CGFloat, y: CGFloat, length: CGFloat, stroke: CGFloat) {
        self.x = x
        self.y = y
        self.length = length
        self.stroke = stroke
    }

    private func at(_ u: CGFloat, _ v: CGFloat) -> CGPoint {
        CGPoint(x: x + u * length, y: y + stroke / 2 + v * length)
    }

    /// Tail to the foot of the windscreen, on the roof's centreline.
    private func cabin(from start: CGPoint? = nil) -> CGMutablePath {
        let path = CGMutablePath()
        path.move(to: start ?? at(-0.05, 0.142))
        if start != nil { path.addLine(to: CGPoint(x: path.currentPoint.x, y: at(0, 0.112).y)) }
        path.addCurve(to: at(0.404, 0), control1: at(0.13, 0.034), control2: at(0.27, 0))
        path.addCurve(to: at(0.745, 0.132), control1: at(0.56, 0), control2: at(0.64, 0.07))
        return path
    }

    /// The roof alone, running out at both ends with the same vertical cut.
    package func roof() -> CGPath {
        let path = cabin()
        path.addCurve(to: at(1.04, 0.232), control1: at(0.83, 0.15), control2: at(0.93, 0.178))
        var pen = GlyphPen()
        pen.stroke(path, stroke, join: .miter)
        pen.clip(CGRect(x: x, y: y - stroke, width: length, height: length))
        return pen.outline
    }

    /// The whole car: the same roof over a closed tail and nose, on two wheels standing on `ground`.
    package func car(ground: CGFloat, wheel: CGFloat, sill: Bool = true) -> CGPath {
        let axle = ground - wheel, left = x + length * 0.2, right = x + length * 0.8
        let tail = x + stroke / 2, nose = x + length - stroke / 2, leg = axle + stroke / 2
        let path = cabin(from: CGPoint(x: tail, y: leg))
        path.addCurve(to: CGPoint(x: nose, y: at(0, 0.225).y), control1: at(0.83, 0.148), control2: at(0.92, 0.168))
        path.addLine(to: CGPoint(x: nose, y: leg))
        var pen = GlyphPen()
        pen.stroke(path, stroke, join: .miter)
        let gap = wheel + 0.95
        if sill { pen.stroke(Draw.d("M\(left + gap) \(axle) H\(right - gap)"), stroke) }
        for centre in [left, right] { pen.stroke(Draw.dot(centre, axle, wheel - stroke / 2), stroke) }
        return pen.outline
    }

    /// The section of roof the tailgate takes, `depth` thick and square at both ends.
    func tailgate(depth: CGFloat) -> CGPath {
        var pen = GlyphPen()
        pen.stroke(cabin(), depth)
        pen.clip(CGRect(x: x, y: y - depth, width: length * 0.36, height: length))
        return pen.outline
    }
    var hinge: CGPoint { at(0.36, 0) }
}
