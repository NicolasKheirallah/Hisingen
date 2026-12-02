namespace Hisingen.Domain;

internal static class LocalClock
{
    public static DateTimeOffset Resolve(DateTime time, TimeZoneInfo zone)
    {
        var offset = zone.IsAmbiguousTime(time)
            ? zone.GetAmbiguousTimeOffsets(time).Max()
            : zone.GetUtcOffset(time);
        return new DateTimeOffset(time, offset);
    }

    public static DateTimeOffset StartOfDay(DateTime date, TimeZoneInfo zone)
    {
        var midnight = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(midnight))
        {
            midnight = midnight.AddMinutes(1);
        }

        return Resolve(midnight, zone);
    }
}
