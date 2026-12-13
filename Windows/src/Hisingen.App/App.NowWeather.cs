using System.Globalization;
using System.Text.Json;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly HttpClient NowWeatherHttp =
        TypedHttpClientFactory.Default.CreateClient(ClientNames.Weather);
    private sealed record NowWeather(TripHistoryScope Scope, (double Latitude, double Longitude) Location,
        double Temperature, int? Code, DateTimeOffset? ObservedAt, DateTimeOffset CheckedAt,
        IReadOnlyList<HourlyWeather> Hourly, double? FeelsLike, int? Humidity,
        double? WindSpeed, double? WindGusts, int? AirQualityIndex, DateTimeOffset? AirQualityObservedAt,
        double? Precipitation, double? VisibilityMeters, bool AirQualityIsEuropean);
    private NowWeather? nowWeather;
    private DateTimeOffset weatherRetryAt;

    private bool CanShareWeatherLocation()
    {
        if (PrivacyRedactionEnabled || !TryGetPreference(PreferenceKeys.ShareVehicleLocationForWeather, false))
        {
            return false;
        }

        var features = EnabledFeaturesOf();
        return features.Contains(AppFeatures.Id(AppFeature.VehicleWeather))
            && features.Contains(AppFeatures.Id(AppFeature.VehicleLocation));
    }

    private static (double Latitude, double Longitude)? WeatherLocation(ReadingSnapshot? reading) =>
        Number(reading, "latitude") is (>= -90 and <= 90 and { } lat)
        && Number(reading, "longitude") is (>= -180 and <= 180 and { } lon)
            ? (Math.Round(lat, 2), Math.Round(lon, 2)) : null;

    private NowWeather? WeatherFor(TripHistoryScope? scope, ReadingSnapshot? reading, DateTimeOffset at) =>
        CanShareWeatherLocation() && nowWeather is { } weather && weather.Scope == scope
        && weather.Location == WeatherLocation(reading) && at - weather.CheckedAt < TimeSpan.FromHours(1)
            ? weather : null;

    /// <summary>True while a failed forecast read is waiting out its retry, so a refresh pass
    /// does not ask again. A clock set back cannot stretch the wait past one retry.</summary>
    internal static bool WeatherBacksOff(DateTimeOffset retryAt, DateTimeOffset now)
    {
        var wait = retryAt - now;
        return wait > TimeSpan.Zero && wait <= EnergyFreshness.FailureRetry;
    }

    private async Task RefreshNowWeatherAsync(SessionRefreshResult result, CancellationToken token)
    {
        if (!CanShareWeatherLocation() || result.IsCached || result.IsOffline
            || result.Scope is not { } scope || session?.SelectedScope() != scope
            || WeatherLocation(result.Reading?.Snapshot) is not { } location
            || (nowWeather is { } cached && cached.Scope == scope && cached.Location == location
                && DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromMinutes(20))
            || WeatherBacksOff(weatherRetryAt, DateTimeOffset.UtcNow))
        {
            return;
        }

        var url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={location.Latitude:0.00}&longitude={location.Longitude:0.00}&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m,wind_gusts_10m,precipitation,visibility&hourly=temperature_2m,precipitation,wind_speed_10m,wind_gusts_10m,weather_code,snowfall&timeformat=unixtime&forecast_days=2");
        try
        {
            using var response = await NowWeatherHttp.GetAsync(url, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                weatherRetryAt = DateTimeOffset.UtcNow + EnergyFreshness.FailureRetry;
                return;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("current", out var current)
                && current.ValueKind == JsonValueKind.Object
                && Number(current, "temperature_2m") is >= -100 and <= 100 and { } temperature)
            {
                var observed = Number(current, "time") is > 0 and <= 253402300799 and { } seconds
                    ? DateTimeOffset.FromUnixTimeSeconds((long)seconds) : (DateTimeOffset?)null;
                var feelsLike = Number(current, "apparent_temperature") is { } feels
                    && feels is >= -100 and <= 100 ? feels : (double?)null;
                var humidity = Number(current, "relative_humidity_2m") is { } relative
                    && relative is >= 0 and <= 100 ? (int?)Math.Round(relative) : null;
                var wind = WindOf(current, "wind_speed_10m");
                var gusts = WindOf(current, "wind_gusts_10m");
                var precipitation = Number(current, "precipitation") is { } rain
                    && rain is >= 0 and <= 500 ? rain : (double?)null;
                var visibility = Number(current, "visibility") is { } sight
                    && sight is >= 0 and <= 250_000 ? sight : (double?)null;
                var air = await AirQualityOfAsync(location, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && CanShareWeatherLocation() && session?.SelectedScope() == scope)
                {
                    nowWeather = new(scope, location, temperature, Int(current, "weather_code"), observed,
                        DateTimeOffset.UtcNow, HourlyOf(root), feelsLike, humidity, wind, gusts,
                        air.Index, air.ObservedAt, precipitation, visibility, air.European);
                }
            }
            else
            {
                weatherRetryAt = DateTimeOffset.UtcNow + EnergyFreshness.FailureRetry;
            }
        }
        catch (Exception exception) when (!token.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            weatherRetryAt = DateTimeOffset.UtcNow + EnergyFreshness.FailureRetry;
            StartupLog.Write("vehicle-weather", exception);
        }
    }

    private string? NowWeatherCondition(int? code)
    {
        var condition = code switch
        {
            0 => Localized("NowWeatherClear", "Clear"),
            1 or 2 => Localized("NowWeatherPartlyCloudy", "Partly cloudy"),
            3 => Localized("NowWeatherOvercast", "Overcast"),
            45 or 48 => Localized("NowWeatherFog", "Fog"),
            >= 51 and <= 57 => Localized("NowWeatherDrizzle", "Drizzle"),
            >= 61 and <= 67 or >= 80 and <= 82 => Localized("NowWeatherRain", "Rain"),
            >= 71 and <= 77 or 85 or 86 => Localized("NowWeatherSnow", "Snow"),
            >= 95 and <= 99 => Localized("NowWeatherThunderstorm", "Thunderstorm"),
            _ => null
        };

        // The condition field carries every returned readout as one newline-separated block. The
        // Now flyout writes each line separately, and the older surfaces still read it as text.
        if (nowWeather is not { } current || current.Code != code
            || session?.SelectedScope() != current.Scope
            || DateTimeOffset.UtcNow - current.CheckedAt >= TimeSpan.FromHours(1))
        {
            return condition;
        }

        var rows = new List<string>();
        if (condition is not null)
        {
            rows.Add(Localized("NowWeatherCondition", "Condition") + ": " + condition);
        }

        var readout = WeatherDetailText(current);
        if (readout is not null)
        {
            rows.AddRange(readout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }

        return rows.Count == 0 ? null : string.Join("\n", rows);
    }

    private string? WeatherDetailText(NowWeather weather)
    {
        var parts = new List<string>();
        var format = AppDisplayPreferences.CreateFormatPolicy(preferences);
        parts.Add(Localized("NowWeatherOutside", "Outside temperature") + ": "
            + format.FormatTemperature(weather.Temperature));
        if (weather.FeelsLike is { } feelsLike)
        {
            parts.Add(Localized("NowWeatherFeelsLike", "Feels like {0}",
                format.FormatTemperature(feelsLike)));
        }

        if (weather.Humidity is { } humidity)
        {
            parts.Add(Localized("NowWeatherHumidity", "Humidity {0}%", humidity));
        }

        // Gusts earn their segment only above the mean wind, and report even when the mean
        // itself was not reported (macOS NowWeatherReadout reads gusts against wind ?? 0).
        var windSegments = new List<string>();
        if (weather.WindSpeed is { } wind)
        {
            windSegments.Add(Localized("NowWeatherWindLabel", "Wind") + ": " + SpeedText(wind, format));
        }

        if (weather.WindGusts is { } gusts && gusts > (weather.WindSpeed ?? 0d))
        {
            windSegments.Add(Localized("NowWeatherGustsLabel", "Gusts") + ": " + SpeedText(gusts, format));
        }

        if (windSegments.Count > 0)
        {
            parts.Add(string.Join(" · ", windSegments));
        }

        if (weather.Precipitation is { } precipitation)
        {
            parts.Add(Localized("NowWeatherPrecipitationLabel", "Precipitation") + ": "
                + precipitation.ToString("0.#", CultureInfo.CurrentCulture) + " mm");
        }

        if (weather.VisibilityMeters is { } visibility)
        {
            var kilometres = visibility / 1000d;
            parts.Add(Localized("NowWeatherVisibilityLabel", "Visibility") + ": "
                + format.FormatDistance(kilometres, kilometres < 1d ? 2 : kilometres < 10d ? 1 : 0));
        }

        if (ForecastText(weather) is { } forecast)
        {
            parts.Add(Localized("NowWeatherForecastLabel", "Forecast") + ": " + forecast);
        }

        if (weather.AirQualityIndex is { } airQuality)
        {
            // The European and US scales are not interchangeable numbers, so the row names
            // the one it came from and when it was observed; the air reading lags the weather.
            var text = weather.AirQualityIsEuropean
                ? Localized("NowWeatherAirQualityEuropean", "Air quality (EAQI) {0}", airQuality)
                : Localized("NowWeatherAirQualityUs", "Air quality (US AQI) {0}", airQuality);
            if (weather.AirQualityObservedAt is { } airObserved)
            {
                text += " · " + Localized("NowWeatherObserved", "Observed {0}",
                    AgePhrase(airObserved, DateTimeOffset.UtcNow));
            }

            parts.Add(text);
        }

        return parts.Count == 0 ? null : string.Join("\n", parts);
    }

    /// <summary>The first wet hour inside the short window, or a proved dry window.</summary>
    private string? ForecastText(NowWeather weather)
    {
        var start = weather.ObservedAt ?? weather.CheckedAt;
        var end = start.AddHours(12);
        var upcoming = weather.Hourly
            .Where(hour => hour.Time >= start && hour.Time <= end)
            .OrderBy(hour => hour.Time)
            .ToArray();
        if (upcoming.Length == 0)
        {
            return null;
        }

        HourlyWeather? wet = null;
        foreach (var hour in upcoming)
        {
            if (IsWetHour(hour))
            {
                wet = hour;
                break;
            }
        }

        if (wet is { } wetHour)
        {
            var time = wetHour.Time.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
            return IsSnow(wetHour.WeatherCode) || wetHour.SnowfallCm is > 0
                ? Localized("NowWeatherSnowForecast", "Snow around {0}", time)
                : Localized("NowWeatherRainForecast", "Rain around {0}", time);
        }

        // A dry window is proved only when every hour reported both rain and snowfall.
        return upcoming.All(hour => hour.PrecipitationMm is not null && hour.SnowfallCm is not null)
            ? Localized("NowWeatherDryForecast", "No precipitation in the next 12 hours")
            : null;
    }

    // Internal so the wet/snow hour rule is pinned by tests without an App instance.
    internal static bool IsWetHour(HourlyWeather hour) =>
        IsWet(hour.WeatherCode)
        || hour.PrecipitationMm is { } rain && rain > 0.05
        || hour.SnowfallCm is > 0;

    private static bool IsWet(int? code) => code is
        >= 51 and <= 67 or >= 80 and <= 82 or >= 95 and <= 99;

    internal static bool IsSnow(int? code) => code is
        >= 71 and <= 77 or 85 or 86;

    private static double? WindOf(JsonElement element, string name) =>
        Number(element, name) is { } value && value is >= 0 and <= 500 ? value : null;

    private static async Task<(int? Index, DateTimeOffset? ObservedAt, bool European)> AirQualityOfAsync(
        (double Latitude, double Longitude) location, CancellationToken token)
    {
        var url = FormattableString.Invariant($"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={location.Latitude:0.00}&longitude={location.Longitude:0.00}&current=european_aqi,us_aqi&timeformat=unixtime");
        try
        {
            using var response = await NowWeatherHttp.GetAsync(url, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, null, false);
            }

            using var document = JsonDocument.Parse(
                await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("current", out var current)
                || current.ValueKind != JsonValueKind.Object)
            {
                return (null, null, false);
            }

            var european = Int(current, "european_aqi") is >= 0 and <= 1000;
            var index = Int(current, "european_aqi") ?? Int(current, "us_aqi");
            if (index is < 0 or > 1000)
            {
                index = null;
            }

            var observed = Number(current, "time") is > 0 and <= 253402300799 and { } seconds
                ? DateTimeOffset.FromUnixTimeSeconds((long)seconds) : (DateTimeOffset?)null;
            return (index, observed, european);
        }
        catch (Exception exception) when (!token.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            StartupLog.Write("vehicle-weather", exception);
            return (null, null, false);
        }
    }

    private static IReadOnlyList<HourlyWeather> HourlyOf(JsonElement root)
    {
        if (!root.TryGetProperty("hourly", out var hourly) || hourly.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var times = hourly.TryGetProperty("time", out var t) ? t : default;
        var temperatures = hourly.TryGetProperty("temperature_2m", out var temp) ? temp : default;
        if (times.ValueKind != JsonValueKind.Array || temperatures.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var count = Math.Min(times.GetArrayLength(), temperatures.GetArrayLength());
        var result = new List<HourlyWeather>(count);
        for (var index = 0; index < count; index++)
        {
            if (!times[index].TryGetDouble(out var seconds)
                || seconds is <= 0 or > 253402300799
                || !temperatures[index].TryGetDouble(out var temperature)
                || !double.IsFinite(temperature))
            {
                continue;
            }

            result.Add(new HourlyWeather(
                DateTimeOffset.FromUnixTimeSeconds((long)seconds),
                temperature,
                ArrayNumber(hourly, "wind_speed_10m", index),
                ArrayNumber(hourly, "wind_gusts_10m", index),
                ArrayNumber(hourly, "precipitation", index),
                ArrayNumber(hourly, "snowfall", index),
                ArrayInt(hourly, "weather_code", index)));
        }

        return result;
    }

    private static double? ArrayNumber(JsonElement hourly, string name, int index) =>
        hourly.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
        && index < array.GetArrayLength() && array[index].ValueKind == JsonValueKind.Number
        && array[index].TryGetDouble(out var value) && double.IsFinite(value)
            ? value : null;

    private static int? ArrayInt(JsonElement hourly, string name, int index) =>
        ArrayNumber(hourly, name, index) is { } value ? (int)Math.Round(value) : null;
}
