import Foundation

extension HisGlyph {
    /// The prefix for a glyph with no SF Symbol counterpart, such as a camera angle.
    static let prefix = "his."

    /// The name to pass where a call site takes a symbol name.
    package var name: String { Self.prefix + rawValue }

    /// The drawing for a symbol name, or `nil` where the system symbol is the right one: status
    /// marks, chevrons, editing and window controls follow the platform.
    package init?(symbol: String) {
        if symbol.hasPrefix(Self.prefix) {
            self.init(rawValue: String(symbol.dropFirst(Self.prefix.count)))
        } else if let glyph = Self.bySymbol[symbol] {
            self = glyph
        } else {
            return nil
        }
    }

    /// One subject, one drawing. Outline and filled spellings of a symbol land on the same glyph,
    /// so a saved custom tab that still names `bolt.fill` matches the Charging card beside it.
    package static let bySymbol: [String: HisGlyph] = [
        "bolt.car": .now, "bolt.car.fill": .now,
        "calendar.day.timeline.left": .plan, "calendar.badge.clock": .plan,
        "chart.bar": .log, "chart.bar.fill": .log,
        "car": .car, "car.side": .car, "car.side.fill": .car,
        "slider.horizontal.3": .settings, "gearshape": .settings,

        "lock": .lock, "lock.fill": .lock, "lock.open": .unlock, "lock.open.fill": .unlock,
        "fan": .climate, "fan.fill": .climate,
        "bolt": .charge, "bolt.fill": .charge, "bolt.circle": .charge,
        "battery.75percent": .chargeLimit,
        "gauge.with.dots.needle.bottom.100percent": .currentLimit,
        "aqi.medium": .airCleaning,
        "car.window.left": .windows, "rectangle.arrowtriangle.2.outward": .windowsVent,
        "rectangle.arrowtriangle.2.inward": .windowsClosed,
        "light.beacon.max": .locate, "horn": .horn, "horn.fill": .horn,
        "headlight.high.beam": .lights, "flashlight.on.fill": .lights,
        "car.side.rear.open": .tailgateOpen,
        "car.side.lock": .openings,

        "circle.grid.2x2": .tyres, "exclamationmark.tirepressure": .tyrePressure, "powerplug": .plug, "powerplug.fill": .plug,
        "ev.charger": .wallbox,
        "windshield.front.and.heat.waves": .maxHeat,
        "point.topleft.down.to.point.bottomright.curvepath": .range,

        "batteryblock": .battery, "battery.100": .battery, "battery.50percent": .battery,
        "waveform.path.ecg": .curve,
        "fuelpump": .fuel, "fuelpump.fill": .fuel,
        "engine.combustion": .engine, "engine.combustion.fill": .engine,
        "drop": .fluids, "drop.fill": .fluids,
        "checklist": .readiness,
        "location": .location, "location.fill": .location, "mappin.and.ellipse": .location,
        "arrow.down.circle": .software, "arrow.down.circle.fill": .software,
        "clock": .clock,
        "wind": .airQuality, "antenna.radiowaves.left.and.right": .signal,
        "wrench.and.screwdriver": .service,
        "shield.checkered": .warranty, "shield.lefthalf.filled": .warranty,
        "shield.lefthalf.filled.badge.checkmark": .warranty, "checkmark.shield": .warranty,
        "paintpalette": .paint,
        "carseat.left": .seat, "carseat.left.fill": .seat,
        "chart.pie": .overview, "chart.pie.fill": .overview,
        "calendar": .calendar,
        "leaf": .leaf, "leaf.fill": .leaf,
        "building.2": .factory, "steeringwheel": .wheel, "road.lanes": .road,
        "doc.text": .report,
        "chart.xyaxis.line": .curve, "chart.line.uptrend.xyaxis": .curve,
        "gauge.with.needle": .efficiency, "speedometer": .odometer,
        "thermometer.medium": .thermometer,
        "list.number": .routine,
        "text.bubble": .message, "car.2": .cars, "car.2.fill": .cars,
        "list.bullet.rectangle": .list, "list.bullet.indent": .list,
        "square.grid.2x2": .grid, "star": .star, "star.fill": .star,
        "cloud.sun": .weather, "cloud.sun.fill": .weather
    ]
}
