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
        page.ApplyChargerSchedule(PlanChargerScheduleOf(page));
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
        // grant set; owner confirmation for a sensitive step happens in the command router below.
        var manual = snapshot with { Authorized = true };
        page.ApplyRoutineBusy(true);
        try
        {
            var report = automation.RunRoutine(
                definition.ToRoutine(),
                DateTimeOffset.UtcNow,
                command => manual.Allows(manual.ActiveTarget, command));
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
                    routine.Steps.Select(step => PlanPage.CommandLabel(step.Command)).ToArray()))
                .ToArray();
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routines", exception);
            return [];
        }
    }

    /// <summary>
    /// The live band reads the car's own charging power first and the paired charger's wall power
    /// or session energy only when that charger reports a fresh value. A missing store or provider
    /// leaves the band without a number rather than borrowing one.
    /// </summary>
    private PlanLiveCharging PlanLiveChargingOf()
    {
        var now = DateTimeOffset.UtcNow;
        var readouts = lastSnapshot?.Result is { } result
            ? VehicleReadouts.From(result)
            : default;
        var charging = readouts.ChargingState.IsActivelyCharging();
        var carPower = readouts.ChargingPowerWatts;
        var power = charging && carPower is > 0 ? carPower / 1000d : (double?)null;
        DateTimeOffset? powerReportedAt = null;
        double? sessionEnergy = null;
        DateTimeOffset? energyReportedAt = null;

        if (session?.SelectedScope() is { } scope && ReadNowChargerPair(scope) is { } pair
            && ReadChargerSnapshot(pair) is { } charger)
        {
            if (charger.State == ChargerState.Charging)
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
    private PlanChargerSchedule? PlanChargerScheduleOf(PlanPage page)
    {
        if (session?.SelectedScope() is not { } scope
            || ReadNowChargerPair(scope) is not { } pair
            || pair.DirectProvider is not { Length: > 0 } source
            || DirectProviderFor(source) is not IDirectChargerScheduleProvider provider)
        {
            return null;
        }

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
                page.ApplyChargerSchedule(schedule);
            }
        }
        catch (DirectChargerException exception)
        {
            StartupLog.Write("plan-charger-schedule", exception);
            planChargerScheduleCache[key] = (null, DateTimeOffset.UtcNow);
            if (session?.SelectedScope() == scope)
            {
                page.ApplyChargerSchedule(null);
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
