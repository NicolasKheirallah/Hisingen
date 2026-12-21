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
public sealed class PolestarProviderException(string message, int statusCode = 0) : Exception(message), ISignInFailure
{
    public int StatusCode { get; } = statusCode;

    /// <summary>True when only a new sign-in can recover: no grant, or one the server retired.</summary>
    public bool RequiresSignIn { get; init; }

    /// <summary>The OAuth `error` code parsed field-exactly from the token-endpoint body that
    /// retired the grant, when the provider parsed one. Internal plumbing so the purge site
    /// can report the code stage-only; the code is validated before any diagnostic use.</summary>
    internal string? OAuthErrorCode { get; init; }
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
/// is observed and a consumer-only VIN is cached, never the other way around.
/// <paramref name="OwnerFirstName"/> is the account holder's given name from userinfo when the
/// IdP reported one; it stays null otherwise and is never logged.</summary>
public readonly record struct PolestarDiscovery(
    PolestarMode Mode,
    IReadOnlyList<ConsumerCarTelemetry> Cars,
    IReadOnlyDictionary<string, ReadingProvenance> Provenance,
    IReadOnlyList<string> Warnings,
    string? OwnerFirstName = null);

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

    /// <summary>Optional portal domains that answered with an error or an unreadable payload
    /// on this refresh. Their previous values stay untouched; the alias is explicit so a
    /// caller can tell an absent reading from a zero.</summary>
    public IReadOnlyList<string> FailedDomains { get; init; } = [];

    /// <summary>Optional portal domains that truthfully reported no data for this vehicle
    /// (HTTP 404 with `DATA_NOT_AVAILABLE`). This is an absence, not an outage.</summary>
    public IReadOnlyList<string> AbsentDomains { get; init; } = [];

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
    private static readonly string[] OptionalReadingKeys = BuildOptionalReadingKeys();

    private static string[] BuildOptionalReadingKeys()
    {
        var keys = new List<string>
        {
            "isCharging", "minutesToFull", "reportedAtUnixSeconds", "daysToService", "distanceToServiceKm",
            "serviceWarning", "brakeFluidWarning", "coolantWarning", "oilWarning", "washerFluidWarning",
            "lowVoltageBatteryWarning", "exteriorLightWarning", "engineHoursToService",
            "healthReportedAtUnixSeconds", "chargingType", "chargerPowerState", "minutesToTarget",
            "minutesToMinimumSoc", "minutesToTargetDistance", "averageConsumption",
            "averageConsumptionAutomatic", "averageConsumptionSinceCharge", "energyUsedManualTripWh",
            "energyUsedAutomaticTripWh", "energyUsedSinceChargeWh", "energyAvailableKwh",
            "energyAvailableIncreaseKwh", "powerLimitKw", "batteryPreconditioningStatus",
            "batteryPreconditioningEndsAtUnixSeconds", "tailgateLocked", "locksReportedAtUnixSeconds",
            "openingsReportedAtUnixSeconds", "interiorTemperatureCelsius", "climateVentilation",
            "climateSessionStartedAtUnixSeconds", "climateSessionEndsAtUnixSeconds", "climateStartReason",
            "passengerSeatHeatingLevel", "rearLeftSeatHeatingLevel", "rearRightSeatHeatingLevel",
            "airQualityIndex", "particulateMatter25", "particulateMatter10", "latitude", "longitude",
            "chargeTargetSettingMode", "pendingChargeTargetSoc", "pendingChargeCurrentLimitAmps",
            "chargeLocationsCount", "chargeLocationAmpLimitAmps", "chargeLocationMinimumSocPercent",
            "chargeLocationLatitude", "chargeLocationLongitude", "chargeLocationOptimizedCharging",
            "chargeLocationBidirectionalCharging", "chargeLocationChargeTimerCount",
            "chargeLocationDepartureTimerCount", "chargeLocationsOptimizedCount",
            "pendingChargeLocationsCount", "pendingChargeLocationDeletionCount",
            "globalChargeTimerCount", "globalChargeTimerActive", "globalChargeTimerStartHour",
            "globalChargeTimerStartMinute", "globalChargeTimerEndHour", "globalChargeTimerEndMinute",
            "globalChargeTimerPending", "globalChargeTimerSyncPending", "pendingClimateTimersCount",
            "pendingClimateTimerDeletionCount", "climateTimersCount", "climateTimerActiveCount",
            "climateTimerOneShotCount", "climateTimerStartHour", "climateTimerStartMinute",
            "chargeNowReportedAtUnixSeconds", "pendingChargingOverride",
            VehicleReadouts.ChargingStateKey, NowTelemetry.ChargingReportedAt,
            NowTelemetry.ChargingPowerReportedAt, NowTelemetry.ChargingCurrent,
            NowTelemetry.ChargingVoltage, NowTelemetry.ChargerConnection, NowTelemetry.Locked,
            NowTelemetry.VehicleAvailable, NowTelemetry.AvailabilityReportedAt,
            NowTelemetry.ClimateMinutes, NowTelemetry.ClimateReportedAt,
            NowTelemetry.ClimateRequestedTemperature, NowTelemetry.DriverSeatHeating,
            NowTelemetry.SteeringWheelHeating, NowTelemetry.Cleaning, NowTelemetry.LocationReportedAt,
            NowTelemetry.MainClimateState,
            TraySignals.PluggedInKey, TraySignals.AlarmTriggeredKey, TraySignals.ClimateActiveKey,
            VolvoProvider.ChargingCurrentLimitKey, NowTelemetry.ChargingOverride,
            CarTelemetry.AltitudeKey, VolvoProvider.SpeedKey, CarTelemetry.HeadingKey
        };
        foreach (var wheel in NowTelemetry.Wheels)
        {
            keys.Add(NowTelemetry.TyrePressure(wheel));
            keys.Add(NowTelemetry.TyreReferencePressure(wheel));
            keys.Add(NowTelemetry.TyreWarning(wheel));
        }

        foreach (var opening in NowTelemetry.Openings)
        {
            keys.Add(opening);
            keys.Add(NowTelemetry.OpeningReportedAt(opening));
        }

        string[] breakdowns = ["ManualTrip", "AutomaticTrip", "SinceCharge"];
        string[] categories = ["Other", "Driving", "Climate", "Battery"];
        foreach (var breakdown in breakdowns)
        {
            foreach (var category in categories)
            {
                keys.Add("energy" + breakdown + category + "Wh");
                keys.Add("energy" + breakdown + "Percent" + category);
            }
        }

        return keys.ToArray();
    }

    private readonly object gate = new();
    private readonly IPolestarTransport transport;
    private readonly IProtectedCredentialStore credentials;
    private readonly TokenLifecycle readTokens;
    private readonly TokenLifecycle writeTokens;
    // The portal M2M grant is independent of the consumer sign-in. Keeping it on its own
    // lifecycle is what lets Augmented mode read portal telemetry while the consumer grant
    // carries identity and remote commands.
    private readonly TokenLifecycle portalTokens;
    private readonly Func<DateTimeOffset> now;
    private readonly PolestarMode mode;
    private readonly OAuthCallbackAuthority callbacks;
    private readonly PolestarQuotaBudget quota;
    private readonly Action<PolestarQuotaBudgetState>? persistQuota;
    private readonly Action<Exception>? report;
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
        Action<PolestarQuotaBudgetState>? persistQuota = null,
        Action<Exception>? report = null)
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
        this.report = report;
        nowClient = nowTransport is null ? null : new PolestarNowClient(nowTransport);
        carDataClient = nowTransport is null ? null
            : new PolestarCarDataClient(nowTransport, carDataDiagnostics,
                () => CultureInfo.CurrentUICulture.Name);
        // The two OAuth clients mint independent grants. Sharing one lifecycle would let a
        // write grant overwrite the read grant's refresh token and access token.
        writeTokens = commandTokens ?? new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        portalTokens = new TokenLifecycle(new TokenLifecycle.Policy(
            lifetime => lifetime > 0 ? Math.Min(300, lifetime / 2) : 300, TimeSpan.FromSeconds(10)));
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
        var domainMode = DomainMode(mode);
        var warnings = new List<string>();

        IReadOnlyList<ConsumerCarTelemetry> portalCars = [];
        if (mode != PolestarMode.Consumer)
        {
            // Data Portal keeps using its read lifecycle, which already mints a portal token in
            // that mode. Augmented needs the separate lifecycle because its consumer grant must
            // not be sent to the portal.
            var portalToken = mode == PolestarMode.DataPortal
                ? await AccessTokenAsync(accountId, CredentialGrant.Read, cancellationToken).ConfigureAwait(false)
                : await PortalAccessTokenAsync(accountId, cancellationToken).ConfigureAwait(false);
            portalCars = await DiscoverPortalAsync(portalToken, cancellationToken).ConfigureAwait(false);
        }

        (IReadOnlyList<ConsumerCarTelemetry> Cars, GraphQLErrorSummary Errors, int Status) consumer =
            ([], new GraphQLErrorSummary(GraphQLErrorClass.None, []), 0);
        string? ownerFirstName = null;
        if (mode != PolestarMode.DataPortal)
        {
            string? consumerToken;
            try
            {
                consumerToken = await AccessTokenAsync(accountId, CredentialGrant.Read, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (PolestarProviderException exception) when (mode == PolestarMode.Augmented
                && exception.RequiresSignIn)
            {
                // Portal telemetry is the primary surface in Augmented mode. Without an
                // interactive consumer grant the garage still comes from the portal; only
                // identity overlays and commands stay unavailable.
                warnings.Add("consumer-session-required");
                consumerToken = null;
            }

            if (consumerToken is not null)
            {
                consumer = await DiscoverConsumerAsync(domainMode, consumerToken, cancellationToken)
                    .ConfigureAwait(false);
                if (consumer.Errors.IsAuthentication)
                {
                    // One forced refresh exactly as the GraphQL client does; a second rejection is final.
                    consumerToken = await AccessTokenAsync(
                        accountId, CredentialGrant.Read, cancellationToken, rejectedToken: consumerToken)
                        .ConfigureAwait(false);
                    consumer = await DiscoverConsumerAsync(domainMode, consumerToken, cancellationToken)
                        .ConfigureAwait(false);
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

                // Best-effort greeting name from the same identity surface the command
                // verification uses. A failure here never fails discovery (see
                // OwnerFirstNameAsync), and the portal M2M token is never sent to userinfo.
                ownerFirstName = await OwnerFirstNameAsync(consumerToken, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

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

        return new PolestarDiscovery(mode, cars, provenance, warnings, ownerFirstName);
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
        var domainMode = DomainMode(mode);
        string? token = null;
        if (mode == PolestarMode.DataPortal)
        {
            // In this mode the read lifecycle holds the portal M2M grant.
            token = await AccessTokenAsync(scope.AccountId, CredentialGrant.Read, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (mode == PolestarMode.Augmented)
        {
            try
            {
                token = await AccessTokenAsync(scope.AccountId, CredentialGrant.Read, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (PolestarProviderException exception) when (exception.RequiresSignIn)
            {
                // Portal telemetry remains available; only consumer overlays and commands need
                // the interactive grant.
                token = null;
            }
        }
        else
        {
            token = await AccessTokenAsync(scope.AccountId, CredentialGrant.Read, cancellationToken)
                .ConfigureAwait(false);
        }

        var portalToken = mode switch
        {
            PolestarMode.Consumer => null,
            PolestarMode.DataPortal => token,
            _ => await PortalAccessTokenAsync(scope.AccountId, cancellationToken).ConfigureAwait(false)
        };
        var fetched = await FetchAsync(token, portalToken, domainMode, scope, cancellationToken, nowFeatures)
            .ConfigureAwait(false);
        if (fetched.UnauthorizedStatus != 0 && token is not null)
        {
            // A refused bearer is the one case where the cached token is known to be dead.
            // Renew against this grant only, then replay the read once with the new token.
            token = await AccessTokenAsync(
                    scope.AccountId, CredentialGrant.Read, cancellationToken, rejectedToken: token)
                .ConfigureAwait(false);
        }

        if (fetched.PortalUnauthorizedStatus != 0 && portalToken is not null)
        {
            if (mode == PolestarMode.DataPortal)
            {
                token = await AccessTokenAsync(scope.AccountId, CredentialGrant.Read, cancellationToken,
                    rejectedToken: portalToken).ConfigureAwait(false);
                portalToken = token;
            }
            else
            {
                portalTokens.Reset();
                portalToken = await PortalAccessTokenAsync(scope.AccountId, cancellationToken,
                    rejectedToken: portalToken).ConfigureAwait(false);
            }
        }

        if (fetched.UnauthorizedStatus != 0 || fetched.PortalUnauthorizedStatus != 0)
        {
            fetched = await FetchAsync(token, portalToken, domainMode, scope, cancellationToken, nowFeatures)
                .ConfigureAwait(false);
        }

        if (fetched.PortalUnauthorizedStatus != 0)
        {
            throw new PolestarProviderException(
                "The renewed Polestar Data Portal grant was rejected.", fetched.PortalUnauthorizedStatus);
        }

        if (fetched.UnauthorizedStatus != 0)
        {
            if (token is null && mode == PolestarMode.Augmented)
            {
                // No consumer session to renew; portal values still stand.
            }
            else
            {
                throw new PolestarProviderException(
                    "The renewed Polestar grant was rejected.", fetched.UnauthorizedStatus);
            }
        }

        var readsServices = mode != PolestarMode.DataPortal && token is not null
            && !fetched.QuotaExhausted && nowFeatures is { Count: > 0 };
        var capturedEpoch = Volatile.Read(ref epoch);
        var commandToken = verifiedCommandTokens is { } verified && verified.Account == scope.AccountId
            ? verified.Write : null;
        var advertisedCapabilities = CarData(scope)?.Equipment?.AdvertisedCapabilities;
        var serviceToken = readsServices ? token : null;
        var details = serviceToken is not null && carDataClient is not null
            ? carDataClient.ReadAsync(
                scope.Vin, serviceToken, commandToken, nowFeatures!, cancellationToken, advertisedCapabilities)
            : null;
        var extras = serviceToken is not null && nowClient is not null
            ? await nowClient.ReadDetailedAsync(scope.Vin, serviceToken, nowFeatures!, cancellationToken)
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
                read = await carDataClient!.ReadAsync(scope.Vin, token!, commandToken, nowFeatures!,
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

        // The availability domain and the C3 battery frame each carry facts the numeric readings
        // cannot hold: the provider's usage-mode word and the wire fields this build left raw.
        var usageMode = fetched.Responses
                .Select(response => response.UsageMode)
                .FirstOrDefault(mode => !string.IsNullOrWhiteSpace(mode))
            ?? extras?.UsageMode;
        var batteryRawFields = fetched.Responses
            .SelectMany(response => response.RawFields ?? [])
            .Concat(extras?.BatteryRawFields ?? [])
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (usageMode is not null || batteryRawFields.Length > 0)
        {
            lock (gate)
            {
                if (epoch == capturedEpoch)
                {
                    var data = carData.GetValueOrDefault(scope) ?? new PolestarCarData();
                    var connectivity = data.Connectivity;
                    if (usageMode is not null)
                    {
                        connectivity = connectivity is { } existing
                            ? existing with { UsageMode = usageMode }
                            : new CarConnectivity("Unknown", null, null, null, null)
                            {
                                UsageMode = usageMode
                            };
                    }

                    carData[scope] = data with
                    {
                        Connectivity = connectivity,
                        BatteryRawFields = batteryRawFields.Length > 0
                            ? batteryRawFields
                            : data.BatteryRawFields
                    };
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
                fetched.QuotaExhausted, fetched.Warnings, fetched.FailedDomains, fetched.AbsentDomains);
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
        bool QuotaExhausted, int UnauthorizedStatus, int PortalUnauthorizedStatus,
        List<string> FailedDomains, List<string> AbsentDomains)> FetchAsync(
        string? consumerToken, string? portalToken, PolestarTelemetryMode domainMode, TripHistoryScope scope,
        CancellationToken cancellationToken, IReadOnlySet<string>? features)
    {
        var responses = new List<DecodedTelemetryResponse>();
        var warnings = new List<string>();
        var quotaExhausted = false;
        var unauthorizedStatus = 0;
        var portalUnauthorizedStatus = 0;
        var failedDomains = new List<string>();
        var absentDomains = new List<string>();

        if (mode != PolestarMode.Consumer)
        {
            if (string.IsNullOrEmpty(portalToken))
            {
                throw new PolestarProviderException("The Polestar Data Portal token is unavailable.");
            }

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
            // Fan out admitted Data Portal domain reads concurrently, then process in order
            // so quota, warnings, and domain lists stay deterministic and thread-safe.
            var fetchedDomains = new List<(string Domain, PolestarHttpResponse Response)>();
            foreach (var batch in admitted.Chunk(4))
            {
                fetchedDomains.AddRange(await Task.WhenAll(batch.Select(async domain =>
                {
                    var res = await GetAsync(PortalUri(scope, PortalDomainPath(domain)), portalToken, cancellationToken)
                        .ConfigureAwait(false);
                    return (domain, res);
                })).ConfigureAwait(false));
            }

            foreach (var (domain, response) in fetchedDomains)
            {
                if (response.StatusCode is 401)
                {
                    // A refused portal bearer is token-level; renew once after the sweep.
                    portalUnauthorizedStatus = response.StatusCode;
                    continue;
                }

                if (response.StatusCode is 403)
                {
                    if (IsRequiredPortalDomain(domain))
                    {
                        // A core domain refused for this VIN is portal-authorization-level.
                        portalUnauthorizedStatus = response.StatusCode;
                    }
                    else
                    {
                        // A domain-scoped permission must not discard battery or odometer.
                        failedDomains.Add(domain);
                        warnings.Add($"domain-forbidden:{domain}:HTTP 403");
                    }

                    continue;
                }

                if (response.IsQuotaExhausted)
                {
                    quotaExhausted = true;
                    failedDomains.Add(domain);
                    if (response.RetryAfterSeconds is { } seconds)
                    {
                        quota.Block(TimeSpan.FromSeconds(seconds), now());
                        PersistQuota();
                    }

                    continue;
                }

                if (!response.IsSuccess)
                {
                    if (IsRequiredPortalDomain(domain))
                    {
                        EnsureSuccess(response, "Polestar telemetry");
                    }

                    if (IsDataNotAvailable(response))
                    {
                        // The portal answered truthfully that this vehicle reports no such data.
                        // It is an absence, not an outage, so it names no warning.
                        absentDomains.Add(domain);
                    }
                    else
                    {
                        failedDomains.Add(domain);
                        warnings.Add($"domain-unavailable:{domain}:HTTP {response.StatusCode}");
                    }

                    continue;
                }

                try
                {
                    responses.Add(DecodePayload(
                        response, domainMode, TelemetryChannel.DataPortal, scope.Vin, domain));
                }
                catch (PolestarProviderException)
                {
                    if (IsRequiredPortalDomain(domain))
                    {
                        throw;
                    }

                    // One malformed optional payload must not discard the battery, odometer or
                    // any other domain that answered. The domain stays explicitly failed and
                    // its previous reading is left untouched.
                    failedDomains.Add(domain);
                    warnings.Add($"domain-unreadable:{domain}");
                }
            }
        }

        if (mode != PolestarMode.DataPortal && !string.IsNullOrEmpty(consumerToken))
        {
            var graphQL = await PostAsync(
                new Uri(PolestarEndpoints.ConsumerGraphQL),
                JsonSerializer.Serialize(new
                {
                    query = TelematicsQuery,
                    variables = new { vins = new[] { scope.Vin } }
                }),
                JsonHeaders(consumerToken),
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

        return (responses, warnings, quotaExhausted, unauthorizedStatus, portalUnauthorizedStatus,
            failedDomains, absentDomains);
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
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Reports a purged dead grant stage-only. The message carries the parsed OAuth
    /// error <em>code</em> validated against the known dead set, never the body or a token
    /// value; a throwing callback never masks the sign-in-required outcome.</summary>
    private void ReportDeadGrant(string? code)
    {
        try
        {
            report?.Invoke(new InvalidOperationException(
                $"polestar-dead-grant: oauth:{SafeOAuthErrorCode(code)}"));
        }
        catch (Exception)
        {
        }
    }

    private static string SafeOAuthErrorCode(string? code) =>
        code is "invalid_grant" or "expired_token" ? code : "unparseable";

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
            portalTokens.CancelInFlightGrant();
            portalTokens.Reset();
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
            nowClient?.Reset();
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
        var capturedEpoch = Volatile.Read(ref epoch);
        var access = await AccessTokenAsync(accountId, CredentialGrant.Read, cancellationToken)
            .ConfigureAwait(false);

        // Charging, timers and OTA use the ordinary session token; only the invocation-backed
        // commands need the separately authorized command client.
        if (!needsCommandClient)
        {
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (capturedEpoch != epoch
                    || lifecycleOwners.GetValueOrDefault(CredentialGrant.Read) != accountId
                    || readTokens.AccessToken != access)
                {
                    throw new PolestarProviderException(
                        "The Polestar sign-in changed before the command could be sent.");
                }

                return new PolestarCommandTokens(access, null);
            }
        }

        if (!HasCommandGrant(accountId))
        {
            throw new PolestarProviderException("Authorize Polestar remote commands first.");
        }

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
        var endpoint = await UserinfoEndpointAsync(cancellationToken).ConfigureAwait(false);

        var read = await CommandIdentityAsync(endpoint, readToken, cancellationToken).ConfigureAwait(false);
        var write = await CommandIdentityAsync(endpoint, commandToken, cancellationToken).ConfigureAwait(false);
        return string.Equals(read.Subject, write.Subject, StringComparison.Ordinal)
            || (read.VerifiedEmail is not null
                && string.Equals(read.VerifiedEmail, write.VerifiedEmail, StringComparison.Ordinal));
    }

    /// <summary>The validated userinfo endpoint from the issuer's discovery document. The
    /// endpoint must stay on the issuer's scheme, host and port with no userinfo or fragment,
    /// exactly as the command-identity check has always required.</summary>
    private async Task<Uri> UserinfoEndpointAsync(CancellationToken cancellationToken)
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

        return endpoint;
    }

    /// <summary>Best-effort account holder first name for discovery: the greeting name is
    /// optional metadata, so any failure (endpoint, identity or transport) yields null
    /// instead of failing discovery. Cancellation still propagates. No identity value
    /// (name, email or subject) is ever logged from here.</summary>
    private async Task<string?> OwnerFirstNameAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = await UserinfoEndpointAsync(cancellationToken).ConfigureAwait(false);
            var identity = await CommandIdentityAsync(endpoint, token, cancellationToken).ConfigureAwait(false);
            return identity.OwnerFirstName;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _ = exception;
            return null;
        }
    }

    private async Task<(string Subject, string? VerifiedEmail, string? OwnerFirstName)> CommandIdentityAsync(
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
        return (CanonicalSubject(id), email, UserinfoFirstName(root));
    }

    // The IdP's userinfo spelling, mirrored from the macOS UserInfoDTO: `given_name` first,
    // then `firstname`. An absent or unusable value stays null; it is never invented.
    private static string? UserinfoFirstName(JsonElement root) =>
        FirstNameProperty(root, "given_name") ?? FirstNameProperty(root, "firstname");

    private static string? FirstNameProperty(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? CanonicalFirstName(value.GetString())
            : null;

    private static string? CanonicalFirstName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var canonical = value.Trim().Normalize(NormalizationForm.FormC);
        if (canonical.Length is < 1 or > 512 || canonical.Any(char.IsControl))
        {
            return null;
        }

        return canonical;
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

    /// <summary>The portal M2M bearer. It can be minted without a consumer sign-in and is shared
    /// by Data Portal and Augmented reads, but never used for a consumer or command request.</summary>
    private async Task<string> PortalAccessTokenAsync(
        string accountId, CancellationToken cancellationToken, string? rejectedToken = null)
    {
        if (!transport.SupportsPortalTokens)
        {
            // Fixture transports and a build without portal client credentials use the same
            // grant the consumer reads use. Production portals mint the M2M token instead.
            return await AccessTokenAsync(accountId, CredentialGrant.Read, cancellationToken, rejectedToken)
                .ConfigureAwait(false);
        }

        var capturedEpoch = Volatile.Read(ref epoch);
        try
        {
            await portalTokens.Refresh(
                rejectedToken is null
                    ? TokenLifecycle.Reason.RenewalWindow
                    : TokenLifecycle.Reason.ServerRefused,
                now(),
                () => Volatile.Read(ref epoch) == capturedEpoch,
                () => transport.RequestPortalTokenAsync(cancellationToken),
                rejectedToken, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Client credentials, not a user grant: an outage or throttle here must not be
            // reported as an expired sign-in.
            throw new PolestarProviderException(
                "The Polestar Data Portal token could not be minted.",
                (exception as PolestarProviderException)?.StatusCode ?? 0);
        }

        if (Volatile.Read(ref epoch) != capturedEpoch)
        {
            throw new OperationCanceledException("The Polestar session changed while minting a portal token.");
        }

        return portalTokens.AccessToken
            ?? throw new PolestarProviderException("The Polestar Data Portal token was empty.");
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
                rejectedToken, cancellationToken).ConfigureAwait(false);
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
            throw new PolestarProviderException("The stored Polestar grant was rejected.")
            {
                RequiresSignIn = true
            };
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
            var purged = false;
            lock (gate)
            {
                // The server retired this grant. Drop it, unless a newer sign-in owns the slot.
                if (epoch == capturedEpoch && signIns.GetValueOrDefault(slot) == signIn)
                {
                    unstored.Remove(slot);
                    credentials.Delete(slot);
                    purged = true;
                }
            }

            if (purged)
            {
                ReportDeadGrant(exception.OAuthErrorCode);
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
                    try
                    {
                        report?.Invoke(exception);
                    }
                    catch (Exception)
                    {
                    }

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
        var oauthErrorCode = ParseOAuthErrorCode(response.Body);
        if (response.StatusCode is 400 or 401 && oauthErrorCode == "invalid_grant")
        {
            throw new PolestarProviderException(
                "The Polestar sign-in has expired. Sign in again.", response.StatusCode)
            {
                RequiresSignIn = true,
                OAuthErrorCode = oauthErrorCode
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
        string vin,
        string? portalDomain = null)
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
        if (portalDomain is null)
        {
            DecodeTelematics(decoded, document.RootElement, decoder, vin);
            return decoded;
        }

        var payload = document.RootElement;
        if (TryObject(payload, "data", out var data))
        {
            payload = data;
        }

        DecodePortalDomain(decoded, portalDomain, payload, decoder);
        return decoded;
    }

    /// <summary>Decodes one Data Portal domain. Each branch follows the shapes in
    /// PolestarDataPortalModels.swift: flat telemetry documents, nested charging setting
    /// values and the optional `data` envelope.</summary>
    private static void DecodePortalDomain(
        DecodedTelemetryResponse decoded, string domain, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        switch (domain)
        {
            case "battery":
                DecodePortalBattery(decoded, payload, decoder);
                break;
            case "odometer":
                DecodePortalOdometer(decoded, payload, decoder);
                break;
            case "health":
                DecodeHealthFields(decoded, payload, decoder);
                break;
            case "exterior":
                DecodePortalExterior(decoded, payload, decoder);
                break;
            case "availability":
                DecodePortalAvailability(decoded, payload, decoder);
                break;
            case "location":
                DecodePortalLocation(decoded, payload, decoder);
                break;
            case "climate":
                DecodePortalClimate(decoded, payload, decoder);
                break;
            case "pre-cleaning":
                DecodePortalPreCleaning(decoded, payload, decoder);
                break;
            case "target-soc":
                DecodePortalTargetSoc(decoded, payload, decoder);
                break;
            case "amp-limit":
                DecodePortalAmpLimit(decoded, payload, decoder);
                break;
            case "charge-locations":
                DecodePortalChargeLocations(decoded, payload, decoder);
                break;
            case "global-charge-timer":
                DecodePortalGlobalChargeTimer(decoded, payload, decoder);
                break;
            case "parking-climate-timer":
                DecodePortalParkingClimateTimer(decoded, payload, decoder);
                break;
            case "charge-now":
                DecodePortalChargeNow(decoded, payload, decoder);
                break;
        }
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
        if (health.ValueKind != JsonValueKind.Object
            && HasAny(payload, "daysToService", "distanceToServiceKm", "serviceWarning",
                "brakeFluidLevelWarning", "engineCoolantLevelWarning", "oilLevelWarning",
                "washerFluidLevelWarning", "lowVoltageBatteryWarning", "engineHoursToService",
                "frontLeftTyrePressureKpa", "frontLeftTyrePressureWarning", "lightWarnings"))
        {
            health = payload;
        }

        if (health.ValueKind == JsonValueKind.Object)
        {
            DecodeHealthFields(decoded, health, decoder);
        }
    }

    private static void DecodePortalBattery(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        AddRanged(decoded, "battery",
            decoder.Double(payload, "batteryChargeLevelPercentage"), 0, 100);
        AddRanged(decoded, "range",
            decoder.Double(payload, "estimatedDistanceToEmptyKm"), 0, 100_000);
        AddRanged(decoded, "chargingPowerWatts",
            decoder.Double(payload, "chargingPowerWatts"), 0, 10_000_000);
        AddRanged(decoded, NowTelemetry.ChargingCurrent,
            decoder.Double(payload, "chargingCurrentAmps"), 0, 10_000);
        AddRanged(decoded, NowTelemetry.ChargingVoltage,
            decoder.Double(payload, "chargingVoltageVolts"), 0, 10_000);
        AddRangedInt(decoded, "minutesToFull",
            decoder.FlexibleInt(payload, "estimatedChargingTimeToFullMinutes"), 0, 525_600);
        AddRangedInt(decoded, "minutesToMinimumSoc",
            decoder.FlexibleInt(payload, "estimatedChargingTimeMinutesToMinimumSoc"), 0, 525_600);
        AddRangedInt(decoded, "minutesToTargetDistance",
            decoder.FlexibleInt(payload, "estimatedChargingTimeMinutesToTargetDistance"), 0, 525_600);

        AddRanged(decoded, "averageConsumption",
            decoder.Double(payload, "averageEnergyConsumptionKwhPer100Km"), 0, 1_000);
        AddRanged(decoded, "averageConsumptionAutomatic",
            decoder.Double(payload, "averageEnergyConsumptionKwhPer100KmAutomatic"), 0, 1_000);
        AddRanged(decoded, "averageConsumptionSinceCharge",
            decoder.Double(payload, "averageEnergyConsumptionKwhPer100KmSinceCharge"), 0, 1_000);
        AddRanged(decoded, "energyUsedManualTripWh",
            decoder.Double(payload, "totalEnergyConsumptionWh"), 0, 1e12);
        AddRanged(decoded, "energyUsedAutomaticTripWh",
            decoder.Double(payload, "totalEnergyConsumptionWhAutomatic"), 0, 1e12);
        AddRanged(decoded, "energyUsedSinceChargeWh",
            decoder.Double(payload, "totalEnergyConsumptionWhSinceCharge"), 0, 1e12);

        if (TryObject(payload, "dischargeInfo", out var discharge))
        {
            AddRanged(decoded, "powerLimitKw",
                decoder.Double(discharge, "powerLimit"), 0, 1_000_000);
            AddRanged(decoded, "energyAvailableKwh",
                decoder.Double(discharge, "energyAvailable"), 0, 1_000_000);
            AddRanged(decoded, "energyAvailableIncreaseKwh",
                decoder.Double(discharge, "energyAvailableIncrease"), 0, 1_000_000);
        }

        AddPortalEnergyBreakdown(decoded, payload, decoder, "energyConsumptionWhManual", "energyManualTrip", wh: true);
        AddPortalEnergyBreakdown(decoded, payload, decoder, "energyConsumptionWhAutomatic", "energyAutomaticTrip", wh: true);
        AddPortalEnergyBreakdown(decoded, payload, decoder, "energyConsumptionWhSinceCharge", "energySinceCharge", wh: true);
        AddPortalEnergyBreakdown(decoded, payload, decoder, "energyConsumptionPercentageManual", "energyManualTripPercent");
        AddPortalEnergyBreakdown(decoded, payload, decoder, "energyConsumptionPercentageAutomatic", "energyAutomaticTripPercent");
        AddPortalEnergyBreakdown(decoded, payload, decoder, "energyConsumptionPercentageSinceCharge", "energySinceChargePercent");

        var chargingType = decoder.FlexibleString(payload, "chargingType");
        if (chargingType.IsAvailable && chargingType.Value is { } typeToken)
        {
            var upper = typeToken.ToUpperInvariant();
            // Wire order follows PolestarGRPC: 1 none, 2 AC, 3 DC, 4 wireless.
            var code = upper.Contains("WIRELESS", StringComparison.Ordinal) ? 4d
                : upper.Contains("DC", StringComparison.Ordinal) ? 3d
                : upper.Contains("AC", StringComparison.Ordinal) ? 2d
                : upper.Contains("NONE", StringComparison.Ordinal) ? 1d
                : (double?)null;
            if (code is { } value)
            {
                decoded.With("chargingType", new ProvenanceValue<double>(value, chargingType.Provenance));
            }
        }

        var powerState = decoder.FlexibleString(payload, "chargerPowerStatus");
        if (powerState.IsAvailable && powerState.Value is { } powerToken)
        {
            var upper = powerToken.ToUpperInvariant();
            var code = upper.Contains("PROVIDING", StringComparison.Ordinal) ? 4d
                : upper.Contains("NO_POWER", StringComparison.Ordinal) ? 1d
                : upper.Contains("INITIALIZ", StringComparison.Ordinal) ? 2d
                : upper.Contains("AVAILABLE", StringComparison.Ordinal) ? 3d
                : upper.Contains("FAULT", StringComparison.Ordinal) ? 5d
                : (double?)null;
            if (code is { } value)
            {
                decoded.With("chargerPowerState", new ProvenanceValue<double>(value, powerState.Provenance));
            }
        }

        var connection = decoder.FlexibleString(payload, "chargerConnectionStatus");
        if (connection.IsAvailable && connection.Value is { } connectionToken)
        {
            var upper = connectionToken.ToUpperInvariant();
            DomainChargerConnection? parsed = upper.Contains("DISCONNECTED", StringComparison.Ordinal)
                ? DomainChargerConnection.Disconnected
                : upper.Contains("CONNECTED", StringComparison.Ordinal) ? DomainChargerConnection.Connected
                : upper.Contains("FAULT", StringComparison.Ordinal) || upper.Contains("ERROR", StringComparison.Ordinal)
                    ? DomainChargerConnection.Fault
                    : null;
            if (parsed is { } value)
            {
                decoded.With(NowTelemetry.ChargerConnection,
                    new ProvenanceValue<double>((int)value, connection.Provenance));
                decoded.With(TraySignals.PluggedInKey, new ProvenanceValue<double>(
                    value == DomainChargerConnection.Connected ? 1d : 0d, connection.Provenance));
            }
        }

        // The portal's V2 token is the primary source; fall back to the legacy token the same
        // way the macOS battery mapper does.
        var charging = ChargingState(payload);
        if (charging != DomainChargingState.Unknown)
        {
            decoded.With("isCharging",
                new ProvenanceValue<double>(charging.IsActivelyCharging() ? 1d : 0d, ReadingProvenance.Observed));
            decoded.With(VehicleReadouts.ChargingStateKey,
                new ProvenanceValue<double>((int)charging, ReadingProvenance.Observed));
        }

        if (ReportedSeconds(payload) is { } reportedAt)
        {
            decoded.With("reportedAtUnixSeconds",
                new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
            if (charging != DomainChargingState.Unknown)
            {
                decoded.With(NowTelemetry.ChargingReportedAt,
                    new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
            }

            if (decoder.Double(payload, "chargingPowerWatts").IsAvailable)
            {
                decoded.With(NowTelemetry.ChargingPowerReportedAt,
                    new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
            }
        }

        if (TryObject(payload, "manualPreconditioning", out var preconditioning))
        {
            var status = decoder.FlexibleString(preconditioning, "preconditioningStatus");
            if (status.IsAvailable && status.Value is { } token)
            {
                var upper = token.ToUpperInvariant();
                var code = upper.Contains("OFF", StringComparison.Ordinal) ? 1d
                    : upper.Contains("FINISHED", StringComparison.Ordinal) ? 2d
                    : upper.Contains("ON", StringComparison.Ordinal) || upper.Contains("ACTIVE", StringComparison.Ordinal) ? 3d
                    : upper.Contains("OPTIMAL", StringComparison.Ordinal) ? 4d
                    : upper.Contains("UNAVAILABLE", StringComparison.Ordinal) ? 5d
                    : (double?)null;
                if (code is { } value)
                {
                    decoded.With("batteryPreconditioningStatus",
                        new ProvenanceValue<double>(value, status.Provenance));
                }
            }

            if (FieldSeconds(preconditioning, "endingAt") is { } endsAt)
            {
                decoded.With("batteryPreconditioningEndsAtUnixSeconds",
                    new ProvenanceValue<double>(endsAt, ReadingProvenance.Observed));
            }
        }

        decoded.RawFields = UnknownPortalFields(payload, BatteryPayloadFields);
    }

    /// <summary>The battery fields this decode understands; everything else stays raw.</summary>
    private static readonly IReadOnlySet<string> BatteryPayloadFields = new HashSet<string>(
        StringComparer.Ordinal)
    {
        "vin", "timestamp", "metaReceivedAt", "metaEventId",
        "batteryChargeLevelPercentage", "estimatedDistanceToEmptyKm", "estimatedDistanceToEmptyMiles",
        "chargingPowerWatts", "chargingCurrentAmps", "chargingVoltageVolts", "chargingType",
        "chargerPowerStatus", "chargerConnectionStatus", "chargingStatus", "chargingStatusV2",
        "estimatedChargingTimeToFullMinutes", "estimatedChargingTimeMinutesToMinimumSoc",
        "estimatedChargingTimeMinutesToTargetDistance", "averageEnergyConsumptionKwhPer100Km",
        "averageEnergyConsumptionKwhPer100KmAutomatic",
        "averageEnergyConsumptionKwhPer100KmSinceCharge", "totalEnergyConsumptionWh",
        "totalEnergyConsumptionWhAutomatic", "totalEnergyConsumptionWhSinceCharge",
        "dischargeInfo", "energyConsumptionWhManual", "energyConsumptionWhAutomatic",
        "energyConsumptionWhSinceCharge", "energyConsumptionPercentageManual",
        "energyConsumptionPercentageAutomatic", "energyConsumptionPercentageSinceCharge",
        "manualPreconditioning", "targetSoc", "targetSocPercentage", "batteryChargeTargetLevel"
    };

    private static IReadOnlyList<string>? UnknownPortalFields(
        JsonElement payload, IReadOnlySet<string> known)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var fields = payload.EnumerateObject()
            .Where(property => !known.Contains(property.Name))
            .Select(property => $"{property.Name}: {property.Value.GetRawText()}")
            .ToArray();
        return fields.Length > 0 ? fields : null;
    }

    private static void AddPortalEnergyBreakdown(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder,
        string sourceField, string prefix, bool wh = false)
    {
        if (!TryObject(payload, sourceField, out var source))
        {
            return;
        }

        var suffix = wh ? "Wh" : string.Empty;
        AddRanged(decoded, prefix + "Driving" + suffix, decoder.Double(source, "driving"), 0, 1e12);
        AddRanged(decoded, prefix + "Climate" + suffix, decoder.Double(source, "climate"), 0, 1e12);
        AddRanged(decoded, prefix + "Battery" + suffix, decoder.Double(source, "battery"), 0, 1e12);
        AddRanged(decoded, prefix + "Other" + suffix, decoder.Double(source, "other"), 0, 1e12);
    }

    private static void DecodePortalOdometer(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        var meters = decoder.FlexibleInt(payload, "odometerMeters");
        if (meters.IsAvailable && meters.Value >= 0)
        {
            decoded.With("odometer",
                new ProvenanceValue<double>(meters.Value / 1000.0, meters.Provenance));
        }
    }

    private static void DecodeHealthFields(
        DecodedTelemetryResponse decoded, JsonElement health, GraphQLFieldDecoder decoder)
    {
        AddRangedInt(decoded, "daysToService", decoder.FlexibleInt(health, "daysToService"), 0, int.MaxValue);
        AddRangedInt(decoded, "distanceToServiceKm",
            decoder.FlexibleInt(health, "distanceToServiceKm"), 0, int.MaxValue);
        AddRangedInt(decoded, "engineHoursToService",
            decoder.FlexibleInt(health, "engineHoursToService"), 0, int.MaxValue);
        AddHealthWarning(decoded, "serviceWarning", decoder, health, "serviceWarning");
        AddHealthWarning(decoded, "brakeFluidWarning", decoder, health, "brakeFluidLevelWarning");
        AddHealthWarning(decoded, "coolantWarning", decoder, health, "engineCoolantLevelWarning");
        AddHealthWarning(decoded, "oilWarning", decoder, health, "oilLevelWarning");
        AddHealthWarning(decoded, "washerFluidWarning", decoder, health, "washerFluidLevelWarning");
        AddHealthWarning(decoded, "lowVoltageBatteryWarning", decoder, health, "lowVoltageBatteryWarning");

        string[] wheels = ["frontLeft", "frontRight", "rearLeft", "rearRight"];
        string[] pressureFields = ["frontLeftTyrePressureKpa", "frontRightTyrePressureKpa", "rearLeftTyrePressureKpa", "rearRightTyrePressureKpa"];
        string[] warningFields = ["frontLeftTyrePressureWarning", "frontRightTyrePressureWarning", "rearLeftTyrePressureWarning", "rearRightTyrePressureWarning"];
        string[] referenceFields = ["frontTyresReferencePressureKpa", "frontTyresReferencePressureKpa", "rearTyresReferencePressureKpa", "rearTyresReferencePressureKpa"];
        for (var index = 0; index < wheels.Length; index++)
        {
            var wheel = wheels[index];
            var pressure = decoder.FlexibleInt(health, pressureFields[index]);
            if (pressure.IsAvailable && pressure.Value is >= 0 and <= 1000)
            {
                decoded.With(NowTelemetry.TyrePressure(wheel),
                    new ProvenanceValue<double>(pressure.Value, pressure.Provenance));
            }

            var reference = decoder.FlexibleInt(health, referenceFields[index]);
            if (reference.IsAvailable && reference.Value is >= 0 and <= 1000)
            {
                decoded.With(NowTelemetry.TyreReferencePressure(wheel),
                    new ProvenanceValue<double>(reference.Value, reference.Provenance));
            }

            var warning = decoder.FlexibleString(health, warningFields[index]);
            if (warning.IsAvailable && warning.Value is { } token
                && TyreWarningCode(token) is { } code)
            {
                decoded.With(NowTelemetry.TyreWarning(wheel),
                    new ProvenanceValue<double>(code, warning.Provenance));
            }
        }

        if (TryObject(health, "lightWarnings", out var lights))
        {
            bool? failed = null;
            foreach (var light in lights.EnumerateObject())
            {
                if (light.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var token = light.Value.GetString()?.ToUpperInvariant() ?? string.Empty;
                if (token.Contains("FAILURE", StringComparison.Ordinal)
                    || token.Contains("FAULT", StringComparison.Ordinal)
                    || token.Contains("DEFECT", StringComparison.Ordinal))
                {
                    failed = true;
                }
                else if (failed != true
                    && (token.Contains("NO_WARNING", StringComparison.Ordinal)
                        || token.Contains("UNSPECIFIED", StringComparison.Ordinal)
                        || token.Contains("NORMAL", StringComparison.Ordinal)))
                {
                    failed ??= false;
                }
            }

            if (failed is { } value)
            {
                decoded.With("exteriorLightWarning",
                    new ProvenanceValue<double>(value ? 1d : 0d, ReadingProvenance.Observed));
            }
        }

        if (ReportedSeconds(health) is { } reportedAt)
        {
            decoded.With("healthReportedAtUnixSeconds",
                new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
        }
    }

    private static void AddHealthWarning(
        DecodedTelemetryResponse decoded, string key, GraphQLFieldDecoder decoder,
        JsonElement health, string field)
    {
        var value = decoder.FlexibleString(health, field);
        if (value.IsAvailable && value.Value is { } token && WarningCode(token) is { } code)
        {
            decoded.With(key, new ProvenanceValue<double>(code, value.Provenance));
        }
    }

    /// <summary>The source's warning vocabulary: an explicit no-warning token is a reported zero,
    /// an active token is a reported one, and an unknown token stays unreported.</summary>
    private static double? WarningCode(string token)
    {
        var upper = token.ToUpperInvariant();
        if (upper.Contains("NO_WARNING", StringComparison.Ordinal)
            || upper.Contains("NORMAL", StringComparison.Ordinal)
            || upper == "FALSE")
        {
            return 0d;
        }

        // UNSPECIFIED means the car did not report this warning, which is different from a
        // reported all-clear. Leaving it unavailable keeps that distinction.
        if (upper.Contains("UNSPECIFIED", StringComparison.Ordinal))
        {
            return null;
        }

        if (upper.Contains("TOO_LOW", StringComparison.Ordinal)
            || upper.Contains("CRITICALLY_LOW", StringComparison.Ordinal)
            || upper.Contains("TIME_FOR_SERVICE", StringComparison.Ordinal)
            || upper.Contains("OVERDUE", StringComparison.Ordinal)
            || upper.Contains("FAULT", StringComparison.Ordinal)
            || upper.Contains("FAILURE", StringComparison.Ordinal)
            || upper.Contains("DEFECT", StringComparison.Ordinal)
            || upper == "TRUE"
            || upper == "LOW_WARNING")
        {
            return 1d;
        }

        return null;
    }

    private static double? TyreWarningCode(string token)
    {
        var upper = token.ToUpperInvariant();
        if (upper.Contains("VERY_LOW", StringComparison.Ordinal))
        {
            return (double)NowTyreWarning.VeryLow;
        }

        if (upper.Contains("LOW", StringComparison.Ordinal))
        {
            return (double)NowTyreWarning.Low;
        }

        if (upper.Contains("HIGH", StringComparison.Ordinal))
        {
            return (double)NowTyreWarning.High;
        }

        if (upper.Contains("FAULT", StringComparison.Ordinal)
            || upper.Contains("ERROR", StringComparison.Ordinal))
        {
            return (double)NowTyreWarning.SensorFault;
        }

        if (upper.Contains("NO_WARNING", StringComparison.Ordinal)
            || upper.Contains("NORMAL", StringComparison.Ordinal))
        {
            return (double)NowTyreWarning.None;
        }

        return null;
    }

    private static void DecodePortalExterior(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        var locked = decoder.FlexibleString(payload, "centralLock");
        if (locked.IsAvailable && locked.Value is { } lockToken)
        {
            var upper = lockToken.ToUpperInvariant();
            var value = upper.Contains("UNLOCKED", StringComparison.Ordinal) ? 0d
                : upper.Contains("LOCKED", StringComparison.Ordinal) ? 1d
                : (double?)null;
            if (value is { } reported)
            {
                decoded.With(NowTelemetry.Locked, new ProvenanceValue<double>(reported, locked.Provenance));
            }
        }

        var alarm = decoder.FlexibleString(payload, "alarm");
        if (alarm.IsAvailable && alarm.Value is { } alarmToken)
        {
            var upper = alarmToken.ToUpperInvariant();
            // Only the TRIGGERED spelling is an alarm event; the spec's IDLE and values such as
            // ARMED are a reported non-event.
            var value = upper.Contains("TRIGGERED", StringComparison.Ordinal) ? 1d : 0d;
            decoded.With(TraySignals.AlarmTriggeredKey,
                new ProvenanceValue<double>(value, alarm.Provenance));
        }

        var tailgateLock = decoder.FlexibleString(payload, "tailgateLock");
        if (tailgateLock.IsAvailable && tailgateLock.Value is { } tailgateToken)
        {
            var upper = tailgateToken.ToUpperInvariant();
            var value = upper.Contains("UNLOCKED", StringComparison.Ordinal) ? 0d
                : upper.Contains("LOCKED", StringComparison.Ordinal) ? 1d
                : (double?)null;
            if (value is { } reported)
            {
                decoded.With("tailgateLocked",
                    new ProvenanceValue<double>(reported, tailgateLock.Provenance));
            }
        }

        foreach (var opening in NowTelemetry.Openings)
        {
            var value = decoder.FlexibleString(payload, opening);
            if (!value.IsAvailable || value.Value is not { } token)
            {
                continue;
            }

            var upper = token.ToUpperInvariant();
            var state = upper.Contains("_CLOSED", StringComparison.Ordinal) || upper == "CLOSED" ? 2d
                : upper.Contains("_AJAR", StringComparison.Ordinal) || upper == "AJAR" ? 3d
                : upper.Contains("_OPEN", StringComparison.Ordinal) || upper == "OPEN" ? 1d
                : (double?)null;
            if (state is { } reported)
            {
                decoded.With(opening, new ProvenanceValue<double>(reported, value.Provenance));
            }
        }

        if (ReportedSeconds(payload) is { } reportedAt)
        {
            decoded.With("locksReportedAtUnixSeconds",
                new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
            decoded.With("openingsReportedAtUnixSeconds",
                new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
            foreach (var opening in NowTelemetry.Openings)
            {
                if (decoded.Values.ContainsKey(opening))
                {
                    decoded.With(NowTelemetry.OpeningReportedAt(opening),
                        new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
                }
            }
        }
    }

    private static void DecodePortalAvailability(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        var status = decoder.FlexibleString(payload, "availabilityStatus");
        if (status.IsAvailable && status.Value is { } token)
        {
            var upper = token.ToUpperInvariant();
            var value = upper is "AVAILABLE" or "AVAILABILITY_STATUS_AVAILABLE" or "ONLINE" ? 1d
                : upper is "UNAVAILABLE" or "AVAILABILITY_STATUS_UNAVAILABLE" or "OFFLINE" ? 0d
                : (double?)null;
            if (value is { } reported)
            {
                decoded.With(NowTelemetry.VehicleAvailable,
                    new ProvenanceValue<double>(reported, status.Provenance));
            }
        }

        var usageMode = decoder.FlexibleString(payload, "usageMode");
        if (usageMode.IsAvailable && usageMode.Value is { } mode)
        {
            decoded.UsageMode = mode;
        }

        if (ReportedSeconds(payload) is { } reportedAt)
        {
            decoded.With(NowTelemetry.AvailabilityReportedAt,
                new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
        }
    }

    private static void DecodePortalLocation(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        var coordinate = payload;
        if (TryObject(payload, "coordinate", out var nested))
        {
            coordinate = nested;
        }

        AddRanged(decoded, "latitude", decoder.Double(coordinate, "latitude"), -90, 90);
        AddRanged(decoded, "longitude", decoder.Double(coordinate, "longitude"), -180, 180);
        if (ParsedDouble(decoder.FlexibleString(payload, "altitude")) is { } altitude)
        {
            AddPlain(decoded, CarTelemetry.AltitudeKey, altitude, -1_000, 20_000, ReadingProvenance.Observed);
        }

        if (ParsedDouble(decoder.FlexibleString(payload, "speed")) is { } speed)
        {
            AddPlain(decoded, VolvoProvider.SpeedKey, speed, 0, 1_000, ReadingProvenance.Observed);
        }

        AddRanged(decoded, CarTelemetry.HeadingKey, decoder.Double(payload, "heading"), 0, 360);
        if (ReportedSeconds(payload) is { } reportedAt)
        {
            decoded.With(NowTelemetry.LocationReportedAt,
                new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
        }
    }

    private static void DecodePortalClimate(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        var running = decoder.FlexibleString(payload, "runningStatus");
        if (running.IsAvailable && running.Value is { } status)
        {
            var upper = status.ToUpperInvariant();
            var value = upper.Contains("RUNNING_STATUS_ON", StringComparison.Ordinal)
                || upper.Contains("RUNNING_STATUS_PENDING", StringComparison.Ordinal) ? 1d
                : upper.Contains("RUNNING_STATUS_OFF", StringComparison.Ordinal) ? 0d
                : (double?)null;
            if (value is { } reported)
            {
                decoded.With(TraySignals.ClimateActiveKey,
                    new ProvenanceValue<double>(reported, running.Provenance));
            }
        }

        AddRangedInt(decoded, NowTelemetry.ClimateMinutes,
            decoder.FlexibleInt(payload, "runtimeLeftMinutes"), 0, 525_600);
        AddRanged(decoded, "interiorTemperatureCelsius",
            decoder.Double(payload, "currentCompartmentTemperatureCelsius"), -80, 100);
        AddRanged(decoded, NowTelemetry.ClimateRequestedTemperature,
            decoder.Double(payload, "requestedCompartmentTemperatureCelsius"), -40, 60);

        foreach (var (field, key) in new[]
        {
            ("requestedFrontLeftSeat", NowTelemetry.DriverSeatHeating),
            ("requestedFrontRightSeat", "passengerSeatHeatingLevel"),
            ("requestedRearLeftSeat", "rearLeftSeatHeatingLevel"),
            ("requestedRearRightSeat", "rearRightSeatHeatingLevel"),
            ("requestedSteeringWheelHeating", NowTelemetry.SteeringWheelHeating)
        })
        {
            var seat = decoder.FlexibleString(payload, field);
            if (seat.IsAvailable && seat.Value is { } token && SeatLevel(token) is { } level)
            {
                decoded.With(key, new ProvenanceValue<double>(level, seat.Provenance));
            }
        }

        var ventilation = decoder.FlexibleString(payload, "ventilation");
        if (ventilation.IsAvailable && ventilation.Value is { } ventToken)
        {
            var upper = ventToken.ToUpperInvariant();
            var value = upper.Contains("COOLING", StringComparison.Ordinal) ? 1d
                : upper.Contains("HEATING", StringComparison.Ordinal) ? 2d
                : upper.Contains("NEUTRAL", StringComparison.Ordinal) ? 3d
                : (double?)null;
            if (value is { } reported)
            {
                decoded.With("climateVentilation",
                    new ProvenanceValue<double>(reported, ventilation.Provenance));
            }
        }

        var mainClimate = decoder.FlexibleString(payload, "mainClimateRunningStatus");
        if (mainClimate.IsAvailable && mainClimate.Value is { } mainToken)
        {
            var upper = mainToken.ToUpperInvariant();
            var value = upper.EndsWith("_ON", StringComparison.Ordinal) ? 1d
                : upper.EndsWith("_OFF", StringComparison.Ordinal) ? 0d
                : (double?)null;
            if (value is { } reported)
            {
                decoded.With(NowTelemetry.MainClimateState,
                    new ProvenanceValue<double>(reported, mainClimate.Provenance));
            }
        }

        if (FieldSeconds(payload, "startedAt") is { } startedAt)
        {
            decoded.With("climateSessionStartedAtUnixSeconds",
                new ProvenanceValue<double>(startedAt, ReadingProvenance.Observed));
        }

        if (FieldSeconds(payload, "endingAt") is { } endsAt)
        {
            decoded.With("climateSessionEndsAtUnixSeconds",
                new ProvenanceValue<double>(endsAt, ReadingProvenance.Observed));
        }

        var reason = decoder.FlexibleString(payload, "startReason");
        if (reason.IsAvailable && reason.Value is { } reasonToken)
        {
            var upper = reasonToken.ToUpperInvariant();
            var value = upper.Contains("MANUAL", StringComparison.Ordinal) ? 1d
                : upper.Contains("REMOTE", StringComparison.Ordinal) ? 2d
                : upper.Contains("TIMER", StringComparison.Ordinal) ? 3d
                : upper.Contains("KEEP", StringComparison.Ordinal) ? 4d
                : (double?)null;
            if (value is { } reported)
            {
                decoded.With("climateStartReason",
                    new ProvenanceValue<double>(reported, reason.Provenance));
            }
        }

        if (ReportedSeconds(payload) is { } reportedAt)
        {
            decoded.With(NowTelemetry.ClimateReportedAt,
                new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
        }
    }

    private static void DecodePortalPreCleaning(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        var running = decoder.FlexibleString(payload, "runningStatus");
        if (running.IsAvailable && running.Value is { } status)
        {
            var upper = status.ToUpperInvariant();
            var value = upper.Contains("RUNNING_STATUS_ON", StringComparison.Ordinal)
                || upper.Contains("RUNNING_STATUS_PENDING", StringComparison.Ordinal) ? 1d
                : upper.Contains("RUNNING_STATUS_OFF", StringComparison.Ordinal) ? 0d
                : (double?)null;
            if (value is { } reported)
            {
                decoded.With(NowTelemetry.Cleaning,
                    new ProvenanceValue<double>(reported, running.Provenance));
            }
        }

        AddRangedInt(decoded, "airQualityIndex",
            decoder.FlexibleInt(payload, "measuredAirQualityIndex"), 0, 100_000);
        AddRangedInt(decoded, "particulateMatter25",
            decoder.FlexibleInt(payload, "measuredParticulateMatter25"), 0, 100_000);
    }

    private static void DecodePortalTargetSoc(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        var level = ProvenanceValue<double>.Unavailable();
        if (payload.TryGetProperty("targetSoc", out var target))
        {
            level = target.ValueKind == JsonValueKind.Object
                ? FirstDouble(decoder, target, "batteryChargeTargetLevel", "value", "targetSocPercentage")
                : decoder.Double(payload, "targetSoc");
        }

        if (!level.IsAvailable)
        {
            level = decoder.Double(payload, "targetSocPercentage");
        }

        AddRanged(decoded, "targetSoc", level, 0, 100);

        if (target.ValueKind == JsonValueKind.Object)
        {
            var mode = decoder.FlexibleString(target, "chargeTargetLevelSettingType");
            if (mode.IsAvailable && mode.Value is { } token)
            {
                var code = token.ToUpperInvariant() switch
                {
                    "DAILY" => 1d,
                    "LONG_TRIP" => 2d,
                    "CUSTOM" => 3d,
                    _ => (double?)null
                };
                if (code is { } value)
                {
                    decoded.With("chargeTargetSettingMode",
                        new ProvenanceValue<double>(value, mode.Provenance));
                }
            }
        }

        if (TryObject(payload, "pendingTargetSoc", out var pending))
        {
            var pendingLevel = FirstDouble(decoder, pending,
                "batteryChargeTargetLevel", "value", "targetSocPercentage");
            AddRanged(decoded, "pendingChargeTargetSoc", pendingLevel, 0, 100);
        }
    }

    private static void DecodePortalAmpLimit(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        var limit = ProvenanceValue<double>.Unavailable();
        if (payload.TryGetProperty("ampLimit", out var amp))
        {
            limit = amp.ValueKind == JsonValueKind.Object
                ? FirstDouble(decoder, amp, "ampLimit", "value")
                : decoder.Double(payload, "ampLimit");
        }

        if (!limit.IsAvailable && TryObject(payload, "syncedAmpLimit", out var synced))
        {
            limit = FirstDouble(decoder, synced, "ampLimit", "value");
        }

        AddRanged(decoded, VolvoProvider.ChargingCurrentLimitKey, limit, 0, 1_000);

        if (TryObject(payload, "pendingAmpLimit", out var pending))
        {
            AddRanged(decoded, "pendingChargeCurrentLimitAmps",
                FirstDouble(decoder, pending, "ampLimit", "value"), 0, 1_000);
        }
    }

    private static void DecodePortalChargeLocations(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        if (payload.TryGetProperty("chargeLocations", out var locations)
            && locations.ValueKind == JsonValueKind.Array)
        {
            decoded.With("chargeLocationsCount",
                new ProvenanceValue<double>(locations.GetArrayLength(), ReadingProvenance.Observed));
            var optimized = 0;
            JsonElement? first = null;
            foreach (var location in locations.EnumerateArray())
            {
                if (location.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                first ??= location;
                if (decoder.Bool(location, "isOptimizedChargingEnabled") is { IsAvailable: true, Value: true })
                {
                    optimized++;
                }
            }

            if (first is { } item)
            {
                AddRanged(decoded, "chargeLocationAmpLimitAmps",
                    decoder.Double(item, "ampLimit"), 0, 1_000);
                AddRanged(decoded, "chargeLocationMinimumSocPercent",
                    decoder.Double(item, "minimumSoc"), 0, 100);
                if (TryObject(item, "coordinate", out var coordinate))
                {
                    AddRanged(decoded, "chargeLocationLatitude",
                        decoder.Double(coordinate, "latitude"), -90, 90);
                    AddRanged(decoded, "chargeLocationLongitude",
                        decoder.Double(coordinate, "longitude"), -180, 180);
                }

                AddFlag(decoded, "chargeLocationOptimizedCharging",
                    decoder.Bool(item, "isOptimizedChargingEnabled"));
                AddFlag(decoded, "chargeLocationBidirectionalCharging",
                    decoder.Bool(item, "isBidirectionalChargingEnabled"));

                if (item.TryGetProperty("chargeTimers", out var timers)
                    && timers.ValueKind == JsonValueKind.Array)
                {
                    decoded.With("chargeLocationChargeTimerCount",
                        new ProvenanceValue<double>(timers.GetArrayLength(), ReadingProvenance.Observed));
                }

                if (item.TryGetProperty("departureTimes", out var departures)
                    && departures.ValueKind == JsonValueKind.Array)
                {
                    decoded.With("chargeLocationDepartureTimerCount",
                        new ProvenanceValue<double>(departures.GetArrayLength(), ReadingProvenance.Observed));
                }
            }

            decoded.With("chargeLocationsOptimizedCount",
                new ProvenanceValue<double>(optimized, ReadingProvenance.Observed));
        }

        AddCount(decoded, "pendingChargeLocationsCount", payload, "pendingChargeLocations");
        AddCount(decoded, "pendingChargeLocationDeletionCount", payload, "pendingDeleteChargeLocations");
    }

    private static void DecodePortalGlobalChargeTimer(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        if (TryObject(payload, "globalChargeTimer", out var timer))
        {
            decoded.With("globalChargeTimerCount",
                new ProvenanceValue<double>(1, ReadingProvenance.Observed));
            AddFlag(decoded, "globalChargeTimerActive", decoder.Bool(timer, "activated"));
            if (TryObject(timer, "start", out var start))
            {
                AddRangedInt(decoded, "globalChargeTimerStartHour",
                    decoder.FlexibleInt(start, "hour"), 0, 23);
                AddRangedInt(decoded, "globalChargeTimerStartMinute",
                    decoder.FlexibleInt(start, "minute"), 0, 59);
            }

            if (TryObject(timer, "stop", out var stop))
            {
                AddRangedInt(decoded, "globalChargeTimerEndHour",
                    decoder.FlexibleInt(stop, "hour"), 0, 23);
                AddRangedInt(decoded, "globalChargeTimerEndMinute",
                    decoder.FlexibleInt(stop, "minute"), 0, 59);
            }

            if (TryObject(timer, "metadata", out var metadata)
                && TryObject(metadata, "syncStatus", out var syncStatus)
                && decoder.FlexibleString(syncStatus, "value").Value is { } status)
            {
                decoded.With("globalChargeTimerSyncPending",
                    new ProvenanceValue<double>(status.Equals("PENDING", StringComparison.OrdinalIgnoreCase) ? 1d : 0d,
                        ReadingProvenance.Observed));
            }
        }

        if (TryObject(payload, "pendingGlobalChargeTimer", out _))
        {
            decoded.With("globalChargeTimerPending",
                new ProvenanceValue<double>(1, ReadingProvenance.Observed));
        }
    }

    private static void DecodePortalParkingClimateTimer(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        if (payload.TryGetProperty("parkingClimateTimers", out var timers)
            && timers.ValueKind == JsonValueKind.Array)
        {
            decoded.With("climateTimersCount",
                new ProvenanceValue<double>(timers.GetArrayLength(), ReadingProvenance.Observed));
            var active = 0;
            var oneShot = 0;
            JsonElement? first = null;
            foreach (var timer in timers.EnumerateArray())
            {
                if (timer.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                first ??= timer;
                if (decoder.Bool(timer, "activated") is { IsAvailable: true, Value: true })
                {
                    active++;
                }

                if (decoder.Bool(timer, "repeat") is { IsAvailable: true, Value: false })
                {
                    oneShot++;
                }
            }

            decoded.With("climateTimerActiveCount",
                new ProvenanceValue<double>(active, ReadingProvenance.Observed));
            decoded.With("climateTimerOneShotCount",
                new ProvenanceValue<double>(oneShot, ReadingProvenance.Observed));
            if (first is { } item && TryObject(item, "readyAt", out var readyAt))
            {
                AddRangedInt(decoded, "climateTimerStartHour",
                    decoder.FlexibleInt(readyAt, "hour"), 0, 23);
                AddRangedInt(decoded, "climateTimerStartMinute",
                    decoder.FlexibleInt(readyAt, "minute"), 0, 59);
            }
        }

        AddCount(decoded, "pendingClimateTimersCount", payload, "pendingParkingClimateTimers");
        AddCount(decoded, "pendingClimateTimerDeletionCount", payload, "pendingDeleteParkingClimateTimers");
    }

    private static void DecodePortalChargeNow(
        DecodedTelemetryResponse decoded, JsonElement payload, GraphQLFieldDecoder decoder)
    {
        if (TryObject(payload, "syncedOverrideChargeTimer", out var synced))
        {
            AddFlag(decoded, NowTelemetry.ChargingOverride, decoder.Bool(synced, "override"));
            if (FieldSeconds(synced, "updatedAtTimestamp") is { } reportedAt)
            {
                decoded.With("chargeNowReportedAtUnixSeconds",
                    new ProvenanceValue<double>(reportedAt, ReadingProvenance.Observed));
            }
        }
        else
        {
            AddFlag(decoded, NowTelemetry.ChargingOverride, decoder.Bool(payload, "chargeNow"));
        }

        if (TryObject(payload, "pendingOverrideChargeTimer", out var pending))
        {
            AddFlag(decoded, "pendingChargingOverride", decoder.Bool(pending, "override"));
        }
    }

    private static void AddRanged(
        DecodedTelemetryResponse decoded, string key, ProvenanceValue<double> value,
        double minimum, double maximum)
    {
        if (value.IsAvailable && value.Value is { } number && double.IsFinite(number)
            && number >= minimum && number <= maximum)
        {
            decoded.With(key, new ProvenanceValue<double>(number, value.Provenance));
        }
    }

    private static void AddRangedInt(
        DecodedTelemetryResponse decoded, string key, ProvenanceValue<int> value,
        int minimum, int maximum)
    {
        if (value.IsAvailable && value.Value >= minimum && value.Value <= maximum)
        {
            decoded.With(key, new ProvenanceValue<double>(value.Value, value.Provenance));
        }
    }

    private static void AddPlain(
        DecodedTelemetryResponse decoded, string key, double value,
        double minimum, double maximum, ReadingProvenance provenance)
    {
        if (double.IsFinite(value) && value >= minimum && value <= maximum)
        {
            decoded.With(key, new ProvenanceValue<double>(value, provenance));
        }
    }

    private static void AddFlag(
        DecodedTelemetryResponse decoded, string key, ProvenanceValue<bool> value)
    {
        if (value.IsAvailable && value.Value is { } flag)
        {
            decoded.With(key, new ProvenanceValue<double>(flag ? 1d : 0d, value.Provenance));
        }
    }

    private static void AddCount(
        DecodedTelemetryResponse decoded, string key, JsonElement payload, string field)
    {
        if (payload.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Array)
        {
            decoded.With(key, new ProvenanceValue<double>(value.GetArrayLength(), ReadingProvenance.Observed));
        }
    }

    private static ProvenanceValue<double> FirstDouble(
        GraphQLFieldDecoder decoder, JsonElement parent, params string[] fields)
    {
        foreach (var field in fields)
        {
            var value = decoder.Double(parent, field);
            if (value.IsAvailable)
            {
                return value;
            }
        }

        return ProvenanceValue<double>.Unavailable();
    }

    private static double? ParsedDouble(ProvenanceValue<string> value) =>
        value.IsAvailable && double.TryParse(value.Value, NumberStyles.Float,
            CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
            ? parsed
            : null;

    private static double? SeatLevel(string token)
    {
        var upper = token.ToUpperInvariant();
        if (upper.Contains("_OFF", StringComparison.Ordinal) || upper == "OFF") return 0;
        if (upper.Contains("_LOW", StringComparison.Ordinal) || upper.Contains("LEVEL1", StringComparison.Ordinal)
            || upper.Contains("LEVEL_1", StringComparison.Ordinal) || upper == "LOW") return 1;
        if (upper.Contains("MEDIUM", StringComparison.Ordinal) || upper.Contains("LEVEL2", StringComparison.Ordinal)
            || upper.Contains("LEVEL_2", StringComparison.Ordinal)) return 2;
        if (upper.Contains("HIGH", StringComparison.Ordinal) || upper.Contains("LEVEL3", StringComparison.Ordinal)
            || upper.Contains("LEVEL_3", StringComparison.Ordinal)) return 3;
        return null;
    }

    private static void AddReported(
        DecodedTelemetryResponse decoded, string key, ProvenanceValue<int> value, int minimum)
    {
        if (value.IsAvailable && value.Value >= minimum)
        {
            decoded.With(key, new ProvenanceValue<double>(value.Value, value.Provenance));
        }
    }

    private static double? ReportedSeconds(JsonElement reading) => FieldSeconds(reading, "timestamp");

    private static double? FieldSeconds(JsonElement parent, string field)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(field, out var value))
        {
            return null;
        }

        return SecondsOf(value);
    }

    private static double? SecondsOf(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("seconds", out var seconds))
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
        if (battery.ValueKind != JsonValueKind.Object)
        {
            return DomainChargingState.Unknown;
        }

        if (!battery.TryGetProperty("chargingStatusV2", out var status)
            && !battery.TryGetProperty("chargingStatus", out status))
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
        TelemetryState state, DateTimeOffset fetchedAt, bool quotaExhausted,
        IReadOnlyList<string> warnings, IReadOnlyList<string> failedDomains, IReadOnlyList<string> absentDomains)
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
            new ReadingSnapshot(fetchedAt, values, missing), provenance, quotaExhausted, warnings)
        {
            FailedDomains = failedDomains,
            AbsentDomains = absentDomains
        };
    }

    private static PolestarTelemetryMode DomainMode(PolestarMode value) => value switch
    {
        PolestarMode.Consumer => PolestarTelemetryMode.Consumer,
        PolestarMode.DataPortal => PolestarTelemetryMode.DataPortal,
        PolestarMode.Augmented => PolestarTelemetryMode.Augmented,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown Polestar mode.")
    };

    /// <summary>The portal's charging resources live under `/charging/`, not `/telemetry/`.
    /// Using the telemetry segment made every charging setting read fail while battery and
    /// odometer kept working, which hid the charge target and current limit.</summary>
    private static string PortalDomainPath(string domain) => domain switch
    {
        "target-soc" => "charging/target-soc",
        "amp-limit" => "charging/amp-limit",
        "charge-locations" => "charging/charge-locations",
        "global-charge-timer" => "charging/global-charge-timer",
        "parking-climate-timer" => "charging/parking-climate-timer",
        "charge-now" => "charging/charge-now",
        "climate" => "telemetry/parking-climatization",
        _ => $"telemetry/{domain}"
    };

    private static bool IsRequiredPortalDomain(string domain) =>
        PolestarPortalFetchPlan.CoreDomains.Contains(domain, StringComparer.Ordinal);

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

    /// <summary>The OAuth `error` member of a token-endpoint body (RFC 6749 section 5.2), or
    /// null when the body is unparseable or carries no such string field. Mirrors macOS
    /// `OAuthErrorBody.code`: only the top-level field counts, never a description.</summary>
    private static string? ParseOAuthErrorCode(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("error", out var error)
                || error.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var code = error.GetString();
            return string.IsNullOrEmpty(code) ? null : code;
        }
        catch (JsonException)
        {
            return null;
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

    /// <summary>HTTP 404 with body code `DATA_NOT_AVAILABLE` means the vehicle truthfully has no
    /// such data, matching PolestarDataPortalError.isDataNotAvailable on macOS. It is an
    /// absence, not an outage, so it is not reported as a failed domain.</summary>
    private static bool IsDataNotAvailable(PolestarHttpResponse response)
    {
        if (response.StatusCode != 404)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(response.Body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String
                && string.Equals(code.GetString(), "DATA_NOT_AVAILABLE", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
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
