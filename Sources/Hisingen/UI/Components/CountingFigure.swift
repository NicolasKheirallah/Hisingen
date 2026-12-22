import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The pace of a figure counting from one reading to the next.
///
/// ``EnergyLine`` fills with the same curve, so the figure and the line arrive together.
enum CountPace {
    /// Longer for a longer count, up to a point: a range that grew by forty kilometres should not
    /// keep the reader waiting for the last of them.
    static func duration(from: Double, to: Double) -> TimeInterval {
        let distance = abs(to - from)
        guard distance.isFinite, distance > 0 else { return 0 }
        return min(0.45 + 0.1 * max(distance - 1, 0), 1.6)
    }

    /// Quick away and slow to settle, so the last few numbers can be read one at a time.
    static func animation(from: Double, to: Double) -> Animation {
        .timingCurve(1.0 / 3, 2.0 / 3, 2.0 / 3, 1, duration: max(duration(from: from, to: to), 0.3))
    }
}

/// Where each digit wheel of a counter stands for a value between two whole numbers.
///
/// It turns like a car's odometer: a wheel moves only while the one to its right passes from 9 to
/// 0. Changing each digit on its own shows numbers that were never there, such as 99 between 89
/// and 90.
enum Odometer {
    struct Wheel: Equatable, Identifiable {
        /// Power of ten, counted from the right.
        let place: Int
        let digit: Int
        /// How far this wheel has turned toward the next digit, from 0 up to 1.
        let turn: Double
        /// 0 for a leading zero, which is not drawn, up to 1 for a digit that is.
        let presence: Double

        var id: Int { place }
    }

    static func wheels(for value: Double) -> [Wheel] {
        let value = value.isFinite ? min(max(value, 0), 999_999) : 0
        let whole = value.rounded(.down)
        let turn = dwell(value - whole)
        let number = Int(whole)
        let places = String(turn > 0 ? number + 1 : number).count
        var power = 1
        return (0..<places).map { place in
            defer { power *= 10 }
            let isCarrying = number % power == power - 1
            let ownTurn = isCarrying ? turn : 0
            let above = number / power
            return Wheel(place: place, digit: above % 10, turn: ownTurn,
                         presence: place == 0 || above > 0 ? 1 : ownTurn)
        }.reversed()
    }

    /// Holds each number still for a moment before the next one comes, which is what makes the
    /// counter tick instead of sliding past.
    private static func dwell(_ fraction: Double) -> Double {
        let share = min(max((fraction - 0.2) / 0.6, 0), 1)
        return share * share * (3 - 2 * share)
    }
}

/// A whole number drawn on digit wheels. Animate the value and the wheels turn.
///
/// The digits are always drawn this way, at rest too, so nothing shifts when a count starts or
/// ends. Font and colour come from the environment.
struct OdometerText: View, Animatable {
    nonisolated var value: Double

    nonisolated var animatableData: Double {
        get { value }
        set { value = newValue }
    }

    var body: some View {
        HStack(spacing: 0) {
            ForEach(Odometer.wheels(for: value)) { wheel in
                Self.digit(wheel.digit)
                    .hidden()
                    .overlay { DigitWheel(wheel: wheel) }
                    .modifier(LeadingDigitWidth(presence: wheel.presence))
            }
        }
    }

    fileprivate static func digit(_ digit: Int) -> Text {
        Text(String(format: "%d", locale: L10n.displayLocale, digit))
    }
}

private struct DigitWheel: View {
    let wheel: Odometer.Wheel

    var body: some View {
        GeometryReader { proxy in
            // Short enough that a turning digit has faded before it reaches the label below.
            let step = proxy.size.height * 0.36
            ZStack {
                // A leading zero is never drawn; the first digit rolls in from nothing.
                if wheel.presence == 1 {
                    OdometerText.digit(wheel.digit)
                        .offset(y: -step * wheel.turn)
                        .opacity(max(0, 1 - wheel.turn * 1.6))
                }
                if wheel.turn > 0 {
                    OdometerText.digit((wheel.digit + 1) % 10)
                        .offset(y: step * (1 - wheel.turn))
                        .opacity(max(0, wheel.turn * 1.6 - 0.6))
                }
            }
            .frame(width: proxy.size.width, height: proxy.size.height)
        }
    }
}

/// Opens room for a new leading digit as it turns in, so 99 to 100 widens smoothly.
private struct LeadingDigitWidth: ViewModifier {
    let presence: Double

    func body(content: Content) -> some View {
        LeadingDigitLayout(presence: presence) { content }
    }
}

private struct LeadingDigitLayout: Layout {
    let presence: Double

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let size = subviews.first?.sizeThatFits(.unspecified) ?? .zero
        return CGSize(width: size.width * presence, height: size.height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        subviews.first?.place(at: CGPoint(x: bounds.maxX, y: bounds.minY), anchor: .topTrailing, proposal: .unspecified)
    }

    func explicitAlignment(of guide: VerticalAlignment, in bounds: CGRect, proposal: ProposedViewSize,
                           subviews: Subviews, cache: inout ()) -> CGFloat? {
        subviews.first.map { bounds.minY + $0.dimensions(in: .unspecified)[guide] }
    }
}

/// Names a figure whose last shown value outlives the panel.
struct SeenFigure: Hashable {
    let vin: String
    let name: String
}

/// The value each figure showed when the reader last looked.
///
/// The panel is rebuilt every time it opens, and a charge moves while it is closed, so without
/// this the reader would only ever see the finished number. Kept in memory only.
@MainActor
final class SeenFigureLedger: VehicleMemoryCaching {
    static let shared = SeenFigureLedger()

    private var values: [SeenFigure: Double] = [:]

    init(registry: VehicleMemoryCacheRegistry = .shared) {
        registry.register(self)
    }

    func last(_ figure: SeenFigure) -> Double? { values[figure] }
    func record(_ value: Double, for figure: SeenFigure) { values[figure] = value }

    func dropCachedVehicles(_ scope: VehicleScope) {
        values = values.filter { !scope.covers($0.key.vin) }
    }

    func dropCachedSnapshots(_ scope: VehicleScope) { dropCachedVehicles(scope) }
}

/// A reading that counts to its next value instead of being replaced by it.
///
/// A new reading that lands mid-count continues from the number on screen. VoiceOver is given the
/// real reading throughout: the numbers in between are not reports from the car.
struct CountingFigure: View {
    let value: Double?
    var figure: SeenFigure?

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var shown: Double?
    @State private var hasArrived = false

    init(_ value: Double?, figure: SeenFigure? = nil) {
        self.value = value?.rounded()
        self.figure = figure
        _shown = State(initialValue: Self.opening(value?.rounded(), figure: figure))
    }

    var body: some View {
        Group {
            if let shown {
                OdometerText(value: shown)
                    // The wheels would still turn if the value were animated, so under Reduce
                    // Motion each number is its own view and the two cross-fade.
                    .id(reduceMotion ? shown : 0)
                    .transition(.opacity)
            } else {
                Text("–").transition(.opacity)
            }
        }
        .monospacedDigit()
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(value.map { String(format: "%.0f", locale: L10n.displayLocale, $0) } ?? "–")
        .task(id: value) { await count() }
    }

    @MainActor
    static func opening(_ value: Double?, figure: SeenFigure?) -> Double? {
        guard let value else { return nil }
        guard !Motion.prefersReducedMotion, let figure else { return value }
        return SeenFigureLedger.shared.last(figure) ?? value
    }

    private func count() async {
        let opening = !hasArrived
        hasArrived = true
        if let value, let figure { SeenFigureLedger.shared.record(value, for: figure) }
        guard shown != value else { return }
        guard let from = shown, let value, !reduceMotion else {
            withAnimation(.easeOut(duration: Motion.fast)) { shown = value }
            return
        }
        if opening {
            try? await Task.sleep(for: .seconds(CountingDelay.afterPanelArrival))
            guard !Task.isCancelled else { return }
        }
        withAnimation(CountPace.animation(from: from, to: value)) { shown = value }
    }
}

enum CountingDelay {
    /// Long enough for the panel to be there before the first number moves.
    static let afterPanelArrival: TimeInterval = 0.3
}
