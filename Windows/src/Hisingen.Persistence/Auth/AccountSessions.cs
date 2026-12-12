using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Auth;

/// <summary>One connected account. Neither half is a secret.</summary>
public readonly record struct ConnectedAccount(string Provider, string AccountId);

/// <summary>How connecting one account ended.</summary>
public enum AccountConnection
{
    /// <summary>At least one car is listed and one is selected.</summary>
    Connected,
    /// <summary>The account answered and lists no car.</summary>
    NoVehicles,
    /// <summary>The signed-in account does not list the VIN the reader asked for.</summary>
    VehicleNotOnAccount,
    /// <summary>The stored grant is gone or retired.</summary>
    SignInRequired,
    /// <summary>The provider could not be reached or answered with an error. The grant is kept.</summary>
    Unavailable
}

/// <summary>
/// What happens around a stored grant: discovery and selection after sign-in, restore at launch and
/// sign-out. It reads no token; the providers and the credential store keep that work.
/// </summary>
public sealed class AccountSessions(
    ProviderRegistry providers, IProtectedCredentialStore credentials, PreferencesStore preferences)
{
    /// <summary>The account id a sign-in without a label uses.</summary>
    public const string DefaultAccountId = "default";

    /// <summary>The accounts to restore. Machine-local: it is not part of a settings archive.</summary>
    private static readonly PreferenceDescriptor<string> Connected =
        new("connected_accounts", string.Empty, static value => value);
    /// <summary>The pinned Polestar VIN, hashed: the raw VIN is not written to preferences.</summary>
    private static readonly PreferenceDescriptor<string> PolestarVehicleMatch =
        new("account_polestar_vehicle_match", string.Empty, static value => value, transferable: false);

    private readonly object gate = new();

    /// <summary>Why the last discovery failed, for the diagnostic log. Null after a success.</summary>
    public Exception? LastFailure { get; private set; }

    public IReadOnlyList<ConnectedAccount> Accounts
    {
        get { lock (gate) return Read(); }
    }

    /// <summary>The car the reader last had on screen; restore keeps it selected when it is still
    /// listed, instead of the first car by VIN.</summary>
    public TripHistoryScope? PreferredVehicle { get; set; }

    /// <summary>The accounts a restore would try: a stored grant and no explicit sign-out.</summary>
    public IReadOnlyList<ConnectedAccount> Restorable() =>
    [
        .. Accounts.Concat(
                providers.Providers.Select(provider => new ConnectedAccount(provider, DefaultAccountId)))
            .Distinct()
            .Where(CanRestore)
    ];

    /// <summary>Accepts a 17-character VIN after trimming and uppercasing. The letters I, O and Q
    /// are not VIN characters, so they are rejected along with every other invalid character.</summary>
    public static string? NormalizePolestarVin(string? input)
    {
        var vin = input?.Trim().ToUpperInvariant();
        return vin is { Length: 17 } && vin.All(character =>
            (character is >= '0' and <= '9' or >= 'A' and <= 'Z')
            && character is not ('I' or 'O' or 'Q')) ? vin : null;
    }

    /// <summary>
    /// Remembers a signed-in account and selects the matching car when a Polestar VIN is supplied,
    /// or the first car when there is no saved selection.
    /// </summary>
    public async Task<AccountConnection> ConnectAsync(
        string provider, string accountId, CancellationToken cancellationToken = default,
        string? polestarVin = null)
    {
        var identity = new CredentialScope(provider, accountId, CredentialGrant.Read);
        provider = identity.Provider;
        accountId = identity.AccountId;
        if (polestarVin is not null)
        {
            if (!string.Equals(provider, ProviderRegistry.PolestarProviderName, StringComparison.OrdinalIgnoreCase)
                || NormalizePolestarVin(polestarVin) is not { } vin)
            {
                throw new ArgumentException("A valid Polestar VIN is required.", nameof(polestarVin));
            }

            preferences.Set(
                PolestarVehicleMatch, VehicleMatch(vin), PreferenceScope.Account(provider, accountId));
        }

        preferences.Set(SignInCoordinator.ExplicitSignOut, false, PreferenceScope.Account(provider, accountId));
        Remember(new ConnectedAccount(provider, accountId));
        return await DiscoverAsync(provider, accountId, cancellationToken, selectRequestedCar: true)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Reconnects every account that still has a grant and was not signed out. One account failing
    /// does not stop the others.
    /// </summary>
    public async Task<IReadOnlyList<(ConnectedAccount Account, AccountConnection Result)>> RestoreAsync(
        CancellationToken cancellationToken = default)
    {
        // The default accounts are tried too, so a grant stored before the list existed restores.
        var results = new List<(ConnectedAccount, AccountConnection)>();
        foreach (var account in Restorable())
        {
            results.Add((account, await DiscoverAsync(account.Provider, account.AccountId, cancellationToken)
                .ConfigureAwait(false)));
        }

        if (PreferredVehicle is { } preferred && providers.Fleet.Contains(preferred)
            && providers.Fleet.IsVisible(preferred))
        {
            providers.Select(preferred.Provider, preferred.AccountId, preferred.Vin);
        }

        return results;
    }

    /// <summary>
    /// Checks the saved grant and asks the provider for the account's car list without changing
    /// the selected car or remembering anything. A retired grant reports SignInRequired.
    /// </summary>
    public async Task<AccountConnection> TestAsync(
        string provider, string accountId, CancellationToken cancellationToken = default)
    {
        var identity = new CredentialScope(provider, accountId, CredentialGrant.Read);
        provider = identity.Provider;
        accountId = identity.AccountId;
        if (credentials.Read(identity) is null)
        {
            return AccountConnection.SignInRequired;
        }

        try
        {
            var cars = await providers.DiscoverAsync(provider, accountId, cancellationToken)
                .ConfigureAwait(false);
            LastFailure = null;
            return cars.Count == 0 ? AccountConnection.NoVehicles : AccountConnection.Connected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LastFailure = exception;
            // A provider that retired the grant has already removed it from the store.
            return credentials.Read(identity) is null
                ? AccountConnection.SignInRequired
                : AccountConnection.Unavailable;
        }
    }

    /// <summary>
    /// Purges the account's cars, cached readings and stored grants, and records the sign-out so a
    /// leftover grant is never restored.
    /// </summary>
    public void SignOut(string provider, string accountId)
    {
        var identity = new CredentialScope(provider, accountId, CredentialGrant.Read);
        provider = identity.Provider;
        accountId = identity.AccountId;
        // Recorded first: if anything below fails, restore still stays closed for this account.
        preferences.Set(SignInCoordinator.ExplicitSignOut, true, PreferenceScope.Account(provider, accountId));
        try
        {
            if (providers.IsRegistered(provider))
            {
                providers.SignOut(provider, accountId);
            }
        }
        finally
        {
            // An adapter without a live provider purges nothing, so the store is cleared here too.
            credentials.DeleteAccount(provider, accountId);
            if (string.Equals(provider, ProviderRegistry.PolestarProviderName, StringComparison.OrdinalIgnoreCase))
            {
                preferences.Set(PolestarVehicleMatch, string.Empty, PreferenceScope.Account(provider, accountId));
            }

            Forget(new ConnectedAccount(provider, accountId));
        }
    }

    private bool CanRestore(ConnectedAccount account)
    {
        var identity = new CredentialScope(
            account.Provider, account.AccountId, CredentialGrant.Read);
        return providers.IsRegistered(identity.Provider)
            && !preferences.Get(SignInCoordinator.ExplicitSignOut,
                PreferenceScope.Account(identity.Provider, identity.AccountId))
            && credentials.Read(identity) is not null;
    }

    private async Task<AccountConnection> DiscoverAsync(
        string provider, string accountId, CancellationToken cancellationToken, bool selectRequestedCar = false)
    {
        var accountScope = PreferenceScope.Account(provider, accountId);
        var requestedMatch = string.Equals(
            provider, ProviderRegistry.PolestarProviderName, StringComparison.OrdinalIgnoreCase)
                ? preferences.Get(PolestarVehicleMatch, accountScope) : string.Empty;
        IReadOnlyList<FleetVehicle> cars;
        try
        {
            if (requestedMatch.Length > 0)
            {
                // Discovery stores every car it has ever seen for an account. Drop the earlier
                // answer first so only cars this sign-in lists can satisfy the pinned VIN.
                providers.Fleet.SignOut(provider, accountId);
            }

            cars = await providers.DiscoverAsync(provider, accountId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LastFailure = exception;
            // A provider that retired the grant has already removed it from the store.
            return credentials.Read(new CredentialScope(provider, accountId, CredentialGrant.Read)) is null
                ? AccountConnection.SignInRequired
                : AccountConnection.Unavailable;
        }

        LastFailure = null;
        if (requestedMatch.Length > 0)
        {
            var match = cars.FirstOrDefault(car =>
                NormalizePolestarVin(car.Vin) is { } vin && VehicleMatch(vin) == requestedMatch);
            if (match.Scope is null)
            {
                return AccountConnection.VehicleNotOnAccount;
            }

            if (providers.Fleet.IsVisible(match.Scope))
            {
                if (providers.SelectedScope is null || (selectRequestedCar && providers.SelectedScope != match.Scope))
                {
                    providers.Select(match.Provider, match.AccountId, match.Vin);
                }

                return AccountConnection.Connected;
            }
        }

        if (cars.Count == 0)
        {
            return AccountConnection.NoVehicles;
        }

        if (providers.SelectedScope is null)
        {
            var first = cars.Where(car => providers.Fleet.IsVisible(car.Scope))
                .OrderBy(car => car.Vin, StringComparer.Ordinal).FirstOrDefault();
            if (first.Scope is not null)
            {
                providers.Select(first.Provider, first.AccountId, first.Vin);
            }
        }

        return AccountConnection.Connected;
    }

    private void Remember(ConnectedAccount account)
    {
        lock (gate)
        {
            var identity = new CredentialScope(
                account.Provider, account.AccountId, CredentialGrant.Read);
            account = new ConnectedAccount(identity.Provider, identity.AccountId);
            var accounts = Read();
            if (!accounts.Contains(account))
            {
                Write([.. accounts, account]);
            }
        }
    }

    /// <summary>Records an account the host authenticated outside the OAuth coordinator, such
    /// as a Developer Portal M2M session. The account id is canonicalized like every other.</summary>
    public void RememberAccount(string provider, string accountId) =>
        Remember(new ConnectedAccount(provider, accountId));

    private void Forget(ConnectedAccount account)
    {
        lock (gate)
        {
            var identity = new CredentialScope(
                account.Provider, account.AccountId, CredentialGrant.Read);
            account = new ConnectedAccount(identity.Provider, identity.AccountId);
            Write([.. Read().Where(known => known != account)]);
        }
    }

    private ConnectedAccount[] Read()
    {
        var stored = preferences.Get(Connected);
        if (string.IsNullOrWhiteSpace(stored))
        {
            return [];
        }

        try
        {
            var decoded = JsonSerializer.Deserialize<ConnectedAccount[]>(stored) ?? [];
            var normalized = new List<ConnectedAccount>();
            foreach (var account in decoded)
            {
                try
                {
                    var identity = new CredentialScope(
                        account.Provider, account.AccountId, CredentialGrant.Read);
                    var candidate = new ConnectedAccount(identity.Provider, identity.AccountId);
                    if (!normalized.Contains(candidate))
                    {
                        normalized.Add(candidate);
                    }
                }
                catch (ArgumentException)
                {
                    // Corrupt preferences cannot create a credential or account scope.
                }
            }

            return normalized.ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void Write(ConnectedAccount[] accounts) =>
        preferences.Set(Connected, JsonSerializer.Serialize(accounts));

    private static string VehicleMatch(string vin) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(vin)));
}
