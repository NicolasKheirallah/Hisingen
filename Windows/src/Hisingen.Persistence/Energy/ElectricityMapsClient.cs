using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// Electricity Maps' live carbon intensity for a Swedish or European price zone. The reader
/// supplies the token; without one nothing is requested and nothing is drawn.
/// </summary>
public sealed class ElectricityMapsClient
{
    public static readonly Uri DefaultEndpoint =
        new("https://api.electricitymap.org/v3/carbon-intensity/latest");

    public static readonly TimeSpan HitLifetime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MissLifetime = TimeSpan.FromMinutes(2);

    private sealed record Entry(DateTimeOffset StoredAt, GridCarbonReading? Reading, string Fingerprint);

    private readonly IPriceTransport transport;
    private readonly Func<DateTimeOffset> now;
    private readonly Dictionary<string, Entry> cache = new(StringComparer.Ordinal);

    public ElectricityMapsClient(IPriceTransport transport, Func<DateTimeOffset>? now = null)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public Task<GridCarbonReading?> FetchAsync(
        PlannerZone zone, string apiKey, CancellationToken cancellationToken = default) =>
        FetchAsync(ZoneId(zone), apiKey, cancellationToken);

    public Task<GridCarbonReading?> FetchAsync(
        EuropeanSpotZone zone, string apiKey, CancellationToken cancellationToken = default) =>
        FetchAsync(ZoneId(zone), apiKey, cancellationToken);

    public async Task<GridCarbonReading?> FetchAsync(
        string zoneId, string apiKey, CancellationToken cancellationToken = default)
    {
        var key = (apiKey ?? string.Empty).Trim();
        if (key.Length == 0 || BuildUrl(zoneId) is not { } url)
        {
            return null;
        }

        var instant = now();
        var fingerprint = Fingerprint(key);
        if (cache.TryGetValue(zoneId, out var saved) && saved.Fingerprint == fingerprint)
        {
            var lifetime = saved.Reading is null ? MissLifetime : HitLifetime;
            var age = instant - saved.StoredAt;
            if (age >= TimeSpan.Zero && age < lifetime)
            {
                return saved.Reading;
            }
        }

        GridCarbonReading? reading = null;
        try
        {
            var response = await transport.SendAsync(
                new PriceRequest("GET", url, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Accept"] = "application/json",
                    ["auth-token"] = key
                }, null), cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is >= 200 and <= 299 && response.Body is { Length: > 0 } body)
            {
                reading = Parse(body, zoneId);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            reading = null;
        }

        cache[zoneId] = new Entry(instant, reading, fingerprint);
        return reading;
    }

    public void Reset() => cache.Clear();

    public static string ZoneId(PlannerZone zone) => "SE-" + zone switch
    {
        PlannerZone.Se1 => "SE1",
        PlannerZone.Se2 => "SE2",
        PlannerZone.Se3 => "SE3",
        PlannerZone.Se4 => "SE4",
        _ => "SE3"
    };

    /// <summary>Electricity Maps v3 zone identifiers for the supported European bidding zones.</summary>
    public static string ZoneId(EuropeanSpotZone zone) => zone switch
    {
        EuropeanSpotZone.No1 => "NO-NO1",
        EuropeanSpotZone.No2 => "NO-NO2",
        EuropeanSpotZone.No3 => "NO-NO3",
        EuropeanSpotZone.No4 => "NO-NO4",
        EuropeanSpotZone.No5 => "NO-NO5",
        EuropeanSpotZone.Dk1 => "DK-DK1",
        EuropeanSpotZone.Dk2 => "DK-DK2",
        EuropeanSpotZone.Fi => "FI",
        EuropeanSpotZone.DeLu => "DE",
        EuropeanSpotZone.Fr => "FR",
        EuropeanSpotZone.Nl => "NL",
        EuropeanSpotZone.Be => "BE",
        EuropeanSpotZone.At => "AT",
        _ => "SE-SE3"
    };

    /// <summary>The zone for the reader's active market, or null when no supported zone is
    /// configured, so an unconfigured non-Swedish market never requests Swedish intensity.</summary>
    public static string? ZoneId(bool sweden, PlannerZone swedishZone, EuropeanSpotZone? europeanZone) =>
        sweden ? ZoneId(swedishZone) : europeanZone is { } zone ? ZoneId(zone) : null;

    public static Uri? BuildUrl(string zoneId)
    {
        if (string.IsNullOrWhiteSpace(zoneId) || zoneId.Length > 64
            || zoneId.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
        {
            return null;
        }

        return new Uri(DefaultEndpoint.AbsoluteUri + "?zone=" + Uri.EscapeDataString(zoneId));
    }

    /// <summary>
    /// A reading needs a finite, non-negative <c>carbonIntensity</c>. Anything else — an error
    /// body, a 401, a missing field — is null, and the caller leaves its line out rather than
    /// showing a number it cannot source.
    /// </summary>
    public static GridCarbonReading? Parse(string json, string fallbackZoneId)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("carbonIntensity", out var intensityValue)
                || intensityValue.ValueKind != JsonValueKind.Number
                || !intensityValue.TryGetDouble(out var intensity)
                || !double.IsFinite(intensity) || intensity < 0)
            {
                return null;
            }

            var zone = root.TryGetProperty("zone", out var zoneValue) && zoneValue.ValueKind == JsonValueKind.String
                && zoneValue.GetString() is { Length: > 0 } named
                    ? named
                    : fallbackZoneId;
            var stamp = root.TryGetProperty("updatedAt", out var updated)
                && updated.ValueKind == JsonValueKind.String
                && updated.GetString() is { } updatedText
                    ? ParseTimestamp(updatedText)
                    : root.TryGetProperty("datetime", out var datetime)
                        && datetime.ValueKind == JsonValueKind.String
                        && datetime.GetString() is { } datetimeText
                            ? ParseTimestamp(datetimeText)
                            : null;
            return new GridCarbonReading(zone, intensity, stamp, GridCarbonReading.ElectricityMapsSource);
        }
    }

    private static DateTimeOffset? ParseTimestamp(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    /// <summary>Keeps the key out of the cache while still telling two keys apart.</summary>
    private static string Fingerprint(string key) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(key)));
}
