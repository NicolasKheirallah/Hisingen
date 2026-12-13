using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Auth;

/// <summary>
/// One interactive authorization attempt. The state is the authority's one-time callback key;
/// the session instance itself is owned by the coordinator, so a rebuilt or previously used
/// session cannot be replayed. The PKCE verifier is returned beside the session and never stored
/// here.
/// </summary>
public sealed record SignInSession(
    string Provider,
    string AccountId,
    string State,
    CredentialGrant Grant,
    DateTimeOffset StartedAt);

/// <summary>The grants currently on file for one account after a completed sign-in.</summary>
public sealed record SignedInAccount(
    string Provider,
    string AccountId,
    IReadOnlyList<CredentialGrant> Grants);

/// <summary>
/// Converts a validated authorization code into a token grant. The verifier bound to the
/// authorization request's S256 challenge is passed beside the code so the transport can send
/// `code_verifier`. An implementation must never perform network I/O itself; the provider
/// transport that owns the wire is a separate concern.
/// </summary>
public delegate TokenLifecycle.Grant TokenExchange(string code, string verifier, CredentialGrant grant);

/// <summary>An asynchronous provider token exchange. Cancellation is bound to the callback's epoch.</summary>
public delegate Task<TokenLifecycle.Grant> AsyncTokenExchange(
    string code, string verifier, CredentialGrant grant, CancellationToken cancellationToken);

/// <summary>
/// The application-level sign-in flow: register and bind a one-time redirect, build the outbound
/// authorization URL, validate the callback, put the resulting token in protected storage, carry
/// location consent across to the recorder barrier, and keep the refresh cache inside the session
/// epoch. Every operation is local; no provider endpoint is contacted.
/// </summary>
public sealed class SignInCoordinator
{
    // RFC 2606 reserved domain. It is only a URL placeholder for callers that have not supplied
    // a provider endpoint; this class never issues a request to it.
    private const string PlaceholderEndpoint = "https://authorization.invalid/authorize";

    private static readonly TokenLifecycle.Policy LifecyclePolicy = new(
        lifetime => Math.Min(60d, Math.Max(0d, lifetime / 2d)), TimeSpan.FromMinutes(1));

    /// <summary>
    /// Durable, account-scoped sign-out marker. Not transferable and not a credential key, so it
    /// survives a relaunch and an archive import without ever carrying a secret.
    /// </summary>
    public static readonly PreferenceDescriptor<bool> ExplicitSignOut =
        new("explicit_sign_out", false, value => value);

    private readonly object gate = new();
    private readonly OAuthCallbackAuthority authority;
    private readonly IProtectedCredentialStore credentials;
    private readonly Func<DateTimeOffset> now;
    private readonly TripHistoryStore? recorder;
    private readonly PreferencesStore? preferences;
    private readonly AsyncTokenExchange exchange;
    private readonly Func<Exception, bool> isDeadGrant;
    private readonly Action<Exception>? report;
    private readonly Dictionary<string, SignInSession> sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> sessionGenerations = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Provider, string AccountId, CredentialGrant Grant), long>
        accountGenerations = [];
    private readonly Dictionary<(string Provider, string AccountId, CredentialGrant Grant), TokenLifecycle>
        lifecycles = [];
    private readonly HashSet<TripHistoryScope> attachedScopes = [];
    private VehicleRefreshCoordinator? refresh;
    private TripHistoryScope? selectedScope;
    private long epoch;

    public SignInCoordinator(
        OAuthCallbackAuthority authority,
        IProtectedCredentialStore credentials,
        Func<DateTimeOffset> now,
        TripHistoryStore? recorder = null,
        PreferencesStore? preferences = null,
        TokenExchange? exchange = null,
        Func<Exception, bool>? isDeadGrant = null,
        Action<Exception>? report = null)
        : this(authority, credentials, now, recorder, preferences,
            (code, verifier, grant, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult((exchange ?? ExchangeWithoutTransport)(code, verifier, grant));
            },
            isDeadGrant, true, report)
    {
    }

    public SignInCoordinator(
        OAuthCallbackAuthority authority,
        IProtectedCredentialStore credentials,
        Func<DateTimeOffset> now,
        AsyncTokenExchange exchange,
        TripHistoryStore? recorder = null,
        PreferencesStore? preferences = null,
        Func<Exception, bool>? isDeadGrant = null,
        Action<Exception>? report = null)
        : this(authority, credentials, now, recorder, preferences, exchange, isDeadGrant, true, report)
    {
    }

    private SignInCoordinator(
        OAuthCallbackAuthority authority,
        IProtectedCredentialStore credentials,
        Func<DateTimeOffset> now,
        TripHistoryStore? recorder,
        PreferencesStore? preferences,
        AsyncTokenExchange exchange,
        Func<Exception, bool>? isDeadGrant,
        bool _,
        Action<Exception>? report = null)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(exchange);

        this.authority = authority;
        this.credentials = credentials;
        this.now = now;
        this.recorder = recorder;
        this.preferences = preferences;
        this.exchange = exchange;
        // The provider supplies its own dead-grant vocabulary; default to none when the caller
        // has no transport to classify a refresh failure.
        this.isDeadGrant = isDeadGrant ?? (_ => false);
        this.report = report;
    }

    /// <summary>
    /// Registers the exact redirect when the authority has none for the provider, opens a one-time
    /// flow and returns its authorization URL, session and PKCE verifier. When the endpoint or
    /// client identifier is omitted, inert placeholders are used; no live provider is implied.
    /// </summary>
    public (Uri Url, SignInSession Session, string Verifier) Begin(
        string provider,
        string accountId,
        string redirectUri,
        CredentialGrant grant,
        IReadOnlyList<string>? scopes = null,
        string? clientId = null,
        string? authorizationEndpoint = null,
        string? audience = null,
        IReadOnlyDictionary<string, string>? extraParameters = null)
    {
        var identity = new CredentialScope(provider, accountId, grant);
        provider = identity.Provider;
        accountId = identity.AccountId;
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);

        var (request, verifier) = IssueRequest(provider, accountId, redirectUri, grant, scopes);
        Uri url;
        try
        {
            url = AuthorizationUrlBuilder.Build(new AuthorizationRequestInput(
                provider,
                clientId ?? provider,
                authorizationEndpoint ?? PlaceholderEndpoint,
                redirectUri,
                request,
                audience,
                extraParameters));
        }
        catch
        {
            authority.Invalidate(request.State);
            throw;
        }

        var session = new SignInSession(provider, accountId, request.State, grant, now());
        lock (gate)
        {
            var key = (provider, accountId, grant);
            var generation = accountGenerations.GetValueOrDefault(key) + 1;
            accountGenerations[key] = generation;
            foreach (var previous in sessions
                         .Where(pair => pair.Value.Provider == provider
                             && pair.Value.AccountId == accountId
                             && pair.Value.Grant == grant)
                         .ToArray())
            {
                authority.Invalidate(previous.Key);
                sessions.Remove(previous.Key);
                sessionGenerations.Remove(previous.Key);
            }

            sessions[request.State] = session;
            sessionGenerations[request.State] = generation;
        }

        return (url, session, verifier);
    }

    /// <summary>
    /// Validates the callback before touching storage. A rejected callback leaves the live flow and
    /// the session usable; a successful one consumes both. Consent is applied for the selected
    /// vehicle so the recorder barrier can never remain wider than the saved preference.
    /// </summary>
    public SignedInAccount Complete(
        SignInSession session,
        Uri callbackUri,
        string? verifier,
        TripHistoryScope? vehicle = null) =>
        CompleteAsync(session, callbackUri, verifier, vehicle, CancellationToken.None)
            .GetAwaiter().GetResult();

    public async Task<SignedInAccount> CompleteAsync(
        SignInSession session,
        Uri callbackUri,
        string? verifier,
        TripHistoryScope? vehicle = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(callbackUri);
        cancellationToken.ThrowIfCancellationRequested();
        long capturedEpoch;
        long capturedGeneration;
        lock (gate)
        {
            if (!sessions.TryGetValue(session.State, out var issued) || !ReferenceEquals(issued, session))
            {
                throw new InvalidOperationException(
                    "stale-session: the session was not issued here, was used, or was invalidated.");
            }

            // Capture with the identity check, not just before the exchange: a sign-out in the
            // gap between the two must also be visible to the final re-check.
            capturedEpoch = epoch;
            capturedGeneration = sessionGenerations[session.State];
        }

        var result = authority.Complete(session.Provider, session.AccountId, callbackUri, verifier,
            session.Grant);
        if (!result.Accepted)
        {
            throw new InvalidOperationException($"callback-rejected: {result.Reason}");
        }

        // Sign-out can land while the exchange is in flight. The captured generation is
        // re-checked under the same gate below, before any credential or token state is written.
        TokenLifecycle.Grant token;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            token = await exchange(result.Code!, verifier!, session.Grant, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            ForgetSession(session);
            throw;
        }

        if (string.IsNullOrWhiteSpace(token.AccessToken))
        {
            ForgetSession(session);
            throw new InvalidOperationException("The exchange returned no access token.");
        }

        if (!TokenLifetimePolicy.IsValid(token.ExpiresIn))
        {
            ForgetSession(session);
            throw new InvalidOperationException("The exchange returned an invalid token lifetime.");
        }

        var scope = new CredentialScope(session.Provider, session.AccountId, session.Grant);
        VehicleRefreshCoordinator? coordinator;
        TripHistoryScope? target;
        lock (gate)
        {
            var key = (session.Provider, session.AccountId, session.Grant);
            if (epoch != capturedEpoch
                || accountGenerations.GetValueOrDefault(key) != capturedGeneration
                || !sessions.TryGetValue(session.State, out var active)
                || !ReferenceEquals(active, session))
            {
                throw new OperationCanceledException(
                    "The session changed while the code was being exchanged.");
            }

            sessions.Remove(session.State);
            sessionGenerations.Remove(session.State);
            cancellationToken.ThrowIfCancellationRequested();
            // Only a refresh token is stored: a later renewal presents whatever is in this slot.
            // Without one, the previous session's token must not survive this sign-in.
            if (string.IsNullOrEmpty(token.RefreshToken))
            {
                credentials.Delete(scope);
            }
            else
            {
                credentials.Write(scope, token.RefreshToken);
            }

            if (!lifecycles.TryGetValue(key, out var lifecycle))
            {
                lifecycle = TokenLifecycle.ForProtectedStore(
                    LifecyclePolicy, credentials, scope, isDeadGrant, report: report);
                lifecycles[key] = lifecycle;
            }

            lifecycle.Reset();
            // Already stored above, where a failure surfaces. Seeding it stops a second write.
            lifecycle.RefreshToken = token.RefreshToken;
            lifecycle.Adopt(token, now());
            preferences?.Set(ExplicitSignOut, false, PreferenceScope.Account(session.Provider, session.AccountId));
            coordinator = refresh;
            target = vehicle ?? selectedScope;
        }

        if (target is not null)
        {
            ApplyConsent(coordinator, target);
        }

        return new SignedInAccount(session.Provider, session.AccountId,
            StoredGrants(credentials, session.Provider, session.AccountId, session.Grant));
    }

    /// <summary>
    /// Deletes every credential for the pair, drops pending flows and sessions, resets token state,
    /// and fails the refresh cache closed so no reading from that account survives the sign-out.
    /// </summary>
    public int SignOut(string provider, string accountId)
    {
        var identity = new CredentialScope(provider, accountId, CredentialGrant.Read);
        provider = identity.Provider;
        accountId = identity.AccountId;
        int removed;
        VehicleRefreshCoordinator? coordinator;
        TripHistoryScope[] scopes;
        lock (gate)
        {
            // Bump first: a sign-in whose exchange is in flight must not write back what we purge.
            epoch++;
            removed = credentials.DeleteAccount(provider, accountId);
            preferences?.Set(ExplicitSignOut, true, PreferenceScope.Account(provider, accountId));
            _ = authority.Invalidate(provider, accountId);
            foreach (var state in sessions.Keys
                         .Where(state => sessions[state].Provider == provider
                             && sessions[state].AccountId == accountId)
                         .ToArray())
            {
                sessions.Remove(state);
                sessionGenerations.Remove(state);
            }

            foreach (var key in lifecycles.Keys
                         .Where(key => key.Provider == provider && key.AccountId == accountId)
                         .ToArray())
            {
                lifecycles[key].Reset();
                lifecycles.Remove(key);
            }

            coordinator = refresh;
            scopes = attachedScopes
                .Where(scope => scope.Provider == provider && scope.AccountId == accountId)
                .ToArray();
            if (selectedScope is { } selected
                && selected.Provider == provider && selected.AccountId == accountId)
            {
                selectedScope = null;
            }
        }

        if (coordinator is not null)
        {
            // Strip coordinates first, then fail the whole cache closed. Reversing this order
            // would let InvalidatePrivacy overwrite the stale marker with a fresh Partial result.
            foreach (var scope in scopes)
            {
                coordinator.InvalidatePrivacy(scope);
            }

            coordinator.Suspend();
        }

        return removed;
    }

    /// <summary>
    /// The startup restore gate. An explicit sign-out is durable: even when a stale credential has
    /// survived on disk, no automatic restore may adopt it until a new interactive sign-in clears
    /// the suppression for this account.
    /// </summary>
    public bool CanRestoreSession(string provider, string accountId)
    {
        var identity = new CredentialScope(provider, accountId, CredentialGrant.Read);
        provider = identity.Provider;
        accountId = identity.AccountId;
        var preferenceScope = PreferenceScope.Account(provider, accountId);
        if (preferences is not null && preferences.Get(ExplicitSignOut, preferenceScope))
        {
            return false;
        }

        return Enum.GetValues<CredentialGrant>()
            .Any(grant => credentials.Read(new CredentialScope(provider, accountId, grant)) is not null);
    }

    /// <summary>
    /// Binds the refresh authority to one vehicle, replays saved consent into the recorder and
    /// strips coordinates already in the cache until a fresh, consented refresh arrives.
    /// </summary>
    public void AttachRefresh(VehicleRefreshCoordinator refresh, TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            this.refresh = refresh;
            selectedScope = scope;
            attachedScopes.Add(scope);
        }

        // Rebinding the auth owner is an epoch change even when the selected scope is textually
        // identical. Clear first so an in-flight response from the old session cannot survive.
        refresh.ClearSelection();
        refresh.Select(scope.Provider, scope.AccountId, scope.Vin);
        ApplyConsent(refresh, scope);
    }

    private (OAuthCallbackAuthority.AuthorizationRequest Request, string Verifier) IssueRequest(
        string provider,
        string accountId,
        string redirectUri,
        CredentialGrant grant,
        IReadOnlyList<string>? scopes)
    {
        try
        {
            return authority.BeginWithVerifier(provider, accountId, null, grant, scopes);
        }
        catch (InvalidOperationException exception)
            when (exception.Message.Contains("no registered redirect", StringComparison.Ordinal))
        {
            RegisterRedirect(provider, redirectUri);
            return authority.BeginWithVerifier(provider, accountId, null, grant, scopes);
        }
    }

    private void RegisterRedirect(string provider, string redirectUri)
    {
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var parsed))
        {
            throw new ArgumentException("The redirect must be an absolute URI.", nameof(redirectUri));
        }

        string[] hosts = parsed.Scheme == Uri.UriSchemeHttp && parsed.IsLoopback
            ? Array.Empty<string>()
            : new[] { parsed.Host };
        authority.RegisterRedirect(provider, redirectUri, hosts);
    }

    private void ApplyConsent(VehicleRefreshCoordinator? coordinator, TripHistoryScope scope)
    {
        if (recorder is not null && preferences is not null)
        {
            _ = RecorderPrivacyBridge.Apply(preferences, recorder, scope);
        }

        coordinator?.InvalidatePrivacy(scope);
    }

    private static IReadOnlyList<CredentialGrant> StoredGrants(
        IProtectedCredentialStore credentials,
        string provider,
        string accountId,
        CredentialGrant fallback)
    {
        var grants = Enum.GetValues<CredentialGrant>()
            .Where(candidate => credentials.Read(new CredentialScope(provider, accountId, candidate))
                is not null)
            .ToArray();
        return grants.Length == 0 ? new[] { fallback } : grants;
    }

    private void ForgetSession(SignInSession session)
    {
        lock (gate)
        {
            if (sessions.TryGetValue(session.State, out var active) && ReferenceEquals(active, session))
            {
                sessions.Remove(session.State);
                sessionGenerations.Remove(session.State);
            }
        }
    }

    // A coordinator without a provider exchange never turns an authorization code into a token.
    private static TokenLifecycle.Grant ExchangeWithoutTransport(
        string code, string verifier, CredentialGrant _) =>
        throw new InvalidOperationException(
            "A provider token exchange is not wired; no authorization code is persisted.");
}
