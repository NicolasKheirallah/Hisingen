import CoreGraphics
import Foundation

/// The Hisingen icon family.
///
/// Two rules hold it together. The line draws the car or the object, and the one solid part is what
/// the icon is about. And every side view is the same car: ``Roofline`` draws the app icon, the menu
/// bar and the glyphs here. Glyphs sit on a 24-unit grid, y down, with a 1.3-unit line, square-cut
/// ends and a single colour.
package enum HisGlyph: String, CaseIterable, Sendable {
    // The car and what it can be told to do.
    case now, plan, log, car, settings
    case lock, unlock, climate, charge, chargeLimit, currentLimit, airCleaning
    case windows, windowsVent, windowsClosed, locate, horn, lights
    case tailgate, tailgateOpen
    case doorFrontLeft, doorFrontRight, doorRearLeft, doorRearRight
    case doorFrontLeftShut, doorFrontRightShut, doorRearLeftShut, doorRearRightShut
    case windowFrontLeft, windowFrontRight, windowRearLeft, windowRearRight
    case hood, trunk, sunroof, chargeLid, fuelFlap
    case viewFront, viewFrontQuarter, viewSide, viewRearQuarter, viewRear, viewTop
    case tyre, wallbox, plug, maxHeat, range

    // What the cards and settings are about.
    case battery, diagnostics, fuel, engine, fluids, readiness, openings, tyres, location, chargeLocation
    case software, clock, activity, powertrain, airQuality, signal, service, warranty, paint, seat
    case factory, overview, warning, calendar, calendarCharge, leaf, wheel, road, report, sessions
    case curve, efficiency, odometer, thermometer, routine, message, cars, list, grid, star, weather, tyrePressure, fillUp

    /// The finished drawing, ready to fill.
    package var outline: CGPath {
        var pen = GlyphPen()
        if !drawVehicle(&pen) { drawSubject(&pen) }
        return pen.outline
    }
}
