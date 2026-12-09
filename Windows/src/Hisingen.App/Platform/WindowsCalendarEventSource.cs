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
                    now))
                .ToArray();
        }
        catch (Exception)
        {
            // Missing identity, denied permission or a cancelled read: no calendar input is
            // better than a guessed one.
            return [];
        }
    }
}
