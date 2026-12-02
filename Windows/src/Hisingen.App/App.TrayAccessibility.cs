using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    internal IReadOnlyList<TrayAccessibilityActionDescriptor> TrayTimerActions(TripHistoryScope scope)
    {
        if (lastSnapshot is not { } snapshot || snapshot.Result.Scope != scope || snapshot.Schedules is not { } schedules)
        {
            return [];
        }

        var actions = new List<TrayAccessibilityActionDescriptor>();
        foreach (var timer in schedules)
        {
            if (timer.Kind is not (ScheduleKind.Climate or ScheduleKind.GlobalCharging)
                || timer.StartHour is not (>= 0 and <= 23) || timer.StartMinute is not (>= 0 and <= 59))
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
            actions.Add(new(nameof(PlanSchedule) + actions.Count.ToString(CultureInfo.InvariantCulture), name,
                available ? () => OpenTrayTimer(scope, timer) : null,
                available ? null : Localized("PlanOnboardScheduleUnavailable", "This onboard schedule is no longer available.")));
        }

        return actions;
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
