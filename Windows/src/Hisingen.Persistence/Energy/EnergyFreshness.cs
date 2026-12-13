namespace Hisingen.Persistence.Energy;

/// <summary>When a third-party energy figure may still be shown, and when a failed fetch is
/// tried again. A figure past its age is absent, never presented as current.</summary>
public static class EnergyFreshness
{
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan GridCarbonLifetime = TimeSpan.FromHours(1);
    public static readonly TimeSpan FailureRetry = TimeSpan.FromMinutes(5);

    public static bool GridCarbonIsCurrent(
        DateTimeOffset checkedAt, string? readingZone, string? selectedZone, DateTimeOffset now) =>
        readingZone is not null && string.Equals(readingZone, selectedZone, StringComparison.Ordinal)
        && Within(checkedAt, GridCarbonLifetime, now);

    public static bool SolarForecastIsCurrent(DateTimeOffset? fetchedAt, DateTimeOffset now) =>
        fetchedAt is { } at && Within(at, SolarForecastClient.StaleLifetime, now);

    /// <summary>The "checked at" stamp to store for a cache that refetches after
    /// <paramref name="lifetime"/>. A failed fetch is dated back so it is retried after
    /// <see cref="FailureRetry"/> instead of holding an empty answer for the whole lifetime.</summary>
    public static DateTimeOffset CheckedStamp(DateTimeOffset now, TimeSpan lifetime, bool succeeded) =>
        succeeded || lifetime <= FailureRetry ? now : now - (lifetime - FailureRetry);

    private static bool Within(DateTimeOffset at, TimeSpan lifetime, DateTimeOffset now)
    {
        var age = now - at;
        return age >= -ClockSkew && age < lifetime;
    }
}
