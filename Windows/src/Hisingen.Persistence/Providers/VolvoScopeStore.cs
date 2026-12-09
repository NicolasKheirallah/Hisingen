using System.Text.Json;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Providers;

/// <summary>
/// The read grant's scope evidence. It is deliberately separate from the token: the token is a
/// credential, while this record is the non-secret answer to "what may this session read?".
/// </summary>
public sealed record VolvoScopeRecord(
    IReadOnlyList<string> RequestedScopes,
    IReadOnlyList<string> GrantedScopes,
    VolvoScopeTier? Tier,
    DateTimeOffset GrantedAt,
    DateTimeOffset? ExpiresAt)
{
    public bool HasGranted(string scope) => GrantedScopes.Contains(scope, StringComparer.Ordinal);
}

/// <summary>Where the provider keeps one account's read-scope record across a relaunch.</summary>
public interface IVolvoScopeStore
{
    VolvoScopeRecord? Read(string accountId);

    void Write(string accountId, VolvoScopeRecord record);

    void Remove(string accountId);
}

/// <summary>
/// Account-scoped preference storage. The record is non-secret and not transferable: a settings
/// archive must not imply a grant that the new installation never received. A malformed record is
/// ignored instead of being read as an empty grant.
/// </summary>
public sealed class PreferencesVolvoScopeStore(PreferencesStore preferences) : IVolvoScopeStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly PreferencesStore preferences =
        preferences ?? throw new ArgumentNullException(nameof(preferences));

    public VolvoScopeRecord? Read(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        var raw = preferences.Get(PreferenceKeys.VolvoScopeRecord,
            PreferenceScope.Account(VolvoProviderOptions.DefaultProviderName, accountId));
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredScopeRecord>(raw, Json);
            return stored is null
                ? null
                : new VolvoScopeRecord(
                    stored.RequestedScopes ?? [],
                    stored.GrantedScopes ?? [],
                    stored.Tier is { } tier && Enum.IsDefined(tier) ? tier : null,
                    stored.GrantedAt,
                    stored.ExpiresAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Write(string accountId, VolvoScopeRecord record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(record);
        preferences.Set(PreferenceKeys.VolvoScopeRecord,
            JsonSerializer.Serialize(new StoredScopeRecord(
                record.RequestedScopes.ToArray(),
                record.GrantedScopes.ToArray(),
                record.Tier,
                record.GrantedAt,
                record.ExpiresAt), Json),
            PreferenceScope.Account(VolvoProviderOptions.DefaultProviderName, accountId));
    }

    public void Remove(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        preferences.Set(PreferenceKeys.VolvoScopeRecord, string.Empty,
            PreferenceScope.Account(VolvoProviderOptions.DefaultProviderName, accountId));
    }

    private sealed record StoredScopeRecord(
        string[]? RequestedScopes,
        string[]? GrantedScopes,
        VolvoScopeTier? Tier,
        DateTimeOffset GrantedAt,
        DateTimeOffset? ExpiresAt);
}

/// <summary>Test/headless store. It keeps the record for this process only.</summary>
public sealed class InMemoryVolvoScopeStore : IVolvoScopeStore
{
    private readonly Dictionary<string, VolvoScopeRecord> records = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public VolvoScopeRecord? Read(string accountId)
    {
        lock (gate)
        {
            return records.GetValueOrDefault(accountId);
        }
    }

    public void Write(string accountId, VolvoScopeRecord record)
    {
        lock (gate)
        {
            records[accountId] = record;
        }
    }

    public void Remove(string accountId)
    {
        lock (gate)
        {
            records.Remove(accountId);
        }
    }
}
