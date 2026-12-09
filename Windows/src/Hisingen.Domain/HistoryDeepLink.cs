namespace Hisingen.Domain;

/// <summary>What a Log deep link asks the page to show.</summary>
public sealed record LogDeepLink(
    string? SectionId = null,
    string? SessionId = null,
    string? TripId = null,
    HistoryPeriod? Period = null,
    HistoryGroup? Group = null);

/// <summary>
/// Parses <c>hisingen://log?...</c> links. Unknown values are ignored rather than guessed, and a
/// link with no recognised part is not a Log link at all.
/// </summary>
public static class LogDeepLinkParser
{
    private static readonly HashSet<string> Sections =
    [
        "overview", "charts", "sessions", "charging", "trips", "observations",
        "export", "report", "audit", "coverage", "confidence"
    ];

    public static LogDeepLink? TryParse(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!string.Equals(uri.Scheme, "hisingen", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var host = uri.Host;
        var path = uri.AbsolutePath.Trim('/');
        if (!string.Equals(host, "log", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, "log", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var query = Query(uri);
        var pathSection = string.Equals(host, "log", StringComparison.OrdinalIgnoreCase) && path.Length > 0
            ? path
            : path.StartsWith("log/", StringComparison.OrdinalIgnoreCase)
                ? path[4..].Trim('/')
                : null;
        var section = Value(query, "section") ?? pathSection;
        section = section?.Trim().ToLowerInvariant() switch
        {
            "charging-sessions" or "session" => "sessions",
            "charging-curve" or "chart" => "charts",
            "trip" => "trips",
            "observed" => "observations",
            var value when value is not null && Sections.Contains(value) => value,
            _ => null
        };
        var sessionId = Clean(Value(query, "session") ?? Value(query, "sessionId"));
        var tripId = Clean(Value(query, "trip") ?? Value(query, "tripId"));
        var period = ParsePeriod(Value(query, "period"));
        var group = ParseGroup(Value(query, "group"));
        if (section is null && sessionId is null && tripId is null && period is null && group is null)
        {
            return null;
        }

        return new LogDeepLink(section, sessionId, tripId, period, group);
    }

    private static Dictionary<string, string> Query(Uri uri)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var query = uri.Query.TrimStart('?');
        if (query.Length == 0)
        {
            return result;
        }

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var key = separator < 0 ? pair : pair[..separator];
            var value = separator < 0 ? string.Empty : pair[(separator + 1)..];
            if (key.Length > 0)
            {
                result[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value).Trim();
            }
        }

        return result;
    }

    private static string? Value(Dictionary<string, string> query, string key) =>
        query.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > 120 ? null : value.Trim();

    private static HistoryPeriod? ParsePeriod(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "7" or "7d" or "week" => HistoryPeriod.SevenDays,
        "30" or "30d" or "month" => HistoryPeriod.ThirtyDays,
        "90" or "90d" or "quarter" => HistoryPeriod.NinetyDays,
        "365" or "1y" or "year" => HistoryPeriod.OneYear,
        "all" => HistoryPeriod.All,
        _ => null
    };

    private static HistoryGroup? ParseGroup(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "all" => HistoryGroup.All,
        "charging" => HistoryGroup.Charging,
        "driving" => HistoryGroup.Driving,
        "energy" or "fuel" or "energy-fuel" => HistoryGroup.EnergyAndFuel,
        "cabin" or "climate" => HistoryGroup.Cabin,
        "activity" or "warnings" => HistoryGroup.Activity,
        "status" or "health" => HistoryGroup.Status,
        _ => null
    };
}
