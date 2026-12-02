using System.Globalization;
using System.Text;
using Hisingen.App.Views.Settings;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly PreferenceDescriptor<string> TibberHomeId =
        new("tibber_selected_home", string.Empty, value => value);
    private static readonly PreferenceDescriptor<string> PerificMeterId =
        new("perific_selected_meter", string.Empty, value => value);
    private static readonly CredentialScope TibberGrant = new(TibberPriceClientOptions.DefaultProviderName,
        TibberPriceClientOptions.DefaultAccountId, CredentialGrant.ApiKey);
    private static readonly CredentialScope PerificGrant = new(PerificPriceClientOptions.DefaultProviderName,
        PerificPriceClientOptions.DefaultAccountId, CredentialGrant.ApiKey);
    private static readonly EnergyHttpTransport EnergyTransport = new();
    private readonly SemaphoreSlim energySettingsGate = new(1);
    private TibberPriceClient? tibber;
    private PerificPriceClient? perific;
    private IReadOnlyList<TibberHome> tibberHomes = [];
    private IReadOnlyList<PerificMeter> perificMeters = [];
    private sealed record TibberPrices(string HomeId, string Currency, DateTimeOffset CheckedAt, IReadOnlyList<PriceSlot> Slots);
    private TibberPrices? tibberPrices;

    private async Task<SettingsActionResult> HandleEnergyProvider(ProviderSetupArgs request)
    {
        if (credentials is not { } store || preferences is not { } settings
            || request.Provider is not ("tibber" or "perific"))
        {
            return SettingsActionResult.Fail(Localized("Settings.Electricity.ProviderUnavailable",
                "This connection is not available."));
        }

        await energySettingsGate.WaitAsync();
        try
        {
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
                }
                else
                {
                    perific = null;
                    perificMeters = [];
                }

                if (isTibber)
                {
                    _ = RefreshEnergySettingsAsync();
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
                    _ = RefreshEnergySettingsAsync();
                }
            }

            var selected = choices.FirstOrDefault(choice => choice.Id == current);
            var message = selected is null
                ? Localized("Settings.Electricity.ProviderChooseSource", "Select a verified source.")
                : Localized("Settings.Electricity.ProviderSelected", "Using {0}.", selected.Name);
            if (!isTibber && request.Action == SettingsProviderAction.Refresh && selected is not null
                && perific is { } meters && await meters.FetchLatestAsync(selected.Id, token) is { } reading)
            {
                message = reading.DayImportedKwh is { } kwh
                    ? Localized("Settings.Electricity.PerificEnergyToday", "{0} kWh imported today · {1}",
                        kwh.ToString("0.##", CultureInfo.CurrentCulture), AgePhrase(reading.ObservedAt, DateTimeOffset.UtcNow))
                    : Localized("Settings.Electricity.PerificReading", "Meter last reported {0}.",
                        AgePhrase(reading.ObservedAt, DateTimeOffset.UtcNow));
            }

            return choices.Length > 0 ? new(true, message, choices, selected?.Id)
                : new(false, Localized("Settings.Electricity.ProviderNoSources", "No homes or meters were available."), []);
        }
        catch (Exception exception) when (exception is PriceProviderException or OperationCanceledException
            or IOException or UnauthorizedAccessException)
        {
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

    private async Task RefreshTibberPricesAsync(CancellationToken token)
    {
        var id = TryGetPreference(TibberHomeId, string.Empty);
        if (id.Length == 0 || credentials is not { } store)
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

        var prices = await supplier.FetchTodayTomorrowAsync(id, token).ConfigureAwait(false);
        if (ReferenceEquals(tibber, supplier) && TryGetPreference(TibberHomeId, string.Empty) == id)
        {
            tibberPrices = new TibberPrices(id, currency, now, prices);
        }
    }

    private sealed class EnergyHttpTransport : IPriceTransport
    {
        private readonly HttpClient http = TypedHttpClientFactory.Default.CreateClient(ClientNames.Price);

        public async Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            if (request.Uri.Scheme != Uri.UriSchemeHttps || !request.Uri.IsDefaultPort || request.Uri.UserInfo.Length != 0
                || request.Uri.IdnHost is not ("api.tibber.com" or "api.enegic.com"))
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
            return new PriceResponse((int)response.StatusCode,
                await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
    }
}
