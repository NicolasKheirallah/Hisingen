using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly PreferenceDescriptor<bool> PlanCalendarWriteBack =
        new("windows_plan_calendar_write_back", false, value => value);

    private readonly Dictionary<string, (PlanChargerSchedule? Value, DateTimeOffset ReadAt)>
        planChargerScheduleCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> planChargerScheduleLoading = new(StringComparer.OrdinalIgnoreCase);

    // The command profile expires before the vehicle reading does. Keep its last advertised
    // charging limits so Plan does not snap back to the conservative 40–100 %/6–32 A fallback and
    // hide a slider whose last-known value is still valid.
    private readonly Dictionary<TripHistoryScope, VehicleChargeBounds> planChargeBounds = new();

    /// <summary>
    /// Supplies the Plan page with the pieces only the app owns: the calendar opt-in, the live
    /// charging figures, saved routines and a stable but non-identifying vehicle key for calendar
    /// deduplication. The page itself stays usable without an app instance.
    /// </summary>
    internal void RefreshPlanParity(PlanPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        page.ApplyCalendarWriteBack(
            TryGetPreference(PlanCalendarWriteBack, false),
            PlanCalendarVehicleKey(),
            PlanVehicleName());
        page.ApplyLiveCharging(PlanLiveChargingOf());
        page.ApplyRoutines(PlanRoutines());
        var chargerSchedule = PlanChargerScheduleOf(page, out var canWriteChargerTimer);
        page.ApplyChargerSchedule(chargerSchedule, canWriteChargerTimer);
        page.ApplyScheduleAuthoring(PlanScheduleAuthoringOf());
        page.ApplyClimateState(PlanClimateStateOf());
        page.ApplyChargeControls(PlanChargeControlsOf());
        page.ApplyChargeLocationContext(PlanChargeLocationPresenceOf(),
            PlanChargeLocationLatitude(), PlanChargeLocationLongitude());
        ConfigurePlanClimate(page);
    }

    private void ConfigurePlanClimate(PlanPage page)
    {
        var scope = session?.SelectedScope();
        if (scope is null || preferences is not { } store)
        {
            page.ConfigureClimateSeats(null, null, null, null, null, null, null, null, null, null);
            page.ConfigureClimateTemperature(null, null);
            return;
        }

        var profile = polestarCommandCapabilities is { } snapshot
            && snapshot.Scope == scope
            && snapshot.CanUseFor(scope, DateTimeOffset.UtcNow)
                ? snapshot.Profile
                : null;

        void Save(PreferenceDescriptor<int> descriptor, int level)
        {
            if (session?.SelectedScope() != scope)
            {
                return;
            }

            store.Set(descriptor, level, PreferenceScope.Vehicle(scope.Vin));
            PresentSettingsChange();
        }

        var supportsTemperature = profile?.ClimateTemperature == true;
        var supportsFrontSeats = profile?.FrontSeatHeating == true;
        var supportsRearSeats = profile?.RearSeatHeating == true;
        var supportsSteering = profile?.SteeringWheelHeating == true;
        page.ConfigureClimateSeats(
            ClimateHeatOf(scope, DriverHeat),
            ClimateHeatOf(scope, FrontRightHeat),
            ClimateHeatOf(scope, RearLeftHeat),
            ClimateHeatOf(scope, RearRightHeat),
            ClimateHeatOf(scope, WheelHeat),
            supportsFrontSeats ? level => Save(DriverHeat, level) : null,
            supportsFrontSeats ? level => Save(FrontRightHeat, level) : null,
            supportsRearSeats ? level => Save(RearLeftHeat, level) : null,
            supportsRearSeats ? level => Save(RearRightHeat, level) : null,
            supportsSteering ? level => Save(WheelHeat, level) : null);
        page.ConfigureClimateTemperature(
            store.Get(PreferenceKeys.RemoteClimateTemperature),
            supportsTemperature
                ? degrees =>
                {
                    if (session?.SelectedScope() != scope)
                    {
                        return;
                    }

                    store.Set(PreferenceKeys.RemoteClimateTemperature, degrees);
                    PresentSettingsChange();
                }
        : null);
    }

    private PlanClimateState PlanClimateStateOf()
    {
        if (session?.SelectedScope() is not { } scope || lastSnapshot is not { } snapshot)
        {
            return new PlanClimateState();
        }

        var reading = snapshot.Result.Reading?.Snapshot;
        var profile = polestarCommandCapabilities is { } current
            && current.Scope == scope
            && current.CanUseFor(scope, DateTimeOffset.UtcNow)
                ? current.Profile
                : null;
        var polestar = scope.Provider == PolestarProvider.ProviderName;
        var supportsTemperature = polestar && profile?.ClimateTemperature == true;
        var supportsFrontSeats = polestar && profile?.FrontSeatHeating == true;
        var supportsRearSeats = polestar && profile?.RearSeatHeating == true;
        var supportsSteering = polestar && profile?.SteeringWheelHeating == true;
        var supportsPreCleaning = commandSink?.Supports(CommandCase.StartPreCleaning, scope) == true;
        var active = NowTelemetry.Flag(reading, TraySignals.ClimateActiveKey) == true;
        var minutes = NowTelemetry.Number(reading, NowTelemetry.ClimateMinutes) is > 0 and <= 1440 and { } remaining
            ? (int?)Math.Round(remaining)
            : null;
        var reason = NowTelemetry.Number(reading, "climateStartReason") switch
        {
            1d => Localized("PlanClimateStartedManually", "Started manually"),
            2d => Localized("PlanClimateStartedByTimer", "Started by a timer"),
            3d => Localized("PlanClimateStartedBySchedule", "Started by a schedule"),
            _ => null
        };
        return new PlanClimateState(
            CabinCelsius: NowTelemetry.Number(reading, "interiorTemperatureCelsius"),
            RequestedCelsius: NowTelemetry.Number(reading, NowTelemetry.ClimateRequestedTemperature),
            ExteriorCelsius: NowTelemetry.Number(reading, "ambientTemperatureCelsius")
                ?? NowTelemetry.Number(reading, "ambientTemperature")
                ?? NowTelemetry.Number(reading, "ambientTempC"),
            Active: active,
            MinutesRemaining: minutes,
            PreCleaningActive: NowTelemetry.Flag(reading, NowTelemetry.Cleaning) == true,
            SupportsTemperature: supportsTemperature,
            SupportsFrontSeats: supportsFrontSeats,
            SupportsRearSeats: supportsRearSeats,
            SupportsSteeringWheel: supportsSteering,
            SupportsPreCleaning: supportsPreCleaning,
            StartReason: reason,
            SessionStartedAt: ReadingTime(reading, "climateSessionStartedAtUnixSeconds"),
            SessionEndsAt: ReadingTime(reading, "climateSessionEndsAtUnixSeconds"));
    }

    private PlanChargeControls PlanChargeControlsOf()
    {
        var scope = session?.SelectedScope();
        var now = DateTimeOffset.UtcNow;
        var snapshot = scope is not null && polestarCommandCapabilities is { } cached
            && cached.Scope == scope
                ? cached
                : null;
        var profile = snapshot?.Profile;
        var fresh = snapshot is not null && snapshot.CanUseFor(scope!, now);

        // The last fresh profile remains the source of the bounds after it expires. A newer
        // profile for the same scope replaces them; an expired one does not.
        if (scope is not null && profile is not null && fresh)
        {
            planChargeBounds[scope] = VehicleChargeBounds.From(
                profile.TargetMinimum, profile.CurrentMinimum, profile.CurrentMaximum,
                profile.DailyTarget);
        }

        var bounds = scope is not null && planChargeBounds.TryGetValue(scope, out var remembered)
            ? remembered
            : scope is not null && commands is { } authority
                ? authority.ChargeBoundsFor(scope)
                : VehicleChargeBounds.Fallback;
        var canSetTarget = fresh && profile is not null
            && ProfileAllows(profile, VehicleCapability.ChargeTarget, CommandCase.SetChargeTarget)
            && commandSink?.Supports(CommandCase.SetChargeTarget, scope!) == true;
        var canSetCurrent = fresh && profile is not null
            && ProfileAllows(profile, VehicleCapability.ChargingCurrentLimit, CommandCase.SetAmpLimit)
            && commandSink?.Supports(CommandCase.SetAmpLimit, scope!) == true;
        var readingStale = lastSnapshot?.Now is { IsCached: true }
            or { IsOffline: true }
            or { IsStale: true };
        // A stale profile is a read-only last-known state even while the vehicle reading is
        // fresh: the write flags may have changed with the car.
        var lastKnown = readingStale || (snapshot is not null && !fresh);
        var locations = PlanLocationWritesFor(scope, profile, fresh);
        return new PlanChargeControls(bounds, canSetTarget, canSetCurrent, lastKnown)
        {
            Locations = locations
        };
    }

    private PlanLocationWrites PlanLocationWritesFor(
        TripHistoryScope? scope, PolestarCommandProfile? profile, bool fresh)
    {
        bool Allows(CommandCase command)
        {
            return scope is not null && fresh && profile is not null
                && ProfileAllows(profile, VehicleCapability.ChargeLocations, command)
                && commandSink?.Supports(command, scope) == true;
        }

        var amperageManaged = profile?.LocationAmperage == false;
        var optimisedManaged = profile?.LocationOptimisation == false;
        return new PlanLocationWrites(
            Create: Allows(CommandCase.CreateChargeLocationAtCar),
            Rename: Allows(CommandCase.UpdateChargeLocationAlias),
            Amperage: Allows(CommandCase.UpdateChargeLocationAmpLimit) && !amperageManaged,
            MinimumSoc: Allows(CommandCase.UpdateChargeLocationMinimumSoc),
            Optimisation: Allows(CommandCase.SetChargeLocationOptimisedCharging) && !optimisedManaged,
            Delete: Allows(CommandCase.DeleteChargeLocation),
            AmperageManagedByVehicle: amperageManaged,
            OptimisationManagedByVehicle: optimisedManaged);
    }

    /// <summary>
    /// The profile's own write flag wins over the static provider catalogue. A missing flag keeps
    /// the command the profile parsed, while an explicit false disables it.
    /// </summary>
    private static bool ProfileAllows(
        PolestarCommandProfile profile, VehicleCapability capability, CommandCase command)
    {
        if (!profile.Supported.Contains(command))
        {
            return false;
        }

        return profile.AdvertisedCapabilities is not { } advertised
            || !advertised.TryGetValue(capability, out var allowed)
            || allowed;
    }

    private string? PlanChargeLocationPresenceOf() =>
        lastSnapshot?.Now.DetailCards?.GetValueOrDefault(NowCardKind.Location) is { Lines.Count: > 0 } card
            ? card.Lines[0]
            : null;

    private double? PlanChargeLocationLatitude() =>
        NowTelemetry.Number(lastSnapshot?.Result.Reading?.Snapshot, "latitude");

    private double? PlanChargeLocationLongitude() =>
        NowTelemetry.Number(lastSnapshot?.Result.Reading?.Snapshot, "longitude");

    private PlanScheduleAuthoring PlanScheduleAuthoringOf()
    {
        var scope = session?.SelectedScope();
        var now = DateTimeOffset.UtcNow;
        var snapshot = scope is not null && polestarCommandCapabilities is { } cached
            && cached.Scope == scope
                ? cached
                : null;
        var profile = snapshot?.Profile;
        var enabledFeatures = EnabledFeaturesOf();
        var kinds = new HashSet<ScheduleKind> { ScheduleKind.Departure };
        if (scope?.Provider == PolestarProvider.ProviderName && profile is not null && commandSink is { } sink)
        {
            if (PlanScheduleGate.Allows(ScheduleKind.GlobalCharging, enabledFeatures)
                && ProfileAllows(profile, VehicleCapability.ChargingSchedule, CommandCase.SetGlobalChargeTimer)
                && sink.Supports(CommandCase.SetGlobalChargeTimer, scope))
            {
                kinds.Add(ScheduleKind.GlobalCharging);
            }

            if (PlanScheduleGate.Allows(ScheduleKind.Climate, enabledFeatures)
                && ProfileAllows(profile, VehicleCapability.ClimateTimers, CommandCase.SetClimateTimer)
                && sink.Supports(CommandCase.SetClimateTimer, scope))
            {
                kinds.Add(ScheduleKind.Climate);
            }
        }

        var reading = lastSnapshot?.Result.Reading?.Snapshot;
        // These flags only exist on the Developer Portal read surface. C3 mode has no pending
        // timer reading, so its queued note comes from the local write tracker on the Plan page
        // instead of borrowing a portal-only key that would read as idle.
        var portalMode = scope?.Provider == PolestarProvider.ProviderName
            && polestarProvider?.Mode != PolestarMode.Consumer;
        var queued = portalMode
            && (NowTelemetry.Flag(reading, "globalChargeTimerPending") == true
                || NowTelemetry.Flag(reading, "globalChargeTimerSyncPending") == true
                || NowTelemetry.Number(reading, "pendingClimateTimersCount") is > 0
                || NowTelemetry.Number(reading, "pendingClimateTimerDeletionCount") is > 0);
        var reported = lastSnapshot?.Schedules?.Count(schedule =>
            schedule.Kind != ScheduleKind.Departure || schedule.BackendId is not null) ?? 0;
        var readingStale = lastSnapshot?.Now is { IsCached: true } or { IsOffline: true } or { IsStale: true };
        var profileStale = snapshot is not null && !snapshot.CanUseFor(scope!, now);
        return new PlanScheduleAuthoring(kinds, queued, readingStale || profileStale, reported);
    }

    internal void SetPlanCalendarWriteBack(bool enabled)
    {
        try
        {
            preferences?.Set(PlanCalendarWriteBack, enabled);
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-calendar-write-back-setting", exception);
        }
    }

    /// <summary>
    /// Runs one saved routine through the automation host. This is the same sink, capability
    /// snapshot, owner verifier and receipt path an automatic rule uses; the host returns one
    /// report the Plan row can show without re-deriving the outcome.
    /// </summary>
    internal async Task RunPlanRoutineAsync(PlanPage page, string routineId)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (string.IsNullOrWhiteSpace(routineId) || automationRules is null)
        {
            page.ApplyRoutineFeedback(
                Localized("PlanRoutineUnavailable", "This routine is no longer available."), false);
            return;
        }

        RoutineDefinition? definition;
        try
        {
            definition = automationRules.ListRoutines()
                .FirstOrDefault(routine => string.Equals(routine.Id, routineId, StringComparison.Ordinal));
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routine-read", exception);
            page.ApplyRoutineFeedback(
                Localized("PlanRoutineUnavailable", "This routine is no longer available."), false);
            return;
        }

        if (definition is null || session?.SelectedScope() is not { } scope
            || automationScope != scope || automation is null)
        {
            page.ApplyRoutineFeedback(
                Localized("PlanRoutineUnavailable", "This routine is no longer available."), false);
            return;
        }

        var snapshot = AutomationSnapshot();
        if (snapshot is null || !snapshot.IsPresent || snapshot.GrantedCommands.Count == 0)
        {
            page.ApplyRoutineFeedback(
                Localized("PlanRoutineNotAuthorized",
                    "Routines need remote commands enabled and a fresh vehicle reading."), false);
            return;
        }

        // The click is the manual opt-in. The snapshot still supplies the fresh capability and
        // grant set; owner confirmation for a sensitive step happens in the command router, so an
        // interactive run must not take the unattended path that refuses those steps up front.
        var manual = snapshot with { Authorized = true };
        var context = AutomationContext.ForSession(manual);
        var routine = definition.ToRoutine();
        var host = automation;
        var at = DateTimeOffset.UtcNow;
        page.ApplyRoutineBusy(true);
        try
        {
            // Each step is a provider round-trip. Run the synchronous sink off the UI thread and
            // await it, so the page keeps painting and can show its busy state.
            host.Reset();
            var report = await Task.Run(() =>
                routine.RunInteractive(host, at, context)).ConfigureAwait(true);
            page.ApplyRoutineFeedback(RoutineMessage(report), report.Outcome == RoutineOutcome.Completed);
            if (report.Outcome == RoutineOutcome.Completed)
            {
                RefreshRequested?.Invoke();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routine-run", exception);
            page.ApplyRoutineFeedback(
                Localized("PlanRoutineFailed", "The routine could not be started."), false);
        }
        finally
        {
            page.ApplyRoutineBusy(false);
        }
    }

    private string RoutineMessage(RoutineReport outcome)
    {
        return outcome.Outcome switch
        {
            RoutineOutcome.Completed => string.Format(
                CultureInfo.CurrentCulture,
                Localized("PlanRoutineCompleted",
                    "{0} finished. {1} of {2} steps were sent."),
                outcome.Name,
                outcome.SentSteps.Count,
                outcome.TotalSteps),
            RoutineOutcome.Stopped => string.Format(
                CultureInfo.CurrentCulture,
                Localized("PlanRoutineStopped",
                    "{0} stopped at step {1} of {2}. {3} steps were sent before it."),
                outcome.Name,
                outcome.StoppedAtIndex + 1,
                outcome.TotalSteps,
                outcome.SentSteps.Count),
            _ => Localized(
                "PlanRoutineDeclined", "{0} was not started.", outcome.Name)
        };
    }

    private IReadOnlyList<PlanRoutineSummary> PlanRoutines()
    {
        if (automationRules is null)
        {
            return [];
        }

        try
        {
            return automationRules.ListRoutines()
                .Select(routine => new PlanRoutineSummary(
                    routine.Id,
                    routine.Name,
                    routine.Steps.Select(step => PlanPage.RoutineStepLabel(
                        new PlanRoutineStepDraft(
                            step.Command,
                            step.Parameters
                                ?? new Dictionary<string, string>(StringComparer.Ordinal)))).ToArray()))
                .ToArray();
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routines", exception);
            return [];
        }
    }

    /// <summary>Reads one routine into the page's editor shape.</summary>
    internal PlanRoutineDraft? ReadPlanRoutine(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || automationRules is null)
        {
            return null;
        }

        try
        {
            return automationRules.ReadRoutine(id) is { } routine
                ? new PlanRoutineDraft(
                    routine.Id,
                    routine.Name,
                    routine.Steps
                        .Select(step => new PlanRoutineStepDraft(
                            step.Command,
                            step.Parameters is null
                                ? new Dictionary<string, string>(StringComparer.Ordinal)
                                : step.Parameters.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)))
                        .ToArray())
                : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routine-read", exception);
            return null;
        }
    }

    /// <summary>Persists one routine and republishes the list on the page that edited it.</summary>
    internal bool SavePlanRoutine(PlanPage page, PlanRoutineDraft draft)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(draft);
        if (automationRules is null)
        {
            return false;
        }

        if (!ValidatePlanRoutine(draft, out var invalidReason))
        {
            page.ApplyRoutineFeedback(invalidReason, false);
            return false;
        }

        var definition = new RoutineDefinition
        {
            Id = draft.Id.Trim(),
            Name = draft.Name.Trim(),
            Steps = draft.Steps
                .Select(step => new RoutineStep(
                    step.Command,
                    true,
                    step.Parameters.Count == 0 ? null
                        : step.Parameters.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)))
                .ToArray()
        };
        try
        {
            if (!automationRules.SaveRoutine(definition))
            {
                return false;
            }

            page.ApplyRoutines(PlanRoutines());
            page.ApplyRoutineFeedback(
                Localized("PlanRoutineSaved", "{0} was saved.", definition.Name), true);
            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routine-save", exception);
            return false;
        }
    }

    /// <summary>
    /// Values are checked against the same vehicle limits the editor shows, not only the generic
    /// command schema: a 50 % target is invalid on a car whose advertised minimum is 60 %.
    /// </summary>
    private bool ValidatePlanRoutine(PlanRoutineDraft draft, out string reason)
    {
        if (string.IsNullOrWhiteSpace(draft.Name))
        {
            reason = Localized("PlanRoutineNameRequired", "Enter a routine name.");
            return false;
        }

        if (draft.Steps.Count is < 1 or > 16)
        {
            reason = Localized("PlanRoutineStepsRequired", "Add at least one step.");
            return false;
        }

        var canonical = PlanPage.MacRoutineStepChoices(15)
            .Select(step => step.Command)
            .ToHashSet();
        // A routine saved by an earlier build may still contain a step the editor no longer
        // offers. Keep it editable so the owner can rename or delete the routine; new steps are
        // filtered by the editor and the canonical set above.
        var existingCommands = new HashSet<CommandCase>();
        try
        {
            foreach (var step in automationRules?.ReadRoutine(draft.Id)?.Steps
                     ?? Array.Empty<RoutineStep>())
            {
                existingCommands.Add(step.Command);
            }
        }
        catch (Exception exception) when (exception is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            StartupLog.Write("plan-routine-validate", exception);
        }

        var bounds = PlanChargeControlsOf().Bounds;
        foreach (var step in draft.Steps)
        {
            if (!canonical.Contains(step.Command) && !existingCommands.Contains(step.Command))
            {
                reason = Localized("PlanRoutineStepUnsupported",
                    "This step is not available in a routine.");
                return false;
            }

            if (!CommandParameters.Validate(step.Command, step.Parameters, out reason))
            {
                return false;
            }

            if (step.Command == CommandCase.SetChargeTarget
                && step.Parameters.TryGetValue("percent", out var percent)
                && int.TryParse(percent, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out var value)
                && (!bounds.AllowsTarget(value) || value % 10 != 0))
            {
                reason = string.Format(
                    CultureInfo.CurrentCulture,
                    Localized("PlanRoutineTargetOutOfRange",
                        "The charge target must be between {0} and {1} percent on this vehicle, in steps of 10."),
                    bounds.TargetRange.Lower,
                    bounds.TargetRange.Upper);
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    internal bool DeletePlanRoutine(PlanPage page, string id)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (string.IsNullOrWhiteSpace(id) || automationRules is null)
        {
            return false;
        }

        try
        {
            if (!automationRules.DeleteRoutine(id))
            {
                return false;
            }

            page.ApplyRoutines(PlanRoutines());
            page.ApplyRoutineFeedback(
                Localized("PlanRoutineDeleted", "The routine was deleted."), true);
            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routine-delete", exception);
            return false;
        }
    }

    internal bool DuplicatePlanRoutine(PlanPage page, string id)
    {
        if (readPlanRoutineForDuplicate(id) is not { } routine)
        {
            return false;
        }

        var copyName = routine.Name + AppStrings.Get("Parity.Copy", " copy");
        if (copyName.Length > 80)
        {
            copyName = copyName[..80];
        }

        var copy = new PlanRoutineDraft(
            Guid.NewGuid().ToString("N"),
            copyName,
            routine.Steps);
        return SavePlanRoutine(page, copy);
    }

    private PlanRoutineDraft? readPlanRoutineForDuplicate(string id) => ReadPlanRoutine(id);

    /// <summary>
    /// Saves a local departure or sends an onboard timer through the same authority as the
    /// schedule rows. The page's editor has already validated the times and weekdays.
    /// </summary>
    internal async Task SavePlanScheduleAsync(
        PlanPage page, PlanSchedule proposed, PlanSchedule? original)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (session?.SelectedScope() is not { } scope || preferences is not { } store)
        {
            page.ApplyError(Localized("PlanScheduleUnavailable",
                "This schedule is no longer available."));
            return;
        }

        page.SetScheduleSaving(true);
        try
        {
            var validation = VehicleScheduleValidation.Validate(
                new VehicleScheduleInput(
                    proposed.Kind,
                    proposed.StartHour,
                    proposed.StartMinute,
                    proposed.EndHour,
                    proposed.EndMinute,
                    proposed.Weekdays?.Count ?? 0,
                    proposed.Index),
                proposed.Kind);
            if (validation != ScheduleValidationCode.Valid
                || !PlanScheduleAuthoringOf().Kinds.Contains(proposed.Kind)
                || (proposed.Kind == ScheduleKind.GlobalCharging
                    && proposed.StartHour == proposed.EndHour
                    && proposed.StartMinute == proposed.EndMinute)
                || (proposed.Kind is ScheduleKind.Departure or ScheduleKind.Climate
                    && proposed.Weekdays is not { Count: > 0 })
                || PlanScheduleHasInvalidWallTime(proposed))
            {
                page.ApplyError(Localized("PlanScheduleInvalid",
                    "This schedule is not valid. Nothing was changed."));
                return;
            }

            if (proposed.Kind == ScheduleKind.Departure)
            {
                try
                {
                    if (new DepartureScheduleStore(store).Save(scope, proposed))
                    {
                        PresentSettingsChange();
                        page.ApplySchedules(
                            SchedulesOf(CarDataOf(scope), scope), DateTimeOffset.UtcNow);
                        page.ApplyCommandFeedback(
                            Localized("PlanScheduleSaved",
                                "The departure was saved on this device."), true);
                    }
                    else
                    {
                        page.ApplyError(Localized("PlanScheduleSaveFailed",
                            "The departure could not be saved. Nothing was changed."));
                    }
                }
                catch (Exception exception) when (exception is IOException or Microsoft.Data.Sqlite.SqliteException)
                {
                    StartupLog.Write("departure-schedule-save", exception);
                    page.ApplyError(Localized("PlanScheduleSaveFailed",
                        "The departure could not be saved. Nothing was changed."));
                }

                return;
            }

            await SendOnboardScheduleAsync(page, scope, proposed, original, delete: false);
        }
        finally
        {
            page.SetScheduleSaving(false);
        }
    }

    /// <summary>
    /// A daylight-saving jump can skip a schedule's wall-clock time. Check the occurrence the
    /// schedule will actually run, not every day in the authoring window.
    /// </summary>
    private bool PlanScheduleHasInvalidWallTime(PlanSchedule schedule)
    {
        var zone = AppHomeTimeZone().Zone;
        var occurrence = PlanTimeline.NextOccurrenceDate(
            schedule with { IsActive = true }, DateTimeOffset.UtcNow, zone);
        if (occurrence is not { } date || schedule.StartHour is not { } startHour)
        {
            return false;
        }

        var startMinute = schedule.StartMinute ?? 0;
        if (zone.IsInvalidTime(new DateTime(
                date.Year, date.Month, date.Day, startHour, startMinute, 0,
                DateTimeKind.Unspecified)))
        {
            return true;
        }

        if (schedule.Kind != ScheduleKind.GlobalCharging || schedule.EndHour is not { } endHour)
        {
            return false;
        }

        var endMinute = schedule.EndMinute ?? 0;
        if (endHour * 60 + endMinute <= startHour * 60 + startMinute)
        {
            date = date.AddDays(1);
        }

        return zone.IsInvalidTime(new DateTime(
            date.Year, date.Month, date.Day, endHour, endMinute, 0,
            DateTimeKind.Unspecified));
    }

    /// <summary>
    /// The live band reads the car's own charging power first and the paired charger's wall power
    /// or session energy only when that charger reports a fresh value. The car's state and power
    /// are gated on the charging report's freshness too, so a stale car reading never dresses up
    /// as live. A missing store or provider leaves the band without a number rather than
    /// borrowing one. Wallbox power carries its report time in the result; car power leaves it
    /// null, which is how the Plan live band labels the figure's source.
    /// </summary>
    private PlanLiveCharging PlanLiveChargingOf()
    {
        var now = DateTimeOffset.UtcNow;
        var result = lastSnapshot?.Result;
        var readouts = result is { } snapshotResult
            ? VehicleReadouts.From(snapshotResult)
            : default;
        var chargingReportedAt = result is { } carResult
            ? ReadingTime(carResult.Reading?.Snapshot, NowTelemetry.ChargingReportedAt)
            : null;
        var carFresh = VehicleFreshness.IsFresh(chargingReportedAt, false, now);
        var charging = carFresh && readouts.ChargingState.IsActivelyCharging();
        var carPower = readouts.ChargingPowerWatts;
        var power = charging && carPower is > 0 ? carPower / 1000d : (double?)null;
        DateTimeOffset? powerReportedAt = null;
        double? sessionEnergy = null;
        DateTimeOffset? energyReportedAt = null;

        if (session?.SelectedScope() is { } scope && ReadNowChargerPair(scope) is { } pair
            && ReadChargerSnapshot(pair) is { } charger)
        {
            if (charger.State == ChargerState.Charging && charger.HasReportedTime
                && VehicleFreshness.IsFresh(charger.ObservedAt, false, now))
            {
                charging = true;
            }

            if (charger.PowerKw is { } wallPower && wallPower > 0
                && VehicleFreshness.IsFresh(charger.PowerReportedAt, false, now))
            {
                power = wallPower;
                powerReportedAt = charger.PowerReportedAt;
            }

            if (charger.SessionEnergyKwh is { } energy
                && VehicleFreshness.IsFresh(charger.SessionEnergyReportedAt, false, now))
            {
                sessionEnergy = energy;
                energyReportedAt = charger.SessionEnergyReportedAt;
            }
        }

        return new PlanLiveCharging(
            charging, power, sessionEnergy, powerReportedAt, energyReportedAt);
    }

    /// <summary>
    /// A host-neutral charger schedule. NexBlue exposes the timer list through its own command
    /// endpoint; a provider without that contract leaves the rows absent rather than inventing a
    /// call. A one-minute cache keeps a projection pass from polling the charger repeatedly.
    /// </summary>
    private PlanChargerSchedule? PlanChargerScheduleOf(PlanPage page, out bool canWrite)
    {
        canWrite = false;
        if (session?.SelectedScope() is not { } scope
            || ReadNowChargerPair(scope) is not { } pair
            || pair.DirectProvider is not { Length: > 0 } source
            || DirectProviderFor(source) is not IDirectChargerScheduleProvider provider)
        {
            return null;
        }

        canWrite = provider is IDirectChargerScheduleWriter;

        var key = source + "|" + pair.Id;
        if (planChargerScheduleCache.TryGetValue(key, out var known)
            && DateTimeOffset.UtcNow - known.ReadAt < TimeSpan.FromMinutes(1))
        {
            return known.Value;
        }

        if (planChargerScheduleLoading.Add(key))
        {
            _ = LoadPlanChargerScheduleAsync(page, provider, pair.Id, key, scope);
        }

        return known.Value;
    }

    private async Task LoadPlanChargerScheduleAsync(
        PlanPage page, IDirectChargerScheduleProvider provider, string chargerId, string key,
        TripHistoryScope scope)
    {
        try
        {
            var schedule = await provider.ScheduleAsync(chargerId);
            planChargerScheduleCache[key] = (schedule, DateTimeOffset.UtcNow);
            if (session?.SelectedScope() == scope)
            {
                page.ApplyChargerSchedule(schedule, provider is IDirectChargerScheduleWriter);
            }
        }
        catch (DirectChargerException exception)
        {
            StartupLog.Write("plan-charger-schedule", exception);
            planChargerScheduleCache[key] = (null, DateTimeOffset.UtcNow);
            if (session?.SelectedScope() == scope)
            {
                page.ApplyChargerSchedule(null, provider is IDirectChargerScheduleWriter);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-charger-schedule", exception);
            planChargerScheduleCache[key] = (null, DateTimeOffset.UtcNow);
        }
        finally
        {
            planChargerScheduleLoading.Remove(key);
        }
    }

    /// <summary>
    /// Saves one previewed charger timer through the provider's own write contract, then reloads
    /// the list from the charger. A refused write leaves the editor open with an honest reason.
    /// </summary>
    internal async Task SavePlanChargerTimerAsync(PlanPage page, PlanChargerTimerDraft draft)
    {
        if (session?.SelectedScope() is not { } scope
            || ReadNowChargerPair(scope) is not { } pair
            || pair.DirectProvider is not { Length: > 0 } source
            || DirectProviderFor(source) is not IDirectChargerScheduleWriter writer)
        {
            page.ApplyChargerTimerFeedback(Localized(
                "PlanChargerTimerNoHost",
                "This charger does not accept timer writes from Hisingen."), false);
            return;
        }

        var key = source + "|" + pair.Id;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await writer.WriteTimerAsync(
                pair.Id,
                new PlanChargerScheduleItem(
                    draft.StartHour,
                    draft.StartMinute,
                    draft.EndHour,
                    draft.EndMinute,
                    draft.Enabled,
                    ScheduleCurrentLimit: null,
                    RepeatDays: draft.RepeatDays),
                draft.ScheduleIndex,
                timeout.Token).ConfigureAwait(false);
            planChargerScheduleCache.Remove(key);
            page.ApplyChargerTimerFeedback(Localized(
                "PlanChargerTimerSaved", "The timer was saved to the charger."), true);
            if (DirectProviderFor(source) is IDirectChargerScheduleProvider reader)
            {
                _ = LoadPlanChargerScheduleAsync(page, reader, pair.Id, key, scope);
            }
        }
        catch (DirectChargerException exception)
        {
            StartupLog.Write("plan-charger-timer", exception);
            page.ApplyChargerTimerFeedback(Localized(
                "PlanChargerTimerRefused",
                "The charger refused the timer. Nothing was changed."), false);
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-charger-timer", exception);
            page.ApplyChargerTimerFeedback(Localized(
                "PlanChargerTimerFailed",
                "The timer could not be confirmed. Check the charger before trying again."), false);
        }
    }

    private string? PlanCalendarVehicleKey()
    {
        if (session?.SelectedScope() is not { } scope)
        {
            return null;
        }

        // The dedupe key is written into a calendar note, so a VIN must not appear in it. A hash
        // of the selected scope is stable across refreshes without exposing the account or VIN.
        var identity = string.Join("\u001F", new[] { scope.Provider, scope.AccountId, scope.Vin });
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexString(digest, 0, 8);
    }

    private string PlanVehicleName() =>
        lastSnapshot?.Build?.ModelName is { Length: > 0 } model
            ? model
            : Localized("PlanCalendarVehicleFallback", "My car");
}
