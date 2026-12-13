namespace Hisingen.App.Views.History;

/// <summary>Local-day and local-week bucket starts for the history charts.</summary>
internal static class HistoryBucketing
{
    /// <summary>
    /// Midnight of the stamp's local day (or the Monday of its local week) in
    /// <paramref name="zone"/>, with the offset that applies at that midnight. Using the stamp's
    /// own offset split one daylight-saving day into two buckets and shifted weekly buckets that
    /// started on the other side of a change by an hour.
    /// </summary>
    public static DateTimeOffset BucketStart(DateTimeOffset stamp, bool weekly, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = TimeZoneInfo.ConvertTime(stamp, zone);
        var date = local.Date;
        if (weekly)
        {
            var back = ((int)date.DayOfWeek + 6) % 7;
            date = date.AddDays(-back);
        }

        var unspecified = DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
        var offset = zone.IsInvalidTime(unspecified)
            ? zone.GetUtcOffset(unspecified.AddHours(1))
            : zone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset);
    }
}
