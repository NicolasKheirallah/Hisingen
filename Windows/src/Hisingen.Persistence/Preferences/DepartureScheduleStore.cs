using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Preferences;

public sealed class DepartureScheduleStore(PreferencesStore preferences)
{
    private static readonly PreferenceDescriptor<string> LocalDepartures =
        new("windows_local_departures", string.Empty, value => value);
    private static readonly object Gate = new();
    private const string Prefix = "local-departure:";

    public static bool IsLocal(PlanSchedule schedule) => schedule.Kind == ScheduleKind.Departure
        && schedule.BackendId?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    public IReadOnlyList<PlanSchedule> Read(TripHistoryScope scope)
    {
        var value = preferences.Get(LocalDepartures, PreferenceScopeOf(scope));
        try
        {
            return value.Length == 0 ? [] : JsonSerializer.Deserialize<PlanSchedule[]>(value)?
                .Where(schedule => IsLocal(schedule) && Valid(schedule)).ToArray() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public bool Save(TripHistoryScope scope, PlanSchedule schedule)
    {
        if (!Valid(schedule) || (schedule.BackendId is not null && !IsLocal(schedule)))
        {
            return false;
        }

        lock (Gate)
        {
            var rows = Read(scope).ToList();
            if (schedule.BackendId is null)
            {
                rows.Add(schedule with { BackendId = Prefix + Guid.NewGuid().ToString("N") });
            }
            else
            {
                var index = rows.FindIndex(item => item.BackendId == schedule.BackendId);
                if (index < 0)
                {
                    return false;
                }

                rows[index] = schedule;
            }

            preferences.Set(LocalDepartures, JsonSerializer.Serialize(rows), PreferenceScopeOf(scope));
            return true;
        }
    }

    public bool Delete(TripHistoryScope scope, PlanSchedule schedule)
    {
        if (!IsLocal(schedule))
        {
            return false;
        }

        lock (Gate)
        {
            var rows = Read(scope).ToList();
            if (rows.RemoveAll(item => item.BackendId == schedule.BackendId) == 0)
            {
                return false;
            }

            preferences.Set(LocalDepartures, JsonSerializer.Serialize(rows), PreferenceScopeOf(scope));
            return true;
        }
    }

    private static bool Valid(PlanSchedule schedule) => schedule.OneShotDate is null
        && (schedule.Weekdays?.All(day => Enum.IsDefined(day)) ?? true)
        && VehicleScheduleValidation.Validate(new VehicleScheduleInput(schedule.Kind,
            schedule.StartHour, schedule.StartMinute, null, null, schedule.Weekdays?.Count ?? 0, null),
            ScheduleKind.Departure) == ScheduleValidationCode.Valid;

    private static PreferenceScope PreferenceScopeOf(TripHistoryScope scope) =>
        new(PreferenceScopeKind.Vehicle, JsonSerializer.Serialize(new[] { scope.Provider, scope.AccountId, scope.Vin }));
}
