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
            return intents;
        }

        void Offer(NowQuickControl control, CommandCase command, string verb,
            string? parameter = null, int value = 0, IntegerRange? range = null)
        {
            if (climateScope is not { } scope
                || !supported.Contains(command)
                || !features.Contains(control.Feature())
                || commandSink?.Supports(command, scope) != true)
            {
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
            details[control] = previous with { Verb = verb };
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
                return;
            }

            var (next, restarts) = LimitStepping.Pressed(current, range, step);
            Offer(control, command, restarts
                ? Localized("NowLowerLimit", "Lower to {0}", $"{next}{unit}")
                : Localized("NowRaiseLimit", "Raise to {0}", $"{next}{unit}"), parameter, next, range);
        }

        if (target is > 0 and <= 100 and { } percent)
        {
            Step(NowQuickControl.ChargeLimit, CommandCase.SetChargeTarget, percent, bounds.TargetRange, "percent", "%");
        }

        if (currentLimit is >= 1 and <= 64 and { } amps && amps == Math.Truncate(amps))
        {
            Step(NowQuickControl.CurrentLimit, CommandCase.SetAmpLimit, (int)amps,
                bounds.AmperageRange, "amps", " A");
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

    private IReadOnlyList<string> NowWarningsOf(
        ReadingSnapshot? reading, IReadOnlySet<NowFeatureFlag> features, CarHealth? health)
    {
        var warnings = new List<string>();
        if (features.Contains(NowFeatureFlag.ExteriorStatus)
            && NowTelemetry.Openings.Any(key => IsOpen(NowTelemetry.Opening(reading, key))))
        {
            warnings.Add(Localized("NowOpeningsWarning", "A door, window or lid is open"));
        }

        if (features.Contains(NowFeatureFlag.TyreAndWarnings))
        {
            foreach (var wheel in NowTelemetry.Wheels)
            {
                if (NowTelemetry.Number(reading, NowTelemetry.TyreWarning(wheel)) is
                    (int)NowTyreWarning.Low or (int)NowTyreWarning.VeryLow or (int)NowTyreWarning.High
                    or (int)NowTyreWarning.SensorFault)
                {
                    warnings.Add(Localized("NowTyreNeedsAttention", "{0} tyre needs attention", PositionText(wheel)));
                }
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

    private IReadOnlyDictionary<NowCardKind, NowDetailCard> NowDetailCards(
        ReadingSnapshot? reading, IReadOnlySet<NowFeatureFlag> features, DomainChargingState charging,
        int? target, double? battery, string? batteryText, double? power, double? minutes,
        ShellHistoryData historyData, DateTimeOffset at, bool hasCar, VehiclePowertrain powertrain,
        IReadOnlyList<string> warnings)
    {
        var cards = new Dictionary<NowCardKind, NowDetailCard>();
        if (!hasCar)
        {
            return cards;
        }

        var vehicle = new NowVehicleContext(true, powertrain);
        void Add(NowCardKind kind, string title, IEnumerable<string?> lines, ViewSurface? destination = null,
            Uri? link = null, bool showUnavailable = false, NowChargingDetail? chargingDetail = null,
            DateTimeOffset? reportedAt = null)
        {
            var reported = lines.OfType<string>().ToList();
            if (reported.Count > 0)
            {
                if (reportedAt is { } stamp)
                {
                    reported.Add(Localized("NowObserved", "Reported {0}", AgePhrase(stamp, at)));
                }

                cards[kind] = new(title, reported, destination, link, Charging: chargingDetail);
            }
            else if (showUnavailable)
            {
                cards[kind] = new(title, (string[])[Localized("NowReadingUnavailable", "Reading unavailable")],
                    destination, HasReading: false);
            }
        }

        var latest = historyData.Sessions.MaxBy(entry => entry.StartedAt);
        var chargingStatus = ChargingText(charging);
        var chargingLines = new List<string?> { chargingStatus };
        var chargingMetrics = new List<NowChargingMetric>();
        foreach (var stat in ChargingStatOrder.Read(TryGetPreference(PreferenceKeys.ChargingStats, "[]")))
        {
            var value = stat switch
            {
                ChargingStat.Connection => ConnectionText(reading),
                ChargingStat.Power => power is { } watts ? FormatPower(watts) : null,
                ChargingStat.Draw => Text(reading, NowTelemetry.ChargingCurrent, "A"),
                ChargingStat.Limit => Text(reading, VolvoProvider.ChargingCurrentLimitKey, "A"),
                ChargingStat.Voltage => Text(reading, NowTelemetry.ChargingVoltage, "V"),
                ChargingStat.Target => target is { } percent ? $"{percent} %" : null,
                ChargingStat.TimeToTarget => charging.IsActivelyCharging() && minutes is >= 0 and <= int.MaxValue and { } remaining
                    ? Localized("NowMinutesRemaining", "{0} min remaining", (int)Math.Ceiling(remaining)) : null,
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
        var chargingDetail = new NowChargingDetail(
            chargingStatus,
            battery,
            batteryText,
            target,
            target is { } targetPercent
                ? Localized("NowTargetLabel.Text", "Target {0}%", targetPercent)
                : null,
            chargingMetrics,
            lastSession);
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

        Add(NowCardKind.Exceptions, Localized("NowExceptionsHeading", "Needs attention"), warnings,
            reportedAt: ReadingTime(reading, "healthReportedAtUnixSeconds"));
        Add(NowCardKind.Openings, Localized("NowOpeningsHeading", "Doors & openings"),
            NowTelemetry.Openings.Select(key => OpeningText(NowTelemetry.Opening(reading, key)) is { } state
                ? $"{PositionText(key)} · {state}" : null), showUnavailable: true,
            reportedAt: ReadingTime(reading, "openingsReportedAtUnixSeconds"));
        Add(NowCardKind.Tyres, Localized("NowTyresHeading", "Tyre status"),
            NowTelemetry.Wheels.Select(wheel => TyreLine(reading, wheel)), showUnavailable: true,
            reportedAt: ReadingTime(reading, "healthReportedAtUnixSeconds"));

        if (features.Contains(NowFeatureFlag.VehicleLocation) && !PrivacyRedactionEnabled
            && Number(reading, "latitude") is >= -90 and <= 90 and { } latitude
            && Number(reading, "longitude") is >= -180 and <= 180 and { } longitude)
        {
            Add(NowCardKind.Location, Localized("NowLocationHeading", "Parking location"),
                new[]
                {
                    FormattableString.Invariant($"{latitude:0.00000}, {longitude:0.00000}"),
                    LocationSpeed(reading),
                    ReadingTime(reading, NowTelemetry.LocationReportedAt) is { } reported
                        ? Localized("NowWeatherObserved", "Observed {0}", AgePhrase(reported, at)) : null
                }, link: NowMapsLink(latitude, longitude));
        }
        else if (features.Contains(NowFeatureFlag.VehicleLocation) && !PrivacyRedactionEnabled)
        {
            Add(NowCardKind.Location, Localized("NowLocationHeading", "Parking location"), [],
                showUnavailable: true);
        }

        return cards;
    }

    private Uri? NowMapsLink(double latitude, double longitude) =>
        TryGetPreference(PreferenceKeys.PersistLocationHistory, false) && !PrivacyRedactionEnabled
            ? VehicleMapUri(latitude, longitude)
            : null;

    private static Uri VehicleMapUri(double latitude, double longitude) => new(FormattableString.Invariant(
        $"https://www.openstreetmap.org/?mlat={latitude:0.00000}&mlon={longitude:0.00000}#map=18/{latitude:0.00000}/{longitude:0.00000}"));

    /// <summary>Speed when the car reported motion; a parked car keeps the row quiet.</summary>
    private string? LocationSpeed(ReadingSnapshot? reading) =>
        Number(reading, VolvoProvider.SpeedKey, "speedKmh", "speed") is { } speed && speed > 0
            ? Localized("NowLocationSpeed", "Speed {0} km/h",
                speed.ToString("0", CultureInfo.CurrentCulture))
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
