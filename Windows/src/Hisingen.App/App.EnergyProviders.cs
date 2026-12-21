using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly PreferenceDescriptor<string> TibberHomeId =
        new("tibber_selected_home", string.Empty, value => value);
    private static readonly PreferenceDescriptor<string> PerificMeterId =
        new("perific_selected_meter", string.Empty, value => value);
    /// <summary>How many SEK one unit of a non-SEK Tibber home's currency buys. Zero means no
    /// conversion was configured, so that series is refused rather than relabelled as SEK.</summary>
    private static readonly PreferenceDescriptor<double> TibberSekPerCurrencyUnit =
        new("tibber_sek_per_currency_unit", 0d,
            value => double.IsFinite(value) && value > 0 ? value : 0d);
    /// <summary>A saved charge location id, or empty for the car's own reported position. Internal
    /// so the electricity Settings section writes the same key the forecast reads.</summary>
    internal static readonly PreferenceDescriptor<string> SolarForecastLocationId =
        new("solar_forecast_location_id", string.Empty, value => value.Trim());
    private static readonly CredentialScope TibberGrant = new(TibberPriceClientOptions.DefaultProviderName,
        TibberPriceClientOptions.DefaultAccountId, CredentialGrant.ApiKey);
    private static readonly CredentialScope PerificGrant = new(PerificPriceClientOptions.DefaultProviderName,
        PerificPriceClientOptions.DefaultAccountId, CredentialGrant.ApiKey);
    private static readonly CredentialScope EntsoeGrant = new("entsoe", "spot", CredentialGrant.ApiKey);
    private static readonly CredentialScope GridCarbonGrant = new("grid", "carbon", CredentialGrant.ApiKey);
    private static readonly EnergyHttpTransport EnergyTransport = new();
    private static readonly EntsoeDayAheadClient EntsoeClient = new(EnergyTransport);
    private static readonly SolarForecastClient SolarClient = new(EnergyTransport);
    private static readonly ElectricityMapsClient CarbonClient = new(EnergyTransport);
    private static readonly Lazy<EnergyPriceCache> EnergyPriceStore = new(() =>
        new EnergyPriceCache(Path.Combine(DataDirectory, "energy-prices.json")));
    private readonly SemaphoreSlim energySettingsGate = new(1);
    private TibberPriceClient? tibber;
    private PerificPriceClient? perific;
    private IReadOnlyList<TibberHome> tibberHomes = [];
    private IReadOnlyList<PerificMeter> perificMeters = [];
    private sealed record TibberPrices(string HomeId, string Currency, DateTimeOffset CheckedAt, IReadOnlyList<PriceSlot> Slots);
    private TibberPrices? tibberPrices;

    // The live home-power frame consumed by the latest auxiliary refresh, or null when that
    // refresh produced none. No socket is held between refreshes, so a failed or cancelled
    // consume clears this instead of leaving the previous frame on show as if it were live.
    private readonly TibberLiveStreamCache tibberLiveStreamCache = new();
    private TibberLiveMeasurement? tibberLiveMeasurement;
    private bool energyPricesBackfilled;
    private GridCarbonReading? gridCarbonReading;
    private DateTimeOffset gridCarbonCheckedAt;
    private string? gridCarbonZone;
    // Set after a failed Tibber call so an outage is not retried on every refresh pass.
    private DateTimeOffset tibberRetryAt;
    private sealed record SolarForecastReading(
        TripHistoryScope? Scope, string? PlaceId, SolarForecast Forecast);
    private SolarForecastReading? solarForecast;

    private async Task<SettingsActionResult> HandleEnergyProvider(ProviderSetupArgs request)
    {
        if (credentials is not { } store || preferences is not { } settings
            || request.Provider is not ("tibber" or "perific" or "entsoe"))
        {
            return SettingsActionResult.Fail(Localized("Settings.Electricity.ProviderUnavailable",
                "This connection is not available."));
        }

        if (request.Provider == "entsoe")
        {
            var result = request.Action switch
            {
                SettingsProviderAction.Disconnect => await SaveEuropeanSpotAsync(null, null, erase: true),
                SettingsProviderAction.Connect or SettingsProviderAction.Select =>
                    await SaveEuropeanSpotAsync(request.Secret, request.Login, erase: false),
                _ => SettingsActionResult.Fail(Localized("Settings.Electricity.ProviderUnavailable",
                    "This connection is not available."))
            };
            if (result.Succeeded)
            {
                AsyncFaults.FireAndForget("refresh-energy-settings", () => RefreshEnergySettingsAsync());
            }

            return result;
        }

        await energySettingsGate.WaitAsync();
        try
        {
            if (request.Provider == "tibber")
            {
                tibberRetryAt = default;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            var isTibber = request.Provider == "tibber";
            var sourceKey = isTibber ? TibberHomeId : PerificMeterId;
            if (request.Action == SettingsProviderAction.Disconnect)
            {
                store.Delete(isTibber ? TibberGrant : PerificGrant);
                settings.Set(sourceKey, string.Empty);
                if (isTibber)
                {
                    tibber = null;
                    tibberHomes = [];
                    tibberPrices = null;
                    tibberLiveMeasurement = null;
                    tibberLiveStreamCache.Clear();
                    ClearEnergyPrices(EnergyPriceKinds.Tibber);
                }
                else
                {
                    perific = null;
                    perificMeters = [];
                }

                if (isTibber)
                {
                    AsyncFaults.FireAndForget("refresh-energy-settings", () => RefreshEnergySettingsAsync());
                }
                return new(true, Localized("Settings.Electricity.ProviderDisconnected", "Disconnected."), []);
            }

            if (request.Action == SettingsProviderAction.Connect)
            {
                if (string.IsNullOrWhiteSpace(request.Secret) || (!isTibber && string.IsNullOrWhiteSpace(request.Login)))
                {
                    return SettingsActionResult.Fail(Localized("Settings.Electricity.ProviderCredentialsRequired",
                        "Enter the connection credentials."));
                }

                if (isTibber)
                {
                    var candidate = new TibberPriceClient(store, EnergyTransport);
                    tibberHomes = (await candidate.SetUpAsync(request.Secret, cancellationToken: token)).Homes;
                    tibber = candidate;
                    tibberPrices = null;
                    tibberLiveMeasurement = null;
                    tibberLiveStreamCache.Clear();
                    ClearEnergyPrices(EnergyPriceKinds.Tibber);
                }
                else
                {
                    var candidate = new PerificPriceClient(store, EnergyTransport);
                    perificMeters = (await candidate.SetUpAsync(request.Login!, request.Secret,
                        cancellationToken: token)).Meters;
                    perific = candidate;
                }
                settings.Set(sourceKey, string.Empty);
            }
            else if (request.Action == SettingsProviderAction.Refresh)
            {
                if (isTibber)
                {
                    if (tibber is { } supplier)
                    {
                        tibberHomes = await supplier.FetchHomesAsync(token);
                    }
                    else
                    {
                        await RestoreTibberAsync(store, token);
                    }
                }
                else if (perific is { } meterClient)
                {
                    perificMeters = await meterClient.FetchMetersAsync(token);
                }
                else
                {
                    var candidate = new PerificPriceClient(store, EnergyTransport);
                    if (await candidate.RestoreAsync(token) is { } restored)
                    {
                        perificMeters = restored.Meters;
                        perific = candidate;
                    }
                }
            }

            var choices = isTibber
                ? tibberHomes.Select(home => new EnergySourceChoice(home.Id, home.Name)).ToArray()
                : perificMeters.Select(meter => new EnergySourceChoice(meter.Id, meter.Name)).ToArray();
            var current = settings.Get(sourceKey);
            if (request.Action == SettingsProviderAction.Select)
            {
                if (request.SourceId is not { } id || !choices.Any(choice => choice.Id == id))
                {
                    return new(false, Localized("Settings.Electricity.ProviderChooseSource", "Select a verified source."),
                        choices, current);
                }

                settings.Set(sourceKey, id);
                current = id;
                if (isTibber)
                {
                    if (tibberPrices is { } previous && previous.HomeId != id)
                    {
                        tibberPrices = null;
                        tibberLiveMeasurement = null;
                        tibberLiveStreamCache.Clear();
                    }

                    ClearEnergyPrices(EnergyPriceKinds.Tibber);
                    AsyncFaults.FireAndForget("refresh-energy-settings", () => RefreshEnergySettingsAsync());
                }
            }

            var selected = choices.FirstOrDefault(choice => choice.Id == current);
            var message = selected is null
                ? Localized("Settings.Electricity.ProviderChooseSource", "Select a verified source.")
                : Localized("Settings.Electricity.ProviderSelected", "Using {0}.", selected.Name);
            if (!isTibber && selected is not null && perific is { } meters)
            {
                var summary = await PerificDaySummaryAsync(meters, selected.Id, token);
                if (summary is { HasEnergy: true } day)
                {
                    message = day.HasCost
                        ? string.Format(CultureInfo.CurrentCulture,
                            Localized("Settings.Electricity.PerificEnergyCostToday",
                                "{0} kWh imported today · {1} {2}"),
                            day.ImportedKwh.ToString("0.##", CultureInfo.CurrentCulture),
                            day.CostSek!.Value.ToString("0.00", CultureInfo.CurrentCulture),
                            day.Currency)
                        : string.Format(CultureInfo.CurrentCulture,
                            Localized("Settings.Electricity.PerificEnergyToday", "{0} kWh imported today"),
                            day.ImportedKwh.ToString("0.##", CultureInfo.CurrentCulture));
                }
                else if (await meters.FetchLatestAsync(selected.Id, token) is { } reading)
                {
                    message = PerificReadingStatus(reading);
                }
            }

            return choices.Length > 0 ? new(true, message, choices, selected?.Id)
                : new(false, Localized("Settings.Electricity.ProviderNoSources", "No homes or meters were available."), []);
        }
        catch (Exception exception) when (exception is PriceProviderException or OperationCanceledException
            or IOException or UnauthorizedAccessException)
        {
            StartupLog.Write("energy-prices", exception);
            return SettingsActionResult.Fail(Localized("Settings.Electricity.ProviderConnectionFailed",
                "The energy provider could not verify the connection."));
        }
        finally
        {
            energySettingsGate.Release();
        }
    }

    private async Task RestoreTibberAsync(IProtectedCredentialStore store, CancellationToken token)
    {
        if (store.Read(TibberGrant) is not { Length: > 0 } secret)
        {
            return;
        }

        var candidate = new TibberPriceClient(store, EnergyTransport);
        tibberHomes = (await candidate.SetUpAsync(secret, cancellationToken: token)).Homes;
        tibber = candidate;
    }

    /// <summary>
    /// Restores the last verified series once per process. A series is used only when its kind,
    /// zone or home and token fingerprint still match, and its slots never become "current" by
    /// themselves: a stale series has no slot covering now, so the planner reads no current price.
    /// </summary>
    private void BackfillEnergyPrices()
    {
        if (energyPricesBackfilled)
        {
            return;
        }

        energyPricesBackfilled = true;
        try
        {
            if (spotPrices is null)
            {
                var zone = TryGetPreference(SettingsPreferences.PriceZone, "SE3");
                if (EnergyPriceStore.Value.Read(EnergyPriceKinds.SwedishSpot, zone.Trim(), "SEK")
                    is { Slots.Count: > 0 } savedSpot)
                {
                    spotPrices = new(zone, savedSpot.CheckedAt,
                        savedSpot.Slots.Select(slot => slot.ToPlannerSlot()).ToArray());
                }
            }

            if (europeanSpotPrices is null
                && EuropeanSpotZoneFromPreference() is { } europeanZone
                && credentials?.Read(EntsoeGrant) is { Length: > 0 } europeanToken
                && EnergyPriceStore.Value.Read(EnergyPriceKinds.EuropeanSpot,
                    EnergyPriceCache.Identity(europeanZone.RawValue(), europeanToken))
                    is { Slots.Count: > 0 } savedEuropean)
            {
                europeanSpotPrices = new(europeanZone.RawValue(),
                    savedEuropean.Currency ?? europeanZone.CurrencyCode(), savedEuropean.CheckedAt,
                    savedEuropean.Slots.Select(slot => slot.ToPlannerSlot()).ToArray());
            }

            if (tibberPrices is null)
            {
                var homeId = TryGetPreference(TibberHomeId, string.Empty);
                if (homeId.Length > 0
                    && credentials?.Read(TibberGrant) is { Length: > 0 } tibberToken
                    && EnergyPriceStore.Value.Read(EnergyPriceKinds.Tibber,
                        EnergyPriceCache.Identity(homeId, tibberToken)) is { Slots.Count: > 0 } savedTibber)
                {
                    tibberPrices = new(homeId, savedTibber.Currency ?? string.Empty,
                        savedTibber.CheckedAt, savedTibber.Slots);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException)
        {
            StartupLog.Write("energy-backfill", exception);
        }
    }

    private static void ClearEnergyPrices(string kind)
    {
        try
        {
            EnergyPriceStore.Value.ClearKind(kind);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write("energy-prices-clear", exception);
        }
    }

    private void PersistEnergyPrices(string kind, string identity, string? currency,
        DateTimeOffset checkedAt, IReadOnlyList<PriceSlot> slots)
    {
        try
        {
            EnergyPriceStore.Value.Write(new EnergyPriceSeries(kind, identity, currency, checkedAt, slots));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write("energy-prices-save", exception);
        }
    }

    /// <summary>A failure stays inside: the planner falls back to the spot series, which an
    /// escaping exception would skip.</summary>
    private async Task RefreshTibberPricesAsync(CancellationToken token)
    {
        if (TibberIsBackingOff())
        {
            return;
        }

        try
        {
            await FetchTibberPricesAsync(token).ConfigureAwait(false);
        }
        catch (Exception exception) when (!token.IsCancellationRequested
            && exception is PriceProviderException or IOException or UnauthorizedAccessException
                or System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            tibberRetryAt = DateTimeOffset.UtcNow + EnergyFreshness.FailureRetry;
            StartupLog.Write("tibber-prices", exception);
        }
    }

    private bool TibberIsBackingOff()
    {
        var wait = tibberRetryAt - DateTimeOffset.UtcNow;
        return wait > TimeSpan.Zero && wait <= EnergyFreshness.FailureRetry;
    }

    private async Task FetchTibberPricesAsync(CancellationToken token)
    {
        var id = TryGetPreference(TibberHomeId, string.Empty);
        if (id.Length == 0 || credentials is not { } store || preferences is not { } settings)
        {
            return;
        }

        TibberPriceClient? supplier;
        TibberHome? home;
        await energySettingsGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (tibber is null)
            {
                await RestoreTibberAsync(store, token).ConfigureAwait(false);
            }

            supplier = tibber;
            home = tibberHomes.FirstOrDefault(home => home.Id == id);
        }
        finally
        {
            energySettingsGate.Release();
        }

        var now = DateTimeOffset.UtcNow;
        if (supplier is null || home?.Currency is not { Length: > 0 } currency
            || (tibberPrices is { } cached && cached.HomeId == id && now - cached.CheckedAt < TimeSpan.FromMinutes(30)))
        {
            return;
        }

        var fetched = await supplier.FetchTodayTomorrowAsync(id, token).ConfigureAwait(false);
        var homeCurrency = EnergyCurrencyGuard.Normalize(currency) ?? currency;
        if (!EnergyCurrencyGuard.TryConvertToSek(
                fetched, homeCurrency, TryGetPreference(TibberSekPerCurrencyUnit, 0d), out var prices))
        {
            // The home bills in another currency and no explicit SEK rate was configured. No
            // price may reach the SEK planner; keep the currency visible and the series empty.
            if (ReferenceEquals(tibber, supplier) && TryGetPreference(TibberHomeId, string.Empty) == id)
            {
                tibberPrices = new TibberPrices(id, homeCurrency, now, []);
            }

            return;
        }

        prices = ApplyTibberFees(prices, homeCurrency, settings);
        if (ReferenceEquals(tibber, supplier) && TryGetPreference(TibberHomeId, string.Empty) == id)
        {
            tibberPrices = new TibberPrices(id, "SEK", now, prices);
            if (credentials.Read(TibberGrant) is { Length: > 0 } storedToken)
            {
                PersistEnergyPrices(EnergyPriceKinds.Tibber,
                    EnergyPriceCache.Identity(id, storedToken), "SEK", now, prices);
            }
        }
    }

    /// <summary>Consumes one live Tibber frame for this auxiliary refresh: resolve the stream
    /// metadata (cached per home, see <see cref="TibberLiveStreamCache"/>), open the subscription,
    /// read its first measurement and close the socket again. Nothing is held between refreshes,
    /// so suppression, a vehicle switch or suspend can only abandon a consume, never strand a
    /// socket. A missing reader, a refused or timed-out stream and a stale first frame all read
    /// as absent: the caller clears the stored measurement rather than showing the last frame.</summary>
    private async Task RefreshTibberLiveMeasurementAsync(CancellationToken token)
    {
        tibberLiveMeasurement = null;
        var homeId = TryGetPreference(TibberHomeId, string.Empty);
        if (homeId.Length == 0 || credentials is not { } store)
        {
            return;
        }

        var tibberToken = store.Read(TibberGrant);
        if (string.IsNullOrWhiteSpace(tibberToken))
        {
            tibberLiveStreamCache.Clear();
            return;
        }

        // Six seconds inside the auxiliary refresh's eight: metadata, handshake and the first
        // frame must fit well inside it, and a slower answer is absent this refresh, not late.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            TibberPriceClient? supplier;
            await energySettingsGate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if (tibber is null && !TibberIsBackingOff())
                {
                    await RestoreTibberAsync(store, timeout.Token).ConfigureAwait(false);
                }

                supplier = tibber;
            }
            finally
            {
                energySettingsGate.Release();
            }

            if (supplier is null)
            {
                return;
            }

            var client = supplier;
            var measurement = await ConsumeTibberLiveMeasurementAsync(
                tibberLiveStreamCache, homeId, tibberToken,
                (id, streamToken) => client.FetchLiveStreamAsync(id, streamToken),
                connector: null, () => DateTimeOffset.UtcNow, timeout.Token).ConfigureAwait(false);
            if (measurement is not null && ReferenceEquals(tibber, supplier)
                && TryGetPreference(TibberHomeId, string.Empty) == homeId
                && store.Read(TibberGrant) == tibberToken)
            {
                tibberLiveMeasurement = measurement;
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StartupLog.Write("tibber-live-refresh", exception);
        }
    }

    /// <summary>One consume, with the metadata fetch and the socket behind seams so a fixture can
    /// script both. The first frame <see cref="TibberLiveClient.ReadAsync"/> returns is already a
    /// measurement (it skips protocol frames), so no held subscription is needed to learn the
    /// current power. Every expected failure returns null: the socket is closed by
    /// <see cref="TibberLiveClient.OpenAsync"/> on a failed open and in the finally below after a
    /// successful one, including when the read is cancelled or refused.</summary>
    internal static async Task<TibberLiveMeasurement?> ConsumeTibberLiveMeasurementAsync(
        TibberLiveStreamCache cache, string homeId, string token,
        Func<string, CancellationToken, Task<TibberLiveStream>> fetchStreamAsync,
        ITibberSocketConnector? connector, Func<DateTimeOffset> now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(fetchStreamAsync);
        ArgumentNullException.ThrowIfNull(now);
        if (string.IsNullOrWhiteSpace(homeId) || string.IsNullOrWhiteSpace(token))
        {
            cache.Clear();
            return null;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!cache.TryGet(homeId, token, now(), out var stream))
            {
                stream = await fetchStreamAsync(homeId, cancellationToken).ConfigureAwait(false);
                // A successful answer is cached whether the reader is enabled or not, so a home
                // without one costs one metadata call per cache window, not one per refresh. A
                // failed fetch throws before this line and is retried next refresh.
                cache.Store(homeId, token, stream, now());
            }

            if (!stream.RealTimeEnabled)
            {
                return null;
            }

            TibberLiveClient? live = null;
            try
            {
                live = await TibberLiveClient.OpenAsync(
                    stream.Url, token, homeId, connector, cancellationToken).ConfigureAwait(false);
                var measurement = await live.ReadAsync(cancellationToken).ConfigureAwait(false);
                return measurement is not null && measurement.IsCurrent(now())
                    && double.IsFinite(measurement.PowerW)
                    ? measurement : null;
            }
            finally
            {
                live?.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation by the caller's token or timeout: absent this refresh, not a fault.
            return null;
        }
        catch (Exception exception) when (exception is PriceProviderException or IOException
            or UnauthorizedAccessException)
        {
            StartupLog.Write("energy-prices", exception);
            return null;
        }
    }

    /// <summary>The live home-power phrase for one measurement, or empty when its power is not a
    /// usable number. Positive watts are the grid meter's momentary import; a negative reading
    /// is the same meter exporting, the same signed reading the Perific line phrases.</summary>
    internal static string TibberLivePowerLine(
        TibberLiveMeasurement measurement, string importFormat, string exportFormat, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        ArgumentNullException.ThrowIfNull(culture);
        if (!double.IsFinite(measurement.PowerW))
        {
            return string.Empty;
        }

        return measurement.PowerW >= 0
            ? string.Format(culture, importFormat, measurement.ImportKw.ToString("0.##", culture))
            : string.Format(culture, exportFormat, (-measurement.PowerW / 1_000).ToString("0.##", culture));
    }

    /// <summary>The stream metadata for one home and token. RealTimeEnabled and the subscription
    /// URL change only when the home's live reader pairing changes, so an answer is trusted for
    /// thirty minutes (the window the price path already trusts a Tibber series for) and a home
    /// or token change misses immediately. The token is compared here, never logged.</summary>
    internal sealed class TibberLiveStreamCache
    {
        private static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(30);

        private string? homeId;
        private string? token;
        private TibberLiveStream? stream;
        private DateTimeOffset fetchedAt;

        public bool TryGet(string homeId, string token, DateTimeOffset now,
            [NotNullWhen(true)] out TibberLiveStream? stream)
        {
            if (this.homeId == homeId && this.token == token && this.stream is not null
                && now - fetchedAt < MaximumAge)
            {
                stream = this.stream;
                return true;
            }

            stream = null;
            return false;
        }

        public void Store(string homeId, string token, TibberLiveStream stream, DateTimeOffset now)
        {
            this.homeId = homeId;
            this.token = token;
            this.stream = stream;
            fetchedAt = now;
        }

        public void Clear()
        {
            homeId = null;
            token = null;
            stream = null;
            fetchedAt = default;
        }
    }

    /// <summary>
    /// Keeps the cached Tibber series all-in but free of the grid company's transfer fee. The fee
    /// is billed once by whoever builds the final series: the planner adds it for its chart and
    /// cost, and <see cref="CurrentPriceSlots"/> adds it for the supplier card. The charger's flat
    /// network fee is used only when no applicable grid tariff is configured, so the two never stack.
    /// </summary>
    private IReadOnlyList<PriceSlot> ApplyTibberFees(
        IReadOnlyList<PriceSlot> prices, string? currency, PreferencesStore settings)
    {
        if (TryGetPreference(SettingsPreferences.RateMode, "fixed") != "automatic")
        {
            return prices;
        }

        var tariff = SettingsPreferences.ReadGridTariff(settings);
        if (tariff.HasFee
            && (string.IsNullOrEmpty(currency) || string.Equals(currency, tariff.CurrencyCode,
                StringComparison.OrdinalIgnoreCase)))
        {
            return prices;
        }

        var fee = session?.SelectedScope() is { } scope && ReadNowChargerPair(scope) is { } pair
            ? pair.NetworkFeeOrePerKwh : 0;
        return fee > 0 && (string.IsNullOrEmpty(currency)
            || string.Equals(currency, "SEK", StringComparison.OrdinalIgnoreCase))
            ? PriceSlots.AddFlatFee(prices, fee)
            : prices;
    }

    /// <summary>Prices the meter's own hours with a real series and sums them. The register call
    /// is made even when no series is configured, so the card still shows energy; a missing price
    /// leaves the cost unknown instead of guessing one.</summary>
    private async Task<PerificPriceSummary?> PerificDaySummaryAsync(
        PerificPriceClient client, string meterId, CancellationToken token)
    {
        try
        {
            var meter = perificMeters.FirstOrDefault(item => item.Id == meterId);
            var hours = await client.FetchTodayTomorrowAsync(
                meterId, CurrentPriceSlots(), meter?.TimeZoneIdentifier, token).ConfigureAwait(false);
            var summary = PerificPriceSummaryExtensions.Summarize(hours);
            return summary.MeteredHours > 0 ? summary : null;
        }
        catch (Exception exception) when (exception is PriceProviderException or OperationCanceledException
            or IOException or UnauthorizedAccessException)
        {
            // A cancelled caller token is logged once as the provider Fail by the caller; faults log here.
            if (exception is not OperationCanceledException)
            {
                StartupLog.Write("energy-prices", exception);
            }

            return null;
        }
    }

    /// <summary>The Settings status for a meter with no priced day yet: when it last reported,
    /// plus the live import or export and the day's imported total when the packet carries them.
    /// Without a live reading the status is the age alone; no zero is invented for a silent meter.</summary>
    private string PerificReadingStatus(PerificLatestReading reading)
    {
        var message = Localized("Settings.Electricity.PerificReading", "Meter last reported {0}.",
            AgePhrase(reading.ObservedAt, DateTimeOffset.UtcNow));
        if (!reading.HasLiveReading)
        {
            return message;
        }

        var live = PerificLivePowerSuffix(reading,
            Localized("Settings.Electricity.PerificLiveImport", "{0} kW imported now"),
            Localized("Settings.Electricity.PerificLiveExport", "{0} kW exported now"),
            CultureInfo.CurrentCulture);
        if (live.Length > 0)
        {
            message += " · " + live;
        }

        if (reading.DayImportedKwh is { } dayImported && double.IsFinite(dayImported))
        {
            message += " · " + string.Format(CultureInfo.CurrentCulture,
                Localized("Settings.Electricity.PerificEnergyToday", "{0} kWh imported today"),
                dayImported.ToString("0.##", CultureInfo.CurrentCulture));
        }

        return message;
    }

    /// <summary>The live power phrase for one reading, or empty when the reading carries no live
    /// phase pair. Importing reads positive net watts; exporting reads the negative side.</summary>
    internal static string PerificLivePowerSuffix(
        PerificLatestReading reading, string importFormat, string exportFormat, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(culture);
        if (!reading.HasLiveReading)
        {
            return string.Empty;
        }

        return reading.NetWatts >= 0
            ? string.Format(culture, importFormat, reading.ImportKw.ToString("0.##", culture))
            : string.Format(culture, exportFormat, reading.ExportKw.ToString("0.##", culture));
    }

    /// <summary>The all-in series the supplier card can price against: Tibber's slots when they
    /// were fetched, otherwise the market series with the reader's policy. The grid transfer fee is
    /// added here once, because the cached series deliberately holds the raw supplier price.</summary>
    private IReadOnlyList<PriceSlot> CurrentPriceSlots()
    {
        BackfillEnergyPrices();
        var selectedHome = TryGetPreference(TibberHomeId, string.Empty);
        var tariff = preferences is { } settings ? SettingsPreferences.ReadGridTariff(settings) : GridTariff.None;
        var networkFee = session?.SelectedScope() is { } scope && ReadNowChargerPair(scope) is { } pair
            ? pair.NetworkFeeOrePerKwh : 0;
        if (tibberPrices is { } cached && cached.HomeId == selectedHome)
        {
            // A supplier series in another currency cannot price a SEK session, even when an
            // explicit conversion was not configured. Only a converted series is labelled SEK.
            if (!EnergyCurrencyGuard.IsSek(cached.Currency))
            {
                return Array.Empty<PriceSlot>();
            }

            if (tariff.HasFee && (string.IsNullOrEmpty(cached.Currency)
                || string.Equals(cached.Currency, tariff.CurrencyCode, StringComparison.OrdinalIgnoreCase)))
            {
                return PriceSlots.AddFee(cached.Slots, tariff);
            }

            return networkFee > 0 && (string.IsNullOrEmpty(cached.Currency)
                || string.Equals(cached.Currency, "SEK", StringComparison.OrdinalIgnoreCase))
                ? PriceSlots.AddFlatFee(cached.Slots, networkFee)
                : cached.Slots;
        }

        if (spotPrices is not { } market || market.Slots.Count == 0
            || TryGetPreference(SettingsPreferences.MarketCountry, "sweden") != "sweden"
            || market.Zone != TryGetPreference(SettingsPreferences.PriceZone, "SE3"))
        {
            return Array.Empty<PriceSlot>();
        }

        var policy = new ElectricityRatePolicy(ElectricityRateMode.Automatic,
            TryGetPreference(SettingsPreferences.Markup, 0d), TryGetPreference(SettingsPreferences.OtherCharges, 0d),
            TryGetPreference(PreferenceKeys.ElectricityIncludesVat, false));
        var spotFee = tariff.HasFee && tariff.CurrencyCode == "SEK" ? tariff : GridTariff.None;
        return market.Slots.Select(slot => new PriceSlot(
            slot.Start, slot.End,
            policy.RetailPrice(slot.SekPerKwh) + spotFee.AverageFeePerKwh(slot.Start, slot.End),
            null, "Spot")).ToArray();
    }

    /// <summary>Live grid carbon for the active market. The reader's key lives in protected
    /// storage; without one, or without a zone this build maps, nothing is requested.</summary>
    internal GridCarbonReading? LiveGridCarbon =>
        TryGetPreference(SettingsPreferences.HasGridCarbonKey, false)
        && EnergyFreshness.GridCarbonIsCurrent(
            gridCarbonCheckedAt, gridCarbonZone, SelectedGridCarbonZone(), DateTimeOffset.UtcNow)
            ? gridCarbonReading : null;

    /// <summary>The last solar forecast fetched for the selected car, when the reader shares its
    /// position with the vehicle weather feature. Another car's forecast, one past its stale
    /// lifetime, or one kept after location sharing was switched off reads as absent.</summary>
    internal SolarForecast? LiveSolarForecast =>
        solarForecast is { } held && held.Scope == session?.SelectedScope() && CanShareWeatherLocation()
        && EnergyFreshness.SolarForecastIsCurrent(held.Forecast.FetchedAt, DateTimeOffset.UtcNow)
            ? held.Forecast : null;

    /// <summary>The live home-power measurement consumed by the latest auxiliary refresh, when
    /// that refresh read one. A refresh that reads none clears it, so a shown figure is never
    /// the previous refresh's frame.</summary>
    internal TibberLiveMeasurement? LiveTibberMeasurement => tibberLiveMeasurement;

    /// <summary>Refreshes the per-refresh energy extras that no other workstream owns: live grid
    /// carbon, the solar forecast and one consumed Tibber live frame. All are best effort and
    /// bounded, so a missing third-party answer never holds up a vehicle refresh.</summary>
    private async Task RefreshEnergyAuxiliaryAsync(TripHistoryScope scope, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await Task.WhenAll(
                RefreshGridCarbonAsync(timeout.Token),
                RefreshSolarForecastAsync(scope, timeout.Token),
                RefreshTibberLiveMeasurementAsync(timeout.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StartupLog.Write("energy-auxiliary", exception);
        }
    }

    private async Task RefreshGridCarbonAsync(CancellationToken token)
    {
        if (!TryGetPreference(SettingsPreferences.HasGridCarbonKey, false)
            || credentials is not { } store || store.Read(GridCarbonGrant) is not { Length: > 0 } key)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var zoneId = SelectedGridCarbonZone();
        if (gridCarbonReading is not null && gridCarbonZone == zoneId
            && now - gridCarbonCheckedAt < TimeSpan.FromMinutes(10))
        {
            return;
        }

        if (zoneId is null)
        {
            return;
        }

        var reading = await CarbonClient.FetchAsync(zoneId, key, token).ConfigureAwait(false);
        if (reading is not null)
        {
            gridCarbonReading = reading;
            gridCarbonCheckedAt = now;
            gridCarbonZone = zoneId;
        }
    }

    private string? SelectedGridCarbonZone()
    {
        if (TryGetPreference(SettingsPreferences.MarketCountry, "sweden") == "sweden")
        {
            var zone = GridTariffZones.PriceZoneFor(TryGetPreference(SettingsPreferences.PriceZone, "SE3"))
                ?? PlannerZone.Se3;
            return ElectricityMapsClient.ZoneId(zone);
        }

        return EuropeanSpotZoneFromPreference() is { } european
            ? ElectricityMapsClient.ZoneId(european) : null;
    }

    private async Task RefreshSolarForecastAsync(TripHistoryScope scope, CancellationToken token)
    {
        if (!CanShareWeatherLocation()
            || lastSnapshot?.Result is not { } shown || shown.Scope != scope
            || shown.Reading?.Snapshot is not { } reading
            || WeatherLocation(reading) is not { } location)
        {
            return;
        }

        var place = SolarPlace(scope, location);
        if (solarForecast is { } cached && cached.Scope == scope
            && cached.PlaceId == place.Id
            && DateTimeOffset.UtcNow - (cached.Forecast.FetchedAt ?? DateTimeOffset.MinValue)
                < TimeSpan.FromMinutes(20))
        {
            return;
        }

        var kwp = TryGetPreference(SettingsPreferences.SolarKwp, 0d);
        SolarArray? array = kwp > 0
            ? new SolarArray(TryGetPreference(SettingsPreferences.SolarTilt, 35d),
                TryGetPreference(SettingsPreferences.SolarAzimuth, 0d), kwp)
            : null;
        var forecast = await SolarClient.FetchAsync(
            place.Latitude, place.Longitude, array, token).ConfigureAwait(false);
        if (forecast is not null && session?.SelectedScope() == scope)
        {
            solarForecast = new SolarForecastReading(scope, place.Id, forecast);
        }
    }

    /// <summary>The saved charge location the reader selected, or the car's own position when no
    /// saved place matches. A saved id whose coordinates are unknown falls back to the car rather
    /// than requesting a forecast for a fabricated point.</summary>
    private SolarForecastPlace SolarPlace(
        TripHistoryScope scope, (double Latitude, double Longitude) vehicle)
    {
        var selected = TryGetPreference(SolarForecastLocationId, string.Empty);
        if (selected.Length == 0)
        {
            return SolarForecastPlace.Vehicle(vehicle.Latitude, vehicle.Longitude);
        }

        var saved = polestarProvider?.CarData(scope)?.ChargeLocations?
            .FirstOrDefault(location => string.Equals(location.Id, selected, StringComparison.Ordinal));
        if (saved is { Latitude: { } latitude, Longitude: { } longitude }
            && double.IsFinite(latitude) && double.IsFinite(longitude)
            && latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180)
        {
            return SolarForecastPlace.Saved(saved.Id, saved.Name ?? saved.Id, latitude, longitude);
        }

        return SolarForecastPlace.Vehicle(vehicle.Latitude, vehicle.Longitude);
    }

    /// <summary>The saved charge locations the Settings picker may offer for the solar forecast:
    /// the selected car's places with usable coordinates, the same list <see cref="SolarPlace"/>
    /// resolves against. A place without coordinates cannot be forecast for, so it is not offered.</summary>
    internal IReadOnlyList<EnergySourceChoice> SolarForecastLocationChoices()
    {
        if (session?.SelectedScope() is not { } scope)
        {
            return [];
        }

        var places = polestarProvider?.CarData(scope)?.ChargeLocations;
        if (places is null)
        {
            return [];
        }

        return places
            .Where(place => place.Latitude is { } latitude && place.Longitude is { } longitude
                && double.IsFinite(latitude) && double.IsFinite(longitude)
                && latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180)
            .Select(place => new EnergySourceChoice(place.Id,
                string.IsNullOrWhiteSpace(place.Name) ? place.Id : place.Name))
            .ToArray();
    }

    private async Task RestoreEnergyProvidersAsync()
    {
        if (credentials is not { } store || preferences is null)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            if (tibber is null)
            {
                await RestoreTibberAsync(store, timeout.Token).ConfigureAwait(false);
            }

            if (perific is null)
            {
                var candidate = new PerificPriceClient(store, EnergyTransport);
                if (await candidate.RestoreAsync(timeout.Token).ConfigureAwait(false) is { } restored)
                {
                    perific = candidate;
                    perificMeters = restored.Meters;
                }
            }
        }
        catch (Exception exception) when (exception is PriceProviderException or OperationCanceledException
            or IOException or UnauthorizedAccessException)
        {
            StartupLog.Write("energy-provider-restore", exception);
        }
    }

    /// <summary>
    /// European day-ahead slots for the automatic price path. The caller hands these to the
    /// planner when the selected market is not Sweden; a token and a zone must both be configured,
    /// and nothing is guessed from the car's position.
    /// </summary>
    internal async Task<(IReadOnlyList<PlannerPriceSlot> Slots, string? Currency)>
        FetchEuropeanSpotSlotsAsync(CancellationToken token)
    {
        if (TryGetPreference(SettingsPreferences.MarketCountry, "sweden") == "sweden"
            || TryGetPreference(SettingsPreferences.RateMode, "fixed") != "automatic"
            || TryGetPreference(SettingsPreferences.ElectricityProvider, "other") == "tibber"
            || EuropeanSpotZoneFromPreference() is not { } zone
            || credentials is not { } store || store.Read(EntsoeGrant) is not { Length: > 0 } authToken)
        {
            return ([], null);
        }

        var prices = await EntsoeClient.FetchAsync(zone, authToken, token).ConfigureAwait(false);
        if (prices is null || prices.Points.Count == 0)
        {
            return ([], null);
        }

        // The market series stays raw: the planner applies the reader's markup and VAT when it
        // reads the cache, so editing the markup re-prices the same stored day-ahead answer. The
        // grid transfer fee is added once after that retail figure. The server's own currency
        // travels beside the slots; a zone's expected code is only the fallback.
        return (prices.Points.Select(point => point.ToPlannerSlot()).ToArray(), prices.Currency);
    }

    /// <summary>
    /// Historical market slots for per-session backfill. The selected source is the same one the
    /// planner reads: Tibber pages back through its API, Sweden reads the day files, and other
    /// markets use the ENTSO-E day-ahead client. A missing credential returns no slots rather than
    /// borrowing another source's prices.
    /// </summary>
    internal async Task<IReadOnlyList<PlannerPriceSlot>> HistoricalMarketSlotsAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken token)
    {
        if (preferences is null || to <= from
            || TryGetPreference(SettingsPreferences.RateMode, "fixed") != "automatic")
        {
            return [];
        }

        var provider = TryGetPreference(SettingsPreferences.ElectricityProvider, "other");
        if (string.Equals(provider, "tibber", StringComparison.OrdinalIgnoreCase))
        {
            var id = TryGetPreference(TibberHomeId, string.Empty);
            var home = tibberHomes.FirstOrDefault(item => item.Id == id);
            if (id.Length > 0 && credentials is not null && tibber != null
                && home?.Currency is { Length: > 0 } currency)
            {
                var fetched = await tibber.FetchPricesAsync(id, from, to, token).ConfigureAwait(false);
                var homeCurrency = EnergyCurrencyGuard.Normalize(currency) ?? currency;
                if (EnergyCurrencyGuard.TryConvertToSek(
                        fetched, homeCurrency, TryGetPreference(TibberSekPerCurrencyUnit, 0d), out var prices))
                {
                    return ApplyTibberFees(prices, homeCurrency, preferences)
                        .Select(slot => slot.ToPlannerSlot())
                        .ToArray();
                }
            }

            // The planner already falls back to Swedish spot when a Tibber home cannot answer.
            if (TryGetPreference(SettingsPreferences.MarketCountry, "sweden") != "sweden")
            {
                return [];
            }
        }

        if (TryGetPreference(SettingsPreferences.MarketCountry, "sweden") == "sweden")
        {
            var zone = TryGetPreference(SettingsPreferences.PriceZone, "SE3");
            var days = new List<PlannerPriceSlot>();
            var startDay = TimeZoneInfo.ConvertTime(from, Stockholm).Date;
            var endDay = TimeZoneInfo.ConvertTime(to, Stockholm).Date;
            for (var day = startDay; day <= endDay; day = day.AddDays(1))
            {
                days.AddRange(await ReadSpotDayAsync(zone, day, token).ConfigureAwait(false));
            }

            return days.OrderBy(slot => slot.Start).ToArray();
        }

        if (EuropeanSpotZoneFromPreference() is { } zoneId
            && credentials?.Read(EntsoeGrant) is { Length: > 0 } authToken)
        {
            var prices = await EntsoeClient.FetchAsync(zoneId, authToken, from, to, token).ConfigureAwait(false);
            return prices?.Points.Select(point => point.ToPlannerSlot()).ToArray() ?? [];
        }

        return [];
    }

    /// <summary>Validates and stores the ENTSO-E token and zone the European spot path reads. The
    /// Settings form sends both; nothing here is written without a verified token.</summary>
    internal async Task<SettingsActionResult> SaveEuropeanSpotAsync(
        string? token, string? zoneId, bool erase, CancellationToken cancellationToken = default)
    {
        if (credentials is not { } store)
        {
            return SettingsActionResult.Fail(
                Localized("Settings.Electricity.ProviderUnavailable", "This connection is not available."));
        }

        if (erase)
        {
            store.Delete(EntsoeGrant);
            preferences?.Set(SettingsPreferences.EuropeanSpotZone, string.Empty);
            preferences?.Set(SettingsPreferences.HasEuropeanSpotKey, false);
            europeanSpotPrices = null;
            ClearEnergyPrices(EnergyPriceKinds.EuropeanSpot);
            return SettingsActionResult.Ok(
                Localized("Settings.Electricity.EntsoeRemoved", "The European spot connection was removed."));
        }

        if (EuropeanSpotZones.FromRaw(zoneId) is not { } zone || string.IsNullOrWhiteSpace(token))
        {
            return SettingsActionResult.Fail(
                Localized("Settings.Electricity.EntsoeZoneRequired", "Choose a price zone and enter a token."));
        }

        var outcome = await EntsoeClient.VerifyAsync(zone, token!, cancellationToken).ConfigureAwait(false);
        switch (outcome.Outcome)
        {
            case EntsoeDayAheadOutcome.Prices:
                store.Write(EntsoeGrant, token!.Trim());
                preferences?.Set(SettingsPreferences.EuropeanSpotZone, zone.RawValue());
                preferences?.Set(SettingsPreferences.HasEuropeanSpotKey, true);
                // A new token or zone must not read an earlier token's or zone's series.
                europeanSpotPrices = null;
                ClearEnergyPrices(EnergyPriceKinds.EuropeanSpot);
                return SettingsActionResult.Ok(Localized("Settings.Electricity.EntsoeSaved",
                    "Day-ahead prices verified for {0}.", zone.RawValue()));
            case EntsoeDayAheadOutcome.Rejected:
                return SettingsActionResult.Fail(
                    Localized("Settings.Electricity.EntsoeTokenRefused", "The token was not accepted."));
            default:
                return SettingsActionResult.Fail(Localized("Settings.Electricity.EntsoeUnavailable",
                    "ENTSO-E could not be reached. Nothing was saved."));
        }
    }

    private EuropeanSpotZone? EuropeanSpotZoneFromPreference() =>
        EuropeanSpotZones.FromRaw(TryGetPreference(SettingsPreferences.EuropeanSpotZone, string.Empty));

    private sealed class EnergyHttpTransport : IPriceTransport
    {
        private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
        {
            "api.tibber.com",
            "api.enegic.com",
            "api.easee.com",
            "api.zaptec.com",
            "api.nexblue.com",
            "web-api.tp.entsoe.eu",
            "api.open-meteo.com",
            "api.electricitymap.org"
        };

        private readonly HttpClient http = TypedHttpClientFactory.Default.CreateClient(ClientNames.Price);

        public async Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            if (request.Uri.Scheme != Uri.UriSchemeHttps || !request.Uri.IsDefaultPort || request.Uri.UserInfo.Length != 0
                || !AllowedHosts.Contains(request.Uri.IdnHost))
            {
                throw new InvalidOperationException("The energy provider endpoint is unavailable.");
            }

            using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Uri);
            if (request.Body is { } body)
            {
                message.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            foreach (var (name, value) in request.Headers)
            {
                if (!name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    message.Headers.TryAddWithoutValidation(name, value);
                }
            }

            using var response = await http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            var retry = response.Headers.RetryAfter;
            return new PriceResponse((int)response.StatusCode,
                await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))
            {
                RetryAfter = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow)
            };
        }
    }
}
