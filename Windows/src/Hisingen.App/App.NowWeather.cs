using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;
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
        double Temperature, int? Code, DateTimeOffset? ObservedAt, DateTimeOffset CheckedAt);
    private NowWeather? nowWeather;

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

    private async Task RefreshNowWeatherAsync(SessionRefreshResult result, CancellationToken token)
    {
        if (!CanShareWeatherLocation() || result.IsCached || result.IsOffline
            || result.Scope is not { } scope || session?.SelectedScope() != scope
            || WeatherLocation(result.Reading?.Snapshot) is not { } location
            || (nowWeather is { } cached && cached.Scope == scope && cached.Location == location
                && DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromMinutes(20)))
        {
            return;
        }

        var url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={location.Latitude:0.00}&longitude={location.Longitude:0.00}&current=temperature_2m,weather_code&timeformat=unixtime");
        try
        {
            using var response = await NowWeatherHttp.GetAsync(url, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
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
                if (!token.IsCancellationRequested && CanShareWeatherLocation() && session?.SelectedScope() == scope)
                {
                    nowWeather = new(scope, location, temperature, Int(current, "weather_code"), observed, DateTimeOffset.UtcNow);
                }
            }
        }
        catch (Exception exception) when (!token.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException or JsonException)
        {
        }
    }

    private string? NowWeatherCondition(int? code) => code switch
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
}
