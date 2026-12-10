using Hisingen.Domain;
using Windows.ApplicationModel.Appointments;

using Hisingen.App.Platform;
namespace Hisingen.App.Platform;

/// <summary>
/// Writes schedule events into a calendar owned by Hisingen. The app-calendar store is used rather
/// than the all-calendars store: a packaged build needs only the general appointments capability,
/// and the reader's other calendars stay untouched. Every miss (unpackaged build, denied access,
/// missing calendar) surfaces as an exception that <see cref="PlanCalendarSync"/> reports as
/// unavailable instead of guessing that an event exists.
/// </summary>
internal sealed class WindowsCalendarWriteBack : IPlanCalendarWriter
{
    private const string CalendarName = "Hisingen";
    private static readonly TimeSpan QueryChunk = TimeSpan.FromDays(28);

    private readonly SemaphoreSlim gate = new(1, 1);
    private AppointmentStore? store;
    private AppointmentCalendar? calendar;

    public async Task<IReadOnlyList<PlanCalendarEvent>> ReadAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            return [];
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var target = await CalendarAsync(cancellationToken).ConfigureAwait(false);
            var events = new List<PlanCalendarEvent>();
            var cursor = from;
            while (cursor < to)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var end = cursor + QueryChunk < to ? cursor + QueryChunk : to;
                var appointments = await target
                    .FindAppointmentsAsync(cursor.LocalDateTime, end - cursor)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
                foreach (var appointment in appointments)
                {
                    var start = appointment.StartTime;
                    var finish = start + appointment.Duration;
                    events.Add(new PlanCalendarEvent(
                        DedupeKeyFromNotes(appointment.Details),
                        appointment.Subject ?? string.Empty,
                        appointment.Details ?? string.Empty,
                        start,
                        finish));
                }

                cursor = end;
            }

            return events;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task WriteAsync(PlanCalendarEvent value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var target = await CalendarAsync(cancellationToken).ConfigureAwait(false);
            var appointment = new Appointment
            {
                Subject = value.Title,
                Details = value.Notes,
                StartTime = value.Start,
                Duration = value.End - value.Start,
                BusyStatus = AppointmentBusyStatus.Free,
                Sensitivity = AppointmentSensitivity.Public
            };
            await target.SaveAppointmentAsync(appointment)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<AppointmentCalendar> CalendarAsync(CancellationToken cancellationToken)
    {
        if (calendar is not null)
        {
            return calendar;
        }

        if (store is null)
        {
            var requested = await AppointmentManager
                .RequestStoreAsync(AppointmentStoreAccessType.AppCalendarsReadWrite)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);
            store = requested
                ?? throw new InvalidOperationException(AppStrings.Get("Parity.TheWindowsAppointmentStoreIsUnavailable", AppStrings.Get("Parity.TheWindowsAppointmentStoreIsUnavailable", "The Windows appointment store is unavailable.")));
        }

        var calendars = await store.FindAppointmentCalendarsAsync()
            .AsTask(cancellationToken)
            .ConfigureAwait(false);
        calendar = calendars.FirstOrDefault(candidate =>
            string.Equals(candidate.DisplayName, CalendarName, StringComparison.Ordinal)
            && candidate.CanCreateOrUpdateAppointments);
        if (calendar is null)
        {
            calendar = await store.CreateAppointmentCalendarAsync(CalendarName)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);
        }

        return calendar;
    }

    private static string DedupeKeyFromNotes(string? notes) =>
        PlanCalendarEvents.KeysInNotes(notes).FirstOrDefault() ?? string.Empty;
}
