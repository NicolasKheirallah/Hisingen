import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension EnvironmentValues {
    @Entry var panelVisitID: UUID? = nil
}

/// Only the readings shown in the comparison survive closing the panel. No location or artwork.
@MainActor
@Observable
final class PanelVisitHistory: VehicleMemoryCaching {
    static let shared = PanelVisitHistory()

    struct Sample: Equatable {
        let vin: String
        let fetched: Date
        let dates: [VehicleReading: Date]
        let battery: Double?
        let range: Int?
        let charging: ChargingState?
        let warnings: [VehicleWarning: Bool]

        init?(_ state: VehicleState) {
            vin = state.identity.vin.normalizedVIN
            guard !vin.isEmpty, !state.freshness.isCached else { return nil }
            fetched = state.fetchedAt
            var times: [VehicleReading: Date] = [:]
            for reading in [VehicleReading.battery, .range, .charging, .health]
            where state.hasFreshReading(reading, now: state.fetchedAt) {
                times[reading] = state.reportedDate(for: reading)
            }
            dates = times
            battery = state.energy.batteryPercentage.flatMap { (0...100).contains($0) ? $0 : nil }
            range = state.energy.rangeKm.flatMap { $0 >= 0 ? $0 : nil }
            let pending = state.commandState.receipts.contains {
                $0.status.isAwaiting && $0.command?.descriptor.displayField == .chargingState
            }
            charging = !pending && state.energy.chargingState.isRecognised ? state.energy.chargingState : nil
            var known: [VehicleWarning: Bool] = [:]
            if let details = state.maintenance.details {
                for warning in details.reportedWarnings { known[warning] = details.warnings.contains(warning) }
            }
            warnings = known
        }
    }

    struct Change: Identifiable {
        let id: String
        let title: String
        let summary: String
    }

    private struct Baseline {
        let sample: Sample?
        let viewed: Date
    }

    @ObservationIgnored private var latest: [String: Baseline] = [:]
    private var visits: [UUID: [String: Baseline]] = [:]

    @ObservationIgnored private var arrivedCards: Set<UUID> = []

    func cardsHaveArrived(_ visit: UUID) -> Bool { arrivedCards.contains(visit) }
    func markCardsArrived(_ visit: UUID) { arrivedCards.insert(visit) }

    init(registry: VehicleMemoryCacheRegistry = .shared) {
        registry.register(self)
    }

    func record(_ sample: Sample, visit: UUID, now: Date = Date()) {
        let vin = sample.vin
        if visits[visit]?[vin] == nil {
            visits[visit, default: [:]][vin] = latest[vin] ?? Baseline(sample: nil, viewed: now)
        }
        guard sample.fetched >= (latest[vin]?.sample?.fetched ?? .distantPast) else { return }
        latest[vin] = Baseline(sample: sample, viewed: now)
    }

    func close(_ visit: UUID) {
        visits[visit] = nil
        arrivedCards.remove(visit)
    }

    func dropCachedVehicles(_ scope: VehicleScope) {
        latest = latest.filter { !scope.covers($0.key) }
        visits = visits.mapValues { entries in entries.filter { !scope.covers($0.key) } }
    }

    func dropCachedSnapshots(_ scope: VehicleScope) { dropCachedVehicles(scope) }

    func changes(_ current: Sample, visit: UUID, unit: DistanceUnit) -> (since: Date, rows: [Change])? {
        guard let baseline = visits[visit]?[current.vin], let old = baseline.sample,
              current.fetched > old.fetched else { return nil }
        var rows: [Change] = []
        func add(_ reading: VehicleReading, _ before: String?, _ after: String?, warning: VehicleWarning? = nil) {
            guard let before, let after, before != after,
                  let start = old.dates[reading], let end = current.dates[reading], end > start else { return }
            rows.append(Change(id: warning?.rawValue ?? reading.rawValue, title: warning?.displayName ?? reading.title,
                               summary: L10n.format("%@ to %@", before, after)))
        }
        add(.battery, old.battery.map { Format.percent($0) }, current.battery.map { Format.percent($0) })
        add(.range, old.range.map { Format.distance(km: $0, unit: unit) },
            current.range.map { Format.distance(km: $0, unit: unit) })
        add(.charging, old.charging?.displayName, current.charging?.displayName)
        func status(_ active: Bool) -> String { active ? L10n.text("Active") : L10n.text("Clear") }
        for warning in VehicleWarning.allCases {
            add(.health, old.warnings[warning].map(status), current.warnings[warning].map(status), warning: warning)
        }
        return rows.isEmpty ? nil : (baseline.viewed, rows)
    }
}

struct PanelVisitChanges: View {
    let state: VehicleState
    @Environment(\.panelVisitID) private var visit
    @Environment(\.preferencesStore) private var preferences
    @State private var expanded = false

    var body: some View {
        if let visit, !preferences.privacyRedactionEnabled, let sample = PanelVisitHistory.Sample(state) {
            let history = PanelVisitHistory.shared
            VStack(alignment: .leading, spacing: 0) {
                if let result = history.changes(sample, visit: visit, unit: preferences.distanceUnit) {
                    DisclosureGroup(isExpanded: $expanded) {
                        ForEach(result.rows) { row in
                            KVRow(row.title, row.summary, symbol: "clock")
                        }
                    } label: {
                        VStack(alignment: .leading, spacing: 3) {
                            Text(L10n.text("Since last visit")).hisType(.body, weight: .medium)
                            Text(Format.dateTimeFormatter.string(from: result.since)).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        }
                    }
                }
            }
            .onChange(of: sample, initial: true) { _, value in history.record(value, visit: visit) }
        }
    }
}
