using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>
    /// The reported charging and climate timers the tray can toggle without asking for a value.
    /// A timer without a backend row is left to the Plan editor: writing it would create a
    /// second timer instead of flipping this one.
    /// </summary>
    internal IReadOnlyList<TrayCommandRequest> TrayTimerRows(TripHistoryScope scope)
    {
        if (lastSnapshot is not { } snapshot || snapshot.Result.Scope != scope
            || snapshot.Schedules is not { } schedules)
        {
            return [];
        }

        var rows = new List<TrayCommandRequest>();
        foreach (var timer in schedules)
        {
            if (timer.Kind is not (ScheduleKind.Climate or ScheduleKind.GlobalCharging)
                || timer.StartHour is not (>= 0 and <= 23) || timer.StartMinute is not (>= 0 and <= 59))
            {
                continue;
            }

            if (timer.Kind == ScheduleKind.Climate
                && (string.IsNullOrWhiteSpace(timer.BackendId) || timer.OneShotDate is not null))
            {
                continue;
            }

            var kind = timer.Kind == ScheduleKind.Climate
                ? Localized("PlanScheduleKind.Climate", "Climate")
                : Localized("PlanScheduleKind.GlobalCharging", "Global charging");
            var clock = snapshot.TrayMenu.Clock == ClockCycle.TwelveHour ? "h:mm tt" : "HH:mm";
            var time = new TimeOnly(timer.StartHour.Value, timer.StartMinute.Value)
                .ToString(clock, CultureInfo.CurrentCulture);
            if (timer.EndHour is >= 0 and <= 23 && timer.EndMinute is >= 0 and <= 59)
            {
                time += "–" + new TimeOnly(timer.EndHour.Value, timer.EndMinute.Value)
                    .ToString(clock, CultureInfo.CurrentCulture);
            }

            var verb = timer.IsActive
                ? Localized("TrayDisableTimer", "Disable Timer")
                : Localized("TrayEnableTimer", "Enable Timer");
            var name = $"{verb} · {kind} · {time}";
            if (timer.Weekdays is { Count: > 0 } days)
            {
                var weekdays = days.Order().Select(day => Localized("PlanWeekday." + day, day.ToString()));
                name += " · " + string.Join(", ", weekdays);
            }

            var available = false;
            TryRun(nameof(MayChangeTrayTimer), () => available = MayChangeTrayTimer(scope, timer));
            var command = timer.Kind == ScheduleKind.Climate
                ? CommandCase.SetClimateTimer
                : CommandCase.SetGlobalChargeTimer;
            rows.Add(new TrayCommandRequest(
                command, CarId(scope), name,
                disabledReason: available ? null : Localized(
                    "PlanOnboardScheduleUnavailable",
                    "This onboard schedule is no longer available."),
                invoke: available ? () => OpenTrayTimer(scope, timer) : null));
        }

        return rows;
    }

    private bool MayChangeTrayTimer(TripHistoryScope scope, PlanSchedule timer) =>
        session?.SelectedScope() == scope && MayChangePlanSchedule(timer, false)
        && ScheduleRequest(scope, timer with { IsActive = !timer.IsActive }, false) is { } request
        && commandRouter?.Describe(request).Blocked == false;

    private void OpenTrayTimer(TripHistoryScope scope, PlanSchedule timer)
    {
        if (!MayChangeTrayTimer(scope, timer) || window is not { } main)
        {
            return;
        }

        ShowExpanded();
        Enqueue(async () =>
        {
            try
            {
                if (MayChangeTrayTimer(scope, timer) && main.SelectTraySchedulePage() is { } page)
                {
                    await SendOnboardScheduleAsync(page, scope, timer with { IsActive = !timer.IsActive }, timer, false);
                }
            }
            catch (Exception exception)
            {
                StartupLog.Write("tray-timer", exception);
                main.SelectTraySchedulePage()?.ApplyError(
                    Localized("PlanOnboardScheduleRefused", "The change could not be confirmed."));
            }
        });
    }
}
