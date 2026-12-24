import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension Format {
    static func barTitle(
        for data: VehicleState?,
        style: MenuBarStyle,
        unit: DistanceUnit,
        includeChargingContext: Bool = true,
        layout: MenuBarLayout = MenuBarLayout()
    ) -> String {
        guard let data else { return "--" }
        let primaryPct: String? = {
            if data.powertrain.isCombustionOnly {
                return data.fuelSystem.levelPercent.map { Format.percent($0) }
            }
            return data.energy.batteryPercentage.map { Format.percent($0) } ?? data.fuelSystem.levelPercent.map { Format.percent($0) }
        }()
        let primaryRange: String? = {
            if let km = data.totalCombinedRangeKm ?? data.energy.rangeKm ?? data.fuelSystem.rangeKm {
                return "\(unit.convert(km: km)) \(unit.suffix)"
            }
            return nil
        }()

        switch style {
        case .battery:
            return primaryPct ?? "--"

        case .batteryAndRange:
            return [primaryPct, primaryRange].compactMap { $0 }.joined(separator: " · ").nilIfEmpty ?? "--"

        case .range:
            return primaryRange ?? "--"

        case .chargingAware:
            if includeChargingContext, data.isCharging {
                // Prefer time-to-TARGET when a sub-100 % target is set; fall back to the
                // backend's time-to-full. Renders as "⚡72→80 · 25m" so the menu bar answers
                // "when do I unplug" rather than "when is it 100 %".
                let minutes = data.energy.diagnostics?.timeToTargetMinutes
                    ?? data.energy.estimatedTimeToFullMinutes
                if let minutes, minutes > 0 {
                    let arrow = (data.energy.targetPercentage.map { $0 < 100 } ?? false)
                        ? "→\(data.energy.targetPercentage!)" : ""
                    let head = [primaryPct ?? "", arrow].filter { !$0.isEmpty }.joined(separator: "")
                    return "\(head) · \(Format.shortDuration(minutes: minutes))"
                }
            }
            return [primaryPct, primaryRange].compactMap { $0 }.joined(separator: " · ").nilIfEmpty ?? "--"

        case .compactCharging:
            if includeChargingContext, data.isCharging,
               let minutes = data.energy.estimatedTimeToFullMinutes, minutes > 0 {
                return "\(primaryPct ?? "--") (\(Format.shortDuration(minutes: minutes)))"
            }
            return primaryPct ?? "--"

        case .batteryAndPower:
            if includeChargingContext, data.isCharging,
               let power = data.energy.powerWatts, power > 0 {
                return [primaryPct, Format.kilowatts(watts: power)].compactMap { $0 }.joined(separator: " · ")
            }
            return [primaryPct, primaryRange].compactMap { $0 }.joined(separator: " · ").nilIfEmpty ?? "--"

        case .iconOnly:
            return ""

        case .lockAndBattery:
            // StatusItemController and the settings preview render the lock as a native
            // SF Symbol. The title remains text-only so it is never mistaken for a lock
            // emoji with a nearly invisible open shackle.
            return primaryPct ?? "--"

        case .custom:
            let items = data.isCharging && includeChargingContext ? layout.charging : layout.idle
            guard !items.isEmpty else { return "" }
            return items.compactMap { item in
                switch item {
                case .battery: return primaryPct
                case .range: return primaryRange
                case .chargeLimit: return data.energy.targetPercentage.map { "→\($0)%" }
                case .timeLeft:
                    let minutes = data.energy.diagnostics?.timeToTargetMinutes ?? data.energy.estimatedTimeToFullMinutes
                    return minutes.flatMap { $0 > 0 ? Format.shortDuration(minutes: $0) : nil }
                case .power: return data.energy.powerWatts.flatMap { $0 > 0 ? Format.kilowatts(watts: $0) : nil }
                }
            }.joined(separator: " · ").nilIfEmpty ?? "--"
        }
    }

    /// Whether the menu bar draws the lock in front of the text.
    static func barShowsLock(style: MenuBarStyle, layout: MenuBarLayout) -> Bool {
        style == .lockAndBattery || (style == .custom && layout.showsLock)
    }
}
