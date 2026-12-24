import MapKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – the drives made again and again, and a map of where the car stopped.

extension HistoryDashboardView {
    /// Hidden under screenshot privacy: every line of it is a place.
    var showsRoutes: Bool {
        !preferences.privacyRedactionEnabled && (!logDerived.routes.isEmpty || !logDerived.mapPlaces.isEmpty)
    }

    var routesCard: some View {
        HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "map", title: L10n.text("Places and Routes"), color: HisingenTheme.ink)
                ForEach(logDerived.routes.prefix(6)) { route in
                    routeRow(route)
                    if route.id != logDerived.routes.prefix(6).last?.id { Divider().opacity(HisingenTheme.dividerOpacity) }
                }
                if logDerived.routes.isEmpty {
                    Text(L10n.text("A route shows here once you have driven it three times."))
                        .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                }
                if !logDerived.mapPlaces.isEmpty { placesMap }
            }
        }
    }

    private func routeRow(_ route: RepeatedRoute) -> some View {
        let unnamed = L10n.text("Unnamed place")
        var facts = [L10n.format("%d trips", route.count), Format.shortDuration(minutes: Int(route.averageMinutes.rounded()))]
        if let use = route.averageConsumption { facts.append(preferences.energyConsumptionUnit.format(kwhPer100Km: use)) }
        return HStack(alignment: .firstTextBaseline, spacing: 8) {
            VStack(alignment: .leading, spacing: 2) {
                Text("\(route.start ?? unnamed) → \(route.end ?? unnamed)")
                    .hisType(.body, weight: .medium).foregroundStyle(HisingenTheme.ink)
                    .fixedSize(horizontal: false, vertical: true)
                Text(facts.joined(separator: " · ")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            }
            Spacer(minLength: 8)
            Text(Format.distance(km: route.averageKm, decimals: 1, unit: preferences.distanceUnit))
                .hisType(.body, weight: .semibold).monospacedDigit()
        }
        .padding(.vertical, 2)
        .accessibilityElement(children: .combine)
    }

    /// The map asks Apple for the area it shows, so it waits for the reader to open it.
    @ViewBuilder
    private var placesMap: some View {
        if showsPlacesMap {
            Map(initialPosition: .automatic) {
                ForEach(logDerived.mapPlaces) { place in
                    Annotation(place.name ?? "", coordinate: CLLocationCoordinate2D(latitude: place.latitude, longitude: place.longitude)) {
                        Text(Format.count(place.count))
                            .hisType(.caption, weight: .semibold)
                            .monospacedDigit()
                            .foregroundStyle(HisingenTheme.canvas)
                            .padding(.horizontal, 5).padding(.vertical, 2)
                            .background(HisingenTheme.ink)
                            .accessibilityLabel(L10n.format("%@, %d trips", place.name ?? L10n.text("Unnamed place"), place.count))
                    }
                }
                ForEach(state.savedChargeLocations.filter { $0.latitude != nil && $0.longitude != nil }) { location in
                    Marker(location.alias.isEmpty ? L10n.text("Saved charge location") : location.alias, systemImage: "bolt.fill",
                           coordinate: CLLocationCoordinate2D(latitude: location.latitude ?? 0, longitude: location.longitude ?? 0))
                        .tint(HisingenTheme.chartInfo)
                }
            }
            .frame(height: 260)
            .accessibilityLabel(L10n.text("Map of where the car stopped"))
            Button(L10n.text("Hide Map")) { showsPlacesMap = false }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
        } else {
            HStack(spacing: 8) {
                Button(L10n.text("Show Map")) { showsPlacesMap = true }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                Text(L10n.text("Apple is asked for the map of the area shown."))
                    .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}
