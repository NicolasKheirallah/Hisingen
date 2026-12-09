using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Commands;

public static class PlanScheduleCommand
{
    public static bool IsCurrent(PlanSchedule expected, PolestarCarData? data, DateTimeOffset now)
    {
        if (data?.Schedules is not { } schedules)
        {
            return false;
        }

        if (expected.Kind == ScheduleKind.Climate
            && (data.ClimateObservation is not { Complete: true } observation
                || observation.ObservedAt == default || observation.ObservedAt > now
                || now - observation.ObservedAt >= TimeSpan.FromMinutes(15)))
        {
            return false;
        }

        return schedules.Any(current => current.Kind == expected.Kind
            && current.BackendId == expected.BackendId && current.Index == expected.Index
            && current.StartHour == expected.StartHour && current.StartMinute == expected.StartMinute
            && current.EndHour == expected.EndHour && current.EndMinute == expected.EndMinute
            && current.IsActive == expected.IsActive && current.OneShotDate == expected.OneShotDate
            && (current.Weekdays ?? []).SequenceEqual(expected.Weekdays ?? []));
    }

    public static CommandRequest? Create(TripHistoryScope scope, PlanSchedule schedule, bool delete)
    {
        ArgumentNullException.ThrowIfNull(scope);
        CommandCase? command = schedule.Kind switch
        {
            ScheduleKind.Climate when !delete || schedule.BackendId is { Length: > 0 } =>
                delete ? CommandCase.DeleteClimateTimer : CommandCase.SetClimateTimer,
            ScheduleKind.GlobalCharging when !delete => CommandCase.SetGlobalChargeTimer,
            _ => null
        };
        if (scope.Provider != PolestarProvider.ProviderName || command is null)
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (schedule.BackendId is { Length: > 0 } id && schedule.Kind == ScheduleKind.Climate)
        {
            values["id"] = id;
        }

        if (!delete)
        {
            if (schedule.StartHour is not int hour || hour is < 0 or > 23
                || schedule.StartMinute is not int minute || minute is < 0 or > 59)
            {
                return null;
            }

            values["hour"] = hour.ToString(CultureInfo.InvariantCulture);
            values["minute"] = minute.ToString(CultureInfo.InvariantCulture);
            values["active"] = schedule.IsActive ? "true" : "false";
            if (schedule.Kind == ScheduleKind.GlobalCharging)
            {
                if (schedule.EndHour is not int end || end is < 0 or > 23
                    || schedule.EndMinute is not int until || until is < 0 or > 59
                    || schedule.Weekdays is { Count: > 0 }
                    || (end == hour && until == minute))
                {
                    return null;
                }
                values["stop"] = FormattableString.Invariant($"{end:00}:{until:00}");
            }
            else if (schedule.Kind == ScheduleKind.Climate)
            {
                if (schedule.Index is { } index)
                {
                    values["index"] = index.ToString(CultureInfo.InvariantCulture);
                }
                if (schedule.Weekdays is { Count: > 0 } weekdays)
                {
                    if (weekdays.Any(day => !Enum.IsDefined(day)) || weekdays.Distinct().Count() != weekdays.Count)
                    {
                        return null;
                    }
                    string[] days = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];
                    values["weekdays"] = string.Join(",", weekdays.Select(day => days[(int)day - 1]));
                }
            }
        }

        var request = new CommandRequest(command.Value, scope, values, AppFeatures.Id(AppFeature.RemoteSchedules),
            command.Value.ToString(), RequiresConfirmation: true);
        return CommandParameters.Validate(request, out _) ? request : null;
    }
}
