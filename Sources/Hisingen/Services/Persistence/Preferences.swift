

import Foundation
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport


/// Selectable size presets for the menu bar dropdown panel. Width and height are
/// applied live: the popover's contentSize and every SwiftUI frame read through
/// `PreferencesStore.panelSize`, so switching presets resizes an open panel instantly.
enum PanelSize: String, CaseIterable, Codable, Sendable {
    case compact
    case standard
    case large
    case wide
    case grand

    var title: String {
        switch self {
        case .compact: return L10n.text("Compact")
        case .standard: return L10n.text("Standard")
        case .large: return L10n.text("Large (Tall)")
        case .wide: return L10n.text("Wide")
        case .grand: return L10n.text("Grand (Wide & Tall)")
        }
    }

    var subtitle: String {
        switch self {
        case .compact: return L10n.text("Minimal footprint")
        case .standard: return L10n.text("Balanced default layout")
        case .large: return L10n.text("Taller panel, more visible history")
        case .wide: return L10n.text("Extra horizontal room for cards")
        case .grand: return L10n.text("Maximum space in both directions")
        }
    }

    var symbol: String {
        switch self {
        case .compact: return "arrow.down.right.and.arrow.up.left"
        case .standard: return "rectangle"
        case .large: return "rectangle.portrait"
        case .wide: return "rectangle.landscape.rotate"
        case .grand: return "arrow.up.left.and.arrow.down.right"
        }
    }

    var width: CGFloat {
        switch self {
        case .compact: return 460
        case .standard: return 620
        case .large: return 620
        case .wide: return 700
        case .grand: return 760
        }
    }

    var idealHeight: CGFloat {
        switch self {
        case .compact: return 540
        case .standard: return 660
        case .large: return 760
        case .wide: return 660
        case .grand: return 780
        }
    }

    var dimensionsLabel: String {
        "\(Int(width)) × \(Int(idealHeight))"
    }
}

/// Content sizing inside the menu bar dropdown, separate from the window's PanelSize preset.
/// It changes the type ramp and the section and card spacing, never a transform over the tree:
/// a smaller type size plus tighter spacing is what fits more rows before scrolling, and the
/// reader's text-size setting still applies on top of it.
enum ContentDensity: String, CaseIterable, Codable, Sendable {
    case compact
    case standard
    case relaxed

    var title: String {
        switch self {
        case .compact: return L10n.text("Compact")
        case .standard: return L10n.text("Standard")
        case .relaxed: return L10n.text("Relaxed")
        }
    }

    var subtitle: String {
        switch self {
        case .compact: return L10n.text("Smallest text, most content per screen")
        case .standard: return L10n.text("Default sizing")
        case .relaxed: return L10n.text("Larger text and controls")
        }
    }

    var symbol: String {
        switch self {
        case .compact: return "textformat.size.smaller"
        case .standard: return "textformat.size"
        case .relaxed: return "textformat.size.larger"
        }
    }

    /// The multiplier the type ramp applies to every tier's base size.
    ///
    /// Gentler than the old raster factor on purpose: 0.85 on a 9pt tier was 7.65pt, and this is a
    /// legibility floor rather than a zoom. Compact also tightens spacing, which is what actually
    /// fits more content on a screen.
    var typeScale: CGFloat {
        switch self {
        case .compact: return 0.92
        case .standard: return 1.0
        case .relaxed: return 1.12
        }
    }

    /// The multiplier for section and card spacing, so density reflows as well as resizes.
    var spacingScale: CGFloat {
        switch self {
        case .compact: return 0.82
        case .standard: return 1.0
        case .relaxed: return 1.18
        }
    }
}

/// The reader's text size. macOS has no system-wide setting an app can follow the way iOS does,
/// so Hisingen carries its own, separate from ``ContentDensity``: density trades spacing for
/// content, this makes the words bigger.
enum TextSize: Int, CaseIterable, Codable, Sendable {
    case standard = 100
    case large = 110
    case larger = 125
    case largest = 150

    var scale: CGFloat { CGFloat(rawValue) / 100 }

    var title: String { Format.percent(Double(rawValue)) }
}

/// How the menu bar dropdown reacts when focus moves elsewhere. `closeOnFocusLoss`
/// mirrors standard macOS popover behavior (any click outside – including another app –
/// dismisses it); `keepOpen` holds the panel until the status item is clicked again.
enum PanelCloseBehavior: String, CaseIterable, Codable, Sendable {
    case keepOpen = "keep-open"
    case closeOnFocusLoss = "close-on-focus-loss"

    var title: String {
        switch self {
        case .keepOpen: return L10n.text("Keep Open Until Dismissed")
        case .closeOnFocusLoss: return L10n.text("Close When Switching Apps")
        }
    }

    var subtitle: String {
        switch self {
        case .keepOpen: return L10n.text("Stays open until you click the menu bar icon again")
        case .closeOnFocusLoss: return L10n.text("Closes automatically when another app takes focus")
        }
    }

    var popoverBehavior: NSPopover.Behavior {
        switch self {
        case .keepOpen: return .semitransient
        case .closeOnFocusLoss: return .transient
        }
    }
}

/// How mid-size dashboard cards (tires/TPMS, vehicle location, fuel & engine,
/// doors & openings) flow when the dropdown is wide enough to fit two columns.
/// Full Width keeps every card stretched across the panel; Two Columns places
/// them side by side so more content is visible before scrolling.
enum WideCardLayout: String, CaseIterable, Codable, Sendable {
    case fullWidth
    case twoColumns

    var title: String {
        switch self {
        case .fullWidth: return L10n.text("Full Width")
        case .twoColumns: return L10n.text("Two Columns")
        }
    }

    var subtitle: String {
        switch self {
        case .fullWidth: return L10n.text("Every card uses the entire panel width")
        case .twoColumns: return L10n.text("Cards flow side by side in two columns")
        }
    }

    var symbol: String {
        switch self {
        case .fullWidth: return "rectangle.expand.vertical"
        case .twoColumns: return "rectangle.split.2x1"
        }
    }
}

enum MenuBarStyle: String, CaseIterable, Codable {
    case battery = "battery"
    case batteryAndRange = "battery-and-range"
    case chargingAware = "charging-aware"
    case compactCharging = "compact-charging"
    case batteryAndPower = "battery-and-power"
    case range = "range"
    case iconOnly = "icon-only"
    case lockAndBattery = "lock-and-battery"
    /// The reader's own list of readings, kept in ``MenuBarLayout``.
    case custom = "custom"

    var title: String {
        switch self {
        case .battery: return L10n.text("Battery Percentage")
        case .batteryAndRange: return L10n.text("Battery and Range")
        case .chargingAware: return L10n.text("Charging Aware (Time to Full)")
        case .compactCharging: return L10n.text("Compact Charging")
        case .batteryAndPower: return L10n.text("Battery and Power")
        case .range: return L10n.text("Range")
        case .iconOnly: return L10n.text("Icon Only (Minimal)")
        case .lockAndBattery: return L10n.text("Lock Status and Battery")
        case .custom: return L10n.text("Custom")
        }
    }
}


enum CarRenderAngle: Int, CaseIterable, Codable, Sendable {
    case frontThreeQuarter = 1
    case frontDirect = 2
    case sideProfile = 0
    case rearThreeQuarter = 3
    case rearProfile = 4
    case overhead = 5

    var title: String {
        switch self {
        case .frontThreeQuarter: return L10n.text("Front Three-Quarter")
        case .frontDirect: return L10n.text("Front Direct")
        case .sideProfile: return L10n.text("Side Profile")
        case .rearThreeQuarter: return L10n.text("Rear Three-Quarter")
        case .rearProfile: return L10n.text("Rear Profile")
        case .overhead: return L10n.text("Overhead (Top-Down)")
        }
    }

    var symbol: String {
        switch self {
        case .frontThreeQuarter: return "his.viewFrontQuarter"
        case .frontDirect: return "his.viewFront"
        case .sideProfile: return "his.viewSide"
        case .rearThreeQuarter: return "his.viewRearQuarter"
        case .rearProfile: return "his.viewRear"
        case .overhead: return "his.viewTop"
        }
    }
}

enum NowReadingsPosition: String, CaseIterable, Sendable {
    case left, right, above, below

    var title: String {
        switch self {
        case .left: return L10n.text("Left")
        case .right: return L10n.text("Right")
        case .above: return L10n.text("Above")
        case .below: return L10n.text("Below")
        }
    }
}

enum NowFirstReading: String, CaseIterable, Sendable {
    case battery, range

    var title: String {
        switch self {
        case .battery: return L10n.text("Battery")
        case .range: return L10n.text("Estimated Range")
        }
    }
}

enum VehicleModelBadgePosition: String, CaseIterable, Codable, Sendable {
    case inlineHeader = "inline-header"
    case topRightOverlay = "top-right-overlay"
    case topLeftOverlay = "top-left-overlay"
    case subheadline = "subheadline"
    case hidden = "hidden"

    var title: String {
        switch self {
        case .inlineHeader: return L10n.text("Inline with Greeting (Top Right)")
        case .topRightOverlay: return L10n.text("Over Vehicle Image (Top Right)")
        case .topLeftOverlay: return L10n.text("Over Vehicle Image (Top Left)")
        case .subheadline: return L10n.text("Below Greeting")
        case .hidden: return L10n.text("Hidden")
        }
    }
}

enum RegistrationNumberBadgePosition: String, CaseIterable, Codable, Sendable {
    case belowGreeting = "below-greeting"
    case platePill = "plate-pill"
    case inlineHeader = "inline-header"
    case topRightOverlay = "top-right-overlay"
    case topLeftOverlay = "top-left-overlay"
    case hidden = "hidden"

    var title: String {
        switch self {
        case .belowGreeting: return L10n.text("Below Greeting")
        case .platePill: return L10n.text("License Plate Style (Below Greeting)")
        case .inlineHeader: return L10n.text("Inline with Greeting (Top Right)")
        case .topRightOverlay: return L10n.text("Over Vehicle Image (Top Right)")
        case .topLeftOverlay: return L10n.text("Over Vehicle Image (Top Left)")
        case .hidden: return L10n.text("Hidden")
        }
    }
}

enum AppearanceMode: String, CaseIterable, Codable, Sendable {
    case system = "system"
    case light = "light"
    case dark = "dark"

    var title: String {
        switch self {
        case .system: return L10n.text("System (Automatic)")
        case .light: return L10n.text("Light")
        case .dark: return L10n.text("Dark")
        }
    }

    var symbol: String {
        switch self {
        case .system: return "circle.lefthalf.filled"
        case .light: return "sun.max.fill"
        case .dark: return "moon.stars.fill"
        }
    }

    var colorScheme: ColorScheme? {
        switch self {
        case .system: return nil
        case .light: return .light
        case .dark: return .dark
        }
    }

    var nsAppearance: NSAppearance? {
        switch self {
        case .system: return nil
        case .light: return NSAppearance(named: .aqua)
        case .dark: return NSAppearance(named: .darkAqua)
        }
    }
}

enum ThemeCategory: String, CaseIterable, Sendable {
    case all = "all"
    case brand = "brand"
    case dark = "dark"
    case sport = "sport"
    case nature = "nature"
    case custom = "custom"

    var title: String {
        switch self {
        case .custom: return L10n.text("Custom")
        case .all: return L10n.text("All")
        case .brand: return L10n.text("Brand")
        case .dark: return L10n.text("OLED & Dark")
        case .sport: return L10n.text("Performance")
        case .nature: return L10n.text("Nature")
        }
    }
}

/// A theme: one of the shipped palettes, or one the reader made.
///
/// Stored everywhere by `rawValue` (`app_theme`, `theme_for_<brand>`, `vehicle_themes_v1`), so a
/// reader's own theme rides the same per-vehicle and per-brand paths as a shipped one. Its raw
/// value is `custom:<id>`, the id of a ``CustomThemeDefinition``.
enum AppTheme: Hashable, Sendable, RawRepresentable, CaseIterable, Codable {
    case hisingen
    case polestar
    case volvo
    case nordicNight
    case aurora
    case charcoalGold
    case circuitBlue
    case forest
    case sandDune
    case custom(String)

    static let customPrefix = "custom:"

    /// The shipped palettes, in their designed order. Reader-made themes come from
    /// ``CustomThemeStore``.
    static let allCases: [AppTheme] = [
        .hisingen, .polestar, .volvo, .nordicNight, .aurora, .charcoalGold, .circuitBlue, .forest, .sandDune
    ]

    init?(rawValue: String) {
        if rawValue.hasPrefix(Self.customPrefix) {
            let id = String(rawValue.dropFirst(Self.customPrefix.count))
            guard !id.isEmpty else { return nil }
            self = .custom(id)
            return
        }
        switch rawValue {
        case "hisingen": self = .hisingen
        case "polestar": self = .polestar
        case "volvo": self = .volvo
        case "nordicNight": self = .nordicNight
        case "aurora": self = .aurora
        case "charcoalGold": self = .charcoalGold
        case "circuitBlue": self = .circuitBlue
        case "forest": self = .forest
        case "sandDune": self = .sandDune
        default: return nil
        }
    }

    var rawValue: String {
        switch self {
        case .hisingen: return "hisingen"
        case .polestar: return "polestar"
        case .volvo: return "volvo"
        case .nordicNight: return "nordicNight"
        case .aurora: return "aurora"
        case .charcoalGold: return "charcoalGold"
        case .circuitBlue: return "circuitBlue"
        case .forest: return "forest"
        case .sandDune: return "sandDune"
        case .custom(let id): return Self.customPrefix + id
        }
    }

    var customID: String? {
        if case .custom(let id) = self { return id }
        return nil
    }

    init(from decoder: Decoder) throws {
        let raw = try decoder.singleValueContainer().decode(String.self)
        guard let theme = AppTheme(rawValue: raw) else {
            throw DecodingError.dataCorrupted(.init(codingPath: decoder.codingPath,
                                                    debugDescription: "Unknown theme \(raw)"))
        }
        self = theme
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.singleValueContainer()
        try container.encode(rawValue)
    }

    var title: String { HisingenTheme.palette(for: self).name }
    var subtitle: String { HisingenTheme.palette(for: self).subtitle }
    var category: ThemeCategory { HisingenTheme.palette(for: self).category }
    var accentColorHex: String { HisingenTheme.palette(for: self).accentHex }
    var previewHexColors: [String] { HisingenTheme.palette(for: self).swatches }
}

/// How often Sparkle automatically consults the signed update feed while Hisingen runs.
/// Raw values are the stored UserDefaults strings; changing them would silently reset
/// existing installations' selections.
enum UpdateCheckInterval: String, CaseIterable, Codable, Sendable {
    case everyHour = "hour"
    case everySixHours = "six_hours"
    case daily = "daily"
    case weekly = "weekly"
    case monthly = "monthly"

    var title: String {
        switch self {
        case .everyHour: return L10n.text("Every Hour")
        case .everySixHours: return L10n.text("Every 6 Hours")
        case .daily: return L10n.text("Daily")
        case .weekly: return L10n.text("Weekly")
        case .monthly: return L10n.text("Monthly")
        }
    }

    /// Sparkle schedules automatic checks this many seconds after its last completed check.
    var seconds: TimeInterval {
        switch self {
        case .everyHour: return 3600
        case .everySixHours: return 21600
        case .daily: return 86400
        case .weekly: return 604800
        case .monthly: return 2592000
        }
    }
}
