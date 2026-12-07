import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SolarSurplusAdviceLine: View {
    let state: VehicleState
    let array: SolarArray
    let forecast: SolarForecastOutcome?
    let drawKw: Double
    @ObservedObject private var homeCharging: HomeChargingModel
    @ObservedObject private var tibber: TibberLiveModel
    @ObservedObject private var perific: HouseMeterModel

    init(state: VehicleState, array: SolarArray, forecast: SolarForecastOutcome?, drawKw: Double,
         homeCharging: HomeChargingModel) {
        self.state = state
        self.array = array
        self.forecast = forecast
        self.drawKw = drawKw
        self.homeCharging = homeCharging
        self.tibber = homeCharging.tibberLive
        self.perific = homeCharging.houseMeter
    }

    var body: some View {
        TimelineView(.periodic(from: .now, by: 30)) { context in
            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("Solar charging advice"))
                    .hisType(.caption, weight: .semibold)
                advice(at: context.date)
            }
        }
    }

    @ViewBuilder
    private func advice(at now: Date) -> some View {
        if let pairing = homeCharging.chargingPairing(for: state),
           let home = state.savedChargeLocations.first(where: { $0.id == pairing.locationID }),
           home.latitude != nil, home.longitude != nil {
            if isAtHome(pairing, at: now) {
                readings(home: home, at: now)
            } else {
                note(L10n.text("Solar advice is available at the paired charger."))
            }
        } else {
            note(L10n.text("Link a charger to a saved charge location to see solar advice."))
        }
    }

    private func isAtHome(_ pairing: HomeChargingPairing, at now: Date) -> Bool {
        guard !state.freshness.isCached else { return false }
        if pairing.isAtPairedLocation(state.chargeLocationPresence),
           let reportedAt = state.location?.timestamp,
           SolarSurplusAdvisor.isCurrent(reportedAt, now: now, limit: SolarSurplusAdvisor.maximumParkedReadingAge) {
            return true
        }
        let cable = homeCharging.telemetry(for: pairing).connectorEvidence(now: now, vehicleConnection: nil)
        return !pairing.isSharedCharger && cable.connected == true && cable.evidence == .confirmedByCharger
    }

    @ViewBuilder
    private func readings(home: ChargeLocationSnapshot, at now: Date) -> some View {
        if state.energy.chargingState == .discharging {
            note(L10n.text("Discharging"))
        } else if case .forecast(let forecast, let place) = forecast {
            if SolarSurplusAdvisor.matches(place, home: home) {
                result(forecast, now: now)
            } else {
                note(L10n.text("Choose the paired charge location for this forecast."))
            }
        } else {
            note(L10n.text("The solar forecast is unavailable right now"))
        }
    }

    @ViewBuilder
    private func result(_ forecast: SolarForecast, now: Date) -> some View {
        let battery = SolarSurplusAdvisor.Battery(
            percent: state.energy.batteryPercentage, targetPercent: state.energy.targetPercentage.map(Double.init),
            reportedAt: state.reportedDate(for: .battery), isCached: state.freshness.isCached
                || state.freshness.readingObservations?[.battery]?.isCached == true,
            isCharging: state.isCharging
        )
        let grid = SolarSurplusAdvisor.gridExport(
            tibber: tibber.link == .live ? tibber.reading : nil,
            perific: perific.link == .live ? perific.reading : nil,
            now: now
        )
        switch SolarSurplusAdvisor.evaluate(battery: battery, drawKw: drawKw, grid: grid, array: array,
                                             forecast: forecast, now: now) {
        case .needsBattery:
            note(L10n.text("Solar advice needs a current battery reading and charge limit."))
        case .chargeLimitReached:
            note(L10n.text("Charging complete"))
        case .needsGridExport:
            note(L10n.text("Waiting for a live grid reading with export data."))
        case .needsForecast:
            note(L10n.text("The solar forecast is unavailable right now"))
        case .available(let export, let output, let advice, let next):
            let source = export.source == .tibber ? "Tibber Pulse"
                : L10n.format("%@ %@", "Perific", L10n.text("(estimated)"))
            KVRow(L10n.text("Grid export"), Format.powerKw(export.kw), info: L10n.format("Source: %@", source))
            KVRow(L10n.text("Estimated panel output"), Format.powerKw(output.kw))
            switch advice {
            case .alreadyCharging:
                note(L10n.text("Charging"))
            case .coversPlannedDraw:
                note(L10n.text("Grid export and forecast output cover the planned charging rate."))
            case .belowPlannedDraw:
                note(L10n.text("Grid export or forecast output is below the planned charging rate."))
            }
            if let next {
                let time = Format.shortTime(date: next.start, timeZone: forecast.timeZone)
                let label = next.start.formatted(
                    Date.FormatStyle(locale: L10n.displayLocale, timeZone: forecast.timeZone).month(.abbreviated).day()
                )
                note(L10n.format("Stronger sun forecast at %@.", L10n.format("%@ · %@", label, time)))
            }
        }
    }

    private func note(_ message: String) -> some View {
        Text(message)
            .hisType(.micro)
            .foregroundStyle(HisingenTheme.inkMuted)
            .hisCaptionLeading()
            .fixedSize(horizontal: false, vertical: true)
    }
}
