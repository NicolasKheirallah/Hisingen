import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The journeys of the period that repeat, each with how many trips and readings it rests on.
@MainActor
struct RepeatedRoutesSection: View {
    let trips: [TripHistoryEntry]
    let places: [NamedPlace]
    let preferences: PreferencesStore

    @State private var expanded = false

    var body: some View {
        let routes = RepeatedRoutes.routes(from: trips)
        if !routes.isEmpty {
            DisclosureGroup(isExpanded: $expanded) {
                VStack(alignment: .leading, spacing: 8) {
                    ForEach(routes.prefix(5)) { row($0) }
                    note(L10n.text("Trips count as one route when both ends are within 300 m and the distance within 15 %."))
                }
                .padding(.top, 4)
            } label: {
                Label(L10n.format("Repeated routes (%d)", routes.count), systemImage: "repeat")
                    .hisType(.micro, weight: .medium)
                    .foregroundStyle(.secondary)
            }
            .disclosureGroupStyle(WholeRowDisclosureStyle())
        }
    }

    private func row(_ route: RepeatedRoutes.Route) -> some View {
        let temperatures = route.temperatures
        let consumption = route.consumption
        let count = route.trips.count
        return VStack(alignment: .leading, spacing: 2) {
            Text(title(route)).hisType(.caption, weight: .semibold)
            note(L10n.format("%d trips · usually %@ and %@", count,
                             Format.distance(km: route.medianDistanceKm, decimals: 1, unit: preferences.distanceUnit),
                             minutes(route.medianDuration)))
            note(L10n.format("Journey time from %@ to %@. Latest: %@.",
                             minutes(route.durations.lowerBound), minutes(route.durations.upperBound),
                             minutes(route.latest.duration)))
            if let range = temperatures.range {
                note(L10n.format("%@ to %@, known for %d of %d trips.",
                                 Format.temperature(celsius: range.lowerBound, unit: preferences.temperatureUnit),
                                 Format.temperature(celsius: range.upperBound, unit: preferences.temperatureUnit),
                                 temperatures.count, count))
            } else {
                note(L10n.text("No temperature readings on this route."))
            }
            if let median = consumption.median {
                note(L10n.format("Usually %@, known for %d of %d trips.",
                                 Format.energyConsumption(kwhPer100Km: median, unit: preferences.energyConsumptionUnit),
                                 consumption.count, count))
            } else {
                note(L10n.text("No trip on this route has an energy figure of its own."))
            }
        }
        .accessibilityElement(children: .combine)
    }

    private func title(_ route: RepeatedRoutes.Route) -> String {
        let trip = route.latest
        func name(_ latitude: Double?, _ longitude: Double?) -> String {
            guard !preferences.privacyRedactionEnabled,
                  let place = NamedPlace.at(latitude: latitude, longitude: longitude, in: places)
            else { return L10n.text("Unnamed place") }
            return place.name
        }
        return L10n.format("%@ to %@", name(trip.startLatitude, trip.startLongitude),
                           name(trip.endLatitude, trip.endLongitude))
    }

    private func minutes(_ duration: TimeInterval) -> String {
        Format.shortDuration(minutes: max(1, Int(duration / 60)))
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.micro).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}
