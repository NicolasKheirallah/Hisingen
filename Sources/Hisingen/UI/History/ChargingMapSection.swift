import MapKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Where charging happened, as pins and as a table that says the same in words.
struct ChargingMapSection: View {
    let rows: [HistoryInsights.LocationCostRow]
    let savedLocations: [ChargeLocationSnapshot]
    let namedPlaces: [NamedPlace]

    @Environment(\.preferencesStore) private var preferences
    @AppStorage(PreferencesStore.privacyRedactionKey) private var redacted = false
    @State private var expanded = false
    @State private var privatePlaces: Set<String> = []

    var body: some View {
        DisclosureGroup(isExpanded: $expanded) {
            if redacted {
                Text(L10n.text("The charging map is hidden while Screenshot Privacy Mode is on."))
                    .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                content(ChargingMapData(rows: rows, savedLocations: savedLocations,
                                        namedPlaces: namedPlaces, privatePlaces: privatePlaces))
            }
        } label: {
            Text(L10n.text("Charging Map")).hisType(.caption, weight: .semibold)
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .onAppear { privatePlaces = preferences.chargingMapPrivatePlaces }
    }

    private func content(_ data: ChargingMapData) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            let pinned = data.places.filter { $0.latitude != nil && $0.longitude != nil }
            if !pinned.isEmpty {
                Map(interactionModes: []) {
                    ForEach(pinned) { place in
                        Marker(place.name, coordinate: CLLocationCoordinate2D(
                            latitude: place.latitude ?? 0, longitude: place.longitude ?? 0))
                            .tint(HisingenTheme.ink)
                    }
                }
                .id(pinned.map(\.name).joined())
                .frame(height: 180)
                .accessibilityLabel(L10n.text("Charging Map"))
                .accessibilityValue(L10n.text("The table below lists the same places."))
            }
            ForEach(data.places) { place in
                HStack(alignment: .top, spacing: 8) {
                    VStack(alignment: .leading, spacing: 1) {
                        Text(place.name).hisType(.caption, weight: .medium)
                        Text(L10n.format("Charges: %d · %@", place.sessionCount, Format.energyKwh(place.energyKwh)))
                            .hisType(.micro).foregroundStyle(.secondary)
                    }
                    Spacer(minLength: 6)
                    VStack(alignment: .trailing, spacing: 1) {
                        ForEach(place.rows) { row in
                            if let cost = row.totalCost, let currency = row.currency {
                                Text(Format.currency(cost, symbol: currency)).hisType(.caption).monospacedDigit()
                            }
                        }
                    }
                    Button {
                        setPrivate(place.name, true)
                    } label: {
                        Image(systemName: "eye.slash")
                    }
                    .buttonStyle(.pressable)
                    .help(L10n.text("Keep this place off the charging map"))
                    .accessibilityLabel(L10n.format("Keep %@ off the charging map", place.name))
                }
                .accessibilityElement(children: .contain)
            }
            if !data.privateNames.isEmpty {
                Button(L10n.format("Show private places (%d)", data.privateNames.count)) {
                    for name in data.privateNames { setPrivate(name, false) }
                }
                .buttonStyle(.pressable)
                .hisType(.micro)
            }
        }
    }

    private func setPrivate(_ name: String, _ hidden: Bool) {
        if hidden { privatePlaces.insert(name.lowercased()) } else { privatePlaces.remove(name.lowercased()) }
        preferences.chargingMapPrivatePlaces = privatePlaces
    }
}
