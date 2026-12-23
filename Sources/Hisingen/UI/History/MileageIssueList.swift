import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The findings of the mileage check, each with the trip to fix or a way to accept it.
@MainActor
struct MileageIssueList: View {
    let issues: [MileageCheck.Issue]
    let acknowledged: Set<String>
    let unit: DistanceUnit
    let open: (TripHistoryEntry) -> Void
    let setAcknowledged: (MileageCheck.Issue, Bool) -> Void

    var body: some View {
        let remaining = issues.count { !acknowledged.contains($0.id) }
        VStack(alignment: .leading, spacing: 6) {
            Text(remaining == 0 ? L10n.text("Every finding is accepted.")
                                : L10n.format("%d things to check before you export", remaining))
                .hisType(.caption, weight: .semibold)
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 8) {
                    ForEach(issues) { row($0) }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(height: min(180, CGFloat(issues.count) * 56))
        }
    }

    private func row(_ issue: MileageCheck.Issue) -> some View {
        let accepted = acknowledged.contains(issue.id)
        return VStack(alignment: .leading, spacing: 3) {
            Text(Self.describe(issue, unit: unit))
                .hisType(.micro)
                .foregroundStyle(accepted ? .secondary : .primary)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 8) {
                Button(L10n.text("Open Trip")) { open(issue.trip) }
                Button(accepted ? L10n.text("Flag Again") : L10n.text("Accept as Is")) {
                    setAcknowledged(issue, !accepted)
                }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.mini)
        }
    }

    static func describe(_ issue: MileageCheck.Issue, unit: DistanceUnit) -> String {
        let when = Format.dateTimeFormatter.string(from: issue.trip.startedAt)
        func distance(_ km: Double) -> String { Format.distance(km: km, decimals: 1, unit: unit) }
        return switch issue.kind {
        case .missingReason:
            L10n.format("%@: a business trip without a reason.", when)
        case .overlap(let other):
            L10n.format("%@: overlaps the trip that started %@.", when,
                        Format.dateTimeFormatter.string(from: other.startedAt))
        case .odometerGap(_, let km) where km > 0:
            L10n.format("%@: %@ on the odometer before this trip is not in the log.", when, distance(km))
        case .odometerGap(_, let km):
            L10n.format("%@: the odometer starts %@ below where the previous trip ended.", when, distance(-km))
        case .odometerMismatch(let km):
            L10n.format("%@: the odometer readings give %@, but the trip says %@.", when,
                        distance(km), distance(issue.trip.distanceKm))
        }
    }
}
