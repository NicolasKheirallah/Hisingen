using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hisingen.Persistence.Security;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// Owns one Home Assistant connection, the discovery it produced and its endpoint-bound grant.
/// </summary>
public sealed class HomeAssistantSessionHost
{
    private static readonly CredentialScope Grant = new(HomeAssistantClientOptions.DefaultProviderName,
        HomeAssistantClientOptions.DefaultAccountId, CredentialGrant.ApiKey);

    private sealed record SavedGrant(string Endpoint, string Token);

    private readonly object gate = new();
    private readonly IProtectedCredentialStore credentials;
    private readonly Func<Uri, string, IHomeAssistantTransport> transportFactory;
    private readonly IHomeAssistantTiming? timing;

    private volatile HomeAssistantClient? client;
    private volatile HomeAssistantDiscovery? lastDiscovery;
    private IHomeAssistantTransport? activeTransport;
    private string? activeEndpoint;
    private long revision;

    public HomeAssistantSessionHost(
        IProtectedCredentialStore credentials,
        Func<Uri, string, IHomeAssistantTransport>? transportFactory = null,
        IHomeAssistantTiming? timing = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        this.credentials = credentials;
        this.transportFactory = transportFactory ?? ((address, token) => new HomeAssistantHttpTransport(address, token));
        this.timing = timing;
    }

    public event EventHandler? StateChanged;

    public bool IsConfigured => client?.IsConfigured == true;

    public IReadOnlyList<HomeAssistantDiscoveredCharger> DiscoveredChargers =>
        lastDiscovery?.Chargers ?? Array.Empty<HomeAssistantDiscoveredCharger>();

    public HomeAssistantDiscovery? LastDiscovery => lastDiscovery;

    public HomeAssistantChargerSnapshot? ReadPairedCharger(
        string id, HomeChargerEntityMap entities, Uri? endpoint = null)
    {
        lock (gate)
        {
            var charger = lastDiscovery?.Chargers.FirstOrDefault(item => item.Id == id);
            return client is { IsConfigured: true } current && charger is not null
                && (endpoint is null || activeEndpoint == EndpointKey(endpoint))
                ? current.NormalizePair(charger, entities) : null;
        }
    }

    public Task RefreshChargerStatesAsync(CancellationToken cancellationToken = default, HomeChargerEntityMap? entities = null) =>
        client is { IsConfigured: true } current
            ? current.RefreshChargerStatesAsync(cancellationToken, entities) : Task.CompletedTask;

    public Task<ActionReceipt> SendPairedChargerActionAsync(
        string id, HomeChargerEntityMap entities, ChargerAction action, CancellationToken cancellationToken = default,
        Uri? endpoint = null)
    {
        lock (gate)
        {
            if (client is not { IsConfigured: true } current
                || lastDiscovery?.Chargers.Any(charger => charger.Id == id) != true
                || (endpoint is not null && activeEndpoint != EndpointKey(endpoint)))
            {
                throw new InvalidOperationException("The paired charger is unavailable.");
            }

            return current.SendChargeCommandAsync(id, action, entities, null, cancellationToken);
        }
    }

    public SessionConfirmation ConfirmChargerAction(ActionReceipt receipt, HomeAssistantChargerSnapshot observation) =>
        client?.ConfirmPaired(receipt, observation) ?? SessionConfirmation.Unconfirmed;

    /// <summary>
    /// The plan service for the currently validated connection, or null when Home Assistant is not
    /// configured or is connected to a different endpoint than the paired charger's. A new wrapper
    /// per read is cheap and always follows a reconnect to a new client.
    /// </summary>
    public HomeChargingPlanClient? PlansFor(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        lock (gate)
        {
            return client is { IsConfigured: true } current && activeEndpoint == EndpointKey(endpoint)
                ? new HomeChargingPlanClient(current) : null;
        }
    }

    public async Task<bool> RestoreAsync(Uri address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        string? stored;
        long ticket;
        lock (gate)
        {
            stored = credentials.Read(Grant);
            ticket = revision;
        }

        if (stored is null)
        {
            return false;
        }

        SavedGrant? grant;
        try
        {
            grant = JsonSerializer.Deserialize<SavedGrant>(stored);
        }
        catch (JsonException)
        {
            return false;
        }

        if (grant is null || grant.Endpoint != EndpointKey(address) || string.IsNullOrWhiteSpace(grant.Token))
        {
            return false;
        }

        await ConnectAsync(address, grant.Token, ticket, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>A printed host never carries a token or an address.</summary>
    public override string ToString() =>
        $"HomeAssistantSessionHost({(IsConfigured ? "configured" : "unconfigured")})";

    /// <summary>
    /// Validates the address and token on a fresh client, then discovers chargers. Nothing is
    /// published until both steps succeed. A failed replacement leaves the current session usable.
    /// </summary>
    public Task<HomeAssistantSetup> ConnectAsync(
        Uri address, string token, CancellationToken cancellationToken = default)
    {
        long ticket;
        lock (gate)
        {
            ticket = revision;
        }

        return ConnectAsync(address, token, ticket, cancellationToken);
    }

    private async Task<HomeAssistantSetup> ConnectAsync(
        Uri address, string token, long ticket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var endpoint = EndpointKey(address);
        var transport = transportFactory(address, token)
            ?? throw new InvalidOperationException("The Home Assistant transport factory returned no transport.");
        var fresh = new HomeAssistantClient(new InMemoryCredentialStore(), transport, timing: timing);
        HomeAssistantSetup setup;
        IHomeAssistantTransport? previousTransport;
        HomeAssistantClient? previousClient;
        try
        {
            setup = await fresh.SetUpAsync(address, token, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var discovery = await fresh.DiscoverAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (ticket != revision)
                {
                    throw new InvalidOperationException(
                        "Home Assistant setup was superseded by a newer session change.");
                }

                credentials.Write(Grant, JsonSerializer.Serialize(new SavedGrant(endpoint, token)));
                previousTransport = activeTransport;
                previousClient = client;
                activeTransport = transport;
                activeEndpoint = endpoint;
                lastDiscovery = discovery;
                client = fresh;
                revision++;
            }
        }
        catch
        {
            DisposeTransport(transport);
            TrySignOut(fresh);
            throw;
        }

        if (previousClient is not null)
        {
            TrySignOut(previousClient);
        }

        if (!ReferenceEquals(previousTransport, transport))
        {
            DisposeTransport(previousTransport);
        }

        OnStateChanged();
        return setup;
    }

    /// <summary>Re-reads discovery on the configured client. No client means no discovery.</summary>
    public async Task<HomeAssistantDiscovery?> RefreshDiscoveryAsync(CancellationToken cancellationToken = default)
    {
        var current = client;
        if (current is null || !current.IsConfigured)
        {
            return null;
        }

        HomeAssistantDiscovery discovery;
        try
        {
            discovery = await current.DiscoverAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (!IsConfigured)
        {
            return null;
        }

        lock (gate)
        {
            if (!ReferenceEquals(client, current))
            {
                return null;
            }

            lastDiscovery = discovery;
        }

        OnStateChanged();
        return discovery;
    }

    /// <summary>Drops the session and its credential grant, then closes the transport.</summary>
    public void SignOut()
    {
        HomeAssistantClient? current;
        IHomeAssistantTransport? transport;
        var changed = false;
        lock (gate)
        {
            changed = client is not null || lastDiscovery is not null || activeTransport is not null;
            current = client;
            transport = activeTransport;
            if (changed || credentials.Read(Grant) is not null)
            {
                credentials.DeleteAccount(Grant.Provider, Grant.AccountId);
            }

            client = null;
            lastDiscovery = null;
            activeTransport = null;
            activeEndpoint = null;
            revision++;
        }

        if (current is not null)
        {
            TrySignOut(current);
        }

        DisposeTransport(transport);
        if (changed)
        {
            OnStateChanged();
        }
    }

    private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>SignOutAsync completes synchronously today, so the grant is gone before return.</summary>
    private static void TrySignOut(HomeAssistantClient target)
    {
        try
        {
            target.SignOutAsync().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // The host has already dropped its state; cleanup must not mask the original failure.
        }
    }

    private static string EndpointKey(Uri address) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.GetLeftPart(UriPartial.Path).TrimEnd('/'))));

    private static void DisposeTransport(IHomeAssistantTransport? transport)
    {
        if (transport is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
