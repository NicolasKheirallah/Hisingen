using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>What one ENTSO-E A44 request produced. A rejected outcome is the token's own failure,
/// so a save can tell a mistyped or revoked token from a service that is not answering.</summary>
public enum EntsoeDayAheadOutcome
{
    Prices,
    Rejected,
    Unavailable
}

public readonly record struct EntsoeDayAheadResult(EntsoeDayAheadOutcome Outcome, EuropeanSpotPrices? Prices)
{
    public static EntsoeDayAheadResult Rejected => new(EntsoeDayAheadOutcome.Rejected, null);
    public static EntsoeDayAheadResult Unavailable => new(EntsoeDayAheadOutcome.Unavailable, null);
    public static EntsoeDayAheadResult From(EuropeanSpotPrices prices) =>
        new(EntsoeDayAheadOutcome.Prices, prices);
}

/// <summary>
/// ENTSO-E's Transparency Platform day-ahead prices (document A44). One request covers two
/// delivery days; a series is read only when it is the requested bidding zone on both sides and
/// priced in MWh. Nothing is converted and no missing slot is filled in.
/// </summary>
public sealed class EntsoeDayAheadClient
{
    public static readonly Uri DefaultEndpoint = new("https://web-api.tp.entsoe.eu/api");

    private sealed record Cache(DateTimeOffset LoadedAt, EuropeanSpotPrices? Prices);

    private readonly IPriceTransport transport;
    private readonly Func<DateTimeOffset> now;
    private readonly Dictionary<EuropeanSpotZone, Cache> cache = new();

    public EntsoeDayAheadClient(IPriceTransport transport, Func<DateTimeOffset>? now = null)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Reads the zone's prices for today and tomorrow, reusing a recent answer.</summary>
    public async Task<EuropeanSpotPrices?> FetchAsync(
        EuropeanSpotZone zone, string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var instant = now();
        if (cache.TryGetValue(zone, out var saved))
        {
            var age = instant - saved.LoadedAt;
            var lifetime = saved.Prices is null ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(15);
            if (age >= TimeSpan.Zero && age < lifetime)
            {
                return saved.Prices;
            }
        }

        var window = DeliveryWindow(zone, instant);
        if (window is not { } range)
        {
            return null;
        }

        var (from, to) = range;
        if (BuildUrl(zone, token, from, to) is not { } url)
        {
            return null;
        }

        var result = await FetchUrlAsync(url, zone, cancellationToken).ConfigureAwait(false);
        var prices = result.Outcome == EntsoeDayAheadOutcome.Prices ? result.Prices : null;
        cache[zone] = new Cache(instant, prices);
        return prices;
    }

    /// <summary>Historical day-ahead prices covering [from, to), without touching the cache.</summary>
    public async Task<EuropeanSpotPrices?> FetchAsync(
        EuropeanSpotZone zone, string token, DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || to <= from
            || BuildUrl(zone, token, from, to) is not { } url)
        {
            return null;
        }

        var result = await FetchUrlAsync(url, zone, cancellationToken).ConfigureAwait(false);
        return result.Outcome == EntsoeDayAheadOutcome.Prices ? result.Prices : null;
    }

    /// <summary>One request for a token the reader is about to save. It bypasses the cache on
    /// purpose: a cached answer belongs to the token that produced it.</summary>
    public async Task<EntsoeDayAheadResult> VerifyAsync(
        EuropeanSpotZone zone, string token, CancellationToken cancellationToken = default)
    {
        var window = DeliveryWindow(zone, now());
        if (string.IsNullOrWhiteSpace(token) || window is not { } range
            || BuildUrl(zone, token, range.Item1, range.Item2) is not { } url)
        {
            return EntsoeDayAheadResult.Unavailable;
        }

        return await FetchUrlAsync(url, zone, cancellationToken).ConfigureAwait(false);
    }

    public void Reset() => cache.Clear();

    private static (DateTimeOffset From, DateTimeOffset To)? DeliveryWindow(
        EuropeanSpotZone zone, DateTimeOffset instant)
    {
        var timeZone = zone.Zone();
        var local = TimeZoneInfo.ConvertTime(instant, timeZone);
        var startOfDay = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
        var from = GridTariffZones.ResolveWallTime(startOfDay, timeZone);
        var to = GridTariffZones.ResolveWallTime(startOfDay.AddDays(2), timeZone);
        return to > from ? (from, to) : null;
    }

    /// <summary>The A44 request. The period is always written in UTC.</summary>
    public static Uri? BuildUrl(
        EuropeanSpotZone zone, string token, DateTimeOffset from, DateTimeOffset to)
    {
        if (string.IsNullOrWhiteSpace(token) || to <= from)
        {
            return null;
        }

        var query = string.Join("&", new[]
        {
            "documentType=A44",
            $"in_Domain={Uri.EscapeDataString(zone.Eic())}",
            $"out_Domain={Uri.EscapeDataString(zone.Eic())}",
            $"periodStart={Uri.EscapeDataString(FormatRequestTime(from))}",
            $"periodEnd={Uri.EscapeDataString(FormatRequestTime(to))}",
            $"securityToken={Uri.EscapeDataString(token.Trim())}"
        });
        return new Uri(DefaultEndpoint.AbsoluteUri.TrimEnd('/') + "?" + query);
    }

    /// <summary>`yyyyMMddHHmm` in UTC, the only shape the A44 endpoint accepts.</summary>
    public static string FormatRequestTime(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);

    private async Task<EntsoeDayAheadResult> FetchUrlAsync(
        Uri url, EuropeanSpotZone zone, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/xml"
        };
        PriceResponse response;
        try
        {
            response = await transport.SendAsync(new PriceRequest("GET", url, headers, null), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return EntsoeDayAheadResult.Unavailable;
        }

        if (response.StatusCode is 401 or 403)
        {
            return EntsoeDayAheadResult.Rejected;
        }

        if (response.StatusCode is < 200 or > 299 || response.Body is not { Length: > 0 } body)
        {
            return EntsoeDayAheadResult.Unavailable;
        }

        return ParseXml(body, zone) is { } prices
            ? EntsoeDayAheadResult.From(prices)
            : EntsoeDayAheadResult.Unavailable;
    }

    /// <summary>
    /// Reads an A44 answer and keeps only the requested zone's series. A period longer than the
    /// two-day request, a conflicting duplicate, an unknown currency or an unreadable period makes
    /// the whole answer unusable instead of leaving a hole the planner could plan through.
    /// </summary>
    public static EuropeanSpotPrices? ParseXml(string xml, EuropeanSpotZone zone)
    {
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > 2_000_000)
        {
            return null;
        }

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 2_000_000,
                IgnoreComments = true,
                IgnoreWhitespace = true
            };
            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, settings);
            document = XDocument.Load(reader);
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException)
        {
            return null;
        }

        var root = document.Root;
        if (root is null || root.Name.LocalName != "Publication_MarketDocument"
            || Text(root, "type") != "A44")
        {
            return null;
        }

        var series = root.Elements()
            .Where(element => element.Name.LocalName == "TimeSeries")
            .Select(element => ReadSeries(element, zone.Eic()))
            .Where(item => item is not null)
            .Select(item => item!)
            .ToArray();
        if (series.Length == 0)
        {
            return null;
        }

        var currencies = series.Select(item => item.Currency).Distinct(StringComparer.Ordinal).ToArray();
        if (currencies.Length != 1 || !IsCurrencyCode(currencies[0]))
        {
            return null;
        }

        var byStart = new SortedDictionary<DateTimeOffset, SpotPricePoint>();
        foreach (var item in series)
        {
            foreach (var period in item.Periods)
            {
                if (period.Points(item.Repeating) is not { } points)
                {
                    return null;
                }

                foreach (var point in points)
                {
                    if (byStart.TryGetValue(point.Start, out var prior) && prior != point)
                    {
                        return null;
                    }

                    byStart[point.Start] = point;
                }
            }
        }

        if (byStart.Count == 0)
        {
            return null;
        }

        var ordered = byStart.Values.ToArray();
        for (var index = 0; index + 1 < ordered.Length; index++)
        {
            if (ordered[index].End > ordered[index + 1].Start)
            {
                return null;
            }
        }

        return new EuropeanSpotPrices(ordered, currencies[0]);
    }

    private sealed record Series(string Currency, bool Repeating, IReadOnlyList<Period> Periods);

    private sealed record Period(
        DateTimeOffset? Start, DateTimeOffset? End, TimeSpan? Step, IReadOnlyDictionary<int, double> Prices)
    {
        public const int MaximumHours = 50;

        /// <summary>Expands one period into slots. A03 carries the last price forward; A01 requires
        /// every position. A header that cannot be read drops the whole answer.</summary>
        public IReadOnlyList<SpotPricePoint>? Points(bool repeating)
        {
            if (Start is not { } start || End is not { } end || Step is not { } step || step <= TimeSpan.Zero)
            {
                return null;
            }

            var duration = end - start;
            if (duration <= TimeSpan.Zero || duration > TimeSpan.FromHours(MaximumHours)
                || duration.Ticks % step.Ticks != 0)
            {
                return null;
            }

            var count = (int)(duration.Ticks / step.Ticks);
            var points = new List<SpotPricePoint>(count);
            double? previous = null;
            for (var position = 1; position <= count; position++)
            {
                previous = Prices.TryGetValue(position, out var price) ? price : repeating ? previous : null;
                if (previous is not { } value || !double.IsFinite(value))
                {
                    return null;
                }

                var from = start + TimeSpan.FromTicks(step.Ticks * (position - 1));
                points.Add(new SpotPricePoint(from, from + step, value / 1_000));
            }

            return points;
        }
    }

    private static Series? ReadSeries(XElement element, string eic)
    {
        if (Text(element, "in_Domain.mRID") != eic || Text(element, "out_Domain.mRID") != eic
            || Text(element, "price_Measure_Unit.name") != "MWH")
        {
            return null;
        }

        var curve = Text(element, "curveType");
        if (curve is not ("A01" or "A03"))
        {
            return null;
        }

        var currency = Text(element, "currency_Unit.name");
        if (string.IsNullOrEmpty(currency))
        {
            return null;
        }

        var periods = element.Elements()
            .Where(child => child.Name.LocalName == "Period")
            .Select(ReadPeriod)
            .Where(period => period is not null)
            .Select(period => period!)
            .ToArray();
        return new Series(currency!, curve == "A03", periods);
    }

    private static Period? ReadPeriod(XElement element)
    {
        var interval = element.Elements().FirstOrDefault(child => child.Name.LocalName == "timeInterval");
        var start = interval is null ? null : ParseTimestamp(Text(interval, "start"));
        var end = interval is null ? null : ParseTimestamp(Text(interval, "end"));
        var step = Text(element, "resolution") switch
        {
            "PT15M" => TimeSpan.FromMinutes(15),
            "PT30M" => TimeSpan.FromMinutes(30),
            "PT60M" or "PT1H" => TimeSpan.FromHours(1),
            _ => (TimeSpan?)null
        };
        if (start is null || end is null || step is null)
        {
            return null;
        }

        var prices = new Dictionary<int, double>();
        foreach (var point in element.Elements().Where(child => child.Name.LocalName == "Point"))
        {
            if (!int.TryParse(Text(point, "position"), NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out var position)
                || position <= 0
                || !double.TryParse(Text(point, "price.amount"), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var price)
                || !double.IsFinite(price))
            {
                continue;
            }

            if (prices.TryGetValue(position, out var prior) && prior != price)
            {
                return null;
            }

            prices[position] = price;
        }

        return new Period(start, end, step, prices);
    }

    private static DateTimeOffset? ParseTimestamp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            return parsed;
        }

        // A few A44 answers leave the seconds off a UTC stamp: 2026-11-16T00:00Z.
        if (text.Length == 17 && text.EndsWith('Z')
            && DateTimeOffset.TryParse(text[..^1] + ":00Z", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var supplemented))
        {
            return supplemented;
        }

        return null;
    }

    private static string? Text(XElement element, string name)
    {
        var child = element.Elements().FirstOrDefault(item => item.Name.LocalName == name);
        return child?.Value.Trim();
    }

    /// <summary>The ISO 4217 codes this platform knows. A code outside the set is not a currency
    /// this build can name, so the answer is refused rather than shown under a wrong symbol.</summary>
    private static readonly Lazy<HashSet<string>> IsoCurrencyCodes = new(() =>
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.AllCultures))
        {
            try
            {
                var region = new RegionInfo(culture.Name);
                if (region.ISOCurrencySymbol is { Length: 3 } symbol)
                {
                    codes.Add(symbol);
                }
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException)
            {
            }
        }

        return codes;
    });

    private static bool IsCurrencyCode(string? code) =>
        code is { Length: 3 } && IsoCurrencyCodes.Value.Contains(code);
}
