import MapKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

struct TripMapView: View {
    let data: TripMapData

    @AppStorage(PreferencesStore.privacyRedactionKey) private var redacted = false

    var body: some View {
        if redacted {
            Text(L10n.text("Trip positions are hidden while Screenshot Privacy Mode is on."))
                .hisType(.micro).foregroundStyle(.secondary)
        } else if !data.isEmpty {
            VStack(alignment: .leading, spacing: 4) {
                Map(interactionModes: []) {
                    if let start = data.start {
                        Marker(L10n.text("Start"), systemImage: "flag", coordinate: coordinate(start))
                            .tint(HisingenTheme.ink)
                    }
                    if let end = data.end {
                        Marker(L10n.text("End"), systemImage: "flag.checkered", coordinate: coordinate(end))
                            .tint(HisingenTheme.ink)
                    }
                    ForEach(Array(data.recorded.enumerated()), id: \.offset) { _, point in
                        Annotation("", coordinate: coordinate(point)) {
                            Circle().fill(HisingenTheme.ink).frame(width: 6, height: 6)
                        }
                    }
                }
                .frame(height: 160)
                .accessibilityLabel(L10n.text("Map of the trip"))
                .accessibilityValue(summary)
                Text(summary)
                    .hisType(.micro).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var summary: String {
        data.recorded.isEmpty
            ? L10n.text("Start and end only. The road taken was not recorded.")
            : L10n.format("Flags mark the ends, dots the %d positions recorded on the way. No route is drawn.",
                          data.recorded.count)
    }

    private func coordinate(_ point: TripMapData.Point) -> CLLocationCoordinate2D {
        CLLocationCoordinate2D(latitude: point.latitude, longitude: point.longitude)
    }
}
