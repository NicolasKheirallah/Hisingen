using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Providers;

/// <summary>The app-level client settings a provider needs before any account can sign in.
/// Values are stored in protected slots; this record never prints them.</summary>
public sealed record ProviderClientCredentials(string ClientId, string ClientSecret, string? ApiKey = null)
{
    public override string ToString() => "ProviderClientCredentials(<redacted>)";
}

/// <summary>
/// Reads and writes the client credentials used to build a live provider. These are separate
/// from account grants: signing out of an account must not erase the client registration, and
/// clearing the client registration must not be reported as signing out.
/// </summary>
public static class ProviderClientCredentialsStore
{
    private const string StoreProvider = "provider-credentials";

    /// <summary>The providers whose client settings this build can store. A typo must fail
    /// instead of writing an unreachable slot.</summary>
    public static bool IsSupported(string provider) =>
        string.Equals(provider?.Trim(), ProviderRegistry.PolestarProviderName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(provider?.Trim(), ProviderRegistry.VolvoProviderName, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for Polestar, whose public sign-in needs no API key; Volvo needs all three.</summary>
    private static bool RequiresApiKey(string provider) =>
        string.Equals(provider?.Trim(), ProviderRegistry.VolvoProviderName, StringComparison.OrdinalIgnoreCase);

    public static ProviderClientCredentials? Read(IProtectedCredentialStore store, string provider)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (!IsSupported(provider))
        {
            return null;
        }

        var clientId = store.Read(Scope(provider, CredentialGrant.ApiKey));
        var clientSecret = store.Read(Scope(provider, CredentialGrant.Password));
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            return null;
        }

        var apiKey = store.Read(Scope(provider, CredentialGrant.Identity));
        return new ProviderClientCredentials(
            clientId.Trim(), clientSecret.Trim(),
            string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim());
    }

    /// <summary>Writes a complete set in one call. An incomplete set changes nothing.</summary>
    public static void Write(
        IProtectedCredentialStore store, string provider,
        string clientId, string clientSecret, string? apiKey)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (!IsSupported(provider))
        {
            throw new ArgumentException("Unknown provider.", nameof(provider));
        }

        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            throw new ArgumentException("A client id and secret are required.", nameof(clientId));
        }

        if (RequiresApiKey(provider) && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("An API key is required for Volvo.", nameof(apiKey));
        }

        store.Write(Scope(provider, CredentialGrant.ApiKey), clientId.Trim());
        store.Write(Scope(provider, CredentialGrant.Password), clientSecret.Trim());
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            store.Delete(Scope(provider, CredentialGrant.Identity));
        }
        else
        {
            store.Write(Scope(provider, CredentialGrant.Identity), apiKey.Trim());
        }
    }

    /// <summary>Removes every client slot for one provider. Account grants are untouched.</summary>
    public static bool Delete(IProtectedCredentialStore store, string provider)
    {
        ArgumentNullException.ThrowIfNull(store);
        return IsSupported(provider) && store.DeleteAccount(StoreProvider, provider.Trim().ToLowerInvariant()) > 0;
    }

    private static CredentialScope Scope(string provider, CredentialGrant grant) =>
        new(StoreProvider, provider.Trim().ToLowerInvariant(), grant);
}
