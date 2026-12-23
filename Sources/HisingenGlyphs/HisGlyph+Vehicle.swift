import CoreGraphics
import Foundation

/// The car itself, its parts and its controls.
extension HisGlyph {
    // MARK: Shared drawings

    static var planBody: CGPath { Draw.d("M6.9 6.2 C7 3.2 8.8 2 12 2 C15.2 2 17 3.2 17.1 6.2 V19.4 C17 21.4 16.2 22 14.4 22 H9.6 C7.8 22 7 21.4 6.9 19.4 Z") }
    static var screen: CGPath { Draw.d("M8.6 10.2 Q12 8 15.4 10.2") }
    static var bolt: CGPath { Draw.d("M14 1.8 L5 13.6 H10.9 L9.4 22.2 L19 9.8 H12.7 Z") }
    static var drop: CGPath { Draw.d("M12 3 C15 7.4 17.4 10.6 17.4 14.4 C17.4 17.8 15 20.2 12 20.2 C9 20.2 6.6 17.8 6.6 14.4 C6.6 10.6 9 7.4 12 3 Z") }
    static func wave(_ x: CGFloat, _ top: CGFloat, _ bottom: CGFloat, _ a: CGFloat) -> CGPath {
        let h = (bottom - top) / 2, m = top + h, k = a * 1.75
        return Draw.d("M\(x) \(bottom) C\(x - k) \(bottom - h * 0.36) \(x - k) \(m + h * 0.36) \(x) \(m) C\(x + k) \(m - h * 0.36) \(x + k) \(top + h * 0.36) \(x) \(top)")
    }

    static func blade(_ turn: CGFloat) -> CGPath {
        let p = CGMutablePath()
        let q = { (r: CGFloat, a: CGFloat) in Draw.polar(r, a + turn) }
        p.move(to: q(3.1, -30))
        p.addCurve(to: q(10.2, 2), control1: q(5.6, -36), control2: q(8.4, -20))
        p.addArc(center: .init(x: 12, y: 12), radius: 10.2, startAngle: (2 + turn - 90) * .pi / 180, endAngle: (50 + turn - 90) * .pi / 180, clockwise: false)
        p.addCurve(to: q(3.1, 30), control1: q(8, 26), control2: q(5.2, 22))
        p.addArc(center: .init(x: 12, y: 12), radius: 3.1, startAngle: (30 + turn - 90) * .pi / 180, endAngle: (-30 + turn - 90) * .pi / 180, clockwise: true)
        p.closeSubpath()
        return p
    }

    static let sideCar = Roofline(x: 0.9, y: 7.4, length: 22.2, stroke: GlyphPen.line)
    private func above(_ pen: inout GlyphPen, mirrors: (Bool, Bool) = (true, true)) {
        pen.stroke(Self.planBody)
        pen.stroke(Self.screen)
        if mirrors.0 { pen.solid(Draw.rect(4.4, 7.7, 2.6, 1.3)) }
        if mirrors.1 { pen.solid(Draw.rect(17, 7.7, 2.6, 1.3)) }
    }

    private func shutDoor(_ pen: inout GlyphPen, left: Bool, front: Bool) {
        above(&pen, mirrors: (!(left && front), !(!left && front)))
        let slab = Draw.rect((left ? 6.9 : 17.1) - 1.3, front ? 9 : 14.4, 2.6, 4.6)
        pen.cut(slab, margin: 0.9)
        pen.solid(slab)
    }

    private func door(_ pen: inout GlyphPen, left: Bool, front: Bool) {
        above(&pen, mirrors: (!(left && front), !(!left && front)))
        let y: CGFloat = front ? 9 : 14.4, x: CGFloat = left ? 6.9 : 17.1, d: CGFloat = left ? -1 : 1
        pen.cut(Draw.rect(x - 1, y, 2, 4.8))
        // Hinged at the leading edge, trailing edge out, as a real door opens.
        let slab = Draw.rect(-0.95, 0, 1.9, 6.2)
        var t = CGAffineTransform(translationX: x + d * 0.95, y: y + 0.55).rotated(by: -d * 56 * .pi / 180)
        pen.solid(slab.copy(using: &t) ?? slab)
    }

    private func window(_ pen: inout GlyphPen, left: Bool, front: Bool) {
        above(&pen)
        pen.solid(Draw.rect(left ? 8.65 : 12.55, front ? 12 : 16.7, 2.8, front ? 3.6 : 3.5))
    }

    private func lid(_ pen: inout GlyphPen, left: Bool, _ mark: CGPath, _ scale: CGFloat, _ centre: CGPoint) {
        above(&pen)
        pen.cut(Draw.rect(left ? 5.9 : 16.1, 12.6, 2, 6.8))
        pen.solid(mark.moved((left ? 3.9 : 20.2) - centre.x * scale, 16 - centre.y * scale, scale: scale))
    }

    private func orbit(_ pen: inout GlyphPen, _ angle: CGFloat?) {
        if let angle {
            pen.stroke(Draw.arc(12, 12, 9.9, angle + 32, angle + 328), 1.1)
            pen.stroke(Draw.arc(12, 12, 9.7, angle - 25, angle + 25), 3)
        } else {
            for i in 0..<4 { pen.stroke(Draw.d("M2.65 7 V2.65 H7").turned(CGFloat(i) * 90), join: .miter) }
        }
        pen.solid(Draw.d("M9.1 8.6 C9.1 7 10.2 6.2 12 6.2 C13.8 6.2 14.9 7 14.9 8.6 V16.4 C14.9 17.4 14.4 17.8 13.5 17.8 H10.5 C9.6 17.8 9.1 17.4 9.1 16.4 Z"))
        pen.cut(Draw.d("M10 10.9 Q12 9.6 14 10.9").copy(strokingWithWidth: 1.2, lineCap: .butt, lineJoin: .miter, miterLimit: 4))
    }

    /// Returns `false` for a glyph that belongs to ``drawSubject(_:)``.
    func drawVehicle(_ pen: inout GlyphPen) -> Bool {
        switch self {
        case .now:
            pen.solid(Roofline(x: 0.9, y: 7, length: 22.2, stroke: 1.7).roof())
            pen.solid(Draw.rect(0.9, 15.3, 22.2, 1.7))
        case .car: pen.solid(Self.sideCar.car(ground: 17.4, wheel: 2.2))
        case .plan:
            pen.stroke(Draw.rect(2.65, 4.65, 18.7, 16.7), join: .miter)
            pen.stroke(Draw.d("M2.65 9.4 H21.35"))
            pen.solid(Draw.rect(6.6, 1.8, 1.5, 4.6))
            pen.solid(Draw.rect(15.9, 1.8, 1.5, 4.6))
            pen.solid(Draw.rect(7.6, 12.6, 11.4, 4.6))
        case .log:
            pen.stroke(Draw.d("M2 20.4 H22"))
            for (x, y) in [(3.2, 13.4), (8, 8.6), (12.8, 11), (17.6, 3.6)] { pen.solid(Draw.rect(x, y, 3.2, 18 - y)) }
        case .settings:
            pen.stroke(Draw.d("M2 7.6 H22 M2 16.4 H22"))
            let a = Draw.rect(13.6, 4.4, 3.4, 6.4), b = Draw.rect(7, 13.2, 3.4, 6.4)
            pen.cut(a, margin: 1.2)
            pen.cut(b, margin: 1.2)
            pen.solid(a)
            pen.solid(b)
        case .lock, .unlock:
            pen.solid(Draw.rect(4.8, 10.8, 14.4, 10.8))
            pen.stroke(self == .lock ? Draw.d("M7.9 11 V7.2 C7.9 1.75 16.1 1.75 16.1 7.2 V11") : Draw.d("M7.9 11 V5.6 C7.9 0.15 16.1 0.15 16.1 5.6 V6.9"), 1.5)
            pen.cut(Draw.rect(11.3, 14.4, 1.4, 3.6))
        case .climate:
            for i in 0..<4 { pen.solid(Self.blade(CGFloat(i) * 90)) }
            pen.solid(Draw.dot(12, 12, 1.7))
        case .charge: pen.solid(Self.bolt)
        case .chargeLimit:
            pen.stroke(Draw.rect(1.7, 7.65, 18.4, 8.7), join: .miter)
            pen.solid(Draw.rect(21.3, 10.1, 1.3, 3.8))
            pen.solid(Draw.rect(3.6, 9.55, 10.8, 4.9))
            pen.solid(Draw.rect(13.6, 2.6, 1.6, 3.4))
            pen.solid(Draw.rect(13.6, 18, 1.6, 3.4))
        case .currentLimit:
            pen.solid(Draw.rect(2, 3.4, 20, 2.2))
            pen.stroke(Draw.d("M2.3 15 C5 6.4 9.3 6.4 12 15 C14.7 23.6 19 23.6 21.7 15"))
        case .airCleaning:
            pen.solid(Draw.rect(10.8, 2.6, 2.8, 18.8))
            for (x, y) in [(3.6, 6.2), (7, 12), (3.6, 17.8)] { pen.solid(Draw.dot(x, y, 1.5)) }
            for y in [6.2, 12, 17.8] { pen.stroke(Draw.d("M16.2 \(y) H22")) }
        case .windows, .windowsVent, .windowsClosed:
            pen.stroke(Draw.d("M21.8 21 V12.8 C18.4 7 14.6 3 10 3 H2.2 V21 Z"), join: .miter)
            pen.stroke(Draw.d("M2.2 15.4 H21.8"))
            let glass = Draw.d("M19.9 13.5 V13.2 C17 8.2 13.8 4.9 10 4.9 H4.1 V13.5 Z")
            let top: CGFloat = self == .windowsClosed ? 0 : (self == .windowsVent ? 7.2 : 10.6)
            pen.solid(glass.intersection(Draw.rect(0, top, 24, 24)))
        case .locate:
            pen.stroke(Draw.d("M6.4 11.4 L8.2 7.4 H15.8 L17.6 11.4"), join: .miter)
            pen.stroke(Draw.d("M5 18.2 V13.6 Q5 11.4 7.2 11.4 H16.8 Q19 11.4 19 13.6 V18.2 Z"), join: .miter)
            for x in [6.8, 14.0] { pen.solid(Draw.rect(x, 13.6, 3.2, 1.8)) }
            for x in [5.4, 15.8] { pen.solid(Draw.rect(x, 18.4, 2.8, 2)) }
            pen.stroke(Draw.d("M4.2 8.6 L2 6.2 M2.9 11.4 L0.2 10.4 M19.8 8.6 L22 6.2 M21.1 11.4 L23.8 10.4"))
            pen.shift(0, -1)
        case .horn:
            pen.solid(Draw.d("M4.2 10.2 H7.4 C11 10.2 13 7.8 13.8 4.2 H15.6 V19.8 H13.8 C13 16.2 11 13.8 7.4 13.8 H4.2 Z"))
            pen.solid(Draw.rect(1.6, 8.4, 1.6, 7.2))
            pen.stroke(Draw.d("M18 7.9 L22 6.2 M18.2 12 H22.6 M18 16.1 L22 17.8"))
        case .lights:
            pen.solid(Draw.d("M12.4 4 C25 4 25 20 12.4 20 Z"))
            pen.stroke(Draw.d("M2 5.4 H9.8 M2 12 H9.8 M2 18.6 H9.8"))
        case .tailgate, .tailgateOpen:
            let car = self == .tailgate ? Self.sideCar : Roofline(x: 0.9, y: 9.4, length: 22.2, stroke: GlyphPen.line)
            pen.solid(car.car(ground: car.y + 10, wheel: 2.2))
            pen.cut(Draw.rect(0, 0, car.hinge.x + 0.9, car.y + 5.3))
            let lid = car.tailgate(depth: 2.1)
            pen.solid(self == .tailgate ? lid : lid.turned(42, about: car.hinge.x, car.hinge.y))
        case .doorFrontLeft: door(&pen, left: true, front: true)
        case .doorFrontRight: door(&pen, left: false, front: true)
        case .doorRearLeft: door(&pen, left: true, front: false)
        case .doorRearRight: door(&pen, left: false, front: false)
        case .doorFrontLeftShut: shutDoor(&pen, left: true, front: true)
        case .doorFrontRightShut: shutDoor(&pen, left: false, front: true)
        case .doorRearLeftShut: shutDoor(&pen, left: true, front: false)
        case .doorRearRightShut: shutDoor(&pen, left: false, front: false)
        case .windowFrontLeft: window(&pen, left: true, front: true)
        case .windowFrontRight: window(&pen, left: false, front: true)
        case .windowRearLeft: window(&pen, left: true, front: false)
        case .windowRearRight: window(&pen, left: false, front: false)
        case .hood:
            above(&pen)
            pen.solid(Self.planBody.intersection(Draw.rect(0, 0, 24, 7.6)))
        case .trunk:
            above(&pen)
            pen.solid(Self.planBody.intersection(Draw.rect(0, 17.4, 24, 7)))
        case .sunroof:
            above(&pen)
            pen.solid(Draw.rect(9, 11.8, 6, 5.6))
        case .chargeLid: lid(&pen, left: true, Self.bolt, 0.42, .init(x: 12, y: 12))
        case .fuelFlap: lid(&pen, left: false, Self.drop, 0.42, .init(x: 12, y: 11.6))
        case .viewFront: orbit(&pen, 0)
        case .viewFrontQuarter: orbit(&pen, 45)
        case .viewSide: orbit(&pen, 90)
        case .viewRearQuarter: orbit(&pen, 135)
        case .viewRear: orbit(&pen, 180)
        case .viewTop: orbit(&pen, nil)
        case .tyre:
            pen.stroke(Draw.dot(12, 12, 8.7), 2.6)
            for i in 0..<5 { pen.stroke(Draw.d("M12 9.4 V4.4").turned(CGFloat(i) * 72), 1.5) }
            pen.solid(Draw.dot(12, 12, 1.5))
        case .wallbox:
            pen.stroke(Draw.rect(2.6, 2.6, 11.4, 15), join: .miter)
            pen.solid(Self.bolt.moved(8.3 - 12 * 0.5, 10.1 - 12 * 0.5, scale: 0.5))
            pen.stroke(Draw.d("M8.3 17.6 V21.2 H19.6 V11"), join: .miter)
            pen.solid(Draw.rect(17.4, 5.6, 4.4, 6))
        case .plug:
            pen.stroke(Draw.d("M8.8 7 V1.8 M15.2 7 V1.8"), 1.5)
            pen.solid(Draw.d("M5 7 H19 V9.8 C19 13.7 15.9 16.8 12 16.8 C8.1 16.8 5 13.7 5 9.8 Z"))
            pen.stroke(Draw.d("M12 16 V22.2"), 1.5)
        case .maxHeat:
            pen.stroke(Draw.d("M4.2 14.6 H2.4 L5.6 4 Q12 2.4 18.4 4 L21.6 14.6 H19.8"), join: .miter)
            for x in [7.6, 12, 16.4] { pen.stroke(Self.wave(x, 8, 21.4, 1.2), 1.5) }
        case .range:
            pen.solid(Draw.dot(4.4, 18.2, 2.7))
            pen.stroke(Draw.dot(19.2, 5.8, 2.1))
            pen.stroke(Draw.d("M8.4 18.2 H9.6 C15.4 18.2 8.4 5.8 14.2 5.8 H15.2"))
        default: return false
        }
        return true
    }
}
