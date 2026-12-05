import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct ClimateControlCard: View {
    let state: VehicleState
    let gate: ControlsCommandGate
    let onShowSchedule: (ScheduleKind) -> Void
    /// Plan shows this card as the climate settings timers and the Now card use; starting climate
    /// lives on Now there, and timers are added from the schedule list.
    var settingsOnly = false

    @State private var targetTemperature: Double = 21
    @State private var driverSeat: HeatingLevel = .unspecified
    @State private var passengerSeat: HeatingLevel = .unspecified
    @State private var rearLeftSeat: HeatingLevel = .unspecified
    @State private var rearRightSeat: HeatingLevel = .unspecified
    @State private var steeringHeating: HeatingLevel = .unspecified
    @State private var showRearSeats = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    static let probe = RemoteCommand.startClimate(
        temperatureCelsius: 0,
        frontLeftSeat: .unspecified,
        frontRightSeat: .unspecified,
        rearLeftSeat: .unspecified,
        rearRightSeat: .unspecified,
        steeringWheel: .unspecified
    )

    private var preferences: PreferencesStore { gate.preferences }
    private var profile: VehicleCapabilityProfile { state.capabilityProfile }
    private var features: Set<AppFeature> { gate.features }

    private var climateActive: Bool { state.isClimateActive }

    var body: some View {
        let climateCommands = [Self.probe, RemoteCommand.startPreCleaning, RemoteCommand.stopPreCleaning]
        Card {
            VStack(alignment: .leading, spacing: 14) {
                HStack {
                    CardHeader(
                        symbol: "fan",
                        title: L10n.text("Climate & Conditioning"),
                        color: climateActive ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted,
                        isSemantic: true,
                        glyph: AnyView(SpinningFanView(
                            isSpinning: climateActive && !reduceMotion,
                            size: 14,
                            color: climateActive ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted
                        ))
                    )
                    if climateActive {
                        Pill(
                            text: state.climateStatus?.activity.displayName ?? L10n.text("Active"),
                            color: HisingenTheme.semanticWarning,
                            symbol: "fan"
                        )
                        .transition(reduceMotion ? .opacity : .opacity.combined(with: .scale(scale: 0.95)))
                    }
                }
                .hisAnimation(Motion.entrance, value: climateActive)
                .hisAnimation(Motion.stateChange, value: state.climateStatus?.activity)

                gate.dimReason(gate.liveAvailability(climateCommands))

                if features.contains(.remoteClimate) {
                    if profile.hasSelectableClimateTemperature {
                        temperatureControls
                    } else {
                        climateAutomaticInfo
                            .hisAnimation(Motion.stateChange, value: climateActive)
                            .hisAnimation(Motion.stateChange, value: state.climateStatus?.timeRemainingMinutes)
                    }

                    if let climatizationNote {
                        Text(climatizationNote)
                            .hisType(.micro)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }

                    // Behavior information, not a control: the car may heat seats and the
                    // steering wheel on its own during parked climate (`Car` 37.12).
                    if state.otaCapabilities?.supportsAutomaticSeatAndWheelHeating == true {
                        Text(L10n.text("May heat seats and steering wheel automatically"))
                            .hisType(.micro)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }

                    if let departureWeatherHint {
                        Text(departureWeatherHint)
                            .hisType(.micro)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }

                    if profile.hasSelectableSeatHeating || profile.hasSelectableSteeringWheelHeating {
                        seatAndSteeringControls
                    }

                    rearSeatHeatingStatus

                    if !settingsOnly {
                        Divider().opacity(HisingenTheme.dividerOpacity)
                        climateStartStopButtons
                    }

                    if !settingsOnly && features.contains(.remoteSchedules) && profile.permits(.climateTimers) {
                        Button {
                            onShowSchedule(.climate)
                        } label: {
                            HStack(spacing: 4) {
                                Image(systemName: "calendar.badge.clock")
                                Text(L10n.text("Schedule departure preconditioning…"))
                                    .hisType(.caption, weight: .medium)
                            }
                            .frame(maxWidth: .infinity, minHeight: 26)
                        }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                        if (state.energy.pendingClimateTimerCount ?? 0) > 0
                            || (state.energy.pendingClimateTimerDeletionCount ?? 0) > 0
                            || state.energy.pendingTimerSettings == true {
                            HStack(spacing: 4) {
                                Image(systemName: "clock.badge.clock")
                                    .hisType(.micro)
                                    .foregroundStyle(.secondary)
                                    .accessibilityHidden(true)
                                Text(L10n.text("Timer update queued · applies when the car wakes"))
                                    .hisType(.micro, weight: .medium)
                                    .foregroundStyle(.secondary)
                            }
                            .accessibilityElement(children: .ignore)
                            .accessibilityLabel(L10n.text("Timer update queued · applies when the car wakes"))
                            .transition(.opacity)
                        }
                    }
                }

                if profile.permits(.preCleaning) && features.contains(.remotePreCleaning) {
                    let isCleaning = state.airQuality?.cleaningState == .on
                    let actionCommand: RemoteCommand = isCleaning ? .stopPreCleaning : .startPreCleaning
                    Button {
                        gate.send(actionCommand)
                    } label: {
                        HStack(spacing: 6) {
                            Image(systemName: "aqi.medium")
                                .foregroundStyle(isCleaning ? HisingenTheme.semanticGood : .secondary)
                            Text(L10n.text(isCleaning
                                ? "Stop Air Cleaning" : "Clean Cabin Air (PM2.5 Pre-Clean)"))
                                .hisType(.label, weight: .medium)
                            gate.sendingOverlay(actionCommand)
                        }
                        .frame(maxWidth: .infinity, minHeight: 30)
                    }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .disabled(gate.isDisabled(actionCommand))
                }
            }
        }
        .opacity(gate.liveOpacity(climateCommands))
        .hisAnimation(Motion.stateChange, value: gate.liveAvailability(climateCommands))
        .onAppear {
            targetTemperature = min(
                climateTemperatureRange.upperBound,
                max(climateTemperatureRange.lowerBound, preferences.remoteClimateTemperature)
            )
            driverSeat = preferences.remoteDriverSeatHeating
            passengerSeat = preferences.remoteFrontRightSeatHeating
            rearLeftSeat = preferences.remoteRearLeftSeatHeating
            rearRightSeat = preferences.remoteRearRightSeatHeating
            steeringHeating = preferences.remoteSteeringWheelHeating
            showRearSeats = rearLeftSeat != .unspecified || rearRightSeat != .unspecified
        }
        .onChange(of: climateTemperatureRange) { _, bounds in
            targetTemperature = min(bounds.upperBound, max(bounds.lowerBound, targetTemperature))
        }
    }

    private var maxHeatCommand: RemoteCommand {
        .startClimate(
            temperatureCelsius: 30,
            frontLeftSeat: profile.hasSelectableSeatHeating ? .level3 : .unspecified,
            frontRightSeat: profile.hasSelectableSeatHeating ? .level3 : .unspecified,
            rearLeftSeat: profile.hasSelectableSeatHeating ? .level3 : .unspecified,
            rearRightSeat: profile.hasSelectableSeatHeating ? .level3 : .unspecified,
            steeringWheel: profile.hasSelectableSteeringWheelHeating ? .level3 : .unspecified
        )
    }

    private func adjustTemperature(byDisplayUnits delta: Double) {
        let unit = preferences.temperatureUnit
        let currentDisplay: Double
        switch unit {
        case .celsius: currentDisplay = targetTemperature
        case .fahrenheit: currentDisplay = targetTemperature * 9 / 5 + 32
        }
        let nextDisplay = currentDisplay + delta
        let nextCelsius: Double
        switch unit {
        case .celsius: nextCelsius = nextDisplay
        case .fahrenheit: nextCelsius = (nextDisplay - 32) * 5 / 9
        }
        let bounds = climateTemperatureRange
        let clamped = min(bounds.upperBound, max(bounds.lowerBound, (nextCelsius * 2).rounded() / 2))
        targetTemperature = clamped
        preferences.remoteClimateTemperature = clamped
    }

    private var temperatureStep: Double {
        preferences.temperatureUnit == .fahrenheit ? 1 : 0.5
    }

    private var temperatureControls: some View {
        VStack(spacing: 10) {
            if let interior = state.climateStatus?.interiorTemperatureCelsius {
                HStack(spacing: 6) {
                    Image(systemName: "thermometer.medium")
                        .foregroundStyle(HisingenTheme.accent)
                        .hisType(.caption)
                    Text(L10n.text("Current Cabin:"))
                        .hisType(.caption, weight: .medium)
                        .foregroundStyle(.secondary)
                    Text(Format.temperature(celsius: interior, unit: preferences.temperatureUnit))
                        .hisType(.caption, weight: .bold)
                        .monospacedDigit()
                        .foregroundStyle(HisingenTheme.temperatureColor(celsius: interior))
                    if let requested = state.climateStatus?.requestedTemperatureCelsius {
                        Text("·")
                            .foregroundStyle(.secondary)
                        Text(L10n.text("Target"))
                            .hisType(.caption, weight: .medium)
                            .foregroundStyle(.secondary)
                        Text(Format.temperature(celsius: requested, unit: preferences.temperatureUnit))
                            .hisType(.caption, weight: .bold)
                            .monospacedDigit()
                            .foregroundStyle(HisingenTheme.temperatureColor(celsius: requested))
                    }
                    if let exterior = state.weather?.temperatureCelsius {
                        Text("·")
                            .foregroundStyle(.secondary)
                        Text(L10n.text("Outside:"))
                            .hisType(.caption, weight: .medium)
                            .foregroundStyle(.secondary)
                        Text(Format.temperature(celsius: exterior, unit: preferences.temperatureUnit))
                            .hisType(.caption, weight: .bold)
                            .monospacedDigit()
                    }
                    Spacer()
                }
                .padding(.horizontal, 8)
                .padding(.vertical, 4)
                .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: 0, style: .continuous))
            }

            HStack {
                Button {
                    gate.send(maxHeatCommand)
                } label: {
                    HStack(spacing: 3) {
                        Image(systemName: "windshield.front.heat")
                        Text(L10n.text("Max Heat")).hisType(.micro, weight: .semibold)
                        gate.sendingOverlay(maxHeatCommand)
                    }
                }
                .buttonStyle(.hisSecondary(HisingenTheme.semanticWarning))
                .controlSize(.small)
                .disabled(gate.isDisabled(maxHeatCommand))
                .help(L10n.text("Sends 30 °C with every heater at maximum. Does not change your saved settings."))
                Spacer()
                VStack(alignment: .leading, spacing: 1) {
                    Text(L10n.text("Preconditioning Command Setpoint"))
                        .hisType(.label, weight: .medium)
                        .foregroundStyle(.secondary)
                    Text(L10n.text("Saved command setting; not live cabin telemetry"))
                        .hisType(.micro)
                        .foregroundStyle(.secondary)
                    if let remaining = state.climateStatus?.timeRemainingMinutes, climateActive, remaining > 0 {
                        Text(L10n.format("%d min remaining", remaining))
                            .hisType(.caption, weight: .medium)
                            .foregroundStyle(HisingenTheme.accent)
                            .transition(.opacity)
                    }
                }
                .hisAnimation(Motion.stateChange, value: state.climateStatus?.timeRemainingMinutes)
                .hisAnimation(Motion.entrance, value: climateActive)
                Spacer()
                Text(Format.temperature(celsius: targetTemperature, unit: preferences.temperatureUnit))
                    .hisType(.displaySmall, weight: .bold)
                    .monospacedDigit()
                    .foregroundStyle(HisingenTheme.temperatureColor(celsius: targetTemperature))
                    .hisTelemetryValue(targetTemperature, reduceMotion: reduceMotion)
                    .accessibilityLabel(L10n.text("Target temperature"))
                    .accessibilityValue(Format.temperature(celsius: targetTemperature, unit: preferences.temperatureUnit))
            }

            HStack(spacing: 8) {
                Button {
                    adjustTemperature(byDisplayUnits: -temperatureStep)
                } label: {
                    Image(systemName: "minus")
                        .hisType(.body, weight: .bold)
                        .frame(width: 32, height: 32)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(targetTemperature <= climateTemperatureRange.lowerBound)
                // It hard-stopped at the vehicle's limit with nothing saying why, so the control
                // read as broken at exactly the moment the reader was asking what the range was.
                .help(L10n.format("This vehicle accepts %@ to %@.",
                                  Format.temperature(celsius: climateTemperatureRange.lowerBound, unit: preferences.temperatureUnit),
                                  Format.temperature(celsius: climateTemperatureRange.upperBound, unit: preferences.temperatureUnit)))
                .accessibilityLabel(L10n.text("Decrease target temperature"))

                HStack(spacing: 4) {
                    ForEach([19, 20, 21, 22, 23].filter { climateTemperatureRange.contains(Double($0)) }, id: \.self) { temp in
                        let isSelected = abs(targetTemperature - Double(temp)) < 0.25
                        Button {
                            targetTemperature = Double(temp)
                            preferences.remoteClimateTemperature = Double(temp)
                        } label: {
                            Text(Format.temperature(celsius: Double(temp), unit: preferences.temperatureUnit, decimals: 0))
                                .hisType(.label, weight: isSelected ? .bold : .medium)
                                .padding(.vertical, 3)
                                .frame(maxWidth: .infinity)
                                .background {
                                    if isSelected {
                                        RoundedRectangle(cornerRadius: 0)
                                            .fill(HisingenTheme.semanticWarning.opacity(0.18))
                                    } else {
                                        HoverChipFill(shape: RoundedRectangle(cornerRadius: 0))
                                    }
                                }
                                .foregroundStyle(isSelected ? HisingenTheme.semanticWarning : .secondary)
                                .animation(reduceMotion ? nil : Motion.selection, value: isSelected)
                        }
                        .buttonStyle(.pressable)
                        .accessibilityLabel(L10n.format(
                            "Set target to %@",
                            Format.temperature(celsius: Double(temp), unit: preferences.temperatureUnit, decimals: 0)
                        ))
                        .accessibilityAddTraits(isSelected ? [.isSelected] : [])
                    }
                }

                Button {
                    adjustTemperature(byDisplayUnits: temperatureStep)
                } label: {
                    Image(systemName: "plus")
                        .hisType(.body, weight: .bold)
                        .frame(width: 32, height: 32)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(targetTemperature >= climateTemperatureRange.upperBound)
                .accessibilityLabel(L10n.text("Increase target temperature"))
            }
        }
    }

    /// What this car's climatization type, heater and runtime are, from `ParkingClimatization`
    /// (`Car` 37.1, 37.2 and 37.3). Absent when the backend did not say, so the card adds no
    /// claim. One line for the next scheduled departure when the hourly forecast there is at or
    /// below freezing. The frost sentence needs a climate timer the user can set, so it is left
    /// out where the car does not support timers.
    private var departureWeatherHint: String? {
        guard let advice = DepartureWeatherAdvice.advice(
            schedules: state.energy.schedules,
            climateTimers: state.climateTimers,
            forecast: state.weather?.hourlyTemperatures ?? []
        ) else { return nil }
        let canSetClimateTimer = features.contains(.remoteSchedules) && profile.permits(.climateTimers)
        var sentences: [String] = []
        if advice.needsClimateTimer && canSetClimateTimer {
            sentences.append(L10n.format(
                "Frost forecast at %@ (%@). A climate timer would clear the windows.",
                Format.shortTime(date: advice.departure),
                Format.temperature(celsius: advice.temperatureCelsius, unit: preferences.temperatureUnit, decimals: 0)
            ))
        }
        if advice.hot && canSetClimateTimer {
            sentences.append(L10n.format(
                "Hot forecast at %@ (%@). A climate timer would cool the cabin.",
                Format.shortTime(date: advice.departure),
                Format.temperature(celsius: advice.temperatureCelsius, unit: preferences.temperatureUnit, decimals: 0)
            ))
        }
        if advice.coldBattery {
            sentences.append(L10n.text("Cold battery charges more slowly on DC."))
        }
        return sentences.isEmpty ? nil : sentences.joined(separator: " ")
    }

    private var climatizationNote: String? {
        var parts: [String] = []
        switch state.otaCapabilities?.climatizationType {
        case .heating: parts.append(L10n.text("Heating only"))
        case .heatingAndCooling: parts.append(L10n.text("Heating and cooling"))
        default: break
        }
        switch state.otaCapabilities?.climatizationHeatingType {
        case .electrical: parts.append(L10n.text("Electric heater"))
        case .fuel: parts.append(L10n.text("Fuel heater"))
        default: break
        }
        if let minutes = state.otaCapabilities?.climatizationMaximumRuntimeMinutes {
            parts.append(L10n.format("Runs up to %d min", minutes))
        }
        return parts.isEmpty ? nil : parts.joined(separator: " · ")
    }

    @ViewBuilder
    private var climateAutomaticInfo: some View {
        if climateActive {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(L10n.text("Cabin Preconditioning Running"))
                        .hisType(.body, weight: .semibold)
                        .foregroundStyle(HisingenTheme.ink)
                    if let remaining = state.climateStatus?.timeRemainingMinutes {
                        Text(L10n.format("%d min remaining", remaining))
                            .hisType(.caption, weight: .medium)
                            .foregroundStyle(HisingenTheme.semanticWarning)
                    } else {
                        Text(L10n.text("Preconditions vehicle using in-car comfort settings."))
                            .hisType(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
                Spacer()
                if let interior = state.climateStatus?.interiorTemperatureCelsius {
                    VStack(alignment: .trailing, spacing: 1) {
                        Text(L10n.text("Interior")).hisType(.micro).foregroundStyle(.secondary)
                        Text(Format.temperature(celsius: interior, unit: preferences.temperatureUnit))
                            .hisType(.title, weight: .bold)
                            .monospacedDigit()
                            .foregroundStyle(HisingenTheme.temperatureColor(celsius: interior))
                    }
                }
            }
            .padding(9)
            .background(HisingenTheme.semanticWarning.opacity(0.08), in: RoundedRectangle(cornerRadius: 0, style: .continuous))
            .transition(reduceMotion ? .opacity : .opacity.combined(with: .scale(scale: 0.95, anchor: .top)))
        } else {
            HStack {
                Text(L10n.text("Preconditions the cabin to comfortable temperature using in-car climate settings."))
                    .hisType(.label)
                    .foregroundStyle(.secondary)
                Spacer()
                if let interior = state.climateStatus?.interiorTemperatureCelsius {
                    Text(Format.temperature(celsius: interior, unit: preferences.temperatureUnit))
                        .hisType(.body, weight: .semibold)
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                }
            }
            .transition(.opacity)
        }
    }

    private var seatAndSteeringControls: some View {
        VStack(spacing: 8) {
            HStack(spacing: 8) {
                if profile.hasSelectableSeatHeating
                    && state.otaCapabilities?.controlSettings?.frontSeatSettings != false {
                    HeatingLevelControl(
                        title: L10n.text("Driver"), symbol: "carseat.left", level: $driverSeat
                    ) {
                        preferences.remoteDriverSeatHeating = $0
                    }
                    .disabled(gate.isDisabled(Self.probe))

                    HeatingLevelControl(
                        title: L10n.text("Passenger"), symbol: "carseat.right", level: $passengerSeat
                    ) {
                        preferences.remoteFrontRightSeatHeating = $0
                    }
                    .disabled(gate.isDisabled(Self.probe))
                }

                if profile.hasSelectableSteeringWheelHeating
                    && state.otaCapabilities?.controlSettings?.steeringWheelSettings != false {
                    HeatingLevelControl(
                        title: L10n.text("Steering Wheel"), symbol: "steeringwheel",
                        level: $steeringHeating
                    ) {
                        preferences.remoteSteeringWheelHeating = $0
                    }
                    .disabled(gate.isDisabled(Self.probe))
                }
            }

            if profile.hasSelectableSeatHeating
                && state.otaCapabilities?.controlSettings?.rearSeatSettings != false {
                if showRearSeats {
                    HStack(spacing: 8) {
                        HeatingLevelControl(
                            title: L10n.text("Rear left"), symbol: "carseat.left",
                            level: $rearLeftSeat
                        ) {
                            preferences.remoteRearLeftSeatHeating = $0
                        }
                        .disabled(gate.isDisabled(Self.probe))
                        HeatingLevelControl(
                            title: L10n.text("Rear right"), symbol: "carseat.right",
                            level: $rearRightSeat
                        ) {
                            preferences.remoteRearRightSeatHeating = $0
                        }
                        .disabled(gate.isDisabled(Self.probe))
                        Spacer(minLength: 0)
                    }
                    .transition(reduceMotion ? .opacity : .opacity.combined(with: .move(edge: .top)))
                } else {
                    Button {
                        withAnimation(Motion.resolve(Motion.layout)) { showRearSeats = true }
                    } label: {
                        HStack(spacing: 4) {
                            Image(systemName: "chevron.down")
                            Text(L10n.text("Rear seat heating")).hisType(.caption, weight: .medium)
                        }
                    }
                    .buttonStyle(.pressable)
                    .foregroundStyle(HisingenTheme.accent)
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
        }
    }

    /// Live rear-seat heat telemetry. The rear seats have no remote control path, so this is
    /// status only, rendered in the same chip idiom as the live cabin temperature.
    private var rearSeatHeatingStatusText: String? {
        var parts: [String] = []
        if let left = state.climateStatus?.rearLeftSeatHeatingLevel, left > 0 {
            parts.append("\(L10n.text("Rear left")) \(L10n.format("Level %d", left))")
        }
        if let right = state.climateStatus?.rearRightSeatHeatingLevel, right > 0 {
            parts.append("\(L10n.text("Rear right")) \(L10n.format("Level %d", right))")
        }
        return parts.isEmpty ? nil : parts.joined(separator: " · ")
    }

    @ViewBuilder
    private var rearSeatHeatingStatus: some View {
        if let status = rearSeatHeatingStatusText {
            HStack(spacing: 6) {
                Image(systemName: "heat.waves")
                    .foregroundStyle(HisingenTheme.semanticWarning)
                    .hisType(.caption)
                Text(L10n.text("Rear seat heating"))
                    .hisType(.caption, weight: .medium)
                    .foregroundStyle(.secondary)
                Text(status)
                    .hisType(.caption, weight: .bold)
                    .monospacedDigit()
                    .foregroundStyle(HisingenTheme.semanticWarning)
                Spacer()
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: 0, style: .continuous))
            .hisAnimation(Motion.stateChange, value: state.climateStatus?.rearLeftSeatHeatingLevel)
            .hisAnimation(Motion.stateChange, value: state.climateStatus?.rearRightSeatHeatingLevel)
        }
    }

    private var startClimateCommand: RemoteCommand {
        .startClimate(
            temperatureCelsius: Float(targetTemperature),
            frontLeftSeat: driverSeat,
            frontRightSeat: passengerSeat,
            rearLeftSeat: showRearSeats ? rearLeftSeat : .unspecified,
            rearRightSeat: showRearSeats ? rearRightSeat : .unspecified,
            steeringWheel: steeringHeating
        )
    }

    private var climateTemperatureRange: ClosedRange<Double> {
        state.otaCapabilities?.controlSettings?.temperatureRange ?? 16...30
    }

    private var climateStartStopButtons: some View {
        // One stable Button identity across start/stop: the icon and label
        // crossfade in place (spinner→fan morph) instead of the whole control
        // snapping to a new view.
        Button {
            gate.send(climateActive ? .stopClimate : startClimateCommand)
        } label: {
            HStack(spacing: 6) {
                ZStack {
                    if climateActive {
                        SpinningFanView(isSpinning: !reduceMotion, size: 13, color: HisingenTheme.canvas)
                            .transition(.opacity)
                    } else {
                        Image(systemName: "fan")
                            .contentTransition(reduceMotion ? .identity : .symbolEffect(.replace))
                            .transition(.opacity)
                    }
                }
                Text(climateActive ? L10n.text("Stop Climate") : L10n.text("Start Climate"))
                    .hisType(.body, weight: .semibold)
                    .contentTransition(reduceMotion ? .identity : .opacity)
                gate.sendingOverlay(climateActive ? .stopClimate : startClimateCommand)
            }
            .frame(maxWidth: .infinity, minHeight: 34)
        }
        .buttonStyle(.hisProminent(climateActive ? HisingenTheme.semanticCritical : HisingenTheme.accent))
        .disabled(gate.isDisabled(climateActive ? .stopClimate : startClimateCommand))
        .accessibilityHint(
            climateActive
                ? L10n.text("Stop Climate")
                : L10n.text("Preconditions the cabin to comfortable temperature using in-car climate settings.")
        )
        .hisAnimation(Motion.stateChange, value: climateActive)
    }
}
