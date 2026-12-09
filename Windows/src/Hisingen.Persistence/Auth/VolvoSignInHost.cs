using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Auth;

/// <summary>The outcome of one Volvo callback. <see cref="RetryUrl"/> is set when Volvo refused
/// the requested scopes and the reader must sign in again with the narrower request.</summary>
public readonly record struct VolvoSignInResult(
    bool Accepted, string? Reason, VolvoAccount? Account = null, Uri? RetryUrl = null)
{
    public static VolvoSignInResult Failure(string reason) => new(false, reason);
}

/// <summary>
/// Owns one interactive Volvo sign-in: the shell opens the returned URL and hands back either the
/// hosted HTTPS callback the reader pasted or the app-scheme callback that page forwards to.
/// The provider keeps the one-time flow, the token exchange and the stored grant.
/// </summary>
public sealed class VolvoSignInHost
{
    /// <summary>The app address the hosted redirect page forwards to, as on macOS.</summary>
    public static readonly Uri AppCallback = new("hisingen://oauth/volvo/callback");

    /// <summary>How long a started flow may be completed.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    private readonly object gate = new();
    private readonly VolvoProvider provider;
    private readonly string redirectUri;
    private readonly Func<DateTimeOffset> now;
    private Pending? pending;

    /// <summary>
    /// The reader's restricted-scope opt-in, supplied by Settings. It is read when a sign-in
    /// starts so a toggle change applies to the next request without rebuilding the host.
    /// </summary>
    public static Func<bool>? RestrictedScopesWanted { get; set; }

    public VolvoSignInHost(
        VolvoProvider provider,
        string redirectUri = VolvoHttpTransport.DefaultRedirectUri,
        Func<DateTimeOffset>? now = null)
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);
        this.redirectUri = redirectUri;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>True while a live, unexpired request is waiting for a callback.</summary>
    public bool HasPending
    {
        get { lock (gate) return pending is { } current && IsLive(current); }
    }

    /// <summary>When the current request stops being completable, or null when none was started.</summary>
    public DateTimeOffset? ExpiresAt
    {
        get { lock (gate) return pending?.ExpiresAt; }
    }

    /// <summary>True for an address this host can complete: the app callback or the hosted page.</summary>
    public bool Handles(Uri callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return IsAppCallback(callback)
            || string.Equals(callback.GetLeftPart(UriPartial.Path), redirectUri, StringComparison.Ordinal);
    }

    /// <summary>
    /// True only for a callback shaped for this host and bound to its exact live pending flow.
    /// The check is side-effect free so a caller can decide whether to awaken a one-shot callback
    /// waiter without consuming or replacing that flow.
    /// </summary>
    public bool MatchesPendingCallback(Uri callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (!Handles(callback))
        {
            return false;
        }

        var fields = ProtocolActivationParser.Parse(callback);
        if (!fields.IsWellFormed
            || string.IsNullOrWhiteSpace(fields.State))
        {
            return false;
        }

        lock (gate)
        {
            return pending is { } current
                && IsLive(current)
                && string.Equals(
                    fields.State,
                    current.Request.State,
                    StringComparison.Ordinal);
        }
    }

    /// <summary>Starts a read-only sign-in. A repeated call for the same account returns the same
    /// URL while it can still complete; anything else replaces it.</summary>
    public Uri Begin(string accountId)
    {
        accountId = new CredentialScope(
            VolvoProviderOptions.DefaultProviderName, accountId, CredentialGrant.Read).AccountId;
        lock (gate)
        {
            if (pending is { } current && current.AccountId == accountId && IsLive(current))
            {
                return current.Request.AuthorizationUrl;
            }

            // A restricted request starts at Full so the provider can cascade back to Standard
            // and Core if Volvo refuses; without the opt-in the read-only Standard tier is sent.
            var restricted = RestrictedScopesWanted?.Invoke() == true;
            var request = provider.BeginSignIn(
                accountId, redirectUri,
                tier: restricted ? VolvoScopeTier.Full : VolvoScopeTier.Standard,
                restrictedWanted: restricted);
            pending = new Pending(accountId, request, now() + PendingLifetime);
            return request.AuthorizationUrl;
        }
    }

    public async Task<Uri?> BeginCommandsAsync(string accountId, string vin, CancellationToken cancellationToken)
    {
        accountId = new CredentialScope(
            VolvoProviderOptions.DefaultProviderName, accountId, CredentialGrant.Write).AccountId;
        var scopes = await provider.GetCommandAuthorizationScopesAsync(accountId, vin, cancellationToken)
            .ConfigureAwait(false);
        if (scopes.Count == 0) return null;
        var request = await provider.BeginCommandSignInAsync(accountId, redirectUri, scopes, cancellationToken)
            .ConfigureAwait(false);
        lock (gate)
        {
            pending = new Pending(accountId, request, now() + PendingLifetime);
        }
        return request.AuthorizationUrl;
    }

    public async Task<VolvoSignInResult> CompleteAsync(
        Uri callback, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Pending current;
        lock (gate)
        {
            if (pending is null)
            {
                return VolvoSignInResult.Failure("no-pending-sign-in");
            }

            if (now() > pending.ExpiresAt)
            {
                pending = null;
                return VolvoSignInResult.Failure("expired-sign-in");
            }

            current = pending;
        }

        if (!MatchesPendingCallback(callback))
        {
            return VolvoSignInResult.Failure(
                Handles(callback) ? "state-mismatch" : "invalid-callback");
        }

        // The flow registered the hosted page, so the app form carries its query back to it.
        var registered = IsAppCallback(callback) ? new Uri(redirectUri + callback.Query) : callback;
        try
        {
            var account = await provider
                .CompleteSignIn(registered, current.Request.Verifier, cancellationToken)
                .ConfigureAwait(false);
            Clear(current);
            return new VolvoSignInResult(true, null, account);
        }
        catch (VolvoSignInRetryException retry)
        {
            lock (gate)
            {
                pending = new Pending(current.AccountId, retry.NextRequest, now() + PendingLifetime);
            }

            return new VolvoSignInResult(false, "narrower-scopes", null, retry.NextRequest.AuthorizationUrl);
        }
        catch (OperationCanceledException)
        {
            ClearIfSpent(current);
            throw;
        }
        catch (Exception)
        {
            ClearIfSpent(current);
            return VolvoSignInResult.Failure("exchange-failed");
        }
    }

    /// <summary>Drops the host's flow without touching credentials.</summary>
    public void Cancel()
    {
        lock (gate)
        {
            if (pending is { } current) provider.CancelSignIn(current.Request.State);
            pending = null;
        }
    }

    /// <summary>Never prints the state, URL, verifier or any token.</summary>
    public override string ToString() => $"VolvoSignInHost(pending={HasPending}, state=redacted)";

    private static bool IsAppCallback(Uri callback) =>
        callback.Scheme == AppCallback.Scheme
        && callback.Host == AppCallback.Host
        && callback.AbsolutePath.TrimEnd('/') == AppCallback.AbsolutePath
        && callback.UserInfo.Length == 0
        && callback.Fragment.Length == 0
        && callback.Port == AppCallback.Port;

    private bool IsLive(Pending value) =>
        now() <= value.ExpiresAt && provider.IsSignInPending(value.Request.State);

    private void Clear(Pending value)
    {
        lock (gate)
        {
            if (ReferenceEquals(pending, value))
            {
                pending = null;
            }
        }
    }

    private void ClearIfSpent(Pending value)
    {
        if (!provider.IsSignInPending(value.Request.State))
        {
            Clear(value);
        }
    }

    private sealed record Pending(string AccountId, VolvoSignInRequest Request, DateTimeOffset ExpiresAt);
}
