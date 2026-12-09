using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Auth;

/// <summary>
/// Owns one interactive Polestar sign-in so a shell only has to open <see cref="AuthorizationUrl"/>
/// and hand the activation back to <see cref="CompleteAsync"/>. The provider keeps ownership of the
/// PKCE verifier, the one-time callback and the token exchange; this host holds the provider's
/// request as one opaque value and never reads a verifier or token into a field or a diagnostic.
/// </summary>
public sealed class InteractiveSignInHost
{
    /// <summary>How long a started flow may be completed.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    private readonly object gate = new();
    private readonly PolestarProvider provider;
    private readonly Func<DateTimeOffset> now;
    private PendingSignIn? pending;

    public InteractiveSignInHost(PolestarProvider provider, Func<DateTimeOffset>? now = null)
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>True while a live, unexpired request is waiting for a callback.</summary>
    public bool HasPending
    {
        get { lock (gate) return pending is { } current && !IsExpired(current); }
    }

    /// <summary>When the current request stops being completable, or null when none was started.</summary>
    public DateTimeOffset? ExpiresAt
    {
        get { lock (gate) return pending?.ExpiresAt; }
    }

    /// <summary>The browser URL for the current request, or null when none was started.</summary>
    public Uri? AuthorizationUrl
    {
        get { lock (gate) return pending?.Request.Url; }
    }

    /// <summary>
    /// Starts a flow, defaulting to the read client's redirect. A second <see cref="Begin"/> for the
    /// same account, mode, grant and redirect is idempotent and returns the existing request, so a
    /// repeated click cannot open a second browser for a state nobody will complete. A different
    /// request throws <see cref="InvalidOperationException"/> until <see cref="Cancel"/> is called.
    /// An expired request is replaced by the new one.
    /// </summary>
    public PolestarSignInRequest Begin(
        string accountId,
        PolestarMode mode = PolestarMode.Consumer,
        CredentialGrant grant = CredentialGrant.Read,
        string? redirectUri = null)
    {
        accountId = new CredentialScope(
            PolestarProvider.ProviderName, accountId, grant).AccountId;
        var selectedRedirect = redirectUri ?? PolestarFlows.Read.RedirectUri;
        PolestarSignInRequest created;
        lock (gate)
        {
            // A request whose one-time flow is spent can never complete, so it is replaced.
            if (pending is { } current && !IsExpired(current)
                && provider.IsSignInPending(current.Request.Request.State))
            {
                if (string.Equals(current.Request.AccountId, accountId, StringComparison.Ordinal)
                    && current.Request.Mode == mode
                    && current.Request.Request.Grant == grant
                    && string.Equals(current.Request.Request.RedirectUri, selectedRedirect, StringComparison.Ordinal))
                {
                    return current.Request;
                }

                throw new InvalidOperationException(
                    "A different Polestar sign-in is already pending; call Cancel before starting another.");
            }

            created = provider.BeginSignIn(mode, accountId, selectedRedirect, grant);
            pending = new PendingSignIn(created, now() + PendingLifetime);
        }

        return created;
    }

    /// <summary>
    /// Routes one activation to the provider. A missing or expired flow, a suspect URI shape and a
    /// state that does not match the pending request are refused before the provider sees the
    /// callback, leaving the live flow intact. A refused callback keeps the request for the reader
    /// to retry; once the provider has consumed the flow, success or not, the request is dropped.
    /// Cancellation propagates. No code, state, verifier or token is included in a result reason.
    /// </summary>
    public async Task<PolestarSignInResult> CompleteAsync(
        Uri callback, CancellationToken cancellationToken = default)
    {
        PolestarSignInRequest request;
        lock (gate)
        {
            if (pending is null)
            {
                return PolestarSignInResult.Failure("no-pending-sign-in");
            }

            if (IsExpired(pending))
            {
                // An expired flow can never be completed. Drop it so the next Begin starts fresh.
                pending = null;
                return PolestarSignInResult.Failure("expired-sign-in");
            }

            request = pending.Request;
        }

        if (callback is null)
        {
            return PolestarSignInResult.Failure("invalid-callback");
        }

        var fields = ProtocolActivationParser.Parse(callback);
        if (!fields.IsWellFormed)
        {
            return PolestarSignInResult.Failure("invalid-callback");
        }

        if (!string.Equals(fields.State, request.Request.State, StringComparison.Ordinal))
        {
            return PolestarSignInResult.Failure("state-mismatch");
        }

        try
        {
            var result = await provider.CompleteSignIn(request, callback, cancellationToken)
                .ConfigureAwait(false);
            if (result.Accepted)
            {
                Clear(request);
            }
            else
            {
                ClearIfSpent(request);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            ClearIfSpent(request);
            throw;
        }
        catch (Exception)
        {
            ClearIfSpent(request);
            return PolestarSignInResult.Failure("exchange-failed");
        }
    }

    private void Clear(PolestarSignInRequest request)
    {
        lock (gate)
        {
            if (pending is { } current && current.Request.Request.State == request.Request.State)
            {
                pending = null;
            }
        }
    }

    /// <summary>The provider consumes the one-time flow before the token POST. Keeping such a
    /// request would hand the same dead URL to the next attempt.</summary>
    private void ClearIfSpent(PolestarSignInRequest request)
    {
        if (!provider.IsSignInPending(request.Request.State))
        {
            Clear(request);
        }
    }

    /// <summary>
    /// Lists the signed-in account's cars so the reader can choose one. Discovery needs no VIN;
    /// it is how the garage is learned. The caller must already have completed the sign-in.
    /// </summary>
    public Task<PolestarDiscovery> DiscoverCarsAsync(
        string accountId, CancellationToken cancellationToken = default) =>
        provider.DiscoverAsync(accountId, cancellationToken);

    /// <summary>Drops the host's flow without touching credentials. The provider's unused one-time
    /// callback is left to expire on its own.</summary>
    public void Cancel()
    {
        lock (gate)
        {
            pending = null;
        }
    }

    /// <summary>Never prints the state, URL, verifier or any token.</summary>
    public override string ToString() => $"InteractiveSignInHost(pending={HasPending}, state=redacted)";

    private bool IsExpired(PendingSignIn value) => now() > value.ExpiresAt;

    private sealed record PendingSignIn(PolestarSignInRequest Request, DateTimeOffset ExpiresAt);
}
