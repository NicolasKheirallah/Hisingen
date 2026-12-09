using Hisingen.Persistence.Automation;
using Windows.ApplicationModel.Appointments;

namespace Hisingen.App.Platform;

/// <summary>
/// Reads upcoming appointments for calendar preconditioning. The API needs a packaged identity and
/// the appointment capability; an unpackaged or denied install returns an empty list rather than
/// inventing an event. No event body, attendee or location leaves this method.
/// </summary>
internal static class WindowsCalendarEventSource
{
    private static readonly TimeSpan Lookahead = TimeSpan.FromDays(14);

    public static async Task<IReadOnlyList<CalendarEvent>> ReadAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        try
        {
            var store = await AppointmentManager.RequestStoreAsync(
                AppointmentStoreAccessType.AllCalendarsReadOnly).AsTask(cancellationToken);
            if (store is null)
            {
                return [];
            }

            var appointments = await store.FindAppointmentsAsync(
                now.LocalDateTime, Lookahead, new FindAppointmentsOptions { MaxCount = 128 })
                .AsTask(cancellationToken);
            return appointments
                .Where(appointment => !string.IsNullOrWhiteSpace(appointment.LocalId))
                .Select(appointment => new CalendarEvent(
                    appointment.LocalId,
                    appointment.StartTime,
                    appointment.AllDay,
                    now,
                    appointment.CalendarId ?? string.Empty))
                .ToArray();
        }
        catch (Exception)
        {
            // Missing identity, denied permission or a cancelled read: no calendar input is
            // better than a guessed one.
            return [];
        }
    }

    /// <summary>
    /// The calendars this install may read, for the preconditioning rule's calendar picker. An
    /// unavailable store returns no entries rather than inventing a calendar.
    /// </summary>
    public static async Task<IReadOnlyList<(string Id, string Name)>> ReadCalendarsAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var store = await AppointmentManager.RequestStoreAsync(
                AppointmentStoreAccessType.AllCalendarsReadOnly).AsTask(cancellationToken);
            if (store is null)
            {
                return [];
            }

            var calendars = await store.FindAppointmentCalendarsAsync().AsTask(cancellationToken);
            return calendars
                .Where(calendar => !string.IsNullOrWhiteSpace(calendar.LocalId))
                .Select(calendar => (
                    calendar.LocalId,
                    string.IsNullOrWhiteSpace(calendar.DisplayName)
                        ? calendar.LocalId
                        : calendar.DisplayName))
                .ToArray();
        }
        catch (Exception)
        {
            return [];
        }
    }
}
