using System.Text;
using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Providers;

/// <summary>The Polestar wiring a session uses. The domain mode decides which surface is
/// the telemetry primary; the provider keeps the two OAuth clients apart by grant.</summary>
public enum PolestarMode
{
    Consumer,
    DataPortal,
    Augmented
}

/// <summary>One transport response. The body stays bytes so a gRPC frame can be bounded before
/// anything is decoded; <see cref="Body"/> is only for JSON surfaces.</summary>
public readonly record struct PolestarHttpResponse(
    int StatusCode, byte[] Content, int? RetryAfterSeconds = null)
{
    public static PolestarHttpResponse Json(int statusCode, string body, int? retryAfterSeconds = null) =>
        new(statusCode, Encoding.UTF8.GetBytes(body), retryAfterSeconds);

    public static PolestarHttpResponse Bytes(int statusCode, byte[] content) => new(statusCode, content);

    public string Body => Encoding.UTF8.GetString(Content);

    public bool IsSuccess => StatusCode is >= 200 and < 300;

    public bool IsQuotaExhausted => StatusCode == 429;
}

/// <summary>The only way the provider reaches the network. Callers inject a real HTTP
/// implementation in the app and a recording fake in tests; nothing here opens a socket.</summary>
public interface IPolestarTransport
{
    /// <summary>True when the transport can mint a Data Portal M2M token from the app's client
    /// registration. A fake transport leaves this false and the portal mode fails closed.</summary>
    bool SupportsPortalTokens => false;

    Task<TokenLifecycle.Grant> RequestPortalTokenAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException("This transport cannot request a Data Portal token.");

    Task<PolestarHttpResponse> SendAsync(
        Uri uri, IReadOnlyDictionary<string, string> headers, string? body, CancellationToken cancellationToken);
}

/// <summary>A provider-level failure that names the HTTP status when there was one.</summary>
public sealed class PolestarProviderException(string message, int statusCode = 0) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    /// <summary>True when only a new sign-in can recover: no grant, or one the server retired.</summary>
    public bool RequiresSignIn { get; init; }
}

/// <summary>The fixed endpoints the adapter depends on, gathered in one place so a provider
/// change is a single edit.</summary>
public static class PolestarEndpoints
{
    public const string ConsumerGraphQL = "https://pc-api.polestar.com/eu-north-1/mystar-v2/";
    public const string DataPortal = "https://pc-api.polestar.com/eu-north-1/data-portal/m2m/";
    public const string Authorization = "https://polestarid.eu.polestar.com/as/authorization.oauth2";
    public const string Token = "https://polestarid.eu.polestar.com/as/token.oauth2";

    /// <summary>The issuer behind both endpoints, used to refuse a callback claiming another one.</summary>
    public const string Issuer = "https://polestarid.eu.polestar.com";
}

/// <summary>Everything a sign-in needs after the redirect comes back. The verifier is kept here
/// rather than in the OAuth authority's public request so the caller cannot accidentally put it
/// in a URL.</summary>
public readonly record struct PolestarSignInRequest(
    PolestarMode Mode,
    string AccountId,
    PolestarFlow Flow,
    OAuthCallbackAuthority.AuthorizationRequest Request,
    string Verifier,
    Uri Url);

public readonly record struct PolestarSignInResult(bool Accepted, string? Reason)
{
    public static PolestarSignInResult Success() => new(true, null);

    public static PolestarSignInResult Failure(string reason) => new(false, reason);
}

/// <summary>Discovered vehicles and where each VIN came from. In augmented mode a portal VIN
/// is observed and a consumer-only VIN is cached, never the other way around.</summary>
public readonly record struct PolestarDiscovery(
    PolestarMode Mode,
    IReadOnlyList<ConsumerCarTelemetry> Cars,
    IReadOnlyDictionary<string, ReadingProvenance> Provenance,
    IReadOnlyList<string> Warnings);

/// <summary>The coordinator's snapshot together with the provenance of every reading key.
/// Missing keys stay in the dictionary with <see cref="ReadingProvenance.Unavailable"/> so a
/// caller can tell "not reported" from a zero.</summary>
public readonly record struct PolestarTelemetrySnapshot(
    ReadingSnapshot Snapshot,
    IReadOnlyDictionary<string, ReadingProvenance> Provenance,
    bool QuotaExhausted,
    IReadOnlyList<string> Warnings)
{
    public IReadOnlyDictionary<string, double?> Values => Snapshot.Values;

    public IReadOnlyList<string> Missing => Snapshot.Missing;

    public DateTimeOffset FetchedAt => Snapshot.FetchedAt;

    public static implicit operator ReadingSnapshot(PolestarTelemetrySnapshot snapshot) => snapshot.Snapshot;
}

/// <summary>
/// Polestar's three connection modes over one injected transport. Sign-in keeps the read and
/// command grants in separate credential slots; telemetry decodes through the shared domain
/// primitives so a missing wire field is reported as unavailable instead of zero.
/// </summary>
public sealed class PolestarProvider
{
    public const string ProviderName = "polestar";

    private static readonly string[] ReadingKeys =
        ["battery", "range", "odometer", "chargingPowerWatts", "targetSoc"];

    /// <summary>Carried when reported, never listed as missing.</summary>
    private static readonly string[] OptionalReadingKeys =
    [
        "isCharging", "minutesToFull", "reportedAtUnixSeconds", "daysToService", "distanceToServiceKm",
        "serviceWarning", "brakeFluidWarning", "coolantWarning", "oilWarning", VehicleReadouts.ChargingStateKey,
        NowTelemetry.ChargingReportedAt, NowTelemetry.ChargingPowerReportedAt
    ];

    private readonly object gate = new();
    private readonly IPolestarTransport transport;
    private readonly IProtectedCredentialStore credentials;
    private readonly TokenLifecycle readTokens;
    private readonly TokenLifecycle writeTokens;
    private readonly Func<DateTimeOffset> now;
    private readonly PolestarMode mode;
    private readonly OAuthCallbackAuthority callbacks;
    private readonly PolestarQuotaBudget quota;
    private readonly Action<PolestarQuotaBudgetState>? persistQuota;
    private readonly PolestarNowClient? nowClient;
    private readonly PolestarCarDataClient? carDataClient;
    private readonly Dictionary<TripHistoryScope, PolestarCarData> carData = [];
    private readonly Dictionary<TripHistoryScope, TelemetryState> telemetry = [];
    private readonly Dictionary<TripHistoryScope, DateTimeOffset> observedAt = [];
    private long epoch;
    // Rotated refresh tokens the store refused. Each is newer than the stored copy.
    private readonly Dictionary<CredentialScope, string> unstored = [];
    private readonly Dictionary<CredentialScope, long> signIns = [];
    // The account whose tokens each lifecycle currently holds.
    private readonly Dictionary<CredentialGrant, string> lifecycleOwners = [];
    private (string Account, string Read, string Write)? verifiedCommandTokens;

    public PolestarProvider(
        IPolestarTransport transport,
        IProtectedCredentialStore credentials,
        TokenLifecycle tokens,
        Func<DateTimeOffset> now,
        PolestarMode mode = PolestarMode.Consumer,
        OAuthCallbackAuthority? callbacks = null,
        TokenLifecycle? commandTokens = null,
        PolestarQuotaBudget? quota = null,
        PolestarCommandClient? nowTransport = null,
        Action<string>? carDataDiagnostics = null,
        Action<PolestarQuotaBudgetState>? persistQuota = null)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        readTokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        this.now = now ?? throw new ArgumentNullException(nameof(now));
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown Polestar mode.");
        }

        this.mode = mode;
        this.callbacks = callbacks ?? new OAuthCallbackAuthority();
        this.quota = quota ?? new PolestarQuotaBudget();
        this.persistQuota = persistQuota;
        nowClient = nowTransport is null ? null : new PolestarNowClient(nowTransport);
        carDataClient = nowTransport is null ? null
            : new PolestarCarDataClient(nowTransport, carDataDiagnostics,
                () => CultureInfo.CurrentUICulture.Name);
        // The two OAuth clients mint independent grants. Sharing one lifecycle would let a
        // write grant overwrite the read grant's refresh token and access token.
        writeTokens = commandTokens ?? new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
    }

    public PolestarQuotaBudget Quota => quota;

    /// <summary>The configured connection surface. The Developer Portal is read-only.</summary>
    public PolestarMode Mode => mode;

    public int PendingSignInCount => callbacks.PendingCount;

    /// <summary>True while the one-time flow for <paramref name="state"/> can still be completed.</summary>
    public bool IsSignInPending(string state) => callbacks.IsFlowPending(state);

    /// <summary>Starts a PKCE sign-in with the client that matches the requested grant. The read
    /// client can list cars; only the command client is allowlisted to invoke remote actions.</summary>
    public PolestarSignInRequest BeginSignIn(
        PolestarMode mode, string accountId, string redirectUri, CredentialGrant grant)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown Polestar mode.");
        }

        accountId = CanonicalAccount(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);

        var flow = PolestarFlows.Select(grant);
        var parsed = new Uri(redirectUri, UriKind.Absolute);
        // The command client's polestar-explore custom scheme still has an approved host
        // (explore.polestar.com). Without it the redirect authority rejects every write flow.
        string[] hosts = string.IsNullOrEmpty(parsed.Host) ? [] : [parsed.Host];
        callbacks.RegisterRedirect(ProviderName, redirectUri, hosts);

        var (request, verifier) = callbacks.BeginWithVerifier(
            ProviderName,
            accountId,
            grant: grant,
            scopes: flow.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var url = AuthorizationUrlBuilder.Build(new AuthorizationRequestInput(
            ProviderName, flow.ClientId, PolestarEndpoints.Authorization, redirectUri, request));
        return new PolestarSignInRequest(mode, accountId, flow, request, verifier, url);
    }

    /// <summary>Validates the callback, exchanges the code over the injected transport and
    /// persists the refresh token under this grant only. An invalid callback consumes nothing
    /// and writes no credential.</summary>
    public Task<PolestarSignInResult> CompleteSignIn(
        PolestarSignInRequest request, Uri callback, CancellationToken cancellationToken = default) =>
        CompleteSignInAsync(request, callback, cancellationToken);

    public async Task<PolestarSignInResult> CompleteSignInAsync(
        PolestarSignInRequest request, Uri callback, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        // Sign-out may land while the token POST is in flight. The epoch is captured before
        // that await and re-checked under the same gate SignOut uses before any state is written.
        var capturedEpoch = Volatile.Read(ref epoch);
        var validated = callbacks.Complete(
            ProviderName, request.AccountId, callback, request.Verifier, request.Request.Grant);
        if (!validated.Accepted)
        {
            return PolestarSignInResult.Failure(validated.Reason ?? "rejected");
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = request.Flow.ClientId,
            ["code"] = validated.Code ?? string.Empty,
            ["redirect_uri"] = request.Request.RedirectUri,
            ["code_verifier"] = request.Verifier
        };
        var response = await PostAsync(
            new Uri(PolestarEndpoints.Token), Form(fields), FormHeaders(), cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            return PolestarSignInResult.Failure($"token-rejected:{response.StatusCode}");
        }

        var grant = ParseGrant(response.Body);
        string? verifiedReadToken = null;
        if (request.Request.Grant == CredentialGrant.Write)
        {
            if (string.IsNullOrWhiteSpace(grant.RefreshToken))
            {
                return PolestarSignInResult.Failure("missing-command-refresh-token");
            }

            verifiedReadToken = await AccessTokenAsync(request.AccountId, CredentialGrant.Read, cancellationToken)
                .ConfigureAwait(false);
            if (!await CommandIdentitiesMatchAsync(verifiedReadToken, grant.AccessToken, cancellationToken)
                .ConfigureAwait(false))
            {
                return PolestarSignInResult.Failure("command-account-mismatch");
            }
        }

        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (epoch != capturedEpoch || (verifiedReadToken is not null
                && (readTokens.AccessToken != verifiedReadToken
                    || lifecycleOwners.GetValueOrDefault(CredentialGrant.Read) != request.AccountId)))
            {
                return PolestarSignInResult.Failure("session-changed");
            }

            var slot = new CredentialScope(ProviderName, request.AccountId, request.Request.Grant);
            if (grant.RefreshToken is { Length: > 0 } refresh)
            {
                credentials.Write(slot, refresh);
            }
            else
            {
                credentials.Delete(slot);
            }

            var lifecycle = LifecycleFor(request.Request.Grant);
            // A renewal still in flight belongs to the grant this sign-in replaces.
            signIns[slot] = signIns.GetValueOrDefault(slot) + 1;
            unstored.Remove(slot);
            lifecycle.CancelInFlightGrant();
            lifecycle.Reset();
            lifecycle.Adopt(grant, now());
            lifecycleOwners[request.Request.Grant] = request.AccountId;

            verifiedCommandTokens = verifiedReadToken is null
                ? null : (request.AccountId, verifiedReadToken, grant.AccessToken);
        }

        return PolestarSignInResult.Success();
    }

    /// <summary>Reads discovery from the surface that owns telemetry in this mode. In augmented
    /// mode the portal lists the garage and consumer cars only fill in missing metadata, with
    /// <see cref="ReadingProvenance.Cached"/> carried through.</summary>
    public Task<PolestarDiscovery> DiscoverAsync(
        TripHistoryScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return DiscoverAsync(scope.AccountId, cancellationToken);
    }

    /// <summary>Lists the account's cars. Discovery needs no VIN: it is how a VIN is learned.</summary>
    public async Task<PolestarDiscovery> DiscoverAsync(
        string accountId, CancellationToken cancellationToken = default)
    {
        accountId = CanonicalAccount(accountId);
        cancellationToken.ThrowIfCancellationRequested();
        var token = await AccessTokenAsync(accountId, CredentialGrant.Read, cancellationToken)
            .ConfigureAwait(false);
        var domainMode = DomainMode(mode);

        IReadOnlyList<ConsumerCarTelemetry> portalCars = mode == PolestarMode.Consumer
            ? []
            : await DiscoverPortalAsync(token, cancellationToken).ConfigureAwait(false);
        var warnings = new List<string>();
        (IReadOnlyList<ConsumerCarTelemetry> Cars, GraphQLErrorSummary Errors, int Status) consumer =
            mode == PolestarMode.DataPortal
                ? ([], new GraphQLErrorSummary(GraphQLErrorClass.None, []), 0)
                : await DiscoverConsumerAsync(domainMode, token, cancellationToken).ConfigureAwait(false);
        if (consumer.Errors.IsAuthentication)
        {
            // One forced refresh exactly as the GraphQL client does; a second rejection is final.
            token = await AccessTokenAsync(accountId, CredentialGrant.Read, cancellationToken, rejectedToken: token)
                .ConfigureAwait(false);
            consumer = await DiscoverConsumerAsync(domainMode, token, cancellationToken).ConfigureAwait(false);
            if (consumer.Errors.IsAuthentication)
            {
                throw new PolestarProviderException(
                    "The renewed Polestar grant was rejected.",
                    consumer.Status is 401 or 403 ? consumer.Status : 401);
            }
        }

        if (consumer.Errors.IsFatal)
        {
            throw new PolestarProviderException("Polestar discovery failed: " +
                string.Join(" | ", consumer.Errors.Summaries.Take(5)));
        }

        warnings.AddRange(consumer.Errors.Summaries.Select(summary => "partial:" + summary));
        var cars = MergeCars(portalCars, consumer.Cars);
        var provenance = new Dictionary<string, ReadingProvenance>(StringComparer.OrdinalIgnoreCase);
        foreach (var car in cars)
        {
            var vin = car.Vin.Value;
            if (!string.IsNullOrEmpty(vin))
            {
                provenance[vin] = car.Vin.Provenance;
            }
        }

        return new PolestarDiscovery(mode, cars, provenance, warnings);
    }

    /// <summary>Decodes the mode's telemetry surfaces and merges observed values over cached
    /// overlays. A quota-exhausted response changes the quota flag and leaves previously
    /// observed values intact, including their original timestamp and provenance.</summary>
    public async Task<PolestarTelemetrySnapshot> ReadTelemetryAsync(
        TripHistoryScope scope, CancellationToken cancellationToken = default,
        IReadOnlySet<string>? nowFeatures = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var token = await AccessTokenAsync(scope.AccountId, CredentialGrant.Read, cancellationToken)
            .ConfigureAwait(false);
        var domainMode = DomainMode(mode);
        var fetched = await FetchAsync(token, domainMode, scope, cancellationToken, nowFeatures).ConfigureAwait(false);
        if (fetched.UnauthorizedStatus != 0)
        {
            // A refused bearer is the one case where the cached token is known to be dead.
            // Renew against this grant only, then replay the read once with the new token.
            token = await AccessTokenAsync(
                    scope.AccountId, CredentialGrant.Read, cancellationToken, rejectedToken: token)
                .ConfigureAwait(false);
            fetched = await FetchAsync(token, domainMode, scope, cancellationToken, nowFeatures).ConfigureAwait(false);
        }

        if (fetched.UnauthorizedStatus != 0)
        {
            throw new PolestarProviderException(
                "The renewed Polestar grant was rejected.", fetched.UnauthorizedStatus);
        }

        var readsServices = mode != PolestarMode.DataPortal && !fetched.QuotaExhausted
            && nowFeatures is { Count: > 0 };
        var capturedEpoch = Volatile.Read(ref epoch);
        var commandToken = verifiedCommandTokens is { } verified && verified.Account == scope.AccountId
            ? verified.Write : null;
        var advertisedCapabilities = CarData(scope)?.Equipment?.AdvertisedCapabilities;
        var details = readsServices && carDataClient is not null
            ? carDataClient.ReadAsync(
                scope.Vin, token, commandToken, nowFeatures!, cancellationToken, advertisedCapabilities)
            : null;
        var extras = readsServices && nowClient is not null
            ? await nowClient.ReadDetailedAsync(scope.Vin, token, nowFeatures!, cancellationToken)
                .ConfigureAwait(false)
            : null;
        if (details is not null)
        {
            var read = await details.ConfigureAwait(false);
            if (read.UnauthorizedStatus is 401 or 403)
            {
                // C3 can reject a bearer the portal accepts. Renew exactly this grant once and
                // replay the car-service reads with the replacement token.
                token = await AccessTokenAsync(scope.AccountId, CredentialGrant.Read, cancellationToken,
                    rejectedToken: token).ConfigureAwait(false);
                read = await carDataClient!.ReadAsync(scope.Vin, token, commandToken, nowFeatures!,
                    cancellationToken, advertisedCapabilities).ConfigureAwait(false);
                if (read.UnauthorizedStatus is 401 or 403)
                {
                    throw new PolestarProviderException(
                        "The renewed Polestar grant was rejected.", read.UnauthorizedStatus);
                }
            }

            // The single health read belongs to the Now client; keep its decoded detail beside the
            // other car services instead of issuing a second GetHealth from the car data client.
            read = read with { Health = read.Health ?? extras?.Health };
            lock (gate)
            {
                // A sign-out during the read must not leave the old account's car behind.
                if (epoch == capturedEpoch)
                {
                    carData[scope] = read.Over(carData.GetValueOrDefault(scope));
                }
            }
        }
        else if (extras?.Health is { } health)
        {
            lock (gate)
            {
                if (epoch == capturedEpoch)
                {
                    carData[scope] = new PolestarCarData(Health: health)
                        .Over(carData.GetValueOrDefault(scope));
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var state = StateFor(scope);
            foreach (var response in fetched.Responses)
            {
                // Only the domains that actually answered are applied; a 429 on one domain
                // leaves its previous reading untouched instead of blanking the whole refresh.
                state.Apply(response);
            }

            if (fetched.QuotaExhausted)
            {
                state.MarkQuotaExhausted();
            }

            if (fetched.Responses.Count > 0)
            {
                observedAt[scope] = now();
            }

            var snapshot = BuildSnapshot(state, observedAt.GetValueOrDefault(scope),
                fetched.QuotaExhausted, fetched.Warnings);
            if (extras is { Values.Count: > 0 })
            {
                snapshot = MergeNowReadings(snapshot, extras.Values);
            }

            var acquisition = fetched.Responses.Count == 0 && extras is not { Values.Count: > 0 }
                ? ReadingAcquisition.Unavailable
                : fetched.QuotaExhausted ? ReadingAcquisition.Degraded : ReadingAcquisition.Normal;
            return snapshot with { Snapshot = snapshot.Snapshot with { Acquisition = acquisition } };
        }
    }

    private PolestarTelemetrySnapshot MergeNowReadings(
        PolestarTelemetrySnapshot snapshot, IReadOnlyDictionary<string, double?> extras)
    {
        var values = new Dictionary<string, double?>(snapshot.Values, StringComparer.Ordinal);
        var provenance = new Dictionary<string, ReadingProvenance>(snapshot.Provenance, StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        bool KeepExisting(string key, string timestampKey) =>
            snapshot.Values.GetValueOrDefault(key) is not null
            && (snapshot.Values.GetValueOrDefault(timestampKey) is { } existing
                ? extras.GetValueOrDefault(timestampKey) is not { } incoming || incoming < existing
                : extras.GetValueOrDefault(timestampKey) is null);
        var keepCharging = KeepExisting(VehicleReadouts.ChargingStateKey, NowTelemetry.ChargingReportedAt);
        var keepPower = KeepExisting(VolvoProvider.ChargingPowerKey, NowTelemetry.ChargingPowerReportedAt);
        foreach (var (key, value) in extras)
        {
            if ((keepCharging && key is VehicleReadouts.ChargingStateKey or TraySignals.ChargingKey or NowTelemetry.ChargingReportedAt)
                || (keepPower && key is VolvoProvider.ChargingPowerKey or NowTelemetry.ChargingPowerReportedAt)
                || (KeepExisting(key, "reportedAtUnixSeconds") && key is "battery" or "range" or "minutesToFull" or "reportedAtUnixSeconds"))
            {
                continue;
            }

            values[key] = value;
            provenance[key] = ReadingProvenance.Observed;
            changed.Add(key);
        }

        return snapshot with
        {
            Snapshot = new ReadingSnapshot(snapshot.FetchedAt == default ? now() : snapshot.FetchedAt, values,
                snapshot.Missing.Where(key => !changed.Contains(key)).ToArray()),
            Provenance = provenance
        };
    }

    private async Task<(List<DecodedTelemetryResponse> Responses, List<string> Warnings,
        bool QuotaExhausted, int UnauthorizedStatus)> FetchAsync(
        string token, PolestarTelemetryMode domainMode, TripHistoryScope scope,
        CancellationToken cancellationToken, IReadOnlySet<string>? features)
    {
        var responses = new List<DecodedTelemetryResponse>();
        var warnings = new List<string>();
        var quotaExhausted = false;
        var unauthorizedStatus = 0;

        if (mode != PolestarMode.Consumer)
        {
            var current = now();
            var hour = current.UtcDateTime.Hour;
            IReadOnlyList<string> wanted;
            if (features is null)
            {
                // No feature set (legacy callers): keep the core-only sweep so a single portfolio
                // read never fans out into every optional domain.
                var domains = PolestarPortalFetchPlan.ForBudget(quota.RemainingCalls, hour);
                wanted = PolestarPortalFetchPlan.CoreDomains
                    .Where(domain => domains.Contains(domain, StringComparer.Ordinal)).ToArray();
                if (wanted.Count < PolestarPortalFetchPlan.CoreDomains.Length)
                {
                    quotaExhausted = true;
                }
            }
            else
            {
                var plan = PolestarPortalFetchPlan.ForBudget(
                    features, PolestarPortalFetchPlan.MaximumCost, hour);
                var untilReset = NextUtcMidnight(current) - current;
                var budget = PolestarPortalFetchPlan.RefreshCallBudget(quota.RemainingCalls, untilReset);
                wanted = plan.Take(budget).ToArray();
                if (budget < plan.Count)
                {
                    quotaExhausted = true;
                }
            }

            // Reserve the whole cycle before any response arrives, so a Retry-After on one
            // domain cannot retroactively cancel a sibling domain that was already admitted.
            // Persist the counter on the way out so a restart resumes the same day's spend.
            var admitted = new List<string>(wanted.Count);
            foreach (var domain in wanted)
            {
                if (!quota.TryReserve(now(), out _))
                {
                    quotaExhausted = true;
                    break;
                }

                admitted.Add(domain);
            }

            PersistQuota();
            foreach (var domain in admitted)
            {
                var response = await GetAsync(PortalUri(scope, $"telemetry/{domain}"), token, cancellationToken)
                    .ConfigureAwait(false);
                if (response.StatusCode is 401 or 403)
                {
                    unauthorizedStatus = response.StatusCode;
                }
                else if (response.IsQuotaExhausted)
                {
                    quotaExhausted = true;
                    if (response.RetryAfterSeconds is { } seconds)
                    {
                        quota.Block(TimeSpan.FromSeconds(seconds), now());
                        PersistQuota();
                    }
                }
                else
                {
                    responses.Add(DecodePayload(response, domainMode, TelemetryChannel.DataPortal, scope.Vin));
                }
            }
        }

        if (mode != PolestarMode.DataPortal)
        {
            var graphQL = await PostAsync(
                new Uri(PolestarEndpoints.ConsumerGraphQL),
                JsonSerializer.Serialize(new
                {
                    query = TelematicsQuery,
                    variables = new { vins = new[] { scope.Vin } }
                }),
                JsonHeaders(token),
                cancellationToken).ConfigureAwait(false);
            if (graphQL.StatusCode is 401 or 403)
            {
                unauthorizedStatus = graphQL.StatusCode;
            }
            else if (graphQL.IsQuotaExhausted)
            {
                quotaExhausted = true;
                if (graphQL.RetryAfterSeconds is { } seconds)
                {
                    quota.Block(TimeSpan.FromSeconds(seconds), now());
                    PersistQuota();
                }
            }
            else
            {
                using var document = ParseJson(graphQL.Body, "Polestar telemetry");
                var errors = GraphQLResponseInspector.Inspect(document.RootElement);
                if (errors.IsAuthentication)
                {
                    unauthorizedStatus = 401;
                }
                else if (errors.IsFatal)
                {
                    throw new PolestarProviderException("Polestar telemetry failed: " +
                        string.Join(" | ", errors.Summaries.Take(5)));
                }
                else
                {
                    warnings.AddRange(errors.Summaries.Select(summary => "partial:" + summary));
                    responses.Add(DecodePayload(graphQL, domainMode, TelemetryChannel.ConsumerGraphQL, scope.Vin));
                }
            }

            // The consumer gRPC telematics surface (services.vehiclestates.* over HTTP/2 with
            // protobuf framing, see macOS PolestarGRPC.swift) is not implemented on Windows yet
            // (audit AUTH-07). The former JSON POST to "grpc/telematics" was an invented path and
            // is removed; GraphQL remains the only consumer telemetry channel here.
        }

        return (responses, warnings, quotaExhausted, unauthorizedStatus);
    }

    private void PersistQuota()
    {
        if (persistQuota is not { } persist)
        {
            return;
        }

        try
        {
            persist(quota.Snapshot());
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // A state store can be momentarily unavailable; the in-memory counter still holds
            // the spend, and a later reservation tries again.
            _ = exception;
        }
    }

    private static DateTimeOffset NextUtcMidnight(DateTimeOffset now) =>
        new(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);

    /// <summary>Purges both grants and every cached reading for the account. Pending callbacks
    /// and in-flight token work are invalidated so a late grant cannot re-bind the account.</summary>
    public void SignOut(string accountId)
    {
        accountId = CanonicalAccount(accountId);
        lock (gate)
        {
            // CompleteSignInAsync re-checks this epoch under the same gate before it adopts a
            // grant that landed after the user signed out.
            Interlocked.Increment(ref epoch);
            credentials.Delete(new CredentialScope(ProviderName, accountId, CredentialGrant.Read));
            credentials.Delete(new CredentialScope(ProviderName, accountId, CredentialGrant.Write));
            callbacks.Invalidate(ProviderName, accountId);
            foreach (var slot in unstored.Keys.Where(slot => slot.AccountId == accountId).ToArray())
            {
                unstored.Remove(slot);
            }

            lifecycleOwners.Clear();
            readTokens.CancelInFlightGrant();
            readTokens.Reset();
            writeTokens.CancelInFlightGrant();
            writeTokens.Reset();
            verifiedCommandTokens = null;
            foreach (var scope in telemetry.Keys.Where(scope => scope.AccountId == accountId).ToArray())
            {
                telemetry.Remove(scope);
                observedAt.Remove(scope);
            }

            foreach (var scope in carData.Keys.Where(scope => scope.AccountId == accountId).ToArray())
            {
                carData.Remove(scope);
            }

            carDataClient?.Reset();
        }
    }

    /// <summary>The last answered equipment, software, trip and schedule reads for one car,
    /// or null before any of them answered.</summary>
    public PolestarCarData? CarData(TripHistoryScope scope)
    {
        lock (gate)
        {
            return carData.GetValueOrDefault(scope);
        }
    }

    /// <summary>Whether this account has authorized the command client.</summary>
    public bool HasCommandGrant(string accountId)
    {
        accountId = CanonicalAccount(accountId);
        return credentials.Read(
            new CredentialScope(ProviderName, accountId, CredentialGrant.Write)) is not null;
    }

    public bool HasUnstoredGrant(string accountId, CredentialGrant grant)
    {
        accountId = CanonicalAccount(accountId);
        lock (gate)
        {
            return unstored.ContainsKey(new CredentialScope(ProviderName, accountId, grant));
        }
    }

    /// <summary>
    /// The tokens one remote command needs. The command client's token is fetched only for vehicle
    /// invocations, and stays null when the reader has not authorized remote commands.
    /// </summary>
    public async Task<PolestarCommandTokens> CommandTokensAsync(
        string accountId, bool needsCommandClient, CancellationToken cancellationToken = default)
    {
        accountId = CanonicalAccount(accountId);
        if (!HasCommandGrant(accountId))
        {
            throw new PolestarProviderException("Authorize Polestar remote commands first.");
        }

        var capturedEpoch = Volatile.Read(ref epoch);
        var access = await AccessTokenAsync(accountId, CredentialGrant.Read, cancellationToken)
            .ConfigureAwait(false);
        var command = await AccessTokenAsync(accountId, CredentialGrant.Write, cancellationToken)
            .ConfigureAwait(false);
        var pair = (accountId, access, command);
        bool verified;
        bool unstoredGrant;
        lock (gate)
        {
            verified = verifiedCommandTokens == pair;
            unstoredGrant = unstored.ContainsKey(
                new CredentialScope(ProviderName, accountId, CredentialGrant.Read))
                || unstored.ContainsKey(
                    new CredentialScope(ProviderName, accountId, CredentialGrant.Write));
        }

        if (unstoredGrant)
        {
            throw new PolestarProviderException(
                "The Polestar command grant could not be stored safely. Sign in again.");
        }

        if (!verified && !await CommandIdentitiesMatchAsync(access, command, cancellationToken).ConfigureAwait(false))
        {
            throw new PolestarProviderException("The Polestar command account does not match the signed-in account.");
        }

        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (capturedEpoch != epoch
                || lifecycleOwners.GetValueOrDefault(CredentialGrant.Read) != accountId
                || lifecycleOwners.GetValueOrDefault(CredentialGrant.Write) != accountId
                || readTokens.AccessToken != access || writeTokens.AccessToken != command)
            {
                throw new PolestarProviderException("The Polestar sign-in changed before the command could be sent.");
            }

            verifiedCommandTokens = pair;
            return new PolestarCommandTokens(access, needsCommandClient ? command : null);
        }
    }

    private async Task<bool> CommandIdentitiesMatchAsync(
        string readToken, string commandToken, CancellationToken cancellationToken)
    {
        var issuer = new Uri(PolestarEndpoints.Issuer);
        var discovery = await transport.SendAsync(new Uri(issuer, "/.well-known/openid-configuration"),
            new Dictionary<string, string> { ["Accept"] = "application/json" }, null, cancellationToken)
            .ConfigureAwait(false);
        if (!discovery.IsSuccess)
        {
            throw new PolestarProviderException("Polestar account verification failed.", discovery.StatusCode);
        }

        using var metadata = JsonDocument.Parse(discovery.Content);
        if (metadata.RootElement.ValueKind != JsonValueKind.Object
            || !metadata.RootElement.TryGetProperty("userinfo_endpoint", out var value)
            || value.ValueKind != JsonValueKind.String
            || !Uri.TryCreate(value.GetString(), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != issuer.Scheme || endpoint.Host != issuer.Host || endpoint.Port != issuer.Port
            || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
        {
            throw new PolestarProviderException("Polestar account verification endpoint is unavailable.");
        }

        var read = await CommandIdentityAsync(endpoint, readToken, cancellationToken).ConfigureAwait(false);
        var write = await CommandIdentityAsync(endpoint, commandToken, cancellationToken).ConfigureAwait(false);
        return string.Equals(read.Subject, write.Subject, StringComparison.Ordinal)
            || (read.VerifiedEmail is not null
                && string.Equals(read.VerifiedEmail, write.VerifiedEmail, StringComparison.Ordinal));
    }

    private async Task<(string Subject, string? VerifiedEmail)> CommandIdentityAsync(
        Uri endpoint, string token, CancellationToken cancellationToken)
    {
        var response = await GetAsync(endpoint, token, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            throw new PolestarProviderException("Polestar account verification failed.", response.StatusCode);
        }

        using var identity = JsonDocument.Parse(response.Content);
        var root = identity.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("sub", out var subject)
            || subject.ValueKind != JsonValueKind.String || subject.GetString() is not { Length: > 0 } id)
        {
            throw new PolestarProviderException("Polestar did not return an account identity.");
        }

        var email = root.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True
            && root.TryGetProperty("email", out var address) && address.ValueKind == JsonValueKind.String
            && address.GetString() is { Length: > 0 } text ? CanonicalEmail(text) : null;
        return (CanonicalSubject(id), email);
    }

    private static string CanonicalSubject(string value)
    {
        var canonical = value.Trim().Normalize(NormalizationForm.FormC);
        if (canonical.Length is < 1 or > 512 || canonical.Any(char.IsControl))
        {
            throw new PolestarProviderException("Polestar did not return a usable account identity.");
        }

        return canonical;
    }

    private static string? CanonicalEmail(string value)
    {
        var canonical = value.Trim().Normalize(NormalizationForm.FormC);
        if (canonical.Length is < 3 or > 320
            || canonical.Any(char.IsControl)
            || canonical.IndexOf('@') <= 0
            || canonical.LastIndexOf('@') != canonical.IndexOf('@'))
        {
            return null;
        }

        return canonical.ToUpperInvariant();
    }

    private async Task<string> AccessTokenAsync(
        string accountId,
        CredentialGrant grant,
        CancellationToken cancellationToken,
        string? rejectedToken = null)
    {
        accountId = CanonicalAccount(accountId);
        var lifecycle = LifecycleFor(grant);
        var capturedEpoch = Volatile.Read(ref epoch);
        var slot = new CredentialScope(ProviderName, accountId, grant);
        var portalMode = mode == PolestarMode.DataPortal
            && grant == CredentialGrant.Read
            && transport.SupportsPortalTokens;
        var stored = credentials.Read(slot);
        lock (gate)
        {
            // One lifecycle serves one account at a time; another account starts from its own grant.
            if (lifecycleOwners.TryGetValue(grant, out var owner) && owner != accountId)
            {
                lifecycle.CancelInFlightGrant();
                lifecycle.Reset();
            }

            lifecycleOwners[grant] = accountId;
            if (!portalMode
                && string.IsNullOrEmpty(lifecycle.AccessToken)
                && lifecycle.RefreshToken is null
                && !string.IsNullOrEmpty(stored))
            {
                lifecycle.PrepareForRestore(stored);
            }
        }

        if (!portalMode && string.IsNullOrEmpty(lifecycle.AccessToken) && lifecycle.RefreshToken is null)
        {
            throw new PolestarProviderException("No stored Polestar grant for this account.")
            {
                RequiresSignIn = true
            };
        }

        // Refresh does the renewal-window arithmetic. A rejected bearer forces an immediate
        // replacement of exactly this token, without touching the other grant's lifecycle. In
        // Data Portal mode the same slot is refilled from the client-credentials grant.
        TokenLifecycle.Outcome outcome;
        try
        {
            outcome = await lifecycle.Refresh(
                rejectedToken is null
                    ? TokenLifecycle.Reason.RenewalWindow
                    : TokenLifecycle.Reason.ServerRefused,
                now(),
                () => Volatile.Read(ref epoch) == capturedEpoch,
                portalMode
                    ? () => transport.RequestPortalTokenAsync(cancellationToken)
                    : () => RotateRefreshAsync(slot, lifecycle, capturedEpoch, cancellationToken),
                rejectedToken).ConfigureAwait(false);
        }
        catch (PolestarProviderException exception) when (exception.RequiresSignIn)
        {
            lock (gate)
            {
                if (lifecycleOwners.GetValueOrDefault(grant) == accountId)
                {
                    lifecycle.Reset();
                }
            }

            throw;
        }

        if (outcome == TokenLifecycle.Outcome.DeadGrant)
        {
            throw new PolestarProviderException("The stored Polestar grant was rejected.");
        }

        lock (gate)
        {
            if (epoch != capturedEpoch || lifecycleOwners.GetValueOrDefault(grant) != accountId)
            {
                throw new OperationCanceledException("The Polestar session changed while renewing a grant.");
            }

            return lifecycle.AccessToken
                ?? throw new PolestarProviderException("The Polestar grant yielded no access token.");
        }
    }

    private TokenLifecycle LifecycleFor(CredentialGrant grant) => grant switch
    {
        CredentialGrant.Read => readTokens,
        CredentialGrant.Write => writeTokens,
        _ => throw new ArgumentOutOfRangeException(nameof(grant), grant,
            "Only read and write grants have a Polestar token lifecycle.")
    };

    private static string CanonicalAccount(string accountId) =>
        new CredentialScope(ProviderName, accountId, CredentialGrant.Read).AccountId;

    /// <summary>Renews one grant and stores the rotated refresh token before anything uses the
    /// result: the server may already have retired the token that was presented.</summary>
    private async Task<TokenLifecycle.Grant> RotateRefreshAsync(
        CredentialScope slot, TokenLifecycle lifecycle, long capturedEpoch, CancellationToken cancellationToken)
    {
        string presented;
        long signIn;
        lock (gate)
        {
            // Read here rather than before the flight, so an earlier rotation is never replayed.
            presented = unstored.GetValueOrDefault(slot)
                ?? credentials.Read(slot) ?? lifecycle.RefreshToken ?? string.Empty;
            signIn = signIns.GetValueOrDefault(slot);
        }

        TokenLifecycle.Grant renewed;
        try
        {
            renewed = await ExchangeRefreshAsync(presented, slot.Grant, cancellationToken).ConfigureAwait(false);
        }
        catch (PolestarProviderException exception) when (exception.RequiresSignIn)
        {
            lock (gate)
            {
                // The server retired this grant. Drop it, unless a newer sign-in owns the slot.
                if (epoch == capturedEpoch && signIns.GetValueOrDefault(slot) == signIn)
                {
                    unstored.Remove(slot);
                    credentials.Delete(slot);
                }
            }

            throw;
        }

        lock (gate)
        {
            // A sign-out or a new sign-in during the request owns the slot now.
            if (epoch == capturedEpoch && signIns.GetValueOrDefault(slot) == signIn
                && renewed.RefreshToken is { Length: > 0 } rotated && rotated != presented)
            {
                try
                {
                    credentials.Write(slot, rotated);
                    unstored.Remove(slot);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    _ = exception;
                    // The rotation remains usable for this process. The public unstored state
                    // prevents a caller from mistaking it for durable persistence.
                    unstored[slot] = rotated;
                }
            }
        }

        return renewed;
    }

    private async Task<TokenLifecycle.Grant> ExchangeRefreshAsync(
        string refresh, CredentialGrant grant, CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = PolestarFlows.Select(grant).ClientId,
            ["refresh_token"] = refresh
        };
        var response = await PostAsync(
            new Uri(PolestarEndpoints.Token), Form(fields), FormHeaders(), cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode is 400 or 401 && IsInvalidGrant(response.Body))
        {
            throw new PolestarProviderException(
                "The Polestar sign-in has expired. Sign in again.", response.StatusCode)
            {
                RequiresSignIn = true
            };
        }

        EnsureSuccess(response, "Polestar token grant");
        return ParseGrant(response.Body);
    }

    private async Task<(IReadOnlyList<ConsumerCarTelemetry> Cars, GraphQLErrorSummary Errors, int Status)>
        DiscoverConsumerAsync(
        PolestarTelemetryMode domainMode, string token, CancellationToken cancellationToken)
    {
        const string query = "query { getConsumerCarsV2 { vin internalVehicleIdentifier modelName "
            + "modelYear registrationNo pno34 structureWeek } }";
        var response = await PostAsync(
            new Uri(PolestarEndpoints.ConsumerGraphQL),
            JsonSerializer.Serialize(new { query }),
            JsonHeaders(token),
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is 401 or 403)
        {
            return ([], new GraphQLErrorSummary(GraphQLErrorClass.Authentication, []), response.StatusCode);
        }

        EnsureSuccess(response, "Polestar vehicle discovery");
        using var document = ParseJson(response.Body, "Polestar vehicle discovery");
        var errors = GraphQLResponseInspector.Inspect(document.RootElement);
        if (errors.IsAuthentication || errors.IsFatal)
        {
            return ([], errors, response.StatusCode);
        }

        var cars = PolestarTelemetry.DecodeConsumerCars(
            document.RootElement, PolestarTelemetry.Decoder(domainMode, TelemetryChannel.ConsumerGraphQL));
        return (cars, errors, response.StatusCode);
    }

    private async Task<IReadOnlyList<ConsumerCarTelemetry>> DiscoverPortalAsync(
        string token, CancellationToken cancellationToken)
    {
        var response = await GetAsync(new Uri(new Uri(PolestarEndpoints.DataPortal), "v1/vehicles"), token, cancellationToken)
            .ConfigureAwait(false);
        EnsureSuccess(response, "Polestar Data Portal vehicle discovery");
        using var document = ParseJson(response.Body, "Polestar Data Portal vehicle discovery");
        var provenance = PolestarTelemetry.ProvenanceFor(DomainMode(mode), TelemetryChannel.DataPortal);
        var cars = new List<ConsumerCarTelemetry>();
        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in data.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } vin)
                {
                    cars.Add(new ConsumerCarTelemetry(
                        new ProvenanceValue<string>(vin, provenance),
                        ProvenanceValue<string>.Unavailable(),
                        ProvenanceValue<string>.Unavailable(),
                        ProvenanceValue<string>.Unavailable(),
                        ProvenanceValue<string>.Unavailable(),
                        ProvenanceValue<string>.Unavailable(),
                        ProvenanceValue<string>.Unavailable()));
                }
            }
        }

        return cars;
    }

    private static IReadOnlyList<ConsumerCarTelemetry> MergeCars(
        IReadOnlyList<ConsumerCarTelemetry> portal, IReadOnlyList<ConsumerCarTelemetry> consumer)
    {
        var byVin = new Dictionary<string, ConsumerCarTelemetry>(StringComparer.OrdinalIgnoreCase);
        foreach (var car in consumer)
        {
            var vin = car.Vin.Value;
            if (!string.IsNullOrEmpty(vin))
            {
                byVin[vin] = car;
            }
        }

        foreach (var car in portal)
        {
            var vin = car.Vin.Value;
            if (string.IsNullOrEmpty(vin))
            {
                continue;
            }

            byVin[vin] = byVin.TryGetValue(vin, out var overlay) ? MergeCar(car, overlay) : car;
        }

        return byVin.Values.ToArray();
    }

    private static ConsumerCarTelemetry MergeCar(ConsumerCarTelemetry primary, ConsumerCarTelemetry overlay) =>
        new(
            Pick(primary.Vin, overlay.Vin),
            Pick(primary.InternalVehicleIdentifier, overlay.InternalVehicleIdentifier),
            Pick(primary.ModelName, overlay.ModelName),
            Pick(primary.ModelYear, overlay.ModelYear),
            Pick(primary.RegistrationNo, overlay.RegistrationNo),
            Pick(primary.Pno34, overlay.Pno34),
            Pick(primary.StructureWeek, overlay.StructureWeek));

    private static ProvenanceValue<T> Pick<T>(ProvenanceValue<T> primary, ProvenanceValue<T> overlay) =>
        primary.IsAvailable ? primary : overlay;

    private static DecodedTelemetryResponse DecodePayload(
        PolestarHttpResponse response,
        PolestarTelemetryMode domainMode,
        TelemetryChannel channel,
        string vin)
    {
        var decoded = new DecodedTelemetryResponse { QuotaExhausted = response.IsQuotaExhausted };
        if (!response.IsSuccess && !response.IsQuotaExhausted)
        {
            EnsureSuccess(response, "Polestar telemetry");
        }

        if (response.IsQuotaExhausted)
        {
            return decoded;
        }

        using var document = ParseJson(response.Body, "Polestar telemetry");
        var decoder = PolestarTelemetry.Decoder(domainMode, channel);
        DecodeTelematics(decoded, document.RootElement, decoder, vin);
        return decoded;
    }

    private static void DecodeTelematics(
        DecodedTelemetryResponse decoded, JsonElement root, GraphQLFieldDecoder decoder, string vin)
    {
        var payload = root;
        if (TryObject(payload, "data", out var data))
        {
            payload = data;
        }

        // The consumer service answers an object holding one array per reading, each entry carrying
        // its VIN. An array of per-car objects is accepted too. The portal returns one flat object.
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("carTelematicsV2", out var telematics))
        {
            payload = telematics.ValueKind switch
            {
                JsonValueKind.Array => SelectArray(telematics, vin),
                JsonValueKind.Object => telematics,
                _ => default
            };
        }

        // The portal serves one flat telemetry document per domain (see the sanitised
        // polestar-portal-battery/-odometer fixtures); the consumer query nests readings under
        // VIN-keyed arrays. Accept both shapes without changing which channel owns the value.
        var battery = SelectReading(payload, "battery", vin);
        if (battery.ValueKind != JsonValueKind.Object
            && HasAny(payload, "batteryChargeLevelPercentage", "estimatedDistanceToEmptyKm", "chargingPowerWatts"))
        {
            battery = payload;
        }

        decoded.With("battery", decoder.Double(battery, "batteryChargeLevelPercentage"));
        decoded.With("range", decoder.Double(battery, "estimatedDistanceToEmptyKm"));
        decoded.With("chargingPowerWatts", decoder.Double(battery, "chargingPowerWatts"));
        var charging = ChargingState(battery);
        if (charging != DomainChargingState.Unknown)
        {
            var provenance = decoder.Double(battery, "batteryChargeLevelPercentage").Provenance;
            if (provenance != ReadingProvenance.Unavailable)
            {
                decoded.With("isCharging", new ProvenanceValue<double>(charging.IsActivelyCharging() ? 1d : 0d, provenance));
                decoded.With(VehicleReadouts.ChargingStateKey, new ProvenanceValue<double>((int)charging, provenance));
            }
        }

        var odometer = SelectReading(payload, "odometer", vin);
        if (odometer.ValueKind != JsonValueKind.Object && HasAny(payload, "odometerMeters"))
        {
            odometer = payload;
        }

        decoded.With("odometer", ToKilometres(decoder.FlexibleInt(odometer, "odometerMeters")));
        decoded.With("targetSoc", decoder.Double(payload, "targetSocPercentage"));

        // Optional readings are added only when the car reported them, so a car without them does
        // not turn every refresh into a partial one.
        if (battery.ValueKind == JsonValueKind.Object)
        {
            AddReported(decoded, "minutesToFull",
                decoder.FlexibleInt(battery, "estimatedChargingTimeToFullMinutes"), minimum: 1);
            if (ReportedSeconds(battery) is { } reportedAt
                && decoder.Double(battery, "batteryChargeLevelPercentage").Provenance is var source
                && source != ReadingProvenance.Unavailable)
            {
                decoded.With("reportedAtUnixSeconds", new ProvenanceValue<double>(reportedAt, source));
                if (charging != DomainChargingState.Unknown)
                {
                    decoded.With(NowTelemetry.ChargingReportedAt, new ProvenanceValue<double>(reportedAt, source));
                }

                if (decoder.Double(battery, "chargingPowerWatts").IsAvailable)
                {
                    decoded.With(NowTelemetry.ChargingPowerReportedAt, new ProvenanceValue<double>(reportedAt, source));
                }
            }
        }

        var health = SelectReading(payload, "health", vin);
        if (health.ValueKind == JsonValueKind.Object)
        {
            AddReported(decoded, "daysToService", decoder.FlexibleInt(health, "daysToService"), minimum: 0);
            AddReported(decoded, "distanceToServiceKm",
                decoder.FlexibleInt(health, "distanceToServiceKm"), minimum: 0);
            AddWarning(decoded, "serviceWarning", decoder, health, "serviceWarning");
            AddWarning(decoded, "brakeFluidWarning", decoder, health, "brakeFluidLevelWarning");
            AddWarning(decoded, "coolantWarning", decoder, health, "engineCoolantLevelWarning");
            AddWarning(decoded, "oilWarning", decoder, health, "oilLevelWarning");
        }
    }

    private static void AddReported(
        DecodedTelemetryResponse decoded, string key, ProvenanceValue<int> value, int minimum)
    {
        if (value.IsAvailable && value.Value >= minimum)
        {
            decoded.With(key, new ProvenanceValue<double>(value.Value, value.Provenance));
        }
    }

    /// <summary>1 when the car reports a warning, 0 when it reports none. An unspecified or
    /// missing value stays unreported rather than reading as "no warning".</summary>
    private static void AddWarning(
        DecodedTelemetryResponse decoded, string key, GraphQLFieldDecoder decoder,
        JsonElement health, string field)
    {
        var value = decoder.FlexibleString(health, field);
        if (!value.IsAvailable || value.Value is not { Length: > 0 } text
            || text.Contains("UNSPECIFIED", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var warning = text.Contains("NO_WARNING", StringComparison.OrdinalIgnoreCase) ? 0d : 1d;
        decoded.With(key, new ProvenanceValue<double>(warning, value.Provenance));
    }

    private static double? ReportedSeconds(JsonElement reading)
    {
        if (!TryObject(reading, "timestamp", out var timestamp)
            || !timestamp.TryGetProperty("seconds", out var seconds))
        {
            return null;
        }

        var parsed = seconds.ValueKind switch
        {
            JsonValueKind.Number when seconds.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(seconds.GetString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var text) => text,
            _ => 0L
        };
        return parsed > 0 ? parsed : null;
    }

    private static DomainChargingState ChargingState(JsonElement battery)
    {
        if (battery.ValueKind != JsonValueKind.Object
            || !battery.TryGetProperty("chargingStatusV2", out var status))
        {
            return DomainChargingState.Unknown;
        }

        return status.ValueKind switch
        {
            JsonValueKind.Number when status.TryGetUInt64(out var code) => GraphQlChargingState(code),
            JsonValueKind.String when ulong.TryParse(status.GetString(), NumberStyles.None, CultureInfo.InvariantCulture,
                out var code) => GraphQlChargingState(code),
            JsonValueKind.String => DomainChargingStateMapping.FromRaw(status.GetString()),
            _ => DomainChargingState.Unknown
        };
    }

    private static DomainChargingState GraphQlChargingState(ulong value) => value switch
    {
        0 => DomainChargingState.Idle,
        1 => DomainChargingState.Charging,
        2 => DomainChargingState.Fault,
        3 => DomainChargingState.Scheduled,
        4 => DomainChargingState.Discharging,
        5 => DomainChargingState.Complete,
        6 => DomainChargingState.SmartCharging,
        _ => DomainChargingState.Unknown
    };

    private static bool HasAny(JsonElement parent, params string[] names)
    {
        if (parent.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var name in names)
        {
            if (parent.TryGetProperty(name, out _))
            {
                return true;
            }
        }

        return false;
    }

    private static JsonElement SelectReading(JsonElement payload, string name, string vin)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(name, out var value))
        {
            return default;
        }

        return value.ValueKind == JsonValueKind.Array ? SelectArray(value, vin) : value;
    }

    private static JsonElement SelectArray(JsonElement array, string vin)
    {
        JsonElement? unmatched = null;
        var matches = 0;
        foreach (var element in array.EnumerateArray())
        {
            if (decoderVin(element) is { } elementVin)
            {
                if (string.Equals(elementVin, vin, StringComparison.OrdinalIgnoreCase))
                {
                    return element;
                }

                unmatched = element;
                matches++;
            }
            else if (unmatched is null)
            {
                unmatched = element;
            }
        }

        // One reading without a VIN is the only shape that can be attributed safely.
        return matches == 0 && array.GetArrayLength() == 1 ? unmatched ?? default : default;

        static string? decoderVin(JsonElement element)
        {
            return element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty("vin", out var property)
                && property.ValueKind == JsonValueKind.String
                ? property.GetString()
                : null;
        }
    }

    private static ProvenanceValue<double> ToKilometres(ProvenanceValue<int> meters)
    {
        if (!meters.IsAvailable)
        {
            return ProvenanceValue<double>.Unavailable();
        }

        return new ProvenanceValue<double>(meters.Value / 1000.0, meters.Provenance);
    }

    private static bool TryObject(JsonElement parent, string name, out JsonElement value)
    {
        value = default;
        return parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out value)
            && value.ValueKind == JsonValueKind.Object;
    }

    private TelemetryState StateFor(TripHistoryScope scope)
    {
        if (!telemetry.TryGetValue(scope, out var state))
        {
            state = new TelemetryState();
            telemetry[scope] = state;
        }

        return state;
    }

    private static PolestarTelemetrySnapshot BuildSnapshot(
        TelemetryState state, DateTimeOffset fetchedAt, bool quotaExhausted, IReadOnlyList<string> warnings)
    {
        var values = new Dictionary<string, double?>(StringComparer.Ordinal);
        var provenance = new Dictionary<string, ReadingProvenance>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var key in ReadingKeys)
        {
            var reading = state.Get<double>(key);
            values[key] = reading.IsAvailable ? reading.Value : null;
            provenance[key] = reading.Provenance;
            if (!reading.IsAvailable)
            {
                missing.Add(key);
            }
        }

        foreach (var key in OptionalReadingKeys)
        {
            var reading = state.Get<double>(key);
            if (reading.IsAvailable)
            {
                values[key] = reading.Value;
                provenance[key] = reading.Provenance;
            }
        }

        return new PolestarTelemetrySnapshot(
            new ReadingSnapshot(fetchedAt, values, missing), provenance, quotaExhausted, warnings);
    }

    private static PolestarTelemetryMode DomainMode(PolestarMode value) => value switch
    {
        PolestarMode.Consumer => PolestarTelemetryMode.Consumer,
        PolestarMode.DataPortal => PolestarTelemetryMode.DataPortal,
        PolestarMode.Augmented => PolestarTelemetryMode.Augmented,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown Polestar mode.")
    };

    private static Uri PortalUri(TripHistoryScope scope, string path) =>
        new(new Uri(PolestarEndpoints.DataPortal), $"v1/vehicles/{Uri.EscapeDataString(scope.Vin)}/{path}");

    private Task<PolestarHttpResponse> GetAsync(Uri uri, string token, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Authorization"] = $"Bearer {token}",
            ["Accept"] = "application/json",
            ["x-client-id"] = ProviderName
        };
        return transport.SendAsync(uri, headers, null, cancellationToken);
    }

    private Task<PolestarHttpResponse> PostAsync(
        Uri uri, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken) =>
        transport.SendAsync(uri, headers, body, cancellationToken);

    private static Dictionary<string, string> FormHeaders() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Content-Type"] = "application/x-www-form-urlencoded",
        ["Accept"] = "application/json"
    };

    private static Dictionary<string, string> JsonHeaders(string token) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Authorization"] = $"Bearer {token}",
        ["Content-Type"] = "application/json",
        ["Accept"] = "application/json"
    };

    private static string Form(IReadOnlyDictionary<string, string> fields) => string.Join("&",
        fields.Select(field => $"{Uri.EscapeDataString(field.Key)}={Uri.EscapeDataString(field.Value)}"));

    /// <summary>An HTML error page or truncated body is a provider failure, not a parser crash.
    /// The body is never quoted: it can carry account data.</summary>
    private static JsonDocument ParseJson(string body, string operation)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            throw new PolestarProviderException(operation + " returned an unreadable answer.");
        }
    }

    private static bool IsInvalidGrant(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                && error.GetString() == "invalid_grant";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void EnsureSuccess(PolestarHttpResponse response, string operation)
    {
        if (!response.IsSuccess)
        {
            throw new PolestarProviderException(
                $"{operation} failed with HTTP {response.StatusCode}", response.StatusCode);
        }
    }

    private const string TelematicsQuery =
        "query CarTelematicsV2($vins: [String!]!) { carTelematicsV2(vins: $vins) { "
        + "battery { vin batteryChargeLevelPercentage estimatedDistanceToEmptyKm chargingStatusV2 "
        + "estimatedChargingTimeToFullMinutes timestamp { seconds } } "
        + "odometer { vin odometerMeters timestamp { seconds } } "
        + "health { vin daysToService distanceToServiceKm serviceWarning brakeFluidLevelWarning "
        + "engineCoolantLevelWarning oilLevelWarning timestamp { seconds } } } }";

    private static TokenLifecycle.Grant ParseGrant(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new PolestarProviderException("The Polestar token response was malformed.");
        }

        using (document)
        {
            var root = document.RootElement;
            var accessToken = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("access_token", out var access)
                && access.ValueKind == JsonValueKind.String
                ? access.GetString()
                : null;
            if (string.IsNullOrEmpty(accessToken))
            {
                throw new PolestarProviderException("The Polestar token response had no access token.");
            }

            string? refresh = null;
            if (root.TryGetProperty("refresh_token", out var rotated)
                && rotated.ValueKind == JsonValueKind.String)
            {
                var text = rotated.GetString();
                refresh = string.IsNullOrWhiteSpace(text)
                    || string.Equals(text, "null", StringComparison.OrdinalIgnoreCase) ? null : text;
            }

            if (!root.TryGetProperty("expires_in", out var lifetime)
                || lifetime.ValueKind != JsonValueKind.Number
                || !lifetime.TryGetDouble(out var expires)
                || !TokenLifetimePolicy.IsValid(expires))
            {
                throw new PolestarProviderException(
                    "The Polestar token response carried an invalid lifetime.");
            }

            return new TokenLifecycle.Grant(accessToken, refresh, expires);
        }
    }
}
