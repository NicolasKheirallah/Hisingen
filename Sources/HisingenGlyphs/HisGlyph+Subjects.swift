import CoreGraphics
import Foundation

/// The subjects of the cards: energy, places, time, records and upkeep.
extension HisGlyph {
    static var pin: CGPath { Draw.d("M12 22 C7.6 16.6 4.9 13 4.9 9.2 C4.9 5 8 2 12 2 C16 2 19.1 5 19.1 9.2 C19.1 13 16.4 16.6 12 22 Z") }
    static var shield: CGPath { Draw.d("M12 2.2 L20 4.8 V11.4 C20 16.4 16.8 19.8 12 21.8 C7.2 19.8 4 16.4 4 11.4 V4.8 Z") }
    private func calendarFrame(_ pen: inout GlyphPen) {
        pen.stroke(Draw.rect(2.65, 4.65, 18.7, 16.7), join: .miter)
        pen.stroke(Draw.d("M2.65 9.4 H21.35"))
        pen.solid(Draw.rect(6.6, 1.8, 1.5, 4.6))
        pen.solid(Draw.rect(15.9, 1.8, 1.5, 4.6))
    }

    private func pump(_ pen: inout GlyphPen) {
        pen.stroke(Draw.d("M4.2 20.6 V2.9 H13.8 V20.6"), join: .miter)
        pen.stroke(Draw.d("M2 20.6 H16"), 1.6)
        pen.solid(Draw.rect(6.1, 4.9, 5.8, 5))
        pen.stroke(Draw.d("M13.8 12 H16.4 V17 C16.4 19.6 20.6 19.6 20.6 17 V8.2 L17 4.4"), join: .miter)
    }

    private func gauge(_ pen: inout GlyphPen, _ needle: CGFloat) {
        pen.stroke(Draw.arc(12, 14.7, 9.6, -118, 118))
        pen.solid(Draw.d("M10.7 14.7 L11.5 7.1 H12.5 L13.3 14.7 Z").turned(needle, about: 12, 14.7))
        pen.solid(Draw.dot(12, 14.7, 2.1))
    }

    func drawSubject(_ pen: inout GlyphPen) {
        switch self {
        case .battery:
            pen.stroke(Draw.rect(1.7, 6.65, 18.4, 10.7), join: .miter)
            pen.solid(Draw.rect(21.3, 9.8, 1.3, 4.4))
            pen.solid(Draw.rect(3.6, 8.55, 11.4, 6.9))
        case .diagnostics:
            pen.stroke(Draw.rect(1.7, 6.65, 18.4, 10.7), join: .miter)
            pen.solid(Draw.rect(21.3, 9.8, 1.3, 4.4))
            pen.stroke(Draw.d("M3.8 12 H7.4 L9.4 8.7 L12.2 15.3 L14.2 12 H18"), 1.5, join: .miter)
        case .fuel: pump(&pen)
        case .fillUp:
            pen.solid(Self.drop.moved(-3.3, 1.2, scale: 0.98))
            pen.stroke(Draw.d("M18.7 2.6 V9.8 M15.1 6.2 H22.3"), 1.5)
        case .engine:
            pen.stroke(Draw.d("M6.2 8.2 H9 L10.8 6.4 H15.4 V9 H17.6 V11.6 H19.6 V9.4 H22 V18 H19.6 V15.8 H17.6 L15.2 19.4 H8.8 L6.2 16.6 Z"), join: .miter)
            pen.stroke(Draw.d("M9 3.4 H15.6 M12.3 3.4 V6.4 M2.4 8.8 V16.2 M2.4 12.5 H6.2"))
            pen.solid(Draw.rect(9, 10.4, 5.4, 4.6))
        case .fluids:
            pen.stroke(Self.drop)
            pen.solid(Self.drop.moved(12 - 12 * 0.66, 12.4 - 12 * 0.66 + 0.4, scale: 0.66).intersection(Draw.rect(0, 13.2, 24, 12)))
        case .readiness:
            for y in [5.2, 12, 18.8] { pen.stroke(Draw.d("M11 \(y) H22")) }
            pen.stroke(Draw.d("M2 5.2 L4.4 7.4 L8.2 2.8 M2 12 L4.4 14.2 L8.2 9.6"), 1.5, join: .miter)
            pen.solid(Draw.rect(3.6, 17.3, 3, 3))
        case .openings:
            pen.stroke(Self.planBody)
            pen.stroke(Self.screen)
            pen.solid(Self.planBody.intersection(Draw.rect(0, 17.4, 24, 7)))
            for side in [-1.0, 1.0] as [CGFloat] {
                var turn = CGAffineTransform(translationX: 12 + side * 7.5, y: 9.4).rotated(by: -side * 50 * .pi / 180)
                pen.solid(Draw.rect(-0.95, 0, 1.9, 4.8).copy(using: &turn) ?? CGMutablePath())
            }
        case .tyres:
            for (x, y) in [(3.0, 2.4), (17.4, 2.4), (3.0, 14.8), (17.4, 14.8)] { pen.solid(Draw.rect(x, y, 3.6, 6.8, r: 0.5)) }
            pen.stroke(Draw.d("M7.8 5.8 H16.2 M7.8 18.2 H16.2 M12 5.8 V18.2"))
        case .tyrePressure:
            pen.stroke(Draw.d("M7.2 2.6 C1.4 6 1.2 13.6 5.4 18.6 H18.6 C22.8 13.6 22.6 6 16.8 2.6"), 1.5, join: .miter)
            for x in [7, 10.35, 13.65, 17] { pen.stroke(Draw.d("M\(x) 19 V22")) }
            pen.solid(Draw.rect(11, 5.4, 2, 6.6))
            pen.solid(Draw.rect(11, 13.8, 2, 2))
        case .location:
            pen.stroke(Self.pin)
            pen.solid(Draw.dot(12, 9.2, 2.9))
        case .chargeLocation:
            pen.solid(Self.pin)
            pen.cut(Self.bolt.moved(12 - 12 * 0.46, 9.4 - 12 * 0.46, scale: 0.46))
        case .software:
            pen.stroke(Draw.d("M2.65 14.6 V21.35 H21.35 V14.6"), join: .miter)
            pen.solid(Draw.d("M10.6 2.2 H13.4 V9.6 H17.8 L12 16.6 L6.2 9.6 H10.6 Z"))
        case .clock:
            pen.stroke(Draw.dot(12, 12, 9.4))
            pen.stroke(Draw.d("M12 5.6 V12.6 H17"), 1.7, join: .miter)
        case .activity:
            pen.stroke(Draw.d("M4.4 5 V22"))
            pen.solid(Draw.rect(2.2, 2.4, 4.4, 4.4))
            pen.solid(Draw.rect(3, 10.6, 2.8, 2.8))
            pen.solid(Draw.rect(3, 17.2, 2.8, 2.8))
            pen.stroke(Draw.d("M9.2 4.6 H22 M9.2 12 H17.4 M9.2 18.6 H20"))
        case .powertrain:
            for (x, y) in [(2.0, 3.0), (18.4, 3.0), (2.0, 14.2), (18.4, 14.2)] { pen.stroke(Draw.rect(x + 0.65, y + 0.65, 2.3, 5.5), join: .miter) }
            pen.stroke(Draw.d("M5.6 6.4 H18.4 M12 6.4 V17.6 M5.6 17.6 H18.4"))
            let m = Draw.rect(8.4, 14, 7.2, 7.2)
            pen.cut(m, margin: 0.9)
            pen.solid(m)
        case .airQuality:
            pen.stroke(Draw.d("M2 8.4 H14.4 C18.4 8.4 18.4 2.9 14.8 2.9 C13.2 2.9 12.2 3.9 12 5.2 M2 15.6 H11 C15 15.6 15 21.1 11.4 21.1 C9.8 21.1 8.8 20.1 8.6 18.8"))
            pen.solid(Draw.rect(2, 11.1, 18.6, 1.9))
        case .signal:
            for (i, h) in [4.6, 8.8, 13.4, 18.4].enumerated() { let r = Draw.rect(2.4 + CGFloat(i) * 5, 21 - h, 3.6, h); if i < 3 { pen.solid(r) } else { pen.stroke(Draw.rect(18.05, 3.25, 2.3, 17.1), join: .miter) } }
        case .service:
            pen.solid(Draw.d("M20.9 5.4 L17.6 8.7 L15.3 6.4 L18.6 3.1 C15.6 1.6 12.2 3.2 11.3 6.1 C10.9 7.5 11 8.7 11.5 9.9 L2.6 18.8 C1.8 19.6 1.8 20.8 2.6 21.5 C3.4 22.2 4.5 22.2 5.3 21.4 L14.1 12.5 C15.3 13 16.6 13.1 17.9 12.7 C20.8 11.8 22.4 8.4 20.9 5.4 Z"))
        case .warranty:
            pen.stroke(Self.shield)
            pen.stroke(Draw.d("M7.8 11.6 L11 14.8 L16.4 8.4"), 1.9, join: .miter)
        case .paint:
            pen.solid(Draw.rect(2.4, 2.6, 15.6, 6))
            pen.stroke(Draw.d("M19.2 5.6 H21.4 V12.4 H11 V15.4"), join: .miter)
            pen.solid(Draw.rect(9.2, 15.4, 3.6, 6.6))
        case .seat:
            pen.solid(Draw.d("M4.4 1.8 H8.4 L9.2 4.8 H5.2 Z"))
            pen.solid(Draw.d("M5.5 6 H9.6 L11.8 14 H19.6 V18 H8.8 Z"))
            pen.stroke(Draw.d("M8.8 21.2 H19.6"))
        case .factory:
            pen.stroke(Draw.d("M2.65 21.35 V10.4 L8.6 6.8 V10.4 L14.6 6.8 V10.4 H21.35 V21.35 Z"), join: .miter)
            pen.stroke(Draw.d("M18.6 10.4 V2.2"), 2.6)
            for x in [5.6, 10.7, 15.8] { pen.solid(Draw.rect(x, 14.2, 2.6, 3.4)) }
        case .overview:
            pen.stroke(Draw.arc(11.2, 12.8, 8.9, 90, 360))
            pen.stroke(Draw.d("M11.2 3.25 V12.8 H20.75"), join: .miter)
            pen.solid(Draw.d("M13.4 10.6 V1.8 C18.2 1.8 22.2 5.8 22.2 10.6 Z"))
        case .warning:
            pen.stroke(Draw.d("M12 3.2 L22 20.6 H2 Z"), join: .miter)
            pen.solid(Draw.rect(11.1, 9.2, 1.8, 5))
            pen.solid(Draw.rect(11.1, 15.9, 1.8, 1.8))
        case .calendar:
            calendarFrame(&pen)
            for r in 0..<2 { for c in 0..<3 { pen.solid(Draw.rect(6 + CGFloat(c) * 4.7, 12.2 + CGFloat(r) * 4, 2.6, 2.4)) } }
        case .calendarCharge:
            calendarFrame(&pen)
            pen.solid(Self.bolt.moved(12 - 12 * 0.44, 15.4 - 12 * 0.44, scale: 0.44))
        case .leaf:
            let l = Draw.d("M4.6 18.4 C2.6 9.4 9 3.6 21 3 C21.4 14 16.4 21.4 7.6 20 Z")
            pen.solid(l)
            pen.cut(Draw.d("M5 19.8 C8.4 14.4 11.6 11.4 16 8.8").copy(strokingWithWidth: 1.3, lineCap: .butt, lineJoin: .round, miterLimit: 4))
            pen.stroke(Draw.d("M2.6 22 C3.6 20.6 4.4 19.8 5.6 18.9"))
        case .wheel:
            pen.stroke(Draw.dot(12, 12, 9.3), 1.6)
            pen.stroke(Draw.d("M3.2 10.6 H20.8"))
            pen.solid(Draw.d("M8 9.95 H16 L14.6 15.4 H9.4 Z"))
            pen.stroke(Draw.d("M12 15 V21"), 2.2)
        case .road:
            pen.stroke(Draw.d("M7.8 2.6 L2.6 21.4 M16.2 2.6 L21.4 21.4"), 1.5)
            for (y, h) in [(2.6, 4.0), (9.2, 4.8), (16.6, 4.8)] { pen.solid(Draw.rect(11, y, 2, h)) }
        case .report:
            pen.stroke(Draw.d("M4.25 2.65 H14.4 L19.75 8 V21.35 H4.25 Z"), join: .miter)
            pen.solid(Draw.rect(7.4, 15.4, 2.2, 3.2))
            pen.solid(Draw.rect(10.9, 12.2, 2.2, 6.4))
            pen.solid(Draw.rect(14.4, 9.8, 2.2, 8.8))
        case .sessions:
            pen.solid(Self.bolt.moved(-1.9, 3, scale: 0.75))
            for (y, w) in [(5.4, 7.2), (12.0, 7.2), (18.6, 7.2)] { pen.stroke(Draw.d("M\(22.4 - w) \(y) H22.4")) }
        case .curve:
            pen.stroke(Draw.d("M2.65 2.4 V21.35 H21.8"), join: .miter)
            pen.solid(Draw.d("M5 19 V11 C7 5.4 9.8 5.2 12.4 8.4 C15 11.6 17.4 14.6 21.4 15.2 V19 Z"))
        case .efficiency: gauge(&pen, 42)
        case .odometer:
            pen.stroke(Draw.d("M1.65 6.05 H22.35 V17.95 H1.65 Z"), join: .miter)
            pen.solid(Draw.rect(14.6, 6, 7.7, 12))
            pen.solid(Draw.rect(5.05, 8.6, 1.3, 6.8))
            pen.stroke(Draw.d("M9.6 9.25 H12.2 V14.75 H9.6 Z"), join: .miter)
            pen.cut(Draw.d("M16.8 9.25 H20.2 L17.9 15.4").copy(strokingWithWidth: 1.4, lineCap: .butt, lineJoin: .miter, miterLimit: 6))
        case .thermometer:
            pen.stroke(Draw.d("M7.4 13.6 V5.2 C7.4 0.95 14 0.95 14 5.2 V13.6 C18.4 17 15.6 22.1 10.7 22.1 C5.8 22.1 3 17 7.4 13.6 Z"))
            pen.solid(Draw.dot(10.7, 17.4, 2.7))
            pen.solid(Draw.rect(9.9, 8, 1.6, 9))
            pen.stroke(Draw.d("M17 5 H21 M17 9 H19.6"))
        case .routine:
            for (i, y) in [2.4, 9.4, 16.4].enumerated() { let r = Draw.rect(3 + CGFloat(i) * 3.6, y, 10.6, 5.2); if i == 0 { pen.solid(r) } else { pen.stroke(Draw.rect(3.65 + CGFloat(i) * 3.6, y + 0.65, 9.3, 3.9), join: .miter) } }
        case .message:
            pen.stroke(Draw.d("M2.65 3.65 H21.35 V16.6 H11 L6.4 21 V16.6 H2.65 Z"), join: .miter)
            pen.solid(Draw.rect(6.2, 7, 11.6, 1.7))
            pen.solid(Draw.rect(6.2, 11, 7.4, 1.7))
        case .cars:
            let behind = Roofline(x: 4.7, y: 4.4, length: 18.4, stroke: GlyphPen.line).roof()
            pen.solid(behind.intersection(Draw.rect(5.2, 0, 17.9, 24)))
            pen.solid(Roofline(x: 0.9, y: 9.6, length: 18.4, stroke: GlyphPen.line).car(ground: 18.4, wheel: 2))
        case .list:
            for y in [5.2, 12, 18.8] { pen.stroke(Draw.d("M8 \(y) H22")); }
            pen.solid(Draw.rect(2, 3.4, 3.6, 3.6))
            pen.solid(Draw.rect(2, 10.2, 3.6, 3.6))
            pen.solid(Draw.rect(2, 17, 3.6, 3.6))
        case .grid:
            pen.solid(Draw.rect(2.4, 2.4, 8.6, 8.6))
            for (x, y) in [(13.65, 3.05), (3.05, 13.65), (13.65, 13.65)] { pen.stroke(Draw.rect(x, y, 7.3, 7.3), join: .miter) }
        case .star:
            pen.stroke(Draw.d("M12 3 L14.7 9 L21.2 9.7 L16.4 14.1 L17.7 20.5 L12 17.2 L6.3 20.5 L7.6 14.1 L2.8 9.7 L9.3 9 Z"), join: .miter)
        case .weather:
            let cloud = Draw.d("M6.2 20.4 C1.2 20.4 1 13.8 5.6 13.2 C6.2 8 13.4 7.4 14.8 12.2 C19.8 11.6 20.4 20.4 15.4 20.4 Z")
            pen.solid(Draw.dot(16.8, 7.4, 3.8))
            pen.cut(cloud, margin: 1.65)
            pen.stroke(cloud)
        default: break
        }
    }
}
