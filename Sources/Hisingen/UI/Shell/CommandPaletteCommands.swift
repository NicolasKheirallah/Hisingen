@testable import HisingenDomain
@testable import HisingenSupport

/// The vehicle commands ⌘K offers. They pass the same gate as the buttons on Now and Plan, so the
/// palette never lists a command the car lacks or sends one a button would refuse.
@MainActor
struct CommandPaletteCommands {
    struct Offer {
        let item: CommandPaletteItem
        let command: RemoteCommand
    }

    let gate: ControlsCommandGate

    private var state: VehicleState { gate.state }

    func command(for id: String) -> RemoteCommand? { offers().first { $0.item.id == id }?.command }

    func offers() -> [Offer] {
        let openings = state.exteriorStatus
        let honk = state.otaCapabilities?.honkFlashMode?.permits(.honkAndFlash) ?? true
        let climate = AutomationCommandPolicy.SavedClimate(preferences: gate.preferences).startCommand
            .adapted(to: state.capabilityProfile, settings: state.otaCapabilities?.controlSettings)
        var out: [Offer?] = []
        out += pair(on: .lock, off: .unlock, isOn: openings?.isLocked, reading: .locks,
                    symbols: ("lock", "lock.open"), terms: "locks")
        out += pair(on: climate, off: .stopClimate, isOn: state.climateStatus.map { _ in state.isClimateActive },
                    reading: .climateStatus, symbols: ("fan", "fan.slash"), terms: "climate")
        out += pair(on: .startPreCleaning, off: .stopPreCleaning, isOn: state.airQuality?.cleaningState.isOn,
                    reading: .airQuality, symbols: ("aqi.medium", "aqi.medium"), terms: "airCleaning")
        out += pair(on: .openTailgate, off: .closeTailgate, isOn: openings?.isTailgateOpen, reading: .openings,
                    symbols: ("car.side.rear.open", "car.side"), terms: "tailgate")
        // A partly open window can be opened further or closed, so both stay unless all are shut.
        let windows = openings?.windowStates ?? []
        let anyOpen = windows.isEmpty || windows.contains(.unknown) ? nil : windows.contains { $0 == .open || $0 == .ajar }
        out.append(offer(.closeWindows, symbol: "car.window.left", terms: "windows",
                         when: anyOpen != false || !state.hasFreshReading(.openings)))
        out.append(offer(.openWindows, symbol: "car.window.left", terms: "windows"))
        out.append(offer(honk ? .honkAndFlash : .flashLights, symbol: "light.beacon.max", terms: "locate"))
        out.append(offer(.startChargingOverride, symbol: "bolt", terms: "charging"))
        out.append(offer(.stopChargingOverride, symbol: "calendar.badge.clock", terms: "charging"))

        // One row for every value, so they wait for a query instead of filling the list.
        let bounds = VehicleChargeBounds(capabilities: state.otaCapabilities)
        let diagnostics = state.energy.diagnostics
        let target = state.energy.targetPercentage
        for value in bounds.targetPresets(step: 5) where value != diagnostics?.unappliedTargetPercentage(current: target) ?? target {
            out.append(offer(.setChargeTarget(value), symbol: "battery.75percent", terms: "chargeLimit", suffix: ":\(value)"))
        }
        let amps = state.energy.currentLimitAmps
        for value in bounds.amperageRange where value != diagnostics?.unappliedLimitAmps(current: amps) ?? amps {
            out.append(offer(.setAmpLimit(value), symbol: "gauge.with.needle", terms: "currentLimit", suffix: ":\(value)"))
        }
        return out.compactMap { $0 }
    }

    /// The verb that fits what the car last said, or both when that is unknown or too old to go by.
    private func pair(on: RemoteCommand, off: RemoteCommand, isOn: Bool?, reading: VehicleReading,
                      symbols: (String, String), terms: String) -> [Offer?] {
        let known = state.hasFreshReading(reading) ? isOn : nil
        return [offer(on, symbol: symbols.0, terms: terms, when: known != true),
                offer(off, symbol: symbols.1, terms: terms, when: known != false)]
    }

    private func offer(_ command: RemoteCommand, symbol: String, terms: String,
                       suffix: String? = nil, when shown: Bool = true) -> Offer? {
        guard shown else { return nil }
        let availability = gate.availability(command)
        let termsKey = "palette.terms.\(terms)"
        switch availability {
        case .disabledBySettings, .unsupportedByVehicle, .unimplementedByProvider, .notVehicleOwner: return nil
        case .available, .unavailableWhileBusy, .unavailableUntilRefresh, .requiresAccountApproval, .invalidSettings: break
        }
        return Offer(
            item: CommandPaletteItem(
                id: "cmd:\(command.identifier)\(suffix ?? "")",
                title: command.title(temperatureUnit: gate.preferences.temperatureUnit),
                subtitle: availability.shortReason, symbol: symbol, category: .command,
                keywords: [L10n.text(termsKey)],
                isEnabled: availability.isAvailable, searchOnly: suffix != nil
            ),
            command: command
        )
    }
}
