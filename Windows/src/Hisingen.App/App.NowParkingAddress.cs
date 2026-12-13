using System.Collections.Concurrent;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Places;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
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
        (double Latitude, double Longitude) Bucket,
        string Address,
        DateTimeOffset CheckedAt);

    // One slot per car: switching vehicles must never show another car's cached address.
    // Written on enrich threads and read on the UI thread, so both caches are concurrent.
    private readonly ConcurrentDictionary<TripHistoryScope, NowParkingAddress> nowParkingAddresses = new();

    private sealed record NowParkingAddressFailure(
        TripHistoryScope Scope,
        (double Latitude, double Longitude) Bucket,
        DateTimeOffset CheckedAt);

    private readonly ConcurrentDictionary<TripHistoryScope, NowParkingAddressFailure> nowParkingAddressFailures = new();

    /// <summary>
    /// Address lookup is the same consent as weather: rounded coordinates go to one external
    /// service, and privacy redaction always wins. No address is requested or shown while the
    /// car's location is hidden.
    /// </summary>
    private bool CanShareParkingAddress() => NowLocationPrivacy.CanShareAddress(
        PrivacyRedactionEnabled,
        TryGetPreference(PreferenceKeys.ShareVehicleLocationForWeather, false),
        EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.VehicleLocation)));

    private static (double Latitude, double Longitude)? ParkingLocation(ReadingSnapshot? reading) =>
        NowLocationPrivacy.RoundedLocation(
            Number(reading, "latitude"), Number(reading, "longitude"));

    private static (double Latitude, double Longitude) ParkingBucket(
        (double Latitude, double Longitude) location) =>
        NowLocationPrivacy.CacheBucket(location.Latitude, location.Longitude);

    /// <summary>
    /// Why no address is drawn for this reading: lookup switched off by consent, a failed lookup
    /// still inside its retry backoff, a cached/offline reading that will not be looked up, or a
    /// lookup still in flight. Never an exception text, and never "finding" forever.
    /// </summary>
    private string? ParkingAddressUnavailableText(TripHistoryScope? scope, ReadingSnapshot? reading)
    {
        if (scope is null || ParkingLocation(reading) is not { } location)
        {
            return null;
        }

        if (!CanShareParkingAddress())
        {
            return Localized("NowAddressLookupOff", "Address lookup is off");
        }

        var bucket = ParkingBucket(location);
        var published = lastSnapshot?.Result;
        var cachedPath = published is not null && published.Scope == scope
            && (published.IsCached || published.IsOffline);
        // Age is the car's report time, not the fetch that carried a copy; a reading with no
        // report time at all is stale rather than fresh.
        var staleReading = ReportStale(reading, DateTimeOffset.UtcNow);
        if (cachedPath || staleReading)
        {
            return Localized("NowAddressUnavailable", "Address unavailable");
        }

        if (nowParkingAddressFailures.TryGetValue(scope, out var failure)
            && failure.Bucket == bucket
            && NowLocationPrivacy.FailureActive(failure.CheckedAt, DateTimeOffset.UtcNow))
        {
            return Localized("NowAddressUnavailable", "Address unavailable");
        }

        return Localized("NowAddressFinding", "Finding the address…");
    }

    private string? ParkingAddressFor(TripHistoryScope? scope, ReadingSnapshot? reading)
    {
        if (scope is null || ParkingLocation(reading) is not { } location
            || !nowParkingAddresses.TryGetValue(scope, out var saved)
            || saved.Bucket != ParkingBucket(location)
            || DateTimeOffset.UtcNow - saved.CheckedAt >= TimeSpan.FromDays(1))
        {
            return null;
        }

        return saved.Address;
    }

    private async Task RefreshParkingAddressAsync(
        SessionRefreshResult result, CancellationToken token)
    {
        if (!CanShareParkingAddress() || result.IsCached || result.IsOffline
            || result.Scope is not { } scope || session?.SelectedScope() != scope
            || ParkingLocation(result.Reading?.Snapshot) is not { } location)
        {
            return;
        }

        var bucket = ParkingBucket(location);
        var now = DateTimeOffset.UtcNow;
        if (nowParkingAddresses.TryGetValue(scope, out var cached)
            && cached.Bucket == bucket && now - cached.CheckedAt < TimeSpan.FromHours(24))
        {
            return;
        }

        // A transient geocoder failure backs off instead of being retried on every refresh.
        if (nowParkingAddressFailures.TryGetValue(scope, out var failure)
            && failure.Bucket == bucket
            && NowLocationPrivacy.FailureActive(failure.CheckedAt, now))
        {
            return;
        }

        var address = await ParkingGeocoder
            .LookupAsync(location.Latitude, location.Longitude, token).ConfigureAwait(false);
        if (token.IsCancellationRequested || session?.SelectedScope() != scope)
        {
            return;
        }

        if (address is null)
        {
            nowParkingAddressFailures[scope] = new(scope, bucket, DateTimeOffset.UtcNow);
            return;
        }

        nowParkingAddressFailures.TryRemove(scope, out _);
        nowParkingAddresses[scope] = new(scope, location, bucket, address, DateTimeOffset.UtcNow);
        Enqueue(() =>
        {
            if (lastSnapshot is not { } previous || previous.Result.Scope != scope)
            {
                return;
            }

            // Rebuild the detail cards from the published reading so the Now location card gains
            // the address now, not only on the next refresh; CarDetails updates as before.
            var reading = previous.Result.Reading?.Snapshot;
            var features = NowFeaturesOf(previous.EnabledFeatures);
            var rebuilt = NowDetailCards(
                reading, features, previous.Now.ChargingState,
                previous.Now.ChargeTargetPercentage, previous.Now.BatteryPercentage,
                previous.Now.BatteryText,
                VehicleReadouts.From(previous.Result).ChargingPowerWatts,
                Number(reading, VolvoProvider.EstimatedChargingTimeKey),
                previous.History, DateTimeOffset.UtcNow, previous.Result.Selected,
                previous.Result.Powertrain,
                previous.Now.DetailCards?.GetValueOrDefault(NowCardKind.Exceptions)?.Lines
                    ?? Array.Empty<string>());
            var nowSnapshot = previous.Now;
            if (previous.Now.DetailCards is { } cards
                && rebuilt.TryGetValue(NowCardKind.Location, out var locationCard))
            {
                var updated = new Dictionary<NowCardKind, NowDetailCard>(cards)
                {
                    [NowCardKind.Location] = locationCard
                };
                nowSnapshot = previous.Now with { DetailCards = updated };
            }

            Present(previous with
            {
                Now = nowSnapshot,
                CarDetails = CarDetailsOf(
                    scope, previous.Result.Reading?.Snapshot, SourceOf(scope.Provider))
            });
        });
    }
}
