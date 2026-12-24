import MapKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// A still map of the last reported position. It takes no gestures, so scrolling the panel
/// never pans it, and VoiceOver gets the age in words.
struct ParkingMapView: View {
    let latitude: Double
    let longitude: Double
    let observedAt: Date?
    var rangeKm: Double? = nil
    var batteryPercent: Double? = nil
    var distanceUnit: DistanceUnit = .kilometers

    @AppStorage("range_circle_shown") private var showsRange = false
    @AppStorage("range_circle_reserve_percent") private var reserve = RangeCircle.defaultReservePercent

    private var radiusKm: Double? {
        showsRange ? RangeCircle.radiusKm(rangeKm: rangeKm, batteryPercent: batteryPercent, reservePercent: reserve) : nil
    }

    var body: some View {
        let coordinate = CLLocationCoordinate2D(latitude: latitude, longitude: longitude)
        let radius = radiusKm
        VStack(alignment: .leading, spacing: 4) {
            Map(initialPosition: .region(MKCoordinateRegion(
                center: coordinate, latitudinalMeters: radius.map { $0 * 2_300 } ?? 400,
                longitudinalMeters: radius.map { $0 * 2_300 } ?? 400)),
                interactionModes: []) {
                Marker(L10n.text("Car"), systemImage: "car", coordinate: coordinate)
                    .tint(HisingenTheme.ink)
                if let radius {
                    MapCircle(center: coordinate, radius: radius * 1_000)
                        .foregroundStyle(HisingenTheme.ink.opacity(0.08))
                        .stroke(HisingenTheme.ink, lineWidth: 1)
                }
            }
            .id("\(latitude),\(longitude),\(Int(radius ?? 0))")
            .frame(height: radius == nil ? 150 : 220)
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(L10n.text("Map of the parking position"))
            .accessibilityValue(Self.ageText(observedAt))
            if rangeKm != nil, batteryPercent != nil {
                Toggle(L10n.text("Show range circle"), isOn: $showsRange)
                    .toggleStyle(.checkbox)
                    .hisType(.caption)
                if showsRange {
                    Stepper(L10n.format("Reserve kept back: %d%%", reserve), value: $reserve, in: 0...50, step: 5)
                        .hisType(.caption)
                    Text(radius.map {
                        L10n.format("Straight-line radius %@. Roads are longer, so you can reach less than this.",
                                    Format.distance(km: $0, decimals: 0, unit: distanceUnit))
                    } ?? L10n.text("The charge is at or below the reserve."))
                        .hisType(.micro)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
    }

    nonisolated static func ageText(_ observedAt: Date?, now: Date = Date()) -> String {
        guard let observedAt else { return L10n.text("Position age not reported.") }
        return L10n.format("Position reported %@.", Format.relativeAge(since: observedAt, now: now))
    }
}
