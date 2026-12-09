using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// Open-Meteo's hourly global shortwave radiation, used only as a visible forecast line beside the
/// charging plan. It is radiation at one place, not a production forecast: Hisingen knows neither
/// the panel array nor the inverter, and it will not invent either.
/// </summary>
public sealed class SolarForecastClient
{
    public static readonly Uri DefaultEndpoint = new("https://api.open-meteo.com/v1/forecast");
    public static readonly TimeSpan SuccessLifetime = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan FailureLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan StaleLifetime = TimeSpan.FromHours(6);

    private sealed record Entry(DateTimeOffset StoredAt, SolarForecast? Forecast, bool IsStale);

    private readonly IPriceTransport transport;
    private readonly Func<DateTimeOffset> now;
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> lastGood = new(StringComparer.Ordinal);

    public SolarForecastClient(IPriceTransport transport, Func<DateTimeOffset>? now = null)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<SolarForecast?> FetchAsync(
        double latitude, double longitude, SolarArray? array = null,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180
            || BuildUrl(latitude, longitude, array) is not { } url)
        {
            return null;
        }

        var key = url.AbsoluteUri;
        var instant = now();
        if (Fresh(key, instant) is { } cached)
        {
            return cached;
        }

        SolarForecast? forecast = null;
        try
        {
            var response = await transport.SendAsync(
                new PriceRequest("GET", url, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Accept"] = "application/json"
                }, null), cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is >= 200 and <= 299 && response.Body is { Length: > 0 } body)
            {
                forecast = Parse(body);
                if (forecast is not null)
                {
                    forecast = forecast with { FetchedAt = instant };
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            forecast = null;
        }

        entries[key] = new Entry(instant, forecast, false);
        if (forecast is not null)
        {
            lastGood[key] = new Entry(instant, forecast, false);
            return forecast;
        }

        var stale = StaleForecast(key, instant);
        if (stale is not null)
        {
            entries[key] = new Entry(instant, stale, true);
        }

        return stale;
    }

    public void Reset()
    {
        entries.Clear();
        lastGood.Clear();
    }

    /// <summary>The request's coordinates are rounded to two decimals, about a kilometre.</summary>
    public static string RoundedCoordinate(double value) =>
        value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>
    /// With an array the request also asks for the radiation on a plane at the panels' tilt and
    /// direction. Only those two angles leave the machine; the array's size never does.
    /// </summary>
    public static Uri? BuildUrl(double latitude, double longitude, SolarArray? array = null)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            return null;
        }

        var hourly = "shortwave_radiation";
        var orientation = string.Empty;
        if (array is { } panels && panels.IsUsable)
        {
            hourly += ",global_tilted_irradiance";
            orientation = $"&tilt={(int)Math.Round(panels.TiltDegrees, MidpointRounding.AwayFromZero)}"
                + $"&azimuth={(int)Math.Round(panels.AzimuthDegrees, MidpointRounding.AwayFromZero)}";
        }

        // Epoch seconds keep an hour an exact instant across a daylight-saving change; one offset
        // would be wrong for the hours after it. The timezone only names the place's own clock.
        var query = "?latitude=" + RoundedCoordinate(latitude)
            + "&longitude=" + RoundedCoordinate(longitude)
            + "&hourly=" + hourly
            + "&forecast_days=2"
            + "&timeformat=unixtime"
            + "&timezone=auto"
            + orientation;
        return new Uri(DefaultEndpoint.AbsoluteUri + query);
    }

    /// <summary>
    /// Parses the `hourly` block. Times arrive as epoch seconds and stamp the end of the hour each
    /// mean covers. A missing, null or non-numeric entry is skipped, never read as zero, and an
    /// answer with no usable hour is a failure so the caller draws nothing.
    /// </summary>
    public static SolarForecast? Parse(string json)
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
                || !root.TryGetProperty("hourly", out var hourly)
                || hourly.ValueKind != JsonValueKind.Object
                || !hourly.TryGetProperty("time", out var times)
                || times.ValueKind != JsonValueKind.Array
                || !hourly.TryGetProperty("shortwave_radiation", out var values)
                || values.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var zone = root.TryGetProperty("timezone", out var zoneValue)
                && zoneValue.ValueKind == JsonValueKind.String
                && GridTariffZones.TryZoneFor(zoneValue.GetString(), out var found)
                    ? found
                    : TimeZoneInfo.Local;
            var tilted = hourly.TryGetProperty("global_tilted_irradiance", out var tiltedValue)
                && tiltedValue.ValueKind == JsonValueKind.Array
                    ? tiltedValue
                    : (JsonElement?)null;

            var points = new List<SolarForecastPoint>();
            var index = 0;
            foreach (var time in times.EnumerateArray())
            {
                if (index < values.GetArrayLength()
                    && time.ValueKind == JsonValueKind.Number && time.TryGetDouble(out var stamp)
                    && double.IsFinite(stamp)
                    && values[index].ValueKind == JsonValueKind.Number
                    && values[index].TryGetDouble(out var watts)
                    && double.IsFinite(watts) && watts >= 0)
                {
                    double? tiltedWatts = null;
                    if (tilted is { } tiltedValues && index < tiltedValues.GetArrayLength()
                        && tiltedValues[index].ValueKind == JsonValueKind.Number
                        && tiltedValues[index].TryGetDouble(out var plane)
                        && double.IsFinite(plane) && plane >= 0)
                    {
                        tiltedWatts = plane;
                    }

                    if (stamp * 1_000 is >= long.MinValue and <= long.MaxValue
                        && stamp <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                    {
                        var at = DateTimeOffset.FromUnixTimeSeconds((long)stamp);
                        points.Add(new SolarForecastPoint(
                            at - SolarForecastPoint.Interval, watts, tiltedWatts));
                    }
                }

                index++;
            }

            return points.Count == 0 ? null : new SolarForecast(points, zone);
        }
    }

    private SolarForecast? Fresh(string key, DateTimeOffset instant)
    {
        if (!entries.TryGetValue(key, out var entry))
        {
            return null;
        }

        var lifetime = entry.Forecast is null || entry.IsStale ? FailureLifetime : SuccessLifetime;
        var age = instant - entry.StoredAt;
        if (age >= TimeSpan.Zero && age < lifetime)
        {
            return entry.Forecast;
        }

        entries.Remove(key);
        return null;
    }

    private SolarForecast? StaleForecast(string key, DateTimeOffset instant)
    {
        if (!lastGood.TryGetValue(key, out var entry))
        {
            return null;
        }

        var age = instant - entry.StoredAt;
        return age >= TimeSpan.Zero && age < StaleLifetime ? entry.Forecast : null;
    }
}
