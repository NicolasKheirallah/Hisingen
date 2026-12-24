import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The control cards under the car: what each one reports, and the command it sends.
extension NowInstrument {
    var visibleQuickControls: [NowQuickControl] {
        NowQuickControl.applicable(
            preferences.customNowControls(for: state.identity.vin) ?? preferences.nowQuickControls,
            features: preferences.features.enabled,
            hasElectricRange: state.powertrain.hasElectricRange,
            profile: state.capabilityProfile,
            supportsTrunkControl: state.otaCapabilities?.supportsTrunkControl == true
        )
    }

    @ViewBuilder
    func quickControlCard(_ control: NowQuickControl) -> some View {
        switch control {
        case .locks: doorsControl
        case .climate: climateControl
        case .charging: chargingControl
        case .chargeLimit: chargeLimitControl
        case .currentLimit: currentLimitControl
        case .airCleaning: airCleaningControl
        case .windows: windowsControl
        case .locate: locateControl
        case .tailgate: tailgateControl
        }
    }

    var quickStatusStrip: some View {
        let applicable = visibleQuickControls
        let controls = summaryOnly ? Array(applicable.prefix(1)) : applicable
        // Three across at most; four sit two by two so no card is left alone on a row.
        let columns = typeSize.isAccessibilitySize ? 1 : (controls.count == 4 ? 2 : max(1, min(3, controls.count)))
        return LazyVGrid(
            columns: Array(repeating: GridItem(.flexible(), spacing: ControlCardMetrics.gap, alignment: .top), count: columns),
            alignment: .leading, spacing: ControlCardMetrics.gap
        ) {
            ForEach(Array(controls.enumerated()), id: \.element) { index, control in
                quickControlCard(control)
                    .opacity(cardsShown || cardsArrived ? 1 : 0)
                    // A short stagger so the cards arrive in reading order. Capped, so a long
                    // selection does not keep the last card waiting.
                    .animation(
                        Motion.resolveCrossfade(Motion.interaction.delay(Double(min(index, 5)) * 0.03)),
                        value: cardsShown
                    )
                    .transition(.opacity)
            }
        }
        .onAppear {
            cardsShown = true
            if let panelVisit { PanelVisitHistory.shared.markCardsArrived(panelVisit) }
        }
        .hisAnimation(Motion.cardChange, value: controls)
    }

    var airCleaningControl: some View {
        let cleaning = state.airQuality?.cleaningState.known
        let command: RemoteCommand = cleaning == .on ? .stopPreCleaning : .startPreCleaning
        return quickControl(
            symbol: "aqi.medium",
            name: L10n.text("Air Cleaning"),
            value: cleaning?.displayName ?? L10n.text("Not reported"),
            reading: .airQuality, hasReading: cleaning != nil,
            activity: cleaning == .on && state.hasFreshReading(.airQuality) ? .running : nil,
            action: command.title(temperatureUnit: preferences.temperatureUnit),
            command: command
        )
    }

    static func windowSummary(_ states: [OpeningState]) -> String {
        let open = states.filter { $0 == .open || $0 == .ajar }.count
        let complete = states.count == VehicleOpening.sideWindows.count && !states.contains(.unknown)
        guard complete else {
            return open > 0 ? L10n.text("Windows Open") : L10n.text("Unknown")
        }
        if open == 0 { return L10n.text("Windows Closed") }
        if open == states.count { return L10n.text("Windows Open") }
        return L10n.format("%1$d of %2$d windows open", open, states.count)
    }

    var windowsControl: some View {
        let states = state.exteriorStatus?.windowStates ?? []
        let open = states.contains { $0 == .open || $0 == .ajar }
        return quickControl(
            symbol: "car.window.left",
            name: L10n.text("Windows"),
            value: Self.windowSummary(states),
            reading: .openings, hasReading: !states.isEmpty,
            valueIsWarning: open && state.hasFreshReading(.openings),
            action: RemoteCommand.closeWindows.title(temperatureUnit: preferences.temperatureUnit),
            command: .closeWindows
        )
    }

    var locateControl: some View {
        let mode = state.otaCapabilities?.honkFlashMode
        let command: RemoteCommand = (mode?.permits(.honkAndFlash) ?? true) ? .honkAndFlash : .flashLights
        return quickControl(
            symbol: "light.beacon.max",
            name: L10n.text("Honk & Flash"),
            value: "",
            reading: .location, hasReading: false,
            action: command.title(temperatureUnit: preferences.temperatureUnit),
            command: command
        )
    }

    var tailgateControl: some View {
        let isOpen = state.exteriorStatus?.isTailgateOpen
        let command: RemoteCommand = isOpen == true ? .closeTailgate : .openTailgate
        return quickControl(
            symbol: "car.side.rear.open",
            name: L10n.text("Tailgate"),
            value: isOpen.map { $0 ? L10n.text("Open") : L10n.text("Closed") } ?? L10n.text("Unavailable"),
            reading: .openings, hasReading: isOpen != nil,
            valueIsWarning: isOpen == true && state.hasFreshReading(.openings),
            action: command.title(temperatureUnit: preferences.temperatureUnit),
            command: command
        )
    }

    var doorsControl: some View {
        let locked = state.exteriorStatus?.isLocked
        return quickControl(
            symbol: locked == false ? "lock.open" : "lock",
            name: L10n.text("Locks"),
            value: locked.map { $0 ? L10n.text("Locked") : L10n.text("Unlocked") } ?? L10n.text("Unavailable"),
            reading: .locks, hasReading: locked != nil,
            valueIsWarning: locked == false && state.hasFreshReading(.locks),
            action: locked == true ? L10n.text("Unlock") : L10n.text("Lock"),
            command: locked == true ? .unlock : .lock
        )
    }

    var rearSeatsSet: Bool {
        preferences.remoteRearLeftSeatHeating != .unspecified || preferences.remoteRearRightSeatHeating != .unspecified
    }

    /// A provider with no climate-status resource has no freshness to check, so the receipt-backed
    /// activity is enough to spin the fan; the countdown below still requires a real reading.
    var climateRunning: Bool {
        guard state.isClimateActive else { return false }
        return state.climateStatus == nil || state.hasFreshReading(.climateStatus)
    }

    /// The car's own activity word when it reports one. "Unavailable" used to stand in for
    /// "this provider cannot report climate status", which read as a missing feature while the
    /// command itself worked.
    var climateValue: String {
        if let name = state.climateStatus?.activity.displayName { return name }
        if state.isClimateActive { return L10n.text("Running") }
        return state.capabilityProfile.permits(.climateStartStop)
            ? L10n.text("Not reported")
            : L10n.text("Unavailable")
    }

    /// The car's own remaining time with the moment it said so, which the card counts down from.
    var climateCountdown: CardCountdownSource? {
        guard climateRunning, let minutes = state.climateStatus?.timeRemainingMinutes, minutes > 0,
              let reportedAt = state.reportedDate(for: .climateStatus) else { return nil }
        return CardCountdownSource(minutes: minutes, reportedAt: reportedAt)
    }

    var climateControl: some View {
        let command: RemoteCommand = state.isClimateActive
            ? .stopClimate
            // The same command Plan's climate settings describe: the saved temperature, seats and
            // wheel, with rear seats only when one was set. Plan no longer has its own start.
            : .startClimate(
                temperatureCelsius: Float(preferences.remoteClimateTemperature),
                frontLeftSeat: preferences.remoteDriverSeatHeating,
                frontRightSeat: preferences.remoteFrontRightSeatHeating,
                rearLeftSeat: rearSeatsSet ? preferences.remoteRearLeftSeatHeating : .unspecified,
                rearRightSeat: rearSeatsSet ? preferences.remoteRearRightSeatHeating : .unspecified,
                steeringWheel: preferences.remoteSteeringWheelHeating
            )
        return quickControl(
            symbol: "fan",
            name: L10n.text("Climate"),
            value: climateValue,
            reading: .climateStatus,
            hasReading: state.climateStatus != nil || state.receiptClimateIsRunning,
            activity: climateRunning ? .running : nil,
            symbolMotion: climateRunning ? .spin : .still,
            countdown: climateCountdown,
            action: state.isClimateActive ? L10n.text("Stop Climate") : L10n.text("Start Climate"),
            command: command
        )
    }

    var chargingControl: some View {
        let overriding = state.energy.chargeNowActive == true
        let isLive = state.isCharging && state.hasFreshReading(.charging)
        // There is no plain "stop charging" command, only the schedule override. A car that is
        // already charging on its own schedule has nothing to offer here; one charging because of
        // an override offers to hand control back to the schedule.
        // Nor can a car without a cable start charging: Charge Now waits for a plug. Judged on the
        // same reported cable state the card writes, so the verb never contradicts the value.
        let unplugged = state.energy.connection == .disconnected
        let hasAction = overriding
            || (state.energy.chargingState != .complete && !unplugged
                && !isLive)
        let status = state.energy.connection == .disconnected && state.energy.chargingState == .idle
            ? L10n.text("Cable disconnected")
            : state.energy.chargingState.displayName
        let draw = state.liveChargingDraw()
        let completion = isLive && usesCompactOverview && !state.freshness.retainedDataCategories.contains(.chargingDetails)
            ? state.estimatedChargingCompletion : nil
        let ready = completion.map { "\(L10n.text("Ready at")) \(Format.shortTime(date: $0))" }
        return quickControl(
            symbol: "bolt",
            name: L10n.text("Charging"),
            value: usesCompactOverview && isLive ? (draw ?? status) : status,
            reading: .charging, hasReading: state.energy.connection != .unknown || state.energy.chargingState.isRecognised,
            activity: isLive ? .live : nil,
            symbolMotion: isLive ? .breathe : .still,
            readout: usesCompactOverview && isLive ? nil : draw,
            note: ready,
            action: hasAction ? (overriding ? L10n.text("Resume Schedule") : L10n.text("Charge Now")) : nil,
            command: overriding ? .stopChargingOverride : .startChargingOverride
        )
    }

    var chargeBounds: VehicleChargeBounds { VehicleChargeBounds(capabilities: state.otaCapabilities) }

    var chargeLimitControl: some View {
        let current = state.energy.targetPercentage.flatMap { $0 > 0 ? $0 : nil }
        return limitControl(
            symbol: "battery.75percent",
            name: L10n.text("Charge Limit"),
            unit: "%", range: chargeBounds.targetRange, current: current,
            queued: state.energy.diagnostics?.unappliedTargetPercentage(current: current),
            changedAt: state.energy.targetPercentageReportedAt,
            format: { Format.percent(Double($0)) },
            command: { .setChargeTarget($0) }
        )
    }

    var currentLimitControl: some View {
        let current = state.energy.currentLimitAmps.flatMap { $0 > 0 ? $0 : nil }
        return limitControl(
            symbol: "gauge.with.dots.needle.bottom.100percent",
            name: L10n.text("Current Limit"),
            unit: "A", range: chargeBounds.amperageRange, current: current,
            queued: state.energy.diagnostics?.unappliedLimitAmps(current: current),
            changedAt: state.energy.currentLimitReportedAt,
            format: Format.amps,
            command: { .setAmpLimit($0) }
        )
    }

    /// The note line under a limit stepper's value. A queued change says what is coming, the
    /// top of the range says why plus is off, and otherwise a setting the car has
    /// not touched for over a month says when it was last set, with the same wording the
    /// charging card's rows carry. Static so tests can pin the choice without rendering.
    static func limitControlNote(
        queued: Int?, base: Int?, upperBound: Int, changedAt: Date?,
        format: (Int) -> String, now: Date = Date()
    ) -> String? {
        if let queued { return L10n.format("%@ queued · applies when the car wakes", format(queued)) }
        if base.map({ $0 >= upperBound }) == true { return L10n.text("Maximum") }
        return VehicleChargingCard.staleSettingNote(reportedAt: changedAt, now: now)
    }

    func limitControl(
        symbol: String,
        name: String,
        unit: String,
        range: ClosedRange<Int>,
        current: Int?,
        queued: Int?,
        changedAt: Date? = nil,
        format: @escaping (Int) -> String,
        command: @escaping (Int) -> RemoteCommand
    ) -> some View {
        let base = queued ?? current
        let awaiting = state.commandState.receipts.contains {
            $0.status.isAwaiting && $0.commandIdentifier == command(range.upperBound).identifier
        }
        return LimitStepperCard(
            symbol: symbol, name: name, range: range, step: preferences.nowLimitStep,
            current: current, queued: queued,
            note: awaiting ? L10n.text("Command sent: waiting for the vehicle") : Self.limitControlNote(
                queued: queued, base: base, upperBound: range.upperBound,
                changedAt: changedAt, format: format
            ),
            age: current == nil ? nil : ownAge(.charging),
            vin: state.identity.vin,
            entry: base.map {
                LimitEntry(title: name, unit: unit, range: range, current: $0,
                           rangeText: L10n.format("From %1$@ to %2$@", format(range.lowerBound), format(range.upperBound)),
                           command: command)
            },
            gate: commandGate, refreshIsExplained: needsRefresh, format: format, command: command
        )
    }

    @ViewBuilder
    func quickControl(
        symbol: String,
        name: String,
        value: String,
        reading: VehicleReading,
        hasReading: Bool,
        activity reportedActivity: CardActivity? = nil,
        symbolMotion: CardSymbol.Kind = .still,
        readout: String? = nil,
        countdown: CardCountdownSource? = nil,
        note: String? = nil,
        valueIsWarning: Bool = false,
        action: String?,
        command: RemoteCommand
    ) -> some View {
        let activity = featuredWarning == nil ? reportedActivity : nil
        let valueColor = valueIsWarning && activity == nil ? HisingenTheme.semanticWarning : (activity?.foreground ?? HisingenTheme.ink)
        let age = hasReading ? ownAge(reading) : nil
        let awaiting = state.commandState.receipts.contains {
            $0.status.isAwaiting && $0.command?.descriptor.proofReading == reading
        }
        let detail = awaiting ? L10n.text("Command sent: waiting for the vehicle") : (note ?? age)
        let remainingNow = countdown.flatMap {
            ClimateCountdown.minutesRemaining(reported: $0.minutes, at: $0.reportedAt, now: Date())
        }
        let spoken = [value, readout, remainingNow.map { L10n.format("%d min remaining", $0) }, detail, note == nil ? nil : age]
            .compactMap { $0 }.joined(separator: ", ")
        if let action {
            let availability = commandGate.availability(command)
            let sending = commandGate.isSending(command)
            let commandTitle = command.title(temperatureUnit: preferences.temperatureUnit)
            let visibleAction = sending ? L10n.text("Sending…") : action
            let blockedReason = availability.isAvailable || sending || awaiting
                || (needsRefresh && availability == .unavailableUntilRefresh) ? nil : availability.shortReason
            Button {
                commandGate.send(command)
            } label: {
                quickControlLabel(
                    symbol: symbol, name: name, value: value, valueColor: valueColor,
                    detail: blockedReason ?? detail, action: visibleAction,
                    actionColor: activity.map { availability.isAvailable ? $0.foreground : $0.secondary }
                        ?? (availability.isAvailable ? HisingenTheme.ink : HisingenTheme.inkMuted),
                    sending: sending, activity: reportedActivity,
                    symbolMotion: symbolMotion, waiting: awaiting, readout: readout, countdown: countdown
                )
            }
            .buttonStyle(.pressable)
            .disabled(!availability.isAvailable)
            .help(availability.shortReason ?? commandTitle)
            .accessibilityLabel(sending ? visibleAction : commandTitle)
            .accessibilityValue(spoken)
            .accessibilityHint(availability.shortReason ?? "")
        } else {
            quickControlLabel(symbol: symbol, name: name, value: value, valueColor: valueColor, detail: detail,
                              activity: reportedActivity, symbolMotion: symbolMotion, waiting: awaiting,
                              readout: readout, countdown: countdown)
                .accessibilityElement(children: .ignore)
                .accessibilityLabel(name)
                .accessibilityValue(spoken)
        }
    }

    /// A control card: the subject and its symbol, the state, then the verb with an arrow at the
    /// foot. Square and flat on the studio fill, so the cards read as part of the same stage as
    /// the car above them. The whole card is the control.
    func quickControlLabel(
        symbol: String, name: String, value: String, valueColor: Color,
        detail: String? = nil, action: String? = nil, actionColor: Color = HisingenTheme.inkMuted, sending: Bool = false,
        activity: CardActivity? = nil,
        symbolMotion: CardSymbol.Kind = .still,
        waiting: Bool = false,
        readout: String? = nil,
        countdown: CardCountdownSource? = nil
    ) -> some View {
        let fill = featuredWarning == nil ? activity : nil
        let secondary = fill?.secondary ?? HisingenTheme.inkMuted
        return VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .top, spacing: ControlCardMetrics.headSpacing) {
                Text(name)
                    .hisType(.label)
                    .foregroundStyle(secondary)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: ControlCardMetrics.headGap)
                if sending {
                    ProgressView()
                        .controlSize(.mini)
                        .tint(secondary)
                        .accessibilityHidden(true)
                } else {
                    CardSymbol(name: symbol, kind: symbolMotion, waiting: waiting, color: secondary)
                }
            }
            if !value.isEmpty {
                Text(value)
                    .hisType(.title)
                    .foregroundStyle(valueColor)
                    .fixedSize(horizontal: false, vertical: true)
                    .contentTransition(reduceMotion ? .opacity : .numericText())
                    .hisAnimation(Motion.stateChange, value: value)
            }
            if let readout {
                Text(readout)
                    .hisType(.body)
                    .foregroundStyle(valueColor)
                    .fixedSize(horizontal: false, vertical: true)
                    .hisTelemetryValue(readout, reduceMotion: reduceMotion)
            }
            if let countdown {
                CardCountdown(minutes: countdown.minutes, reportedAt: countdown.reportedAt, color: secondary)
            }
            if let detail {
                Text(detail)
                    .hisType(.label)
                    .foregroundStyle(secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
            if let action {
                HStack(alignment: .firstTextBaseline, spacing: 5) {
                    Text(action)
                        .hisType(.body)
                        .fixedSize(horizontal: false, vertical: true)
                    if !sending {
                        Image(systemName: "arrow.right")
                            .hisSymbolSize(10)
                            .accessibilityHidden(true)
                    }
                }
                .foregroundStyle(actionColor)
                .padding(.top, 6)
            }
        }
        .multilineTextAlignment(.leading)
        .padding(ControlCardMetrics.padding)
        .frame(maxWidth: .infinity, minHeight: typeSize.isAccessibilitySize ? 56 : 96, maxHeight: .infinity,
               alignment: .topLeading)
        .background(fill?.fill ?? HisingenTheme.palette.studioFill)
        .overlay(alignment: .top) {
            if let activity, fill == nil {
                Rectangle().fill(activity.fill).frame(height: 3).accessibilityHidden(true)
            }
        }
        .hisAnimation(Motion.stateChange, value: activity)
        .contentShape(Rectangle())
    }
}
