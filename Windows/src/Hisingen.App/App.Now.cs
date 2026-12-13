using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

/// <summary>The verdict the tyre summary line carries, classified before any wording is chosen.</summary>
internal enum TyreSummaryKind
{
    SensorFault,
    CheckPressure,
    NoWarningsReported,
    EverythingGood,
    DataUnavailable
}

public sealed partial class App
{
    private static readonly PreferenceDescriptor<int> DriverHeat =
        new(AppNowIdentifier("plan_driver_heat", "driver heat preference"),
            -1, value => Math.Clamp(value, -1, 3));
    private static readonly PreferenceDescriptor<int> FrontRightHeat =
        new(AppNowIdentifier("plan_front_right_heat", "front passenger heat preference"),
            -1, value => Math.Clamp(value, -1, 3));
    private static readonly PreferenceDescriptor<int> RearLeftHeat =
        new(AppNowIdentifier("plan_rear_left_heat", "rear left heat preference"),
            -1, value => Math.Clamp(value, -1, 3));
    private static readonly PreferenceDescriptor<int> RearRightHeat =
        new(AppNowIdentifier("plan_rear_right_heat", "rear right heat preference"),
            -1, value => Math.Clamp(value, -1, 3));
    private static readonly PreferenceDescriptor<int> WheelHeat =
        new(AppNowIdentifier("plan_wheel_heat", "wheel heat preference"),
            -1, value => Math.Clamp(value, -1, 1));

    private static string AppNowIdentifier(string key, string fallback) => key;

    private int? ClimateHeatOf(TripHistoryScope scope, PreferenceDescriptor<int> preference)
    {
        var value = preferences?.Get(preference, PreferenceScope.Vehicle(scope.Vin));
        return value is >= 0 ? value : null;
    }

    internal void ConfigurePlanClimateHeat(PlanPage plan, TripHistoryScope? scope)
    {
        if (scope is null || preferences is not { } store || polestarCommandCapabilities is not { } current
            || current.Scope != scope || !current.Profile.Supported.Contains(CommandCase.StartClimate))
        {
            plan.ConfigureClimateHeat(null, null, null, null);
            return;
        }

        void Save(bool wheel, int level)
        {
            if (session?.SelectedScope() != scope) return;
            store.Set(wheel ? WheelHeat : DriverHeat, level, PreferenceScope.Vehicle(scope.Vin));
            PresentSettingsChange();
        }

        plan.ConfigureClimateHeat(ClimateHeatOf(scope, DriverHeat), ClimateHeatOf(scope, WheelHeat),
            current.Profile.FrontSeatHeating ? level => Save(false, level) : null,
            current.Profile.SteeringWheelHeating ? level => Save(true, level) : null);
    }

    private IReadOnlyList<CommandReceiptRecord> NowReceiptsOf(TripHistoryScope? scope)
    {
        if (scope is null || session?.SelectedScope() != scope || receipts is not { } store)
        {
            return Array.Empty<CommandReceiptRecord>();
        }

        try
        {
            return store.ReadForNow(scope)
                .Where(receipt => CommandObservation.CanObserve(receipt.Command))
                .ToArray();
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-command-receipts", exception);
            return Array.Empty<CommandReceiptRecord>();
        }
    }

    private void FileNowCommand(TripHistoryScope scope, CommandResult result, CommandRequest request)
    {
        if (receipts is not { } store || result.Status is not (CommandStatus.Delivered or CommandStatus.UnknownOutcome))
        {
            return;
        }

        try
        {
            var filed = new CommandReceiptLifecycle(store).File(scope, result, request.Case,
                CommandObservation.RequestedValue(request.Case, request.Parameters));
            if (filed.Receipt is not null)
            {
                Enqueue(() =>
                {
                    PresentSettingsChange();
                    ScheduleInitialCommandConfirmationPoll(scope);
                });
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-command-receipt", exception);
        }
    }

    private TimeSpan? CommandConfirmationPollDelay(TripHistoryScope? scope)
    {
        if (scope is null || receipts is not { } store || session?.SelectedScope() != scope)
        {
            return null;
        }

        try
        {
            return CommandObservation.ConfirmationPollDelay(store.ReadPending(scope), DateTimeOffset.UtcNow);
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-command-poll", exception);
            return null;
        }
    }

    private void ScheduleInitialCommandConfirmationPoll(TripHistoryScope scope)
    {
        if (CommandConfirmationPollDelay(scope) is not null)
        {
            schedule?.ScheduleAfter(CommandObservation.ConfirmationInitialPollDelay, addsJitter: false);
        }
    }

    private CommandSettlement? SettlementOf(string receiptId)
    {
        try
        {
            return receipts?.Read(receiptId) is { } receipt
                ? CommandObservation.Settlement(receipt, DateTimeOffset.UtcNow)
                : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-command-settlement", exception);
            return null;
        }
    }

    private void DismissNowCommand(string receiptId)
    {
        if (receipts is not { } store || session?.SelectedScope() is not { } scope)
        {
            return;
        }

        try
        {
            if (store.Dismiss(scope, receiptId))
            {
                PresentSettingsChange();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-dismiss-receipt", exception);
        }
    }

    private void ReconcileNowReceipts(SessionRefreshResult result)
    {
        if (receipts is not { } store || result.Scope is not { } scope || result.IsCached || result.IsOffline
            || result.Reading?.Snapshot is not { } reading)
        {
            return;
        }

        try
        {
            var lifecycle = new CommandReceiptLifecycle(store);
            foreach (var receipt in lifecycle.Pending(scope).Where(item =>
                         CommandObservation.CanObserve(item.Command)))
            {
                if (CommandObservation.ProofTime(receipt, reading) is { } observed
                    && lifecycle.Observe(scope, receipt.ReceiptId, observed).Changed)
                {
                    commandRouter?.ConfirmObserved(receipt.ReceiptId, observed);
                }
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-command-observation", exception);
        }
    }

    /// <summary>
    /// The block reason when the strict command set lacks a command: permanent only when a
    /// fresh profile says so, transient while no fresh profile is held (agent 77).
    /// </summary>
    internal static (string Key, string Fallback) UnsupportedCommandBlock(bool hasFreshProfile) =>
        hasFreshProfile
            ? ("NowControlHelp.unsupported", "Not supported by this car")
            : ("NowControlNeedsAuthorizationOrReading",
                "Check remote command authorization and the car's latest reading");

    private IReadOnlyDictionary<NowQuickControl, NowCommandRequest> NowCommandIntents(
        ReadingSnapshot? reading, IReadOnlySet<NowFeatureFlag> features,
        Dictionary<NowQuickControl, NowControlDetail> details, IReadOnlySet<CommandCase> supported,
        int? target, double? currentLimit, DomainChargingState charging, DateTimeOffset now, bool stale,
        PolestarCommandProfile? profile, TripHistoryScope? climateScope)
    {
        var intents = new Dictionary<NowQuickControl, NowCommandRequest>();
        var bounds = VehicleChargeBounds.From(
            profile?.TargetMinimum, profile?.CurrentMinimum, profile?.CurrentMaximum, profile?.DailyTarget);
        if (climateScope is { } commandScope)
        {
            commands?.SetChargeBounds(commandScope, bounds);
        }

        void Decorate(NowQuickControl control, string? sub = null, bool active = false)
        {
            var previous = details.GetValueOrDefault(control) ?? new NowControlDetail();
            details[control] = previous with { SubText = sub ?? previous.SubText, IsActive = active };
        }

        // The specific reason this control got no intent, carried to the page through the detail
        // so a blocked tile names its real gate (stale, consent, feature, profile) instead of a
        // generic authorization line.
        void Block(NowQuickControl control, string reason)
        {
            var previous = details.GetValueOrDefault(control) ?? new NowControlDetail();
            details[control] = previous with { BlockReason = reason };
        }

        var locked = NowTelemetry.Flag(reading, NowTelemetry.Locked);
        var lockAge = ReadingTime(reading, "locksReportedAtUnixSeconds") is { } locksReported
            ? Localized("NowObserved", "Reported {0}", AgePhrase(locksReported, now))
            : null;
        if (locked is not null || lockAge is not null)
        {
            var previous = details.GetValueOrDefault(NowQuickControl.Locks) ?? new NowControlDetail();
            details[NowQuickControl.Locks] = previous with
            {
                IsLocked = locked,
                SubText = previous.SubText ?? lockAge
            };
        }

        var climate = NowTelemetry.Flag(reading, TraySignals.ClimateActiveKey);
        var cleaning = NowTelemetry.Flag(reading, NowTelemetry.Cleaning);
        var remaining = climate == true && ReadingTime(reading, NowTelemetry.ClimateReportedAt) is { } reported
            && Number(reading, NowTelemetry.ClimateMinutes) is > 0 and <= 1440 and { } minutes
                ? ClimateCountdown.MinutesRemaining((int)minutes, reported, now) : null;
        Decorate(NowQuickControl.Climate, remaining is { } left
            ? Localized("NowMinutesRemaining", "{0} min remaining", left) : null, climate == true && !stale);
        Decorate(NowQuickControl.AirCleaning, active: cleaning == true && !stale);
        if (stale || commands?.IsOptedIn() != true)
        {
            var reason = stale
                ? Localized("NowControlNeedsFreshReading", "Refresh the car to use this control")
                : Localized("NowControlConsentOff", "Remote controls are not turned on");
            foreach (var control in NowQuickControls.All)
            {
                Block(control, reason);
            }

            return intents;
        }

        void Offer(NowQuickControl control, CommandCase command, string verb,
            string? parameter = null, int value = 0, IntegerRange? range = null)
        {
            if (climateScope is null)
            {
                Block(control, Localized("NowControlHelp.not-reported", "Not reported by the car"));
                return;
            }

            if (!supported.Contains(command))
            {
                // A fresh profile that lacks the command is a permanent "not supported".
                // No fresh profile (never fetched, or past the 15-minute command window
                // while a refresh re-checks) is transient: name the check instead of
                // claiming the car cannot do it. The tile still receives no intent.
                var (blockKey, blockFallback) = UnsupportedCommandBlock(profile is not null);
                Block(control, Localized(blockKey, blockFallback));
                return;
            }

            if (!features.Contains(control.Feature()))
            {
                Block(control, Localized("NowControlHelp.switched-off", "Switched off in Settings"));
                return;
            }

            if (commandSink?.Supports(command, climateScope) != true)
            {
                Block(control, Localized("NowControlHelp.unsupported", "Not supported by this car"));
                return;
            }

            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            if (command == CommandCase.StartClimate && climateScope is { } climateVehicle)
            {
                var polestar = climateVehicle.Provider == PolestarProvider.ProviderName;
                var rearSeatsSet = ClimateHeatOf(climateVehicle, RearLeftHeat) is not null
                    || ClimateHeatOf(climateVehicle, RearRightHeat) is not null;
                var climate = ClimateCommandParameters.Build(
                    supportsTemperature: polestar && profile?.ClimateTemperature != false,
                    supportsFrontSeats: polestar && profile?.FrontSeatHeating == true,
                    supportsRearSeats: polestar && profile?.RearSeatHeating == true,
                    supportsSteeringWheel: polestar && profile?.SteeringWheelHeating == true,
                    temperatureCelsius: TryGetPreference(
                        PreferenceKeys.RemoteClimateTemperature,
                        PreferenceKeys.RemoteClimateTemperature.Default),
                    frontLeftSeat: ClimateHeatOf(climateVehicle, DriverHeat),
                    frontRightSeat: ClimateHeatOf(climateVehicle, FrontRightHeat),
                    rearLeftSeat: rearSeatsSet ? ClimateHeatOf(climateVehicle, RearLeftHeat) : null,
                    rearRightSeat: rearSeatsSet ? ClimateHeatOf(climateVehicle, RearRightHeat) : null,
                    steeringWheel: ClimateHeatOf(climateVehicle, WheelHeat));
                foreach (var (name, climateValue) in climate)
                {
                    parameters[name] = climateValue;
                }
            }
            if (parameter is not null)
            {
                parameters[parameter] = value.ToString(CultureInfo.InvariantCulture);
            }

            intents[control] = new(control, command, parameters, false, NumericRange: range);
            var previous = details.GetValueOrDefault(control) ?? new NowControlDetail();
            details[control] = previous with { Verb = verb, BlockReason = null };
        }

        var lockCommand = QuickCommandPolicy.Locks(locked);
        Offer(NowQuickControl.Locks, lockCommand,
            lockCommand == CommandCase.Unlock
                ? Localized("Command.Unlock", "Unlock")
                : Localized("Command.Lock", "Lock"));

        var climateCommand = QuickCommandPolicy.Climate(climate);
        Offer(NowQuickControl.Climate, climateCommand,
            climateCommand == CommandCase.StopClimate
                ? Localized("Command.StopClimate", "Stop climate")
                : Localized("Command.StartClimate", "Start climate"));

        var cleaningCommand = QuickCommandPolicy.AirCleaning(cleaning);
        Offer(NowQuickControl.AirCleaning, cleaningCommand,
            cleaningCommand == CommandCase.StopPreCleaning
                ? Localized("NowStopAirCleaning", "Stop air cleaning")
                : Localized("NowStartAirCleaning", "Start air cleaning"));

        var overrideActive = NowTelemetry.Flag(reading, NowTelemetry.ChargingOverride) == true;
        if (QuickCommandPolicy.ChargingOverride(
                overrideActive, ConnectionOf(reading), charging) is { } chargingCommand)
        {
            Offer(NowQuickControl.Charging, chargingCommand,
                chargingCommand == CommandCase.StopChargingOverride
                    ? Localized("NowResumeSchedule", "Resume schedule")
                    : Localized("NowChargeNow", "Charge now"));
        }
        else if (!charging.IsActivelyCharging())
        {
            // No override intent and not already charging: name the missing reported
            // basis here so the tile does not fall through to the generic
            // authorization text. An actively charging car keeps the page's own
            // schedule-override reason.
            Block(NowQuickControl.Charging,
                Localized("NowControlHelp.not-reported", "Not reported by the car"));
        }

        var windows = NowTelemetry.Openings.Where(key => key.EndsWith("Window", StringComparison.Ordinal))
            .Select(key => NowTelemetry.Opening(reading, key)).ToArray();
        var windowsCommand = QuickCommandPolicy.Windows(windows);
        Offer(NowQuickControl.Windows, windowsCommand,
            windowsCommand == CommandCase.OpenWindows
                ? Localized("NowOpenWindows", "Open windows")
                : Localized("NowCloseWindows", "Close windows"));

        var tailgate = NowTelemetry.Opening(reading, "tailgate");
        var tailgateCommand = QuickCommandPolicy.Tailgate(
            tailgate, supported.Contains(CommandCase.OpenTailgate));
        Offer(NowQuickControl.Tailgate, tailgateCommand,
            tailgateCommand switch
            {
                CommandCase.CloseTailgate => Localized("NowCloseTailgate", "Close tailgate"),
                CommandCase.OpenTailgate => Localized("NowOpenTailgate", "Open tailgate"),
                _ => Localized("NowUnlockTailgate", "Unlock tailgate")
            });

        if (supported.Contains(CommandCase.HonkAndFlash))
        {
            Offer(NowQuickControl.Locate, CommandCase.HonkAndFlash, Localized("NowControlHonkFlash.Text", "Honk & Flash"));
        }
        else if (supported.Contains(CommandCase.FlashLights))
        {
            Offer(NowQuickControl.Locate, CommandCase.FlashLights, Localized("NowFlashLights", "Flash lights"));
        }
        else
        {
            Offer(NowQuickControl.Locate, CommandCase.HonkHorn, Localized("NowHonkHorn", "Honk horn"));
        }

        var step = TryGetPreference(PreferenceKeys.NowLimitStep, 5) == 10 ? LimitStep.Ten : LimitStep.Five;
        void Step(NowQuickControl control, CommandCase command, int current, IntegerRange range, string parameter, string unit)
        {
            if (current < range.Lower || current > range.Upper)
            {
                Block(control, Localized("NowControlHelp.not-reported", "Not reported by the car"));
                return;
            }

            var (next, restarts) = LimitStepping.Pressed(current, range, step);
            Offer(control, command, restarts
                ? Localized("NowLowerLimit", "Lower to {0}", $"{next}{unit}")
                : Localized("NowRaiseLimit", "Raise to {0}", $"{next}{unit}"), parameter, next, range);
            if (intents.TryGetValue(control, out var intent))
            {
                // The accessibility range action steps by the same pref-backed amount as the card.
                intents[control] = intent with { Step = step };
            }
        }

        if (target is > 0 and <= 100 and { } percent)
        {
            Step(NowQuickControl.ChargeLimit, CommandCase.SetChargeTarget, percent, bounds.TargetRange, "percent", "%");
        }
        else
        {
            // No reported target (or an unusable one): block with the not-reported
            // reason instead of leaving the tile to the generic authorization text.
            Block(NowQuickControl.ChargeLimit,
                Localized("NowControlHelp.not-reported", "Not reported by the car"));
        }

        if (currentLimit is >= 1 and <= 64 and { } amps && amps == Math.Truncate(amps))
        {
            Step(NowQuickControl.CurrentLimit, CommandCase.SetAmpLimit, (int)amps,
                bounds.AmperageRange, "amps", " A");
        }
        else
        {
            Block(NowQuickControl.CurrentLimit,
                Localized("NowControlHelp.not-reported", "Not reported by the car"));
        }

        return intents;
    }

    private static DateTimeOffset? ReadingTime(ReadingSnapshot? reading, string key) =>
        Number(reading, key) is >= 0 and <= 253402300799 and { } value
            ? DateTimeOffset.FromUnixTimeSeconds((long)value) : null;

    private string? ChargingText(DomainChargingState state) => state switch
    {
        DomainChargingState.Charging => Localized("NowCharging", "Charging"),
        DomainChargingState.SmartCharging => Localized("NowSmartCharging", "Smart charging"),
        DomainChargingState.Paused => Localized("NowChargePaused", "Paused"),
        DomainChargingState.Scheduled => Localized("NowChargeScheduled", "Scheduled"),
        DomainChargingState.Idle => Localized("NowChargeIdle", "Not charging"),
        DomainChargingState.Complete => Localized("NowChargeComplete", "Charging complete"),
        DomainChargingState.Discharging => Localized("NowDischarging", "Discharging"),
        DomainChargingState.Fault => Localized("NowChargeFault", "Charging fault"),
        _ => null
    };

    private string? ConnectionText(ReadingSnapshot? reading) => ConnectionOf(reading) switch
    {
        DomainChargerConnection.Connected => Localized("NowConnectorConnected", "Plugged in"),
        DomainChargerConnection.Disconnected => Localized("NowConnectorDisconnected", "Unplugged"),
        DomainChargerConnection.Fault => Localized("NowConnectorFault", "Connector fault"),
        _ => null
    };

    private Dictionary<NowQuickControl, string> NowControlStates(
        ReadingSnapshot? reading, DomainChargingState charging, double? power, int? target,
        double? currentLimit, IReadOnlySet<NowFeatureFlag> features)
    {
        var states = new Dictionary<NowQuickControl, string>();
        void Add(NowQuickControl control, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                states[control] = text;
            }
        }

        if (features.Contains(NowFeatureFlag.ExteriorStatus) || features.Contains(NowFeatureFlag.RemoteLocks))
        {
            Add(NowQuickControl.Locks, NowTelemetry.Flag(reading, NowTelemetry.Locked) switch
            {
                true => Localized("TrayMenuLocked", "Locked"),
                false => Localized("NowUnlocked", "Unlocked"),
                _ => null
            });
            Add(NowQuickControl.Tailgate, OpeningText(NowTelemetry.Opening(reading, "tailgate")));
        }

        if (features.Contains(NowFeatureFlag.ExteriorStatus) || features.Contains(NowFeatureFlag.RemoteWindows))
        {
            var windows = NowTelemetry.Openings.Where(key => key.EndsWith("Window", StringComparison.Ordinal))
                .Select(key => NowTelemetry.Opening(reading, key)).ToArray();
            Add(NowQuickControl.Windows, windows.Any(IsOpen)
                ? Localized("NowWindowsOpen", "Windows open")
                : windows.All(state => state == DomainOpeningState.Closed)
                    ? Localized("NowWindowsClosed", "Windows closed") : null);
        }

        Add(NowQuickControl.Climate, NowTelemetry.Flag(reading, TraySignals.ClimateActiveKey) switch
        {
            true => Localized("NowClimateRunning", "Climate running"),
            false => Localized("NowClimateOff", "Climate off"),
            _ => null
        });
        Add(NowQuickControl.AirCleaning, NowTelemetry.Flag(reading, NowTelemetry.Cleaning) switch
        {
            true => Localized("NowAirCleaningRunning", "Air cleaning running"),
            false => Localized("NowAirCleaningOff", "Air cleaning off"),
            _ => null
        });
        Add(NowQuickControl.Charging, charging.IsActivelyCharging() && power is { } watts
            ? Localized("NowChargingPower", "Charging · {0}", FormatPower(watts))
            : ChargingText(charging) ?? ConnectionText(reading));
        Add(NowQuickControl.ChargeLimit, target is { } percent ? $"{percent}%" : null);
        Add(NowQuickControl.CurrentLimit, currentLimit is { } amps ? $"{amps:0.#} A" : null);
        return states;
    }

    private string? OpeningText(DomainOpeningState state) => state switch
    {
        DomainOpeningState.Open => Localized("NowOpeningOpen", "Open"),
        DomainOpeningState.Closed => Localized("NowOpeningClosed", "Closed"),
        DomainOpeningState.Ajar => Localized("NowOpeningAjar", "Ajar"),
        _ => null
    };

    private static bool IsOpen(DomainOpeningState state) => state is DomainOpeningState.Open or DomainOpeningState.Ajar;

    /// <summary>The Volvo availability reason sentence for this reading, when the car named a
    /// known code. Polestar connectivity wording wins where a car-data read supplied it; an
    /// unknown or absent code stays null so the generic unavailable text carries the row.</summary>
    private static string? VolvoConnectivityReason(ReadingSnapshot? reading) =>
        VolvoAvailabilityReasonText.ForCode(NowTelemetry.AvailabilityReason(reading));

    private IReadOnlyList<string> NowWarningsOf(
        ReadingSnapshot? reading, IReadOnlySet<NowFeatureFlag> features, CarHealth? health)
    {
        var warnings = new List<string>();
        var scope = session?.SelectedScope();
        var carData = scope is null ? null : CarDataOf(scope);
        health ??= carData?.Health;
        if (features.Contains(NowFeatureFlag.ExteriorStatus)
            && NowTelemetry.Openings.Any(key => IsOpen(NowTelemetry.Opening(reading, key))))
        {
            warnings.Add(Localized("NowOpeningsWarning", "A door, window or lid is open"));
        }

        if (NowTelemetry.Flag(reading, NowTelemetry.VehicleAvailable) == false)
        {
            var reason = carData?.Connectivity?.State ?? VolvoConnectivityReason(reading);
            warnings.Add(string.IsNullOrWhiteSpace(reason)
                ? Localized("NowExceptionConnectivity", "Cloud connectivity")
                : Localized("NowExceptionConnectivity", "Cloud connectivity") + " · " + reason);
        }

        if (features.Contains(NowFeatureFlag.TyreAndWarnings))
        {
            var count = NowTelemetry.Wheels.Count(wheel =>
                NowTelemetry.Number(reading, NowTelemetry.TyreWarning(wheel)) is
                    (int)NowTyreWarning.Low or (int)NowTyreWarning.VeryLow or (int)NowTyreWarning.High
                    or (int)NowTyreWarning.SensorFault);
            if (count > 0)
            {
                warnings.Add(Localized("NowExceptionTyres", "Tyre pressure") + " · "
                    + string.Format(CultureInfo.CurrentCulture,
                        Localized("NowExceptionTyreCount", "{0} tyre(s) need attention"), count));
            }
        }

        if (features.Contains(NowFeatureFlag.VehicleHealth) || features.Contains(NowFeatureFlag.TyreAndWarnings))
        {
            foreach (var (key, label) in new[]
            {
                ("serviceWarning", "Service due"), ("brakeFluidWarning", "Brake fluid warning"),
                ("coolantWarning", "Coolant warning"), ("oilWarning", "Oil warning"),
                ("washerFluidWarning", "Washer fluid warning"), ("lowVoltageBatteryWarning", "Low-voltage battery warning"),
                ("softwareWarning", "Software warning")
            })
            {
                if (NowTelemetry.Flag(reading, key) == true
                    || (key == "lowVoltageBatteryWarning" && health?.LowVoltageWarning == true))
                {
                    warnings.Add(Localized("NowWarning." + key, label));
                }
            }

            if (health?.FailedLights is { Count: > 0 } failedLights)
            {
                warnings.Add(Localized("NowWarning.FailedLights", "Lamp failure: {0}", string.Join(", ", failedLights)));
            }
        }

        // A provider may report a numeric climate fault. The card says a fault exists without
        // inventing a readable reason the car did not send.
        if (NowTelemetry.Number(reading, "climateErrorCode") is > 0)
        {
            warnings.Add(Localized("NowExceptionClimate", "Climate system"));
        }

        if (NowTelemetry.Number(reading, "climateWarningCode") is > 0)
        {
            warnings.Add(Localized("NowExceptionClimateWarning", "Climate warning"));
        }

        if (carData?.ClimateObservation is { Complete: false })
        {
            warnings.Add(Localized("NowExceptionTimerSync", "Timer sync"));
        }

        if (carData?.Software?.State is { } software
            && (software.Contains("fail", StringComparison.OrdinalIgnoreCase)
                || software.Contains("error", StringComparison.OrdinalIgnoreCase)))
        {
            warnings.Add(Localized("NowExceptionSoftware", "Vehicle software") + " · "
                + Localized("NowExceptionUpdateFailed", "Update failed"));
        }

        return warnings;
    }

    private string PositionText(string key) => Localized("NowPosition." + key, key switch
    {
        "frontLeft" => "Front left",
        "frontRight" => "Front right",
        "rearLeft" => "Rear left",
        "rearRight" => "Rear right",
        "frontLeftDoor" => "Front left door",
        "frontRightDoor" => "Front right door",
        "rearLeftDoor" => "Rear left door",
        "rearRightDoor" => "Rear right door",
        "frontLeftWindow" => "Front left window",
        "frontRightWindow" => "Front right window",
        "rearLeftWindow" => "Rear left window",
        "rearRightWindow" => "Rear right window",
        "hood" => "Hood",
        "tailgate" => "Tailgate",
        "tankLid" => "Fuel or charge flap",
        "sunroof" => "Sunroof",
        _ => key
    });

    private string? ChargingTypeText(ReadingSnapshot? reading) =>
        NowChargingText.Type(NowTelemetry.Number(reading, "chargingType"));

    private string? ChargingPowerStateText(ReadingSnapshot? reading) =>
        NowChargingText.PowerState(NowTelemetry.Number(reading, "chargerPowerState"));

    private string? ChargingTargetModeText(ReadingSnapshot? reading) =>
        NowChargingText.TargetMode(NowTelemetry.Number(reading, "chargeTargetSettingMode"));

    private string? ChargingSourceSuffix(string? source) =>
        string.IsNullOrWhiteSpace(source) ? null : " (" + source.Trim() + ")";

    private string? ChargingScheduleVerdict(
        IReadOnlyList<PlanSchedule>? schedules, DomainChargingState charging,
        DateTimeOffset at, FormatPolicy format)
    {
        if (schedules is null)
        {
            return null;
        }

        var chargingSchedules = schedules
            .Where(schedule => schedule.Kind is ScheduleKind.GlobalCharging or ScheduleKind.LocationCharging
                && schedule.IsActive)
            .ToArray();
        if (chargingSchedules.Length == 0)
        {
            return Localized("NowChargingNoSchedule", "No charge plan");
        }

        var next = chargingSchedules
            .Select(schedule => PlanTimeline.NextStart(schedule, at))
            .Where(start => start.HasValue)
            .Select(start => start!.Value)
            .DefaultIfEmpty()
            .Min();
        if (next == default)
        {
            return charging is DomainChargingState.Charging or DomainChargingState.SmartCharging
                ? Localized("NowChargingPlanActive", "Charge plan active")
                : Localized("NowChargingPlanNoStart", "Charge plan has no next start");
        }

        return Localized("NowChargingPlanNext", "Charge plan · next {0}", format.FormatTime(next));
    }

    private string? ChargingEnergyBreakdown(ReadingSnapshot? reading, FormatPolicy format)
    {
        var parts = new List<string>();
        void Add(string key, string label)
        {
            if (NowTelemetry.Number(reading, key) is > 0 and { } wattHours)
            {
                parts.Add(label + " " + format.FormatEnergy(wattHours / 1000d));
            }
        }

        Add("energySinceChargeDrivingWh", Localized("NowChargingEnergyDrive", "Traction"));
        Add("energySinceChargeClimateWh", Localized("NowChargingEnergyClimate", "Climate"));
        Add("energySinceChargeBatteryWh", Localized("NowChargingEnergyBattery", "Battery thermal"));
        Add("energySinceChargeOtherWh", Localized("NowChargingEnergyOther", "Other"));
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>
    /// The live-charging gate for cost/time/curve estimates: the car is actively charging and its
    /// charging report is inside the shared freshness window. The report time is the same field
    /// the snapshot stale computation reads (App.Projection, F2); this producer gates on it
    /// directly because the global stale flag is not threaded into the detail-card builder.
    /// </summary>
    internal static bool IsLiveCharging(
        DomainChargingState charging, DateTimeOffset? chargingReportedAt, DateTimeOffset at) =>
        charging.IsActivelyCharging()
            && VehicleFreshness.IsFresh(chargingReportedAt, isCached: false, at);

    /// <summary>
    /// The per-kWh price a cost-to-target may use: the retail rate of the shared price context
    /// (spot-derived in automatic mode, the reader's fixed/night rate otherwise). No context —
    /// automatic pricing with no current slot — means no cost line, never the fixed default.
    /// </summary>
    internal static double? CostToTargetPrice(ChargingPriceContext? context) =>
        context is { } price && double.IsFinite(price.RetailPricePerKwh) && price.RetailPricePerKwh > 0
            ? price.RetailPricePerKwh : null;

    private string? ChargingCostToTarget(
        double? battery, int? target, double? capacityKwh, FormatPolicy format, DateTimeOffset at)
    {
        if (battery is not { } current || target is not { } wanted || capacityKwh is not > 0
            || wanted <= current)
        {
            return null;
        }

        if (CostToTargetPrice(ChargingPriceAt(at)) is not { } price)
        {
            return null;
        }

        var currency = TryGetPreference(
            PreferenceKeys.ElectricityCurrencySymbol, PreferenceKeys.ElectricityCurrencySymbol.Default);
        var cost = (wanted - current) / 100d * capacityKwh.Value * price;
        var money = (format with { CurrencySymbol = currency }).FormatCurrency(cost, 0);
        return Localized("NowChargingCostToTarget", "~{0} to target at {1}/kWh",
            money, price.ToString("0.00", CultureInfo.CurrentCulture));
    }

    private static IReadOnlyList<NowChargingCurvePoint>? ChargingCurve(
        HistoryChargingSession? latest, ShellHistoryData historyData)
    {
        if (latest is null)
        {
            return null;
        }

        var detail = historyData.SessionDetails?
            .FirstOrDefault(item => string.Equals(item.SessionId, latest.Id, StringComparison.Ordinal));
        if (detail?.Samples is not { Count: > 0 } samples)
        {
            return null;
        }

        var points = samples
            .Where(sample => sample.StateOfChargePercent is { } percent
                && double.IsFinite(percent) && percent is >= 0 and <= 100)
            .OrderBy(sample => sample.Timestamp)
            .Select(sample => new NowChargingCurvePoint(
                sample.Timestamp,
                Math.Clamp(sample.StateOfChargePercent!.Value, 0d, 100d),
                sample.PowerKw is > 0 and { } power ? power : null))
            .ToArray();
        return points.Length >= 2 ? points : null;
    }

    private IReadOnlyList<NowChargingSessionRow>? ChargingHistory(
        ShellHistoryData historyData, FormatPolicy format, DateTimeOffset at)
    {
        var rows = historyData.Sessions
            .OrderByDescending(session => session.StartedAt)
            .Take(4)
            .Select(session =>
            {
                var energy = HistoryInsights.SessionEnergy(session);
                var end = session.EndedAt ?? session.LastObservedAt ?? at;
                var minutes = Math.Max(0, (end - session.StartedAt).TotalMinutes);
                var costValue = session.WallboxCost ?? session.SpotCost ?? session.StoredCost
                    ?? session.EstimatedCost ?? session.SpotEstimatedCost;
                var currency = session.CurrencySymbol ?? TryGetPreference(
                    PreferenceKeys.ElectricityCurrencySymbol, PreferenceKeys.ElectricityCurrencySymbol.Default);
                var cost = costValue is { } amount && amount > 0
                    ? (format with { CurrencySymbol = currency }).FormatCurrency(amount, 1)
                    : null;
                // Sample-derived energy keeps the short estimated suffix, as in the Log list.
                var energyText = session.HasKnownEnergy || energy.Kwh > 0
                    ? format.FormatEnergy(energy.Kwh)
                        + (LogPage.IsSampleDerivedEnergy(session)
                            ? " " + Localized("NowChargingEnergyEstimatedShort", "est.")
                            : string.Empty)
                    : Localized("NowChargingEnergyUnknown", "Energy not reported");
                return new NowChargingSessionRow(
                    session.StartedAt,
                    energyText,
                    cost,
                    NowChargingText.Duration(minutes)
                        ?? Localized("NowChargingSessionUnderMinute", "Under a minute"));
            })
            .ToArray();
        return rows.Length == 0 ? null : rows;
    }

    private static string? FormatPressure(double? kilopascals, string unit)
    {
        if (kilopascals is not { } value || !double.IsFinite(value) || value < 0)
        {
            return null;
        }

        return unit switch
        {
            "bar" => (value / 100).ToString("0.00", CultureInfo.CurrentCulture) + " " + unit,
            "psi" => (value / 6.894757293).ToString("0.0", CultureInfo.CurrentCulture) + " " + unit,
            _ => value.ToString("0.#", CultureInfo.CurrentCulture) + " kPa"
        };
    }

    private static string? FormatSpeedText(double? kmh, FormatPolicy format)
    {
        if (kmh is not { } value || !double.IsFinite(value) || value < 0)
        {
            return null;
        }

        return format.DistanceUnit == DistanceUnit.Miles
            ? (value / 1.609344).ToString("0", CultureInfo.CurrentCulture) + " mph"
            : value.ToString("0", CultureInfo.CurrentCulture) + " km/h";
    }

    private static string? FormatAltitudeText(double? meters) =>
        meters is { } value && double.IsFinite(value)
            ? value.ToString("0", CultureInfo.CurrentCulture) + " m"
            : null;

    private static string? FormatAccuracyText(double? meters) =>
        meters is { } value && double.IsFinite(value) && value >= 0
            ? "±" + value.ToString("0.0", CultureInfo.CurrentCulture) + " m"
            : null;

    private static string? FormatHeadingText(double? degrees) =>
        degrees is { } value && double.IsFinite(value)
            ? CarTelemetry.Cardinal(value) + " " + value.ToString("0", CultureInfo.CurrentCulture) + "°"
            : null;

    private string? TyreTemperatureNote(ReadingSnapshot? reading, IReadOnlyList<NowTyreReading> tyres)
    {
        var ambient = Number(reading, NowTelemetry.AmbientTemperature);
        var shift = NowTyreTemperature.Note(
            tyres.Select(tyre => tyre.PressureKpa).OfType<double>().ToArray(), ambient);
        if (ambient is not { } air || shift is not { } change)
        {
            return null;
        }

        var format = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var unit = TryGetPreference(PreferenceKeys.TyrePressureUnit, PreferenceKeys.TyrePressureUnit.Default);
        var amount = FormatPressure(Math.Abs(change), unit);
        if (amount is null)
        {
            return null;
        }

        var template = change < 0
            ? Localized("NowTyreColdNote",
                "Tyres read lower in the cold: at {0} they sit about {1} below their value at {2}.")
            : Localized("NowTyreHeatNote",
                "Tyres read higher in the heat: at {0} they sit about {1} above their value at {2}.");
        return string.Format(CultureInfo.CurrentCulture, template,
            format.FormatTemperature(air, 0), amount, format.FormatTemperature(20, 0));
    }

    /// <summary>
    /// The producer emits the Tyres card only with its feature on, mirroring the Location gate
    /// below; placement and drawing stay the page's decision. With the feature on the card is
    /// always emitted (see the showUnavailable call): a car that reported no tyre keys still
    /// gets the card, carrying the DataUnavailable summary instead of invented readings.
    /// </summary>
    internal static bool TyresCardEmitted(IReadOnlySet<NowFeatureFlag> features) =>
        features.Contains(NowFeatureFlag.TyreAndWarnings);

    /// <summary>
    /// Classifies the tyre summary from the readings alone: an iTPMS car (no wheel pressure)
    /// whose wheels all stayed silent has said nothing, so it reads DataUnavailable, never
    /// "no warnings"; a fully reported set with no fault reads EverythingGood.
    /// </summary>
    internal static (TyreSummaryKind Kind, bool WarningLevelOnly) TyreSummaryOf(
        IReadOnlyList<NowTyreReading> tyres)
    {
        var warningLevelOnly = tyres.Count > 0 && tyres.All(tyre => tyre.PressureKpa is null);
        if (tyres.Any(tyre => tyre.Warning == NowTyreWarning.SensorFault))
        {
            return (TyreSummaryKind.SensorFault, warningLevelOnly);
        }

        if (tyres.Any(tyre => tyre.NeedsAttention))
        {
            return (TyreSummaryKind.CheckPressure, warningLevelOnly);
        }

        if (warningLevelOnly)
        {
            return (tyres.All(tyre => tyre.Warning is null)
                ? TyreSummaryKind.DataUnavailable
                : TyreSummaryKind.NoWarningsReported, warningLevelOnly);
        }

        var reported = tyres.Count(tyre => tyre.PressureKpa is not null || tyre.Warning is not null);
        if (reported == tyres.Count && tyres.Count > 0)
        {
            return (TyreSummaryKind.EverythingGood, warningLevelOnly);
        }

        return (reported > 0 ? TyreSummaryKind.NoWarningsReported : TyreSummaryKind.DataUnavailable,
            warningLevelOnly);
    }

    private string TyreSummaryText(TyreSummaryKind kind) => kind switch
    {
        TyreSummaryKind.SensorFault => Localized("NowTyreSensorFault", "Sensor fault"),
        TyreSummaryKind.CheckPressure => Localized("NowTyreCheckPressure", "Check pressure"),
        TyreSummaryKind.NoWarningsReported => Localized("NowTyreNoWarnings", "No warnings reported"),
        TyreSummaryKind.EverythingGood => Localized("NowTyreEverythingGood", "Everything looks good"),
        _ => Localized("NowTyreUnavailable", "Data unavailable")
    };

    private string? GearText(ReadingSnapshot? reading) =>
        NowTelemetry.Number(reading, "gearPosition") switch
        {
            1 => "P",
            2 => "R",
            3 => "N",
            4 => "D",
            _ => null
        };

    private NowExceptionInputs NowExceptionInputsOf(
        ReadingSnapshot? reading, IReadOnlySet<NowFeatureFlag> features, CarHealth? health,
        PolestarCarData? carData, IReadOnlyList<NowTyreReading> tyres,
        IReadOnlyList<NowOpeningReading> openings)
    {
        // Same VehicleHealth||TyreAndWarnings gate as NowWarningsOf and the readiness
        // reported-warnings/software checks, so a health row is trusted whichever card
        // carries it; with neither feature no health row is produced at all.
        var healthWarningsEnabled = features.Contains(NowFeatureFlag.VehicleHealth)
            || features.Contains(NowFeatureFlag.TyreAndWarnings);
        var warnings = new List<NowHealthWarning>();
        foreach (var (key, label, anchor) in new[]
        {
            ("brakeFluidWarning", "Brake fluid warning", "fluids"),
            ("coolantWarning", "Coolant warning", "fluids"),
            ("oilWarning", "Oil warning", "fluids"),
            ("washerFluidWarning", "Washer fluid warning", "fluids"),
            ("lowVoltageBatteryWarning", "Low-voltage battery warning", "battery-health")
        })
        {
            if (NowTelemetry.Flag(reading, key) == true)
            {
                warnings.Add(new(Localized("NowWarning." + key, label), anchor));
            }
        }

        if (health?.FailedLights is { Count: > 0 } failedLights)
        {
            warnings.Add(new(Localized("NowWarning.FailedLights", "Lamp failure: {0}",
                string.Join(", ", failedLights)), "lighting"));
        }

        return new NowExceptionInputs(
            AlarmTriggered: features.Contains(NowFeatureFlag.ExteriorStatus)
                && NowTelemetry.Flag(reading, TraySignals.AlarmTriggeredKey) == true,
            VehicleAvailable: NowTelemetry.Flag(reading, NowTelemetry.VehicleAvailable),
            ConnectivityReason: carData?.Connectivity?.WakeReason ?? carData?.Connectivity?.State
                ?? VolvoConnectivityReason(reading),
            ServiceWarning: healthWarningsEnabled
                && NowTelemetry.Flag(reading, "serviceWarning") == true,
            FluidWarnings: healthWarningsEnabled
                ? warnings.Where(warning => warning.AnchorId == "fluids").Select(warning => warning.Text).ToArray()
                : [],
            Openings: features.Contains(NowFeatureFlag.ExteriorStatus)
                ? openings.Select(opening =>
                    new NowOpeningAttention(opening.Label, opening.IsOpen)).ToArray()
                : [],
            TyresNeedingAttention: features.Contains(NowFeatureFlag.TyreAndWarnings)
                ? tyres.Count(tyre => tyre.NeedsAttention) : 0,
            HealthWarnings: healthWarningsEnabled
                ? warnings.Where(warning => warning.AnchorId != "fluids").ToArray()
                : [],
            ClimateError: NowTelemetry.Number(reading, "climateErrorCode") is > 0
                ? Localized("NowExceptionReported", "Reported by the car") : null,
            ClimateWarning: NowTelemetry.Number(reading, "climateWarningCode") is > 0
                ? Localized("NowExceptionReported", "Reported by the car") : null,
            TimerSync: carData?.ClimateObservation is { Complete: false }
                ? Localized("NowTimerSyncPending", "Climate timer change not confirmed") : null,
            SoftwareFailed: carData?.Software?.State is { } software
                && (software.Contains("fail", StringComparison.OrdinalIgnoreCase)
                    || software.Contains("error", StringComparison.OrdinalIgnoreCase)),
            SoftwareWarning: NowTelemetry.Flag(reading, "softwareWarning") == true);
    }

    /// <summary>
    /// The exceptions card's rows for one projection. Structured rows are deduped against the
    /// Attention card only when both cards are placed; when the structured inputs produced no
    /// rows at all, the plain warning lines are routed through FallbackRows and deduped the
    /// same way. An empty result stays empty — it is never refilled from the plain lines —
    /// so a card whose every row the Attention card already carries collapses instead of
    /// resurrecting a duplicate.
    /// </summary>
    internal static IReadOnlyList<NowDetailRow> ExceptionRowsOf(
        NowExceptionInputs inputs, IReadOnlyList<string> warnings,
        IEnumerable<NowAttentionKind> attentionKinds, bool attentionPlaced, bool exceptionsPlaced)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(warnings);
        ArgumentNullException.ThrowIfNull(attentionKinds);
        var kinds = attentionKinds.ToArray();
        var structuredRows = NowExceptionPresentation.Rows(inputs);
        return structuredRows.Count > 0
            ? NowExceptionPresentation.Rows(inputs, kinds, attentionPlaced, exceptionsPlaced)
            : NowExceptionPresentation.DedupeAgainstAttention(
                NowExceptionPresentation.FallbackRows(warnings), kinds, attentionPlaced, exceptionsPlaced);
    }

    private IReadOnlyDictionary<NowCardKind, NowDetailCard> NowDetailCards(
        ReadingSnapshot? reading, IReadOnlySet<NowFeatureFlag> features, DomainChargingState charging,
        int? target, double? battery, string? batteryText, double? power, double? minutes,
        ShellHistoryData historyData, DateTimeOffset at, bool hasCar, VehiclePowertrain powertrain,
        IReadOnlyList<string> warnings,
        IEnumerable<NowAttentionKind>? attentionKinds = null,
        bool attentionPlaced = false,
        bool exceptionsPlaced = false)
    {
        var cards = new Dictionary<NowCardKind, NowDetailCard>();
        if (!hasCar)
        {
            return cards;
        }

        var vehicle = new NowVehicleContext(true, powertrain);
        var scope = session?.SelectedScope();
        var carData = scope is null ? null : CarDataOf(scope);
        var schedules = SchedulesOf(carData, scope);
        var format = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var tyreUnit = TryGetPreference(
            PreferenceKeys.TyrePressureUnit, PreferenceKeys.TyrePressureUnit.Default);
        var tyres = NowTelemetry.Wheels.Select(wheel =>
        {
            var warning = NowTelemetry.Number(reading, NowTelemetry.TyreWarning(wheel)) switch
            {
                (int)NowTyreWarning.None => NowTyreWarning.None,
                (int)NowTyreWarning.Low => NowTyreWarning.Low,
                (int)NowTyreWarning.VeryLow => NowTyreWarning.VeryLow,
                (int)NowTyreWarning.High => NowTyreWarning.High,
                (int)NowTyreWarning.SensorFault => NowTyreWarning.SensorFault,
                _ => (NowTyreWarning?)null
            };
            var warningText = warning switch
            {
                NowTyreWarning.None => Localized("NowTyreNoWarning", "No pressure warning"),
                NowTyreWarning.Low => Localized("NowTyreLow", "Low pressure"),
                NowTyreWarning.VeryLow => Localized("NowTyreVeryLow", "Very low pressure"),
                NowTyreWarning.High => Localized("NowTyreHigh", "High pressure"),
                NowTyreWarning.SensorFault => Localized("NowTyreSensorFault", "Sensor fault"),
                _ => null
            };
            var pressure = NowTelemetry.Number(reading, NowTelemetry.TyrePressure(wheel));
            var reference = NowTelemetry.Number(reading, NowTelemetry.TyreReferencePressure(wheel));
            return new NowTyreReading(
                wheel,
                PositionText(wheel),
                pressure,
                reference,
                warning,
                warningText)
            {
                PressureText = FormatPressure(pressure, tyreUnit),
                ReferenceText = FormatPressure(reference, tyreUnit)
            };
        }).ToArray();
        var (tyreSummaryKind, warningLevelOnly) = TyreSummaryOf(tyres);
        var tyreDetail = new NowTyresDetail(
            tyres,
            TyreSummaryText(tyreSummaryKind),
            warningLevelOnly ? null : TyreTemperatureNote(reading, tyres),
            warningLevelOnly);
        // Every panel the card can carry, reported or not: the summary counts unknown panels
        // against the total, so "all closed" is only claimed when every panel reported closed.
        // The page draws chips and schematic panels for reported panels only.
        var openings = NowTelemetry.Openings.Select(key =>
        {
            var state = NowTelemetry.Opening(reading, key);
            return new NowOpeningReading(key, PositionText(key), state, IsOpen(state));
        }).ToArray();
        // The openings schematic picks its silhouette spec from the selected car's reported
        // model (its factory build name, else its provider label), mirroring macOS
        // spec(for:)'s Polestar 3/4 specs with the Polestar 2 fallback for anything else.
        var fleetVehicle = providers?.Fleet.Selected;
        var openingsModelName = fleetVehicle is { } selectedVehicle && selectedVehicle.Scope == scope
            && !string.IsNullOrWhiteSpace(selectedVehicle.Build?.ModelName)
                ? selectedVehicle.Build!.ModelName
                : fleetVehicle is { } labelledVehicle && labelledVehicle.Scope == scope
                    ? labelledVehicle.Label
                    : null;
        var openingsDetail = new NowOpeningsDetail(
            openings,
            NowTelemetry.Flag(reading, NowTelemetry.Locked),
            NowTelemetry.Flag(reading, "tailgateLocked"))
        {
            ModelName = openingsModelName
        };

        void Add(NowCardKind kind, string title, IEnumerable<string?> lines, ViewSurface? destination = null,
            Uri? link = null, bool showUnavailable = false, NowChargingDetail? chargingDetail = null,
            DateTimeOffset? reportedAt = null, IReadOnlyList<NowDetailRow>? rows = null,
            NowOpeningsDetail? openingData = null, NowTyresDetail? tyreData = null,
            NowLocationDetail? locationData = null)
        {
            var reported = lines.OfType<string>().ToList();
            if (rows is { Count: > 0 })
            {
                reported = rows.Select(row => row.Text).ToList();
            }

            if (reported.Count > 0)
            {
                if (reportedAt is { } stamp)
                {
                    reported.Add(Localized("NowObserved", "Reported {0}", AgePhrase(stamp, at)));
                }

                cards[kind] = new(title, reported, destination, link, Charging: chargingDetail,
                    Rows: rows, Openings: openingData, Tyres: tyreData, Location: locationData);
            }
            else if (showUnavailable)
            {
                cards[kind] = new(title, (string[])[Localized("NowReadingUnavailable", "Reading unavailable")],
                    destination, HasReading: false, Rows: rows, Openings: openingData,
                    Tyres: tyreData, Location: locationData);
            }
        }

        var latest = historyData.Sessions.MaxBy(entry => entry.StartedAt);
        var chargingStatus = ChargingText(charging);
        var chargingLines = new List<string?> { chargingStatus };
        var chargingMetrics = new List<NowChargingMetric>();
        var targetSource = ChargingTargetModeText(reading);
        var targetSuffix = ChargingSourceSuffix(targetSource);
        // Estimates only while the charging report is live: a stale or parked car's minutes
        // would describe a charge that is not happening.
        var liveCharging = IsLiveCharging(
            charging, ReadingTime(reading, NowTelemetry.ChargingReportedAt), at);
        var timeToTarget = liveCharging
            ? (minutes is >= 0 and <= int.MaxValue
                ? minutes
                : NowTelemetry.Number(reading, "minutesToTarget"))
            : null;
        var timeToFull = liveCharging
            ? NowTelemetry.Number(reading, "minutesToFull")
                ?? NowTelemetry.Number(reading, "estimatedChargingTimeToFullMinutes")
            : null;
        var energyBreakdown = ChargingEnergyBreakdown(reading, format);
        var bottleneck = NowChargingText.Bottleneck(
            power, NowTelemetry.Number(reading, NowTelemetry.ChargingCurrent),
            NowTelemetry.Number(reading, VolvoProvider.ChargingCurrentLimitKey),
            NowTelemetry.Number(reading, "chargerPowerState"),
            charging.IsActivelyCharging(), charging == DomainChargingState.Paused);
        var costToTarget = liveCharging
            ? ChargingCostToTarget(
                battery, target, carData?.Equipment?.BatteryCapacityKwh, format, at)
            : null;
        var scheduleVerdict = ChargingScheduleVerdict(schedules, charging, at, format);
        var curve = liveCharging ? ChargingCurve(latest, historyData) : null;
        var history = ChargingHistory(historyData, format, at);

        foreach (var stat in ChargingStatOrder.Read(TryGetPreference(PreferenceKeys.ChargingStats, "[]")))
        {
            var value = stat switch
            {
                ChargingStat.Connection => ConnectionText(reading),
                ChargingStat.Type => ChargingTypeText(reading),
                ChargingStat.Power => power is { } watts ? FormatPower(watts) : null,
                ChargingStat.Draw => Text(reading, NowTelemetry.ChargingCurrent, "A"),
                ChargingStat.Limit => Text(reading, VolvoProvider.ChargingCurrentLimitKey, "A"),
                ChargingStat.Voltage => Text(reading, NowTelemetry.ChargingVoltage, "V"),
                ChargingStat.Target => target is { } percent
                    ? $"{percent} %{targetSuffix}" : null,
                ChargingStat.PowerModule => ChargingPowerStateText(reading),
                ChargingStat.TimeToTarget => NowChargingText.Duration(timeToTarget),
                ChargingStat.TimeToMinSoc => NowChargingText.Duration(
                    NowTelemetry.Number(reading, "minutesToMinimumSoc")),
                ChargingStat.AvgConsumption => NowTelemetry.Number(reading, "averageConsumption") is { } avg
                    ? format.FormatConsumption(avg) : null,
                ChargingStat.AvgSinceCharge => NowTelemetry.Number(reading, "averageConsumptionSinceCharge") is { } since
                    ? format.FormatConsumption(since) : null,
                ChargingStat.EnergySinceCharge => NowChargingText.Energy(
                    NowTelemetry.Number(reading, "energyUsedSinceChargeWh")),
                _ => null
            };
            if (value is not null)
            {
                var label = ChargingStatOrderSection.Title(stat);
                chargingMetrics.Add(new NowChargingMetric(stat, label, value));
                chargingLines.Add($"{label} · {value}");
            }
        }

        var lastSession = latest is { } saved
            ? Localized("NowLatestCharging", "Last saved session {0}", AgePhrase(saved.StartedAt, at))
            : null;
        chargingLines.Add(lastSession);
        chargingLines.Add(scheduleVerdict);
        chargingLines.Add(costToTarget);
        chargingLines.Add(bottleneck);
        chargingLines.Add(energyBreakdown);
        var chargingDetail = new NowChargingDetail(
            chargingStatus,
            battery,
            batteryText,
            target,
            target is { } targetPercent
                ? Localized("NowTargetLabel.Text", "Target {0}%", targetPercent)
                : null,
            chargingMetrics,
            lastSession,
            ScheduleVerdict: scheduleVerdict,
            TimeToFullText: NowChargingText.Duration(timeToFull),
            EnergyBreakdownText: energyBreakdown,
            BottleneckText: bottleneck,
            CostToTargetText: costToTarget,
            TargetSourceText: targetSource,
            Curve: curve,
            History: history)
        {
            CurveSessionStartedAt = curve is null ? null : latest?.StartedAt
        };
        Add(NowCardKind.Charging, Localized("NowControlCharging.Text", "Charging"), chargingLines,
            latest is null ? ViewSurface.Plan : ViewSurface.Log, showUnavailable: vehicle.HasElectricRange,
            chargingDetail: chargingDetail,
            reportedAt: ReadingTime(reading, "chargingReportedAtUnixSeconds"));

        Add(NowCardKind.FuelEngine, Localized("NowFuelHeading", "Fuel & engine"), new[]
        {
            Text(reading, VolvoProvider.FuelLevelKey, "%"),
            Number(reading, NowTelemetry.FuelRange) is { } km
                ? Localized("NowFuelRange", "Estimated range {0}",
                    AppDisplayPreferences.CreateFormatPolicy(preferences).FormatDistance(km))
                : null,
            NowTelemetry.Flag(reading, NowTelemetry.EngineRunning) switch
            {
                true => Localized("NowEngineRunning", "Engine running"),
                false => Localized("NowEngineStopped", "Engine stopped"),
                _ => null
            }
        }, showUnavailable: vehicle.HasCombustionEngine,
            reportedAt: ReadingTime(reading, "reportedAtUnixSeconds"));

        var exceptionRows = ExceptionRowsOf(
            NowExceptionInputsOf(reading, features, carData?.Health, carData, tyres, openings),
            warnings, attentionKinds ?? [], attentionPlaced, exceptionsPlaced);
        Add(NowCardKind.Exceptions, Localized("NowExceptionsHeading", "Needs attention"),
            exceptionRows.Select(row => row.Text),
            rows: exceptionRows,
            reportedAt: ReadingTime(reading, "healthReportedAtUnixSeconds"));
        Add(NowCardKind.Openings, Localized("NowOpeningsHeading", "Doors & openings"),
            openings.Select(opening => OpeningText(opening.State) is { } state
                ? $"{opening.Label} · {state}" : null), showUnavailable: true,
            reportedAt: ReadingTime(reading, "openingsReportedAtUnixSeconds"),
            openingData: openingsDetail);
        // Feature-gated like Location below: off means the producer emits no card at all. On,
        // showUnavailable always emits it, so a snapshot with no tyre keys still carries the
        // honest Data-unavailable detail (all-null readings) instead of no card entry.
        if (TyresCardEmitted(features))
        {
            Add(NowCardKind.Tyres, Localized("NowTyresHeading", "Tyre status"),
                tyres.Select(tyre => TyreLine(reading, tyre.Key)), showUnavailable: true,
                reportedAt: ReadingTime(reading, "healthReportedAtUnixSeconds"),
                tyreData: tyreDetail);
        }

        if (features.Contains(NowFeatureFlag.VehicleLocation))
        {
            var hasLocation = Number(reading, "latitude") is >= -90 and <= 90
                && Number(reading, "longitude") is >= -180 and <= 180;
            if (PrivacyRedactionEnabled)
            {
                Add(NowCardKind.Location, Localized("NowLocationHeading", "Parking location"),
                    new[] { Localized("NowLocationWithheld", "Hidden by screenshot privacy") },
                    locationData: new NowLocationDetail(
                        0, 0, null, null, null, null, null, null, null, null, Withheld: true));
            }
            else if (hasLocation)
            {
                var latitude = Number(reading, "latitude")!.Value;
                var longitude = Number(reading, "longitude")!.Value;
                var address = scope is null || !CanShareParkingAddress()
                    ? null : ParkingAddressFor(scope, reading);
                var location = new NowLocationDetail(
                    latitude,
                    longitude,
                    address,
                    Number(reading, CarTelemetry.AltitudeKey),
                    Number(reading, CarTelemetry.AccuracyKey),
                    Number(reading, CarTelemetry.HeadingKey),
                    Number(reading, CarTelemetry.SpeedKey),
                    NowTelemetry.Flag(reading, "parkingBrakeEngaged"),
                    GearText(reading),
                    ReadingTime(reading, NowTelemetry.LocationReportedAt),
                    Withheld: false)
                {
                    AddressUnavailableText = address is null
                        ? ParkingAddressUnavailableText(scope, reading) : null,
                    SpeedText = FormatSpeedText(Number(reading, CarTelemetry.SpeedKey), format),
                    HeadingText = FormatHeadingText(Number(reading, CarTelemetry.HeadingKey)),
                    AltitudeText = FormatAltitudeText(Number(reading, CarTelemetry.AltitudeKey)),
                    AccuracyText = FormatAccuracyText(Number(reading, CarTelemetry.AccuracyKey)),
                    ReportedText = ReadingTime(reading, NowTelemetry.LocationReportedAt) is { } locationReported
                        ? Localized("NowWeatherObserved", "Observed {0}", AgePhrase(locationReported, at))
                        : null
                };
                Add(NowCardKind.Location, Localized("NowLocationHeading", "Parking location"),
                    new[]
                    {
                        location.Address,
                        FormattableString.Invariant($"{latitude:0.00000}, {longitude:0.00000}"),
                        LocationSpeed(reading, format),
                        ReadingTime(reading, NowTelemetry.LocationReportedAt) is { } reported
                            ? Localized("NowWeatherObserved", "Observed {0}", AgePhrase(reported, at)) : null
                    }, link: NowMapsLink(latitude, longitude), locationData: location);
            }
            else
            {
                Add(NowCardKind.Location, Localized("NowLocationHeading", "Parking location"), [],
                    showUnavailable: true);
            }
        }

        return cards;
    }

    private Uri? NowMapsLink(double latitude, double longitude) =>
        PrivacyRedactionEnabled ? null : VehicleMapUri(latitude, longitude);

    private static Uri VehicleMapUri(double latitude, double longitude) => new(FormattableString.Invariant(
        $"https://www.openstreetmap.org/?mlat={latitude:0.00000}&mlon={longitude:0.00000}#map=18/{latitude:0.00000}/{longitude:0.00000}"));

    /// <summary>Speed when the car reported motion; a parked car keeps the row quiet.</summary>
    private string? LocationSpeed(ReadingSnapshot? reading, FormatPolicy format) =>
        Number(reading, VolvoProvider.SpeedKey, "speedKmh", "speed") is { } speed && speed > 0
            ? Localized("Car.Info.Speed", "Speed") + " " + format.FormatSpeed(speed)
            : null;

    private string? TyreLine(ReadingSnapshot? reading, string wheel) =>
        TyreValue(reading, wheel) is { } value ? $"{PositionText(wheel)} · {value}" : null;

    private string? TyreValue(ReadingSnapshot? reading, string wheel)
    {
        var unit = TryGetPreference(PreferenceKeys.TyrePressureUnit, PreferenceKeys.TyrePressureUnit.Default);
        string? FormatPressure(string key) => NowTelemetry.Number(reading, key) is { } kpa
            ? unit switch
            {
                "bar" => (kpa / 100).ToString("0.00", CultureInfo.CurrentCulture) + " " + unit,
                "psi" => (kpa / 6.894757293).ToString("0.0", CultureInfo.CurrentCulture) + " " + unit,
                _ => kpa.ToString("0.#", CultureInfo.CurrentCulture) + " " + "kPa"
            }
            : null;
        var pressure = FormatPressure(NowTelemetry.TyrePressure(wheel));
        var reference = FormatPressure(NowTelemetry.TyreReferencePressure(wheel));
        var warning = NowTelemetry.Number(reading, NowTelemetry.TyreWarning(wheel)) switch
        {
            (int)NowTyreWarning.None => Localized("NowTyreNoWarning", "No pressure warning"),
            (int)NowTyreWarning.Low => Localized("NowTyreLow", "Low pressure"),
            (int)NowTyreWarning.VeryLow => Localized("NowTyreVeryLow", "Very low pressure"),
            (int)NowTyreWarning.High => Localized("NowTyreHigh", "High pressure"),
            (int)NowTyreWarning.SensorFault => Localized("NowTyreSensorFault", "Sensor fault"),
            _ => null
        };
        return pressure is null && reference is null && warning is null
            ? null : string.Join(" · ", new[]
            {
                pressure, reference is null ? null : Localized("NowTyreReference", "Reference {0}", reference), warning
            }.OfType<string>());
    }
}
