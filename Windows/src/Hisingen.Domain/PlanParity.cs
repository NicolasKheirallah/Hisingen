using System.Globalization;

namespace Hisingen.Domain;

/// <summary>
/// The live charging figures a Plan band can show. Every figure is optional because a missing
/// reading stays missing; the band never borrows the car's power for a charger that did not report
/// one, and never invents session energy.
/// </summary>
public sealed record PlanLiveCharging(
    bool IsCharging = false,
    double? PowerKw = null,
    double? SessionEnergyKwh = null,
    DateTimeOffset? PowerReportedAt = null,
    DateTimeOffset? SessionEnergyReportedAt = null)
{
    public bool HasReading => PowerKw is > 0 || SessionEnergyKwh is > 0;
}

/// <summary>The departure and charging instants a car's timers are compared with.</summary>
public readonly record struct PlanTimerSyncPlan(
    DateTimeOffset? Departure = null,
    DateTimeOffset? ChargingStart = null,
    DateTimeOffset? ChargingEnd = null)
{
    public bool HasPlan => Departure is not null
        || (ChargingStart is not null && ChargingEnd is not null);
}

public enum PlanTimerSyncState
{
    Unknown,
    Matches,
    UpdateQueued,
    NoTimers,
    Differs
}

public readonly record struct PlanTimerSyncStatus(
    PlanTimerSyncState State,
    DateTimeOffset? NextTimer = null)
{
    public bool NeedsAttention => State is PlanTimerSyncState.UpdateQueued
        or PlanTimerSyncState.NoTimers or PlanTimerSyncState.Differs;
}

/// <summary>
/// Compares the car's reported departure and charging timers with the plan the reader is looking
/// at. A queued update outranks every comparison because the car has not seen the latest write yet.
/// </summary>
public static class PlanTimerSync
{
    public static readonly TimeSpan MatchTolerance = TimeSpan.FromMinutes(5);

    public static PlanTimerSyncStatus Evaluate(
        IReadOnlyList<PlanSchedule>? schedules,
        bool updatePending,
        PlanTimerSyncPlan plan,
        DateTimeOffset now,
        TimeZoneInfo? zone = null)
    {
        if (updatePending)
        {
            return new PlanTimerSyncStatus(PlanTimerSyncState.UpdateQueued);
        }

        if (schedules is null)
        {
            return new PlanTimerSyncStatus(PlanTimerSyncState.Unknown);
        }

        var relevant = schedules
            .Where(schedule => schedule.IsActive && schedule.Kind is
                ScheduleKind.Departure or ScheduleKind.GlobalCharging or ScheduleKind.LocationCharging)
            .ToArray();
        if (relevant.Length == 0)
        {
            return new PlanTimerSyncStatus(PlanTimerSyncState.NoTimers);
        }

        var nextTimer = relevant
            .Select(schedule => PlanTimeline.NextStart(schedule, now, zone))
            .Where(start => start is not null)
            .Select(start => start!.Value)
            .OrderBy(start => start)
            .Cast<DateTimeOffset?>()
            .FirstOrDefault();

        if (plan.Departure is { } requestedDeparture
            && !relevant.Any(schedule => schedule.Kind == ScheduleKind.Departure
                && StartMatches(schedule, requestedDeparture, now, zone)))
        {
            return new PlanTimerSyncStatus(PlanTimerSyncState.Differs, nextTimer);
        }

        if (plan.ChargingStart is { } requestedStart
            && !relevant.Any(schedule => schedule.Kind is ScheduleKind.GlobalCharging
                    or ScheduleKind.LocationCharging
                && ChargingWindowMatches(schedule, requestedStart, plan.ChargingEnd, now, zone)))
        {
            return new PlanTimerSyncStatus(PlanTimerSyncState.Differs, nextTimer);
        }

        return new PlanTimerSyncStatus(PlanTimerSyncState.Matches, nextTimer);
    }

    private static bool StartMatches(
        PlanSchedule schedule, DateTimeOffset requested, DateTimeOffset now, TimeZoneInfo? zone) =>
        PlanTimeline.NextStart(schedule, now, zone) is { } start
        && Math.Abs((start - requested).TotalMinutes) <= MatchTolerance.TotalMinutes;

    private static bool ChargingWindowMatches(
        PlanSchedule schedule, DateTimeOffset requestedStart, DateTimeOffset? requestedEnd,
        DateTimeOffset now, TimeZoneInfo? zone)
    {
        if (!StartMatches(schedule, requestedStart, now, zone))
        {
            return false;
        }

        if (requestedEnd is not { } end)
        {
            return true;
        }

        return WindowEnd(schedule, PlanTimeline.NextStart(schedule, now, zone)!.Value, zone) is { } finish
            && Math.Abs((finish - end).TotalMinutes) <= MatchTolerance.TotalMinutes;
    }

    /// <summary>The next end instant for a charging window, crossing midnight once.</summary>
    public static DateTimeOffset? WindowEnd(
        PlanSchedule schedule, DateTimeOffset start, TimeZoneInfo? zone = null)
    {
        if (schedule.EndHour is not int endHour || endHour is < 0 or > 23)
        {
            return null;
        }

        var endMinute = schedule.EndMinute ?? 0;
        if (endMinute is < 0 or > 59)
        {
            return null;
        }

        var home = HomeClock.Resolve(zone);
        var localStart = HomeClock.ToHome(start, home);
        var localEnd = localStart.Date.AddHours(endHour).AddMinutes(endMinute);
        if (localEnd <= localStart)
        {
            localEnd = localEnd.AddDays(1);
        }

        return HomeClock.AtWallClock(
            DateOnly.FromDateTime(localEnd), localEnd.Hour, localEnd.Minute, home);
    }
}

/// <summary>One saved routine as the Plan rows need it, without the automation command payloads.</summary>
public sealed record PlanRoutineSummary(
    string Id,
    string Name,
    IReadOnlyList<string> StepTitles,
    bool Enabled = true)
{
    public string StepsText => string.Join(" · ", StepTitles);

    public string AutomationName => StepTitles.Count == 0
        ? Name
        : Name + ", " + StepsText;

    public bool CanRun => Enabled && StepTitles.Count > 0;
}

/// <summary>One timer a paired charger reports, in the charger's own local clock.</summary>
public readonly record struct PlanChargerScheduleItem(
    int StartHour,
    int StartMinute,
    int StopHour,
    int StopMinute,
    bool Enabled,
    int? ScheduleCurrentLimit = null,
    IReadOnlyList<int>? RepeatDays = null)
{
    public string TimeRangeText => string.Format(
        CultureInfo.InvariantCulture, "{0:00}:{1:00}–{2:00}:{3:00}",
        StartHour, StartMinute, StopHour, StopMinute);
}

/// <summary>
/// A charger's timer list. The model is host-neutral: a provider that can read its own schedule
/// fills it in, and no vendor endpoint is invented here.
/// </summary>
public sealed record PlanChargerSchedule(
    string Source,
    IReadOnlyList<PlanChargerScheduleItem> Items,
    string? TimeZoneId = null);

/// <summary>One event the calendar write-back composes from a reported schedule.</summary>
public sealed record PlanCalendarEvent(
    string DedupeKey,
    string Title,
    string Notes,
    DateTimeOffset Start,
    DateTimeOffset End);

/// <summary>
/// Pure event content and dedupe-key handling for schedule write-back. The note carries a stable
/// key so a second sync cannot add the same schedule twice on one calendar; Hisingen never deletes
/// events it wrote, because a schedule can disappear on the vehicle without a local signal.
/// </summary>
public static class PlanCalendarEvents
{
    public const string KeyLinePrefix = "Hisingen schedule key: ";
    public const string NoteBody = "Created by Hisingen from a vehicle schedule.";

    public static string KeyLine(string key) => KeyLinePrefix + key;

    public static string DedupeKey(string? vehicleKey, PlanSchedule schedule)
    {
        var identity = PlanTimeline.Identity(schedule);
        return string.IsNullOrWhiteSpace(vehicleKey) ? identity : vehicleKey + "|" + identity;
    }

    public static bool NotesContainKey(string? notes, string key)
    {
        if (string.IsNullOrEmpty(notes))
        {
            return false;
        }

        var wanted = KeyLine(key);
        foreach (var line in notes.Split('\n'))
        {
            if (string.Equals(line.TrimEnd('\r'), wanted, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static IEnumerable<string> KeysInNotes(string? notes)
    {
        if (string.IsNullOrEmpty(notes))
        {
            yield break;
        }

        foreach (var line in notes.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.StartsWith(KeyLinePrefix, StringComparison.Ordinal)
                && trimmed.Length > KeyLinePrefix.Length)
            {
                yield return trimmed[KeyLinePrefix.Length..];
            }
        }
    }

    /// <summary>
    /// Places one event on the schedule's next start. A charging window that ends after midnight
    /// gets an end on the next day; a schedule with no end becomes a 30-minute event.
    /// </summary>
    public static PlanCalendarEvent? Compose(
        PlanSchedule schedule,
        DateTimeOffset? nextStart,
        string kindTitle,
        string? vehicleName,
        string dedupeKey,
        DateTimeOffset now,
        TimeZoneInfo? zone = null)
    {
        if (nextStart is not { } start || start <= now)
        {
            return null;
        }

        var end = PlanTimerSync.WindowEnd(schedule, start, zone) ?? start.AddMinutes(30);
        if (end <= start)
        {
            end = start.AddMinutes(30);
        }

        var title = string.IsNullOrWhiteSpace(vehicleName)
            ? kindTitle
            : kindTitle + " (" + vehicleName.Trim() + ")";
        return new PlanCalendarEvent(
            dedupeKey,
            title,
            NoteBody + "\n" + KeyLine(dedupeKey),
            start,
            end);
    }
}

public enum PlanCalendarWriteOutcome
{
    Created,
    Existing,
    SaveFailed
}

public sealed record PlanCalendarWriteResult(
    string DedupeKey,
    PlanCalendarWriteOutcome Outcome);

public sealed record PlanCalendarSyncResult(
    IReadOnlyList<PlanCalendarWriteResult> Writes,
    bool Cancelled = false,
    bool StoreUnavailable = false)
{
    public static PlanCalendarSyncResult Empty { get; } = new([]);

    public int Created => Writes.Count(write => write.Outcome == PlanCalendarWriteOutcome.Created);

    public int Existing => Writes.Count(write => write.Outcome == PlanCalendarWriteOutcome.Existing);

    public int SaveFailed => Writes.Count(write => write.Outcome == PlanCalendarWriteOutcome.SaveFailed);
}

/// <summary>The calendar seam. The Windows implementation is the only place an appointment API is called.</summary>
public interface IPlanCalendarWriter
{
    Task<IReadOnlyList<PlanCalendarEvent>> ReadAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    Task WriteAsync(PlanCalendarEvent value, CancellationToken cancellationToken);
}

/// <summary>
/// Adds only the events a calendar does not already hold. The dedupe key is written into the event
/// note, so a second refresh, a relaunch or a second surface all see the same key instead of adding
/// another event. An unavailable calendar store is reported, not retried into a duplicate.
/// </summary>
public sealed class PlanCalendarSync
{
    public static readonly TimeSpan DedupeLookback = TimeSpan.FromDays(60);

    private readonly IPlanCalendarWriter writer;
    private readonly SemaphoreSlim gate = new(1, 1);

    public PlanCalendarSync(IPlanCalendarWriter writer)
    {
        this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    public async Task<PlanCalendarSyncResult> SyncAsync(
        IReadOnlyList<PlanCalendarEvent> desired,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(desired);
        if (desired.Count == 0)
        {
            return PlanCalendarSyncResult.Empty;
        }

        try
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new PlanCalendarSyncResult([], Cancelled: true);
        }

        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new PlanCalendarSyncResult([], Cancelled: true);
            }

            var unique = desired
                .GroupBy(item => item.DedupeKey, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToArray();
            var from = unique.Min(item => item.Start) - DedupeLookback;
            var to = unique.Max(item => item.End) + DedupeLookback;

            IReadOnlyList<PlanCalendarEvent> existing;
            try
            {
                existing = await writer.ReadAsync(from, to, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new PlanCalendarSyncResult([], Cancelled: true);
            }
            catch (Exception)
            {
                return new PlanCalendarSyncResult([], StoreUnavailable: true);
            }

            var knownKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in existing)
            {
                knownKeys.UnionWith(PlanCalendarEvents.KeysInNotes(item.Notes));
            }

            var writes = new List<PlanCalendarWriteResult>();
            foreach (var item in unique)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return new PlanCalendarSyncResult(writes, Cancelled: true);
                }

                if (knownKeys.Contains(item.DedupeKey))
                {
                    writes.Add(new PlanCalendarWriteResult(item.DedupeKey, PlanCalendarWriteOutcome.Existing));
                    continue;
                }

                try
                {
                    await writer.WriteAsync(item, cancellationToken).ConfigureAwait(false);
                    knownKeys.Add(item.DedupeKey);
                    writes.Add(new PlanCalendarWriteResult(item.DedupeKey, PlanCalendarWriteOutcome.Created));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return new PlanCalendarSyncResult(writes, Cancelled: true);
                }
                catch (Exception)
                {
                    writes.Add(new PlanCalendarWriteResult(item.DedupeKey, PlanCalendarWriteOutcome.SaveFailed));
                }
            }

            return new PlanCalendarSyncResult(writes);
        }
        finally
        {
            gate.Release();
        }
    }
}
