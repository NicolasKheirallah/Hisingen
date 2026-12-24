import HisingenIntents
import SwiftUI
import WidgetKit

/// Every car the app has a reading for, one row each. It reads the same garage file the Edit
/// sheet lists, so a removed car is gone as soon as the app rewrites it.
struct GarageWidgetEntry: TimelineEntry, Equatable, Sendable {
    let date: Date
    let cars: [VehicleWidgetSnapshot]

    /// A reading this old no longer describes the car as it is now.
    static let staleAfter: TimeInterval = 24 * 3_600

    func isStale(_ car: VehicleWidgetSnapshot) -> Bool {
        date.timeIntervalSince(car.fetchedAt) >= Self.staleAfter
    }

    /// An older app writes no garage file; its active car is still worth showing.
    static func load(now: Date, directory: URL? = nil) -> GarageWidgetEntry {
        let garage = WidgetSnapshotStore.loadGarage(directory: directory)
        let cars = garage.isEmpty ? [WidgetSnapshotStore.load(directory: directory)].compactMap { $0 } : garage
        return GarageWidgetEntry(date: now, cars: cars)
    }
}

struct GarageTimelineProvider: TimelineProvider {
    func placeholder(in context: Context) -> GarageWidgetEntry { GarageWidgetEntry(date: Date(), cars: []) }

    func getSnapshot(in context: Context, completion: @escaping @Sendable (GarageWidgetEntry) -> Void) {
        completion(.load(now: Date()))
    }

    func getTimeline(in context: Context, completion: @escaping @Sendable (Timeline<GarageWidgetEntry>) -> Void) {
        let now = Date()
        completion(Timeline(entries: [.load(now: now)], policy: .after(now.addingTimeInterval(900))))
    }
}

struct GarageWidget: Widget {
    var body: some WidgetConfiguration {
        StaticConfiguration(kind: "io.kheirallah.hisingen.garage", provider: GarageTimelineProvider()) { entry in
            GarageWidgetView(entry: entry)
        }
        .configurationDisplayName("All cars")
        .description("Battery, charging and reading age for every car, as the app last read them.")
        .supportedFamilies([.systemMedium, .systemLarge])
    }
}

struct GarageWidgetView: View {
    let entry: GarageWidgetEntry

    @Environment(\.widgetFamily) private var family

    private var limit: Int { family == .systemLarge ? 6 : 3 }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            if entry.cars.isEmpty {
                Text(WidgetL10n.text("No vehicle data yet", nil))
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            } else {
                ForEach(entry.cars.prefix(limit), id: \.vin) { row($0) }
                if entry.cars.count > limit {
                    Text(WidgetL10n.format("%d more", entry.cars[0].languageCode, entry.cars.count - limit))
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .containerBackground(.background, for: .widget)
    }

    private func row(_ car: VehicleWidgetSnapshot) -> some View {
        let age = car.checkedLine(now: entry.date)
        let detail = entry.isStale(car)
            ? WidgetL10n.format("Old reading. %@", car.languageCode, age)
            : [car.chargingText, age].compactMap { $0 }.joined(separator: " · ")
        return Link(destination: VehicleWidgetEntry.filled(car, now: entry.date).link) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                VStack(alignment: .leading, spacing: 1) {
                    Text(car.name).font(.system(size: 13)).lineLimit(1)
                    Text(detail).font(.system(size: 10)).lineLimit(1).foregroundStyle(.secondary)
                }
                Spacer(minLength: 8)
                Text(car.batteryText ?? "–")
                    .font(.system(size: 18))
                    .foregroundStyle(entry.isStale(car) ? .secondary : .primary)
            }
            .accessibilityElement(children: .combine)
        }
    }
}
