using System.Security.Cryptography;
using System.Text;

namespace Hisingen.Persistence.Security;

/// <summary>
/// One-time authorization state for a desktop OAuth/PKCE flow. The callback is only accepted
/// when its exact registered redirect, provider, account binding and PKCE verifier all match.
/// A forged or invalid callback does not consume the live flow; a successful one does, so a
/// replay cannot bind a second session.
/// </summary>
public sealed class OAuthCallbackAuthority
{
    // PingFederate may append a `uid` (terms subject) to the post-login redirect. It is an inert
    // auxiliary key: its value is never read, stored or forwarded; only the OAuth keys bind a flow.
    // Volvo ID (Keycloak) may also append `session_state` and `iss`.
    private static readonly HashSet<string> AllowedQueryKeys =
        new(["code", "state", "error", "error_description", "uid", "session_state", "iss"],
            StringComparer.Ordinal);

    private readonly object gate = new();
    private readonly Dictionary<string, RegisteredFlow> flows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Registration> registrations = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> now;
    private readonly TimeSpan lifetime;
    private readonly Action<Exception>? report;

    public OAuthCallbackAuthority(
        Func<DateTimeOffset>? now = null, TimeSpan? lifetime = null, Action<Exception>? report = null)
    {
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.lifetime = lifetime ?? TimeSpan.FromMinutes(10);
        this.report = report;
    }

    /// <summary>
    /// Registers an exact redirect. HTTPS redirects require an explicit approved-host list;
    /// HTTP is only accepted for a loopback redirect used by the native protocol handler.
    /// </summary>
    private static readonly HashSet<string> ApprovedCustomSchemes =
        new(["hisingen", "polestar-explore"], StringComparer.OrdinalIgnoreCase);

    public void RegisterRedirect(
        string provider, string redirectUri, params string[] approvedHosts)
    {
        provider = NormalizeProvider(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var parsed))
        {
            throw new ArgumentException("The redirect must be an absolute URI.", nameof(redirectUri));
        }

        // Uri.GetLeftPart(UriPartial.Path) drops userinfo, so a redirect carrying credentials
        // would otherwise compare equal to the clean registered one on callback validation.
        if (parsed.UserInfo.Length > 0)
        {
            throw new ArgumentException("The redirect must not carry user information.", nameof(redirectUri));
        }

        var isLoopback = parsed.Scheme == "http" && parsed.IsLoopback;
        var isCustom = ApprovedCustomSchemes.Contains(parsed.Scheme);
        if (!isLoopback && !isCustom && parsed.Scheme != "https")
        {
            throw new ArgumentException("The redirect must use HTTPS, an HTTP loopback or an approved custom scheme.",
                nameof(redirectUri));
        }

        var hosts = new HashSet<string>(approvedHosts, StringComparer.OrdinalIgnoreCase);
        if (!isLoopback && hosts.Count == 0)
        {
            throw new ArgumentException("A non-loopback redirect requires approved hosts.", nameof(approvedHosts));
        }

        if (!isLoopback && !hosts.Contains(parsed.Host))
        {
            throw new ArgumentException("The redirect host is not in the approved list.", nameof(redirectUri));
        }

        lock (gate)
        {
            registrations[provider] = new Registration(redirectUri, hosts);
        }
    }

    public AuthorizationRequest Begin(
        string provider,
        string accountBinding,
        string? forcedState = null,
        CredentialGrant grant = CredentialGrant.Read,
        IReadOnlyList<string>? scopes = null)
    {
        provider = NormalizeProvider(provider);
        accountBinding = NormalizeAccount(accountBinding);
        Registration registration;
        lock (gate)
        {
            if (!registrations.TryGetValue(provider, out registration!))
            {
                throw new InvalidOperationException("The provider has no registered redirect.");
            }
        }

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var state = forcedState ?? Base64Url(RandomNumberGenerator.GetBytes(32));
        var request = new AuthorizationRequest(provider, accountBinding, state, Challenge(verifier),
            registration.RedirectUri, grant, scopes ?? [], "S256");
        lock (gate)
        {
            PruneExpiredLocked(now());
            if (!flows.TryAdd(state, new RegisteredFlow(request, verifier, now() + lifetime, false)))
            {
                throw new InvalidOperationException("The callback state collided with an existing flow.");
            }
        }

        return request;
    }

    /// <summary>Returns the verifier alongside the request for tests and the sign-in coordinator.</summary>
    public (AuthorizationRequest Request, string Verifier) BeginWithVerifier(
        string provider, string accountBinding, string? forcedState = null,
        CredentialGrant grant = CredentialGrant.Read, IReadOnlyList<string>? scopes = null)
    {
        var request = Begin(provider, accountBinding, forcedState, grant, scopes);
        string verifier;
        lock (gate)
        {
            verifier = flows[request.State].Verifier;
        }

        return (request, verifier);
    }

    public void Invalidate(string state)
    {
        lock (gate)
        {
            flows.Remove(state);
        }
    }

    public int Invalidate(string provider, string accountBinding)
    {
        provider = NormalizeProvider(provider);
        accountBinding = NormalizeAccount(accountBinding);
        lock (gate)
        {
            var matching = flows.Values
                .Where(flow => flow.Request.Provider == provider && flow.Request.AccountBinding == accountBinding)
                .Select(flow => flow.Request.State)
                .ToArray();
            foreach (var state in matching)
            {
                flows.Remove(state);
            }

            return matching.Length;
        }
    }

    public CallbackResult Complete(
        string provider, string accountBinding, Uri callback, string? verifier,
        CredentialGrant grant = CredentialGrant.Read)
    {
        ArgumentNullException.ThrowIfNull(callback);
        HashSet<string> prunedExpired;
        lock (gate)
        {
            prunedExpired = PruneExpiredLocked(now());
        }

        provider = NormalizeProvider(provider);
        accountBinding = NormalizeAccount(accountBinding);
        if (callback.UserInfo.Length > 0)
        {
            return CallbackResult.Reject("userinfo");
        }

        if (callback.Fragment.Length != 0)
        {
            return CallbackResult.Reject("fragment");
        }

        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
        if (query.AllKeys.Any(key => key is null || !AllowedQueryKeys.Contains(key))
            || query.GetValues("state") is not { Length: 1 }
            || query.GetValues("code") is { Length: > 1 }
            || query.GetValues("uid") is { Length: > 1 }
            || query["redirect_uri"] is not null)
        {
            return CallbackResult.Reject("unexpected-query");
        }

        var state = query["state"];
        if (string.IsNullOrEmpty(state))
        {
            return CallbackResult.Reject("missing-state");
        }

        RegisteredFlow flow;
        lock (gate)
        {
            if (!flows.TryGetValue(state, out flow!) || flow.Claimed)
            {
                // A flow pruned as expired at Complete entry keeps its precise
                // rejection reason instead of looking like an unknown state.
                return CallbackResult.Reject(
                    prunedExpired.Contains(state) ? "expired" : "unknown-or-replayed-state");
            }

            flow.Claimed = true;
        }

        var accepted = false;
        try
        {
            if (flow.Request.Provider != provider)
            {
                return CallbackResult.Reject("provider-mismatch");
            }

            if (flow.Request.AccountBinding != accountBinding)
            {
                return CallbackResult.Reject("account-mismatch");
            }

            if (flow.Request.Grant != grant)
            {
                return CallbackResult.Reject("grant-mismatch");
            }

            if (now() > flow.ExpiresAt)
            {
                return CallbackResult.Reject("expired");
            }

            var redirect = flow.Request.RedirectUri;
            var path = callback.GetLeftPart(UriPartial.Path);
            // System.Uri adds a slash to a bare authority. Accept only the two literal root forms.
            var matchesRoot = callback.AbsolutePath == "/"
                && string.Equals(path, redirect + "/", StringComparison.Ordinal)
                && (callback.OriginalString.StartsWith(redirect + "?", StringComparison.Ordinal)
                    || callback.OriginalString.StartsWith(path + "?", StringComparison.Ordinal));
            if (!string.Equals(path, redirect, StringComparison.Ordinal) && !matchesRoot)
            {
                return CallbackResult.Reject("redirect-mismatch");
            }

            if (string.IsNullOrEmpty(verifier)
                || !string.Equals(Challenge(verifier), flow.Request.CodeChallenge, StringComparison.Ordinal))
            {
                return CallbackResult.Reject("pkce-mismatch");
            }

            var error = query["error"];
            if (!string.IsNullOrEmpty(error))
            {
                return CallbackResult.Reject(SafeProviderError(error));
            }

            var code = query["code"];
            if (string.IsNullOrEmpty(code))
            {
                return CallbackResult.Reject("missing-code");
            }

            accepted = true;
            return CallbackResult.Succeed(code);
        }
        catch (Exception exception)
        {
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }

            return CallbackResult.Reject("invalid-callback");
        }
        finally
        {
            lock (gate)
            {
                if (flows.TryGetValue(state, out var active) && ReferenceEquals(active, flow))
                {
                    if (accepted || now() > flow.ExpiresAt)
                    {
                        // Accepted flows are consumed. A flow that expired by
                        // rejection (including one expiring during validation)
                        // is evicted with its verifier instead of being kept.
                        flows.Remove(state);
                    }
                    else
                    {
                        // A live flow rejected for forgery/mismatch stays pending
                        // for the genuine callback; that retry is intentional.
                        active.Claimed = false;
                    }
                }
            }
        }
    }

    /// <summary>Removes every flow past its expiry (with its verifier). Caller holds the gate.</summary>
    private HashSet<string> PruneExpiredLocked(DateTimeOffset at)
    {
        var expired = flows
            .Where(pair => at > pair.Value.ExpiresAt)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (var state in expired)
        {
            flows.Remove(state);
        }

        return expired.ToHashSet(StringComparer.Ordinal);
    }

    public int PendingCount
    {
        get { lock (gate) return flows.Count; }
    }

    public bool IsFlowPending(string state)
    {
        lock (gate)
        {
            return flows.TryGetValue(state, out var flow) && !flow.Claimed;
        }
    }

    private static string Challenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string SafeProviderError(string error) =>
        error is "access_denied" or "invalid_request" or "unauthorized_client"
            or "unsupported_response_type" or "invalid_scope" or "server_error"
            or "temporarily_unavailable"
            ? "provider-error:" + error
            : "provider-error";

    private static string NormalizeProvider(string provider) =>
        new CredentialScope(provider, "oauth-scope", CredentialGrant.Read).Provider;

    private static string NormalizeAccount(string account) =>
        new CredentialScope("oauth", account, CredentialGrant.Read).AccountId;

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public readonly record struct AuthorizationRequest(
        string Provider,
        string AccountBinding,
        string State,
        string CodeChallenge,
        string RedirectUri,
        CredentialGrant Grant = CredentialGrant.Read,
        IReadOnlyList<string>? Scopes = null,
        string CodeChallengeMethod = "S256");

    public readonly record struct CallbackResult(bool Accepted, string? Code, string? Reason)
    {
        public static CallbackResult Succeed(string code) => new(true, code, null);
        public static CallbackResult Reject(string reason) => new(false, null, reason);
    }

    private sealed record Registration(string RedirectUri, HashSet<string> ApprovedHosts);

    private sealed class RegisteredFlow(
        AuthorizationRequest request, string verifier, DateTimeOffset expiresAt, bool claimed)
    {
        public AuthorizationRequest Request { get; } = request;
        public string Verifier { get; } = verifier;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public bool Claimed { get; set; } = claimed;
    }
}
