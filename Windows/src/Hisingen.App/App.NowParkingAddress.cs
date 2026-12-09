using Hisingen.Domain;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Places;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly HttpClient ParkingAddressHttp =
        TypedHttpClientFactory.Default.CreateClient(ClientNames.Geocode);

    private static readonly ReverseGeocoder ParkingGeocoder = new(ParkingAddressHttp);

    private sealed record NowParkingAddress(
        TripHistoryScope Scope,
        (double Latitude, double Longitude) Location,
        string Address,
        DateTimeOffset CheckedAt);

    private NowParkingAddress? nowParkingAddress;

    /// <summary>
    /// Address lookup is the same consent as weather: rounded coordinates go to one external
    /// service, and privacy redaction always wins. No address is requested or shown while the
    /// car's location is hidden.
    /// </summary>
    private bool CanShareParkingAddress()
    {
        if (PrivacyRedactionEnabled
            || !TryGetPreference(PreferenceKeys.ShareVehicleLocationForWeather, false))
        {
            return false;
        }

        return EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.VehicleLocation));
    }

    private static (double Latitude, double Longitude)? ParkingLocation(ReadingSnapshot? reading) =>
        Number(reading, "latitude") is (>= -90 and <= 90 and { } lat)
        && Number(reading, "longitude") is (>= -180 and <= 180 and { } lon)
        && !(Math.Abs(lat) < 0.0001 && Math.Abs(lon) < 0.0001)
            ? (Math.Round(lat, 5), Math.Round(lon, 5)) : null;

    private string? ParkingAddressFor(TripHistoryScope? scope, ReadingSnapshot? reading) =>
        scope is not null && ParkingLocation(reading) is { } location
        && nowParkingAddress is { } saved && saved.Scope == scope && saved.Location == location
        && DateTimeOffset.UtcNow - saved.CheckedAt < TimeSpan.FromDays(1)
            ? saved.Address : null;

    private async Task RefreshParkingAddressAsync(
        SessionRefreshResult result, CancellationToken token)
    {
        if (!CanShareParkingAddress() || result.IsCached || result.IsOffline
            || result.Scope is not { } scope || session?.SelectedScope() != scope
            || ParkingLocation(result.Reading?.Snapshot) is not { } location
            || (nowParkingAddress is { } cached && cached.Scope == scope
                && cached.Location == location
                && DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromHours(24)))
        {
            return;
        }

        var address = await ParkingGeocoder
            .LookupAsync(location.Latitude, location.Longitude, token).ConfigureAwait(false);
        if (address is null || token.IsCancellationRequested || session?.SelectedScope() != scope)
        {
            return;
        }

        nowParkingAddress = new(scope, location, address, DateTimeOffset.UtcNow);
        Enqueue(() =>
        {
            if (lastSnapshot is { } previous && previous.Result.Scope == scope)
            {
                Present(previous with
                {
                    CarDetails = CarDetailsOf(
                        scope, previous.Result.Reading?.Snapshot, SourceOf(scope.Provider))
                });
            }
        });
    }
}
