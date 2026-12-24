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
                routeNote(logDerived.routes.isEmpty
                          ? L10n.text("A route shows here once you have driven it three times.")
                          : L10n.text("Trips count as one route when both ends are within 300 m and the distance within 15 %."))
                if !logDerived.mapPlaces.isEmpty { placesMap }
            }
        }
    }

    private func routeRow(_ route: RepeatedRoutes.Route) -> some View {
        let ends = tripEnds(route.latest)
        let unnamed = L10n.text("Unnamed place")
        let count = route.trips.count
        let temperatures = route.temperatures
        let consumption = route.consumption
        func minutes(_ duration: TimeInterval) -> String { Format.shortDuration(minutes: max(1, Int(duration / 60))) }
        return VStack(alignment: .leading, spacing: 2) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text("\(ends.start ?? unnamed) → \(ends.end ?? unnamed)")
                    .hisType(.body, weight: .medium).foregroundStyle(HisingenTheme.ink)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 8)
                Text(Format.distance(km: route.medianDistanceKm, decimals: 1, unit: preferences.distanceUnit))
                    .hisType(.body, weight: .semibold).monospacedDigit()
            }
            routeNote([L10n.format("%d trips", count), minutes(route.medianDuration)].joined(separator: " · "))
            routeNote(L10n.format("Journey time from %@ to %@. Latest: %@.", minutes(route.durations.lowerBound),
                                  minutes(route.durations.upperBound), minutes(route.latest.duration)))
            if let median = consumption.median {
                routeNote(L10n.format("Usually %@, known for %d of %d trips.",
                                      preferences.energyConsumptionUnit.format(kwhPer100Km: median), consumption.count, count))
            }
            if let range = temperatures.range {
                routeNote(L10n.format("%@ to %@, known for %d of %d trips.",
                                      Format.temperature(celsius: range.lowerBound, unit: preferences.temperatureUnit),
                                      Format.temperature(celsius: range.upperBound, unit: preferences.temperatureUnit),
                                      temperatures.count, count))
            }
        }
        .padding(.vertical, 2)
        .accessibilityElement(children: .combine)
    }

    private func routeNote(_ text: String) -> some View {
        Text(text).hisType(.label).foregroundStyle(HisingenTheme.inkMuted).fixedSize(horizontal: false, vertical: true)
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
