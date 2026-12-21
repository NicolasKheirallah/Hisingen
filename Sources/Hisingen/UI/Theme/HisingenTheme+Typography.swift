import SwiftUI

@MainActor
extension HisingenTheme {

    /// The global weight ladder: heading, the reading under it, and small print.
    ///
    /// Frozen alongside geometry so that choosing a palette alters colour only, and never
    /// re-proportions the app's type hierarchy.
    private static var weightLadder: (heading: Font.Weight, value: Font.Weight, caption: Font.Weight) {
        (.regular, .regular, .medium)
    }

    static var headingWeight: Font.Weight { weightLadder.heading }

    static var valueWeight: Font.Weight { weightLadder.value }

    /// Optical tracking for small text, from Apple's SF Pro Text table: about +0.24pt at 6pt,
    /// falling linearly to zero at 12pt, where the face's own spacing is already correct.
    ///
    /// §15's compensating mechanism for small type was applied at three sites in the whole app while
    /// 207 of 713 font call sites sat at 9.5pt or below — the app's dominant text size, not an edge
    /// case — and zero tracking on an already-tight face at 9pt is where legibility actually
    /// degrades. Above 12pt this returns 0; the display tiers use ``displayTracking(forSize:)``,
    /// which is negative for the same reason.
    static func tracking(forSize size: CGFloat) -> CGFloat {
        // Polestar sets 16pt running text at -0.3pt. Helvetica Neue needs that air back below
        // 11pt, where the negative value starts closing counters.
        guard size >= 11 else { return (11 - size) * 0.03 }
        return size * textTrackingRatio
    }

    /// Running-text tracking as a ratio of size: polestar.com's -0.3pt at 16pt.
    static var textTrackingRatio: CGFloat { -0.019 }

    /// Extra leading for text that wraps.
    ///
    /// The app had exactly one leading — SwiftUI's ≈1.19× default — for a 40pt hero number and a
    /// 9.5pt explanatory paragraph alike, because `.lineSpacing(` appeared zero times. The damage is
    /// at the small end, and in a localized app: Swedish and German strings carry taller ascenders
    /// and descenders than English at the same point size.
    static var captionLineSpacing: CGFloat { 2 }

    /// Weight for text below 10pt.
    ///
    /// The shared layer has thirteen sites at 9.5pt or smaller and several of them were lighter
    /// than the body they sat under, which is backwards: less size has to be paid for with more
    /// weight, not less.
    static var captionWeight: Font.Weight { weightLadder.caption }

    /// Global display weight for large figures and titles.
    static var displayWeight: Font.Weight { .regular }

    /// Display tracking, expressed as a ratio of the type size.
    ///
    /// A ratio keeps the optical relationship constant: `size * ratio` is a fixed em value, so a
    /// 34pt figure tracks 15% tighter in points than a 40pt one and identically in proportion.
    static var displayTrackingRatio: CGFloat { -0.036 }

    /// Tracking in points for a given size. Use this rather than a raw value so the relationship
    /// to size cannot be lost at the call site.
    static func displayTracking(forSize size: CGFloat) -> CGFloat {
        size * displayTrackingRatio
    }

    /// The licence-plate face: bold monospaced at a fixed point size.
    ///
    /// A plate is printed geometry, not running text, so it does not ride the ramp. Its size is a
    /// call-site choice (the pill, the header and the overlay each carry their own), and only the
    /// face and weight live here.
    static func plateFont(size: CGFloat) -> Font {
        .system(size: size, weight: .bold, design: .monospaced)
    }

    /// The house face. Polestar sets everything in one weight of Unica77 and names Helvetica Neue
    /// as its own fallback, which ships with macOS. Two cuts stand in for the ladder: Roman for
    /// every display, value and label, Medium only where weight is asked for at caption size or
    /// for emphasis a single weight cannot carry. Monospaced design keeps the system face, which
    /// the plate and code readouts rely on.
    nonisolated static func font(size: CGFloat, weight: Font.Weight = .regular, design: Font.Design = .default) -> Font {
        if design == .monospaced {
            return .system(size: size, weight: weight == .regular ? .regular : .medium, design: .monospaced)
        }
        let emphasised = weight == .semibold || weight == .bold || weight == .heavy || weight == .black
            || (weight == .medium && size < 11)
        return .custom(emphasised ? "HelveticaNeue-Medium" : "HelveticaNeue", fixedSize: size)
    }

    /// The smallest size any text is drawn at, whatever the tier, density or call site asks for.
    nonisolated static let minimumTextSize: CGFloat = 10

    /// The size text is drawn at. The reader's text size and the density preset multiply, and the
    /// result never falls under ``minimumTextSize``. Figures of 28pt and up take half the
    /// text-size increase: they are already easy to read, and at 150% a full increase would push
    /// the unit and the range off the row.
    nonisolated static func renderedTextSize(_ size: CGFloat, density: ContentDensity, textSize: TextSize) -> CGFloat {
        let growth = size >= 28 ? 1 + (textSize.scale - 1) / 2 : textSize.scale
        return max(minimumTextSize, size * density.typeScale * growth)
    }

    // MARK: - Shared-layer type ramp

    /// The shared layer's type tiers.
    ///
    /// The 21 component files froze roughly 42 font declarations at eight different point sizes —
    /// 8.5, 9, 9.5, 10, 10.5, 11, 12, 13 — and only two of the 21 primitives responded to the
    /// reader's text size at all, so a card title stayed fixed while the caption inside it grew.
    /// Five tiers replace the eight one-off sizes, and every one of them scales.
    enum TypeTier: CaseIterable {
        /// The smallest annotations. Drawn at the same size as ``micro``: nothing goes below 10pt.
        case nano
        /// Badges, counters, axis labels.
        case micro
        /// A secondary line under a value.
        case caption
        /// Row labels and banner titles. Was 11 and 11.5.
        case label
        /// Card prose. Was 12 and 12.5.
        case body
        /// Card headings.
        case heading
        /// A subheading inside a card.
        case subhead
        /// A card's own title line. Was 15 and 16.
        case title
        /// A section title on a data surface. Was 17 and 18.
        case displaySmall
        /// A screen's secondary focal figure (the charging scene's headline estimate).
        case display
        /// The instrument's primary focal figure: one per screen, everything else defers.
        case displayLarge

        var baseSize: CGFloat {
            switch self {
            case .nano, .micro: return HisingenTheme.minimumTextSize
            case .caption: return 10.5
            case .label: return 11
            case .body: return 12
            case .heading: return 13
            case .subhead: return 14
            case .title: return 15
            case .displaySmall: return 17
            case .display: return 28
            case .displayLarge: return 44
            }
        }

        /// The system style each tier scales relative to, so a reader who raises their text size
        /// gets proportionally larger type rather than a frozen 9pt.
        var textStyle: Font.TextStyle {
            switch self {
            case .nano, .micro: return .caption2
            case .caption: return .caption
            case .label: return .subheadline
            case .body: return .body
            case .heading: return .headline
            case .subhead: return .subheadline
            case .title: return .title3
            case .displaySmall: return .title2
            case .display, .displayLarge: return .largeTitle
            }
        }
    }
}

/// Applies a shared-layer type tier, scaled to the reader's text size.
///
/// A `ViewModifier` rather than a function because `@ScaledMetric` needs a view's lifetime to
/// observe the setting; that is also why the tier is a token rather than a literal at each site.
struct HisingenScaledType: ViewModifier {
    @ScaledMetric private var size: CGFloat
    @Environment(\.preferencesStore) private var preferences
    private let weight: Font.Weight
    private let design: Font.Design

    init(tier: HisingenTheme.TypeTier, weight: Font.Weight, design: Font.Design) {
        _size = ScaledMetric(wrappedValue: tier.baseSize, relativeTo: tier.textStyle)
        self.weight = weight
        self.design = design
    }

    /// The bespoke-size path for ``View/hisType(size:relativeTo:weight:design:)``.
    init(customSize: CGFloat, relativeTo textStyle: Font.TextStyle, weight: Font.Weight, design: Font.Design) {
        _size = ScaledMetric(wrappedValue: customSize, relativeTo: textStyle)
        self.weight = weight
        self.design = design
    }

    private var renderedSize: CGFloat {
        HisingenTheme.renderedTextSize(size, density: preferences.contentDensity, textSize: preferences.textSize)
    }

    func body(content: Content) -> some View {
        content
            .font(HisingenTheme.font(size: renderedSize, weight: weight, design: design))
            // Tracking follows the *rendered* size, so a reader who enlarges their text gets the
            // same optical relationship the fixed sizes were tuned for instead of a 9pt tracking
            // value applied to 13pt type. From displaySmall up the text is display type, so the
            // negative display ratio applies instead of the small-text table.
            .tracking(renderedSize >= HisingenTheme.TypeTier.displaySmall.baseSize
                      ? HisingenTheme.displayTracking(forSize: renderedSize)
                      : HisingenTheme.tracking(forSize: renderedSize))
    }
}

extension View {
    /// Sets a shared-layer type tier, scaled to the reader's text size.
    @MainActor
    func hisType(
        _ tier: HisingenTheme.TypeTier,
        weight: Font.Weight = .regular,
        design: Font.Design = .default
    ) -> some View {
        modifier(HisingenScaledType(tier: tier, weight: weight, design: design))
    }

    /// A bespoke composition figure that still obeys the ramp's mechanics: the size is the
    /// call site's choice (the award compositions carry their own 24–42pt instrument scale),
    /// while text-size scaling, the density multiplier and optical tracking stay owned here.
    /// Frozen `.font(.system(size:))` at a call site remains a violation; this is the way to
    /// opt out of the tier list without opting out of the system.
    @MainActor
    func hisType(
        size: CGFloat,
        relativeTo textStyle: Font.TextStyle = .largeTitle,
        weight: Font.Weight = .regular,
        design: Font.Design = .default
    ) -> some View {
        modifier(HisingenScaledType(customSize: size, relativeTo: textStyle, weight: weight, design: design))
    }

    /// An SF Symbol that scales with the reader's text size. Symbols frozen at a point size
    /// stay put while the ``hisType`` text beside them grows, which breaks the row they sit in.
    @MainActor
    func hisSymbolSize(
        _ size: CGFloat,
        relativeTo textStyle: Font.TextStyle = .body,
        weight: Font.Weight = .regular
    ) -> some View {
        modifier(HisingenScaledSymbol(size: size, relativeTo: textStyle, weight: weight))
    }
}

/// A symbol size that tracks the reader's text setting, for the ``View/hisSymbolSize``
/// modifier. The density multiplier does not apply: a glyph sits in a text row, not on the
/// instrument scale.
@MainActor
struct HisingenScaledSymbol: ViewModifier {
    @ScaledMetric private var size: CGFloat
    @Environment(\.preferencesStore) private var preferences
    private let weight: Font.Weight

    init(size: CGFloat, relativeTo textStyle: Font.TextStyle, weight: Font.Weight) {
        _size = ScaledMetric(wrappedValue: size, relativeTo: textStyle)
        self.weight = weight
    }

    func body(content: Content) -> some View {
        content.font(.system(size: size * preferences.textSize.scale, weight: weight == .regular ? .light : .regular))
    }
}

/// Publishes the reader's text size to a surface's whole tree.
///
/// The type modifiers read the size from the preferences store, which is not observable, so a
/// change also has to reach them through the environment to redraw text already on screen. From
/// 125% the tree also takes the stacked layouts the accessibility sizes use.
private struct HisingenTextSize: ViewModifier {
    let size: TextSize

    func body(content: Content) -> some View {
        content.transformEnvironment(\.dynamicTypeSize) { current in
            switch size {
            case .standard: break
            case .large: current = max(current, .xLarge)
            case .larger: current = max(current, .accessibility1)
            case .largest: current = max(current, .accessibility2)
            }
        }
    }
}

extension View {
    func hisTextSize(_ size: TextSize) -> some View {
        modifier(HisingenTextSize(size: size))
    }
}
