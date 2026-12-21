using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Providers;

/// <summary>One response from the caller-supplied Volvo transport. No transport in this file makes a network call.</summary>
public readonly record struct VolvoHttpResponse(
    int StatusCode,
    string? JsonBody,
    TimeSpan? RetryAfter = null,
    string? ErrorCode = null);

/// <summary>The only outbound seam of the adapter; production and fixture callers supply their own implementation.</summary>
public interface IVolvoTransport
{
    Task<VolvoHttpResponse> SendAsync(
        string path, IReadOnlyDictionary<string, string> headers, string? body, CancellationToken cancellationToken);
}

/// <summary>Client and endpoint settings for one Volvo adapter instance.</summary>
public sealed record VolvoProviderOptions
{
    public const string DefaultProviderName = "volvo";
    public const string FixtureClientId = "fixture-volvo-client";
    public const string FixtureAuthorizationEndpoint = "https://volvo-id.example.invalid/authorize";
    public const string FixtureTokenPath = "/oauth/token";
    public const string FixtureApiKey = "fixture-vcc-api-key";

    public string ProviderName { get; init; } = DefaultProviderName;
    public string ClientId { get; init; } = FixtureClientId;
    public string AuthorizationEndpoint { get; init; } = FixtureAuthorizationEndpoint;
    public string TokenPath { get; init; } = FixtureTokenPath;
    public string ApiKey { get; init; } = FixtureApiKey;
    public string? Audience { get; init; }
    public IReadOnlyDictionary<string, string>? ExtraAuthorizationParameters { get; init; }

    /// <summary>The expected <c>iss</c> on an inbound callback. A different claim is refused.</summary>
    public string? CallbackIssuer { get; init; }
}

/// <summary>The account and vehicle a discovery or telemetry read belongs to.</summary>
public sealed record VolvoRequestScope
{
    public VolvoRequestScope(string accountId, string? vin = null, CredentialGrant grant = CredentialGrant.Read)
    {
        AccountId = new CredentialScope(
            VolvoProviderOptions.DefaultProviderName, accountId, grant).AccountId;
        Vin = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
        Grant = grant;
    }

    public string AccountId { get; }
    public string? Vin { get; }
    public CredentialGrant Grant { get; }
}

/// <summary>The outbound sign-in request and the one-time binding a callback must match.</summary>
public readonly record struct VolvoSignInRequest(
    Uri AuthorizationUrl,
    string State,
    string Verifier,
    IReadOnlyList<string> Scopes,
    VolvoScopeTier? Tier = null,
    bool DropsLocation = false,
    bool RestrictedWanted = false);

/// <summary>The provider refused the requested scopes; the bounded cascade can narrow them.</summary>
internal sealed class VolvoInvalidScopeException : Exception
{
}

/// <summary>
/// A rejected scope tier has been consumed and the next bounded sign-in request is ready. The caller
/// must send the user through <see cref="NextRequest"/> before completing sign-in again.
/// </summary>
public sealed class VolvoSignInRetryException(VolvoSignInRequest nextRequest) : Exception(
    "Volvo refused the requested scopes; retry with the narrower authorization request.")
{
    public VolvoSignInRequest NextRequest { get; } = nextRequest;
}

/// <summary>
/// The vehicle list could not be read: an HTTP refusal (auth, quota or server error), a network
/// failure or an unreadable answer. It is distinct from an empty garage, which returns no vehicles.
/// <see cref="StatusCode"/> is 0 when no HTTP status was received.
/// </summary>
public sealed class VolvoDiscoveryException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>No usable grant remains for the account; only a new sign-in recovers.</summary>
public sealed class VolvoSignInRequiredException()
    : Exception("The Volvo sign-in has expired. Sign in again."), ISignInFailure
{
    public bool RequiresSignIn => true;
}

/// <summary>
/// A command grant rotated on the provider, but the replacement could not be made durable.
/// This is raised before transport admission and must never be treated as an unknown car outcome.
/// </summary>
public sealed class VolvoCredentialPreparationException(string message) : Exception(message);

/// <summary>The signed-in identity. It carries no credential material.</summary>
public readonly record struct VolvoAccount(
    string AccountId, string Provider, IReadOnlyList<string> GrantedScopes, DateTimeOffset ExpiresAt);

/// <summary>The credential document earlier builds stored. It is still read so an upgrade keeps
/// its refresh token; new sign-ins store the refresh token alone.</summary>
public readonly record struct VolvoStoredGrant(string AccessToken, string? RefreshToken, double ExpiresIn)
{
    public string Serialize() => JsonSerializer.Serialize(new
    {
        access_token = AccessToken,
        refresh_token = RefreshToken,
        expires_in = ExpiresIn
    });

    public static bool TryParse(string? json, out VolvoStoredGrant grant)
    {
        grant = default;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var access = ReadString(root, "access_token");
            if (access is null)
            {
                return false;
            }

            var lifetime = ReadNumber(root, "expires_in") ?? 0;
            grant = new VolvoStoredGrant(access, ReadString(root, "refresh_token"), lifetime);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? ReadString(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? ReadNumber(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
        && double.IsFinite(number) ? number : null;
}

/// <summary>A discovered Volvo. Unknown descriptor fields stay null; a capability with no answer stays unknown.</summary>
public readonly record struct VolvoDiscoveredVehicle(
    string Vin,
    string? Brand,
    string? Model,
    int? ModelYear,
    string? FuelType,
    string? DriveType,
    double? ReportedBatteryCapacityKwh,
    VolvoDrivetrain Drivetrain,
    IReadOnlyDictionary<string, VolvoCapabilityFlag> Capabilities)
{
    public const string UnknownLabel = "UNKNOWN";
    public string? ExteriorColour { get; init; }
    public double? EnginePowerKw { get; init; }
    public string? Gearbox { get; init; }
    public string? SteeringOrientation { get; init; }
    public string? Upholstery { get; init; }
    public double? GrossWeightKg { get; init; }
    public int? NumberOfSeats { get; init; }
    public int? NumberOfDoors { get; init; }
    public string? ExteriorImageUrl { get; init; }
    public string? InteriorImageUrl { get; init; }

    public string BrandOrUnknown => Brand ?? UnknownLabel;

    /// <summary>The domain powertrain for this drivetrain. An unreported drivetrain stays Unknown.</summary>
    public VehiclePowertrain Powertrain => Drivetrain.Kind switch
    {
        VolvoDrivetrainKind.Bev => VehiclePowertrain.BatteryElectric,
        VolvoDrivetrainKind.Phev => VehiclePowertrain.PlugInHybrid,
        VolvoDrivetrainKind.MildHybrid => VehiclePowertrain.MildHybrid,
        VolvoDrivetrainKind.Ice => VehiclePowertrain.Combustion,
        _ => VehiclePowertrain.Unknown
    };

    public VolvoCapabilityStatus CapabilityStatus(string key) =>
        Capabilities.TryGetValue(key, out var flag) ? flag.Status : VolvoCapabilityStatus.Unknown;
}

/// <summary>The car details that are strings rather than numeric readings. Absent fields stay null.</summary>
public sealed record VolvoVehicleDetails(
    string? PreferredWorkshopName = null, string? PreferredWorkshopId = null)
{
    public bool HasWorkshop =>
        !string.IsNullOrWhiteSpace(PreferredWorkshopName) || !string.IsNullOrWhiteSpace(PreferredWorkshopId);
}

/// <summary>A telemetry read with the provider's own completeness answer alongside the coordinator snapshot.</summary>
public readonly record struct VolvoTelemetryRead(
    VolvoTelemetryCompleteness Completeness,
    ReadingSnapshot Snapshot,
    VolvoChargingState ChargingState,
    bool? Availability,
    TimeSpan? RetryAfter,
    string? ErrorCode)
{
    /// <summary>Preferred workshop and other string details last reported for this car.</summary>
    public VolvoVehicleDetails? Details { get; init; }

    /// <summary>The sanitised availability reason code the car named alongside
    /// <see cref="Availability"/>, or null when it named none. Display mapping stays with the
    /// views; this carries the provider token only.</summary>
    public string? AvailabilityReason { get; init; }
}

/// <summary>
/// Volvo discovery, sign-in and telemetry through one injected transport. Domain decoding stays in
/// <see cref="VolvoTelemetry"/>; this adapter only requests, unwraps and maps provider payloads.
/// </summary>
public sealed class VolvoProvider
{
    public const string VehiclesPath = "/vehicles";
    public const string EnergyPath = "/energy";
    public const string StatusPath = "/status";
    internal const string NowStatusPrefix = "/now-status/";
    internal static bool IsNowStatusPath(string path) => path is
        "/now-status/doors" or "/now-status/windows" or "/now-status/tyres"
        or "/now-status/diagnostics" or "/now-status/engine-status" or "/now-status/location"
        or "/now-status/statistics" or "/now-status/brakes" or "/now-status/warnings"
        or "/now-status/engine-diagnostics" or "/now-status/energy-capabilities";

    public const string BatteryChargeLevelKey = "batteryChargeLevelPercent";
    public const string ElectricRangeKey = "electricRangeKm";
    public const string ChargingPowerKey = "chargingPowerWatts";
    public const string ChargingCurrentLimitKey = "chargingCurrentLimitAmps";
    public const string TargetChargeLevelKey = "targetChargeLevelPercent";
    public const string EstimatedChargingTimeKey = "estimatedChargingTimeToTargetMinutes";
    public const string OdometerKey = "odometerKm";
    public const string FuelLevelKey = "fuelLevelPercent";
    public const string SpeedKey = "speedKmh";
    public const string PremiumSubscriptionKey = "hasPremiumSubscription";
    public const string SubscriptionPath = "/voc-subscription";
    public const string RevokePath = "/oauth/revoke";
    public static readonly TimeSpan CommandListFreshness = TimeSpan.FromMinutes(15);

    // Sign-out revocation is best-effort: it runs in the background after the local purge,
    // bounded by this timeout without ever delaying sign-out.
    private static readonly TimeSpan RevocationTimeout = TimeSpan.FromSeconds(5);

    private static readonly (VolvoScopeTier Tier, bool DropsLocation)[] CascadeSteps =
    [
        (VolvoScopeTier.Full, false),
        (VolvoScopeTier.Full, true),
        (VolvoScopeTier.Standard, false),
        (VolvoScopeTier.Core, false)
    ];

    public static IReadOnlyList<string> KnownCapabilityKeys { get; } =
    [
        "batteryChargeLevel", "electricRange", "chargerConnectionStatus", "chargingStatus",
        "chargingType", "chargerPowerStatus", "chargingPower", "chargingCurrentLimit",
        "estimatedChargingTimeToTargetBatteryChargeLevel", "targetBatteryChargeLevel"
    ];

    private readonly IVolvoTransport transport;
    private readonly IProtectedCredentialStore credentials;
    private readonly TokenLifecycle tokens;
    private readonly Func<DateTimeOffset> clock;
    private readonly bool fixtureMode;
    private readonly VolvoProviderOptions options;
    private readonly OAuthCallbackAuthority authority;
    private readonly SemaphoreSlim commandTokenGate = new(1, 1);
    private readonly SemaphoreSlim commandSendGate = new(1, 1);
    private long lastCommandTimestamp;
    private readonly Dictionary<string, PendingFlow> pendingFlows = new(StringComparer.Ordinal);
    private readonly object gate = new();
    // Advanced by sign-out and sign-in, so a grant that lands afterwards is dropped.
    private long epoch;
    private string? tokenOwner;
    // A rotated refresh token the store refused. It is newer than the stored copy.
    private readonly Dictionary<string, string> unstored = new(StringComparer.Ordinal);
    private readonly HashSet<string> unstoredCommandGrants = new(StringComparer.Ordinal);
    // Scopes the read sign-in was actually granted. Absent means no record (for example after a
    // restart), and an unknown answer still reads rather than hiding every location.
    private readonly Dictionary<string, IReadOnlySet<string>> readScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VolvoScopeRecord> readScopeRecords = new(StringComparer.Ordinal);
    // Optional endpoints answer on their own cadence. Each entry is one already-parsed payload
    // and the time it stops being reusable; a stand-down is the time a failed endpoint may be
    // probed again.
    private readonly ConcurrentDictionary<(string Vin, string Endpoint), OptionalEndpointEntry> optionalCache = new();
    private readonly ConcurrentDictionary<(string Vin, string Endpoint), DateTimeOffset> optionalStandDown = new();
    // String details from the diagnostics read. They live beside the numeric snapshot, which can
    // carry a value but never a workshop name or id.
    private readonly ConcurrentDictionary<string, VolvoVehicleDetails> vehicleDetails =
        new(StringComparer.OrdinalIgnoreCase);
    // The command list gates remote controls, so it has a shorter age rule of its own. A failed
    // refresh returns the last known names marked stale rather than pretending the car advertises
    // nothing.
    private readonly ConcurrentDictionary<string, CommandListCacheEntry> commandLists =
        new(StringComparer.OrdinalIgnoreCase);
    // Subscription is meaningful only for PHEV Classic. Discovery and vehicle details already
    // report the powertrain, so remember it instead of spending a request per refresh to ask.
    private readonly ConcurrentDictionary<string, VolvoDrivetrainKind> powertrains =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly IVolvoScopeStore scopeStore;
    private readonly Action<Exception>? report;

    public VolvoProvider(
        IVolvoTransport transport,
        IProtectedCredentialStore credentials,
        TokenLifecycle tokens,
        Func<DateTimeOffset> clock,
        bool fixtureMode = false,
        VolvoProviderOptions? options = null,
        OAuthCallbackAuthority? authority = null,
        IVolvoScopeStore? scopeStore = null,
        Action<Exception>? report = null)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        this.tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.fixtureMode = fixtureMode;
        this.options = options ?? new VolvoProviderOptions();
        this.authority = authority ?? new OAuthCallbackAuthority(clock);
        this.scopeStore = scopeStore ?? new InMemoryVolvoScopeStore();
        this.report = report;
    }

    public bool IsFixtureMode => fixtureMode;

    /// <summary>The issuer an inbound callback must claim, when the caller configured one.</summary>
    public string? CallbackIssuer => options.CallbackIssuer;

    /// <summary>
    /// Drops one unused sign-in without touching stored credentials or another pending flow.
    /// A late callback for this state can then no longer be completed; unknown states are a no-op.
    /// </summary>
    public void CancelSignIn(string state)
    {
        if (string.IsNullOrEmpty(state))
        {
            return;
        }

        lock (gate)
        {
            if (pendingFlows.Remove(state))
            {
                authority.Invalidate(state);
            }
        }
    }

    public int PendingSignInCount => authority.PendingCount;

    public bool IsSignInPending(string state) => authority.IsFlowPending(state);

    public async Task<VolvoSignInRequest> BeginCommandSignInAsync(
        string accountId, string redirectUri, IReadOnlyList<string> commandScopes,
        CancellationToken cancellationToken = default)
    {
        accountId = CanonicalAccount(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);
        ArgumentNullException.ThrowIfNull(commandScopes);
        var allowed = new HashSet<string>(VolvoScopes.CommandReadScopes.Concat(VolvoScopes.RestrictedScopes)
            .Where(scope => scope != "location:read"), StringComparer.Ordinal);
        if (commandScopes.Count == 0 || commandScopes.Any(scope => !allowed.Contains(scope)))
        {
            throw new ArgumentException("Select supported Volvo command scopes.", nameof(commandScopes));
        }

        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var redirect))
        {
            throw new ArgumentException("The redirect must be an absolute URI.", nameof(redirectUri));
        }

        long capturedEpoch;
        lock (gate) { capturedEpoch = epoch; }
        var access = await AccessTokenAsync(accountId, null, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(access)) throw new VolvoSignInRequiredException();
        var subject = await ReadSubjectAsync(access, cancellationToken).ConfigureAwait(false);
        var requested = new[] { "openid", "conve:commands" }.Concat(commandScopes)
            .Distinct(StringComparer.Ordinal).ToArray();

        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (epoch != capturedEpoch) throw new OperationCanceledException("The Volvo session changed.");
            credentials.Delete(new CredentialScope(options.ProviderName, accountId, CredentialGrant.Write));
            credentials.Write(new CredentialScope(options.ProviderName, accountId, CredentialGrant.Identity), subject);
            authority.RegisterRedirect(options.ProviderName, redirectUri, redirect.Host);
            var (request, verifier) = authority.BeginWithVerifier(
                options.ProviderName, accountId, grant: CredentialGrant.Write, scopes: requested);
            pendingFlows[request.State] = new PendingFlow(accountId, redirectUri, requested,
                CredentialGrant.Write, null, false, false);
            var url = AuthorizationUrlBuilder.Build(new AuthorizationRequestInput(options.ProviderName,
                options.ClientId, options.AuthorizationEndpoint, redirectUri, request,
                options.Audience, options.ExtraAuthorizationParameters));
            return new VolvoSignInRequest(url, request.State, verifier, requested);
        }
    }

    /// <summary>Registers a one-time PKCE flow and returns its authorization URL, state and verifier.</summary>
    public VolvoSignInRequest BeginSignIn(
        string accountId,
        string redirectUri,
        IReadOnlyList<string>? scopes = null,
        VolvoScopeTier? tier = null,
        bool restrictedWanted = false,
        bool dropsLocation = false)
    {
        accountId = CanonicalAccount(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var redirect))
        {
            throw new ArgumentException("The redirect must be an absolute URI.", nameof(redirectUri));
        }

        // Explicit caller scopes are a decision, not a starting point for the cascade.
        IReadOnlyList<string> grantedScopes;
        VolvoScopeTier? negotiatedTier;
        if (scopes is { Count: > 0 })
        {
            grantedScopes = scopes;
            negotiatedTier = null;
        }
        else if (tier is { } selected)
        {
            grantedScopes = VolvoScopes.ForTier(selected, restrictedWanted, dropsLocation);
            negotiatedTier = selected;
        }
        else
        {
            grantedScopes = VolvoScopes.CoreReadScopes;
            negotiatedTier = null;
        }

        authority.RegisterRedirect(options.ProviderName, redirectUri, redirect.Host);
        var (request, verifier) = authority.BeginWithVerifier(
            options.ProviderName, accountId, grant: CredentialGrant.Read, scopes: grantedScopes);
        lock (gate)
        {
            pendingFlows[request.State] = new PendingFlow(
                accountId, redirectUri, grantedScopes, CredentialGrant.Read,
                negotiatedTier, dropsLocation, restrictedWanted);
        }

        var url = AuthorizationUrlBuilder.Build(new AuthorizationRequestInput(
            options.ProviderName, options.ClientId, options.AuthorizationEndpoint,
            redirectUri, request, options.Audience, options.ExtraAuthorizationParameters));
        return new VolvoSignInRequest(
            url, request.State, verifier, request.Scopes ?? grantedScopes,
            negotiatedTier, dropsLocation, restrictedWanted);
    }

    /// <summary>Validates the callback, exchanges its code over the transport and stores the negotiated grant.</summary>
    public Task<VolvoAccount> CompleteSignIn(string callbackUri, string? verifier, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(callbackUri, UriKind.Absolute, out var parsed))
        {
            throw new ArgumentException("The callback must be an absolute URI.", nameof(callbackUri));
        }

        return CompleteSignIn(parsed, verifier, cancellationToken);
    }

    public async Task<VolvoAccount> CompleteSignIn(
        Uri callbackUri, string? verifier, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callbackUri);
        var state = System.Web.HttpUtility.ParseQueryString(callbackUri.Query)["state"];
        PendingFlow? found = null;
        long capturedEpoch;
        lock (gate)
        {
            capturedEpoch = epoch;
            if (!string.IsNullOrEmpty(state) && pendingFlows.TryGetValue(state, out var known))
            {
                found = known;
            }
        }

        if (string.IsNullOrEmpty(state) || found is not { } flow)
        {
            throw new InvalidOperationException("Sign-in rejected: unknown-or-replayed-state");
        }

        var result = authority.Complete(
            options.ProviderName, flow.AccountId, callbackUri, verifier, flow.Grant);
        if (!result.Accepted || result.Code is not { } code)
        {
            // Mirror the authority's eviction, whatever the rejection reason: an expired
            // flow is evicted there even when the callback is refused earlier for a fragment
            // or an unexpected query key, so a mirror kept here would answer a retry with
            // unknown-or-replayed-state instead of the precise reason. A live flow rejected
            // for forgery/mismatch stays pending on both sides for a genuine retry.
            if (!authority.IsFlowPending(state))
            {
                Forget(state);
            }

            throw new InvalidOperationException($"Sign-in rejected: {result.Reason ?? "invalid-callback"}");
        }

        TokenGrant grant;
        try
        {
            grant = await ExchangeCodeAsync(flow.AccountId, code, verifier, flow.RedirectUri, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (VolvoInvalidScopeException)
        {
            // The authority consumed its flow to accept the callback. Drop this side too; the
            // cascade reissues a bounded narrower request instead of leaving a stale flow behind.
            Forget(state);
            var next = NextCascadeStep(flow);
            if (next is null)
            {
                throw new InvalidOperationException("Sign-in rejected: invalid_scope; no narrower tier remains.");
            }

            var retry = BeginSignIn(
                flow.AccountId, flow.RedirectUri, null, next.Value.Tier,
                flow.RestrictedWanted, next.Value.DropsLocation);
            throw new VolvoSignInRetryException(retry);
        }
        catch
        {
            // The authority consumed its flow to accept the callback. Drop this side too so no
            // pending flow survives a failed exchange; the caller must begin a fresh sign-in.
            Forget(state);
            throw;
        }

        Forget(state);

        if (flow.Grant == CredentialGrant.Write)
        {
            if (string.IsNullOrWhiteSpace(grant.RefreshToken)
                || flow.Scopes.Any(scope => !grant.Scopes.Contains(scope, StringComparer.Ordinal)))
            {
                throw new InvalidOperationException("Volvo did not confirm the required command scopes and refresh grant.");
            }

            var subject = await ReadSubjectAsync(grant.AccessToken, cancellationToken).ConfigureAwait(false);
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (epoch != capturedEpoch) throw new OperationCanceledException("The Volvo session changed.");
                var identity = credentials.Read(new CredentialScope(options.ProviderName, flow.AccountId, CredentialGrant.Identity));
                if (!IdentityMatches(identity, subject))
                {
                    throw new InvalidOperationException("The Volvo command account does not match the signed-in account.");
                }

                credentials.Write(new CredentialScope(options.ProviderName, flow.AccountId, CredentialGrant.Write),
                    JsonSerializer.Serialize(new VolvoCommandGrant(grant.RefreshToken, subject, grant.Scopes.ToArray())));
                unstoredCommandGrants.Remove(flow.AccountId);
            }

            return new VolvoAccount(flow.AccountId, options.ProviderName, grant.Scopes, clock().AddSeconds(grant.ExpiresIn));
        }

        // A read sign-in must not silently replace an account that already authorized remote
        // commands. Validate the returned subject before touching the read grant; a different
        // person at the same account slot would otherwise inherit that account's stored cars
        // and command identity.
        var storedIdentity = credentials.Read(
            new CredentialScope(options.ProviderName, flow.AccountId, CredentialGrant.Identity));
        if (!string.IsNullOrWhiteSpace(storedIdentity))
        {
            var subject = await ReadSubjectAsync(grant.AccessToken, cancellationToken).ConfigureAwait(false);
            if (!IdentityMatches(storedIdentity, subject))
            {
                throw new InvalidOperationException("The Volvo account does not match the authorized session.");
            }
        }

        lock (gate)
        {
            if (epoch != capturedEpoch)
            {
                throw new OperationCanceledException("The Volvo session changed during the sign-in.");
            }

            epoch++;
            // An ordinary read sign-in replaces only the read grant. The command grant and its
            // identity were authorized separately; they stay valid until a command sign-in
            // replaces them or SignOut purges every grant for the account.
            var slot = new CredentialScope(options.ProviderName, flow.AccountId, flow.Grant);
            // Only the refresh token reaches disk; the access token stays in memory.
            if (string.IsNullOrEmpty(grant.RefreshToken))
            {
                credentials.Delete(slot);
            }
            else
            {
                credentials.Write(slot, grant.RefreshToken);
            }

            unstored.Remove(flow.AccountId);
            tokens.CancelInFlightGrant();
            tokens.Reset();
            tokens.Adopt(
                new TokenLifecycle.Grant(grant.AccessToken, grant.RefreshToken, grant.ExpiresIn), clock());
            tokenOwner = flow.AccountId;
        }

        var scopes = grant.Scopes.Count > 0 ? grant.Scopes : flow.Scopes;
        var record = new VolvoScopeRecord(
            flow.Scopes.ToArray(), scopes.ToArray(), flow.Tier, clock(),
            clock().AddSeconds(grant.ExpiresIn));
        lock (gate)
        {
            // The service may answer without a scope list; the requested list is then the best
            // evidence of what this session was allowed to read.
            readScopes[flow.AccountId] = new HashSet<string>(scopes, StringComparer.Ordinal);
            readScopeRecords[flow.AccountId] = record;
        }

        scopeStore.Write(flow.AccountId, record);
        return new VolvoAccount(flow.AccountId, options.ProviderName, scopes, record.ExpiresAt ?? clock());
    }

    /// <summary>
    /// Reads the vehicle list and its per-VIN details. An empty garage returns no vehicles; an HTTP
    /// refusal, a network failure or an unreadable list throws <see cref="VolvoDiscoveryException"/>
    /// so auth and transport problems are never shown as "no cars".
    /// </summary>
    public async Task<IReadOnlyList<VolvoDiscoveredVehicle>> DiscoverAsync(
        VolvoRequestScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        VolvoHttpResponse response;
        try
        {
            response = await SendAsync(VehiclesPath, scope, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw new VolvoDiscoveryException(0, "Volvo vehicle discovery could not reach the service.");
        }

        if (!IsSuccess(response))
        {
            throw new VolvoDiscoveryException(
                response.StatusCode, $"Volvo vehicle discovery failed with HTTP {response.StatusCode}.");
        }

        using var document = TryParse(response.JsonBody)
            ?? throw new VolvoDiscoveryException(response.StatusCode, "Volvo vehicle list was unreadable.");

        var vehicles = new List<VolvoDiscoveredVehicle>();
        foreach (var entry in Entries(document.RootElement))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var vin = MeaningfulString(entry, "vin");
            if (vin is null)
            {
                continue;
            }

            var detail = await ReadDetailsAsync(vin, scope, cancellationToken).ConfigureAwait(false);
            var vehicle = DecodeVehicle(vin, entry, detail);
            powertrains[vin] = vehicle.Drivetrain.Kind;
            vehicles.Add(vehicle);
        }

        return vehicles;
    }

    /// <summary>Reads energy and status and returns a snapshot whose missing keys name every unanswered reading.</summary>
    public async Task<ReadingSnapshot> ReadTelemetryAsync(
        VolvoRequestScope scope, CancellationToken cancellationToken = default) =>
        (await ReadTelemetryDetailedAsync(scope, cancellationToken).ConfigureAwait(false)).Snapshot;

    /// <summary>The last diagnostics answer's string details for one car, or null before the
    /// diagnostics endpoint (or a cached copy of it) has reported any.</summary>
    public VolvoVehicleDetails? Details(string vin) =>
        string.IsNullOrWhiteSpace(vin) ? null : vehicleDetails.GetValueOrDefault(vin);

    /// <summary>The same read with Volvo's completeness answer, charging state and quota metadata.</summary>
    public async Task<VolvoTelemetryRead> ReadTelemetryDetailedAsync(
        VolvoRequestScope scope, CancellationToken cancellationToken = default,
        IReadOnlySet<string>? features = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var energy = await SendAsync(EnergyPath, scope, cancellationToken: cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var status = await SendAsync(StatusPath, scope, cancellationToken: cancellationToken).ConfigureAwait(false);

        var rateLimited = IsRateLimited(energy) || IsRateLimited(status);
        var retryAfter = energy.RetryAfter ?? status.RetryAfter;
        var errorCode = energy.ErrorCode ?? status.ErrorCode;
        // One refused endpoint leaves the other's readings: a combustion car has no energy state.
        var requestFailed = !IsSuccess(energy) && !IsSuccess(status);
        using var energyDocument = TryParse(energy.JsonBody);
        using var statusDocument = TryParse(status.JsonBody);
        var energyPayload = IsSuccess(energy) && energyDocument is not null
            ? Payload(energyDocument.RootElement)
            : default;
        var statusPayload = IsSuccess(status) && statusDocument is not null
            ? Payload(statusDocument.RootElement)
            : default;

        var values = new Dictionary<string, double?>(StringComparer.Ordinal);
        var missing = new List<string>();
        var answered = new List<bool>();
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        VolvoVehicleDetails? details = null;
        AddNumber(values, missing, answered, reasons, BatteryChargeLevelKey, "batteryChargeLevel",
            WrappedNumber(energyPayload, "batteryChargeLevel"), VolvoTelemetry.ReadingUnitKind.None);
        AddNumber(values, missing, answered, reasons, ElectricRangeKey, "electricRange",
            WrappedNumber(energyPayload, "electricRange"), VolvoTelemetry.ReadingUnitKind.Length);
        AddNumber(values, missing, answered, reasons, ChargingPowerKey, "chargingPower",
            WrappedNumber(energyPayload, "chargingPower"), VolvoTelemetry.ReadingUnitKind.Power);
        AddNumber(values, missing, answered, reasons, ChargingCurrentLimitKey, "chargingCurrentLimit",
            WrappedNumber(energyPayload, "chargingCurrentLimit"), VolvoTelemetry.ReadingUnitKind.None);
        var chargeTarget = WrappedNumber(energyPayload, "targetBatteryChargeLevel");
        var targetField = "targetBatteryChargeLevel";
        if (chargeTarget.Value is null)
        {
            chargeTarget = WrappedNumber(energyPayload, "targetBatteryLevel");
            targetField = "targetBatteryLevel";
        }

        AddNumber(values, missing, answered, reasons, TargetChargeLevelKey, targetField,
            chargeTarget, VolvoTelemetry.ReadingUnitKind.None);
        AddNumber(values, missing, answered, reasons, EstimatedChargingTimeKey,
            "estimatedChargingTimeToTargetBatteryChargeLevel",
            WrappedNumber(energyPayload, "estimatedChargingTimeToTargetBatteryChargeLevel"),
            VolvoTelemetry.ReadingUnitKind.None);
        AddNumber(values, missing, answered, reasons, OdometerKey, "odometer",
            WrappedNumber(statusPayload, "odometer"), VolvoTelemetry.ReadingUnitKind.Length);
        if (scope.Vin is not { } fuelVin || powertrains.GetValueOrDefault(fuelVin) != VolvoDrivetrainKind.Bev)
        {
            AddNumber(values, missing, answered, reasons, FuelLevelKey, "fuelLevelPercent",
                WrappedNumber(statusPayload, "fuelLevelPercent"), VolvoTelemetry.ReadingUnitKind.None);
        }
        AddNumber(values, missing, answered, reasons, SpeedKey, "speed",
            WrappedNumber(statusPayload, "speed"), VolvoTelemetry.ReadingUnitKind.Speed);

        var systemChargingToken = WrappedString(energyPayload, "chargingSystemStatus");
        var chargingToken = systemChargingToken ?? WrappedString(energyPayload, "chargingStatus");
        var chargingState = VolvoChargingState.FromRaw(chargingToken);
        var sharedState = DomainChargingStateMapping.FromRaw(chargingToken);
        if (!requestFailed && features is not null)
        {
            if (sharedState != DomainChargingState.Unknown)
            {
                values[VehicleReadouts.ChargingStateKey] = (int)sharedState;
                values[TraySignals.ChargingKey] = sharedState.IsActivelyCharging() ? 1d : 0d;
                values[NowTelemetry.ChargingReportedAt] = WrappedTime(energyPayload,
                    systemChargingToken is null ? "chargingStatus" : "chargingSystemStatus");
                values[NowTelemetry.ChargingPowerReportedAt] = WrappedTime(energyPayload, "chargingPower");
            }

            AddNowReadings(values, energyPayload, statusPayload);
            var locationAllowed = LocationGranted(scope.AccountId);
            List<string> endpoints = rateLimited
                ? [] : NowStatusEndpoints(features, values[FuelLevelKey] is not null, locationAllowed).ToList();
            // Premium VOC subscription is meaningful only for PHEV Classic. The request is
            // skipped for BEVs, where Volvo documents the flag as inapplicable.
            if (!rateLimited && scope.Vin is { } subscriptionVin
                && powertrains.GetValueOrDefault(subscriptionVin) == VolvoDrivetrainKind.Phev)
            {
                endpoints.Add("voc-subscription");
            }

            var pending = new List<string>();
            foreach (var endpoint in endpoints)
            {
                var key = (scope.Vin ?? string.Empty, endpoint);
                if (optionalStandDown.TryGetValue(key, out var until) && clock() < until)
                {
                    continue;
                }

                if (optionalCache.TryGetValue(key, out var cached) && clock() < cached.ExpiresAt)
                {
                    ApplyOptional(endpoint, cached.Payload, values);
                    details = CaptureDetails(endpoint, cached.Payload, details);
                    continue;
                }

                pending.Add(endpoint);
            }

            foreach (var batch in pending.Chunk(4))
            {
                var results = await Task.WhenAll(batch.Select(async endpoint =>
                {
                    var path = endpoint == "voc-subscription"
                        ? SubscriptionPath : NowStatusPrefix + endpoint;
                    return (endpoint, await SendAsync(path, scope, cancellationToken).ConfigureAwait(false));
                })).ConfigureAwait(false);
                foreach (var (endpoint, response) in results)
                {
                    var key = (scope.Vin ?? string.Empty, endpoint);
                    if (response.StatusCode == 429)
                    {
                        rateLimited = true;
                        retryAfter = response.RetryAfter;
                        errorCode = response.ErrorCode ?? "rate_limited";
                        break;
                    }

                    if (!IsSuccess(response))
                    {
                        // Authentication and throttling are session-level and handled above; every
                        // other refusal is scoped to this optional endpoint.
                        if (response.StatusCode != 401)
                        {
                            optionalStandDown[key] = clock() + OptionalStandDownDuration(response.StatusCode);
                        }

                        continue;
                    }

                    using var detail = TryParse(response.JsonBody);
                    if (detail is null)
                    {
                        optionalStandDown[key] = clock() + TimeSpan.FromMinutes(5);
                        continue;
                    }

                    var payload = Payload(detail.RootElement).Clone();
                    optionalStandDown.TryRemove(key, out _);
                    if (OptionalEndpointTtl(endpoint) is { } ttl)
                    {
                        optionalCache[key] = new OptionalEndpointEntry(clock() + ttl, payload);
                    }

                    ApplyOptional(endpoint, payload, values);
                    details = CaptureDetails(endpoint, payload, details);
                }

                if (rateLimited)
                {
                    break;
                }
            }
        }

        if (scope.Vin is { Length: > 0 } vin)
        {
            // A diagnostics answer that no longer names a workshop clears the earlier value
            // instead of leaving it to look current.
            if (details is { HasWorkshop: true })
            {
                vehicleDetails[vin] = details;
            }
            else if (details is not null)
            {
                vehicleDetails.TryRemove(vin, out _);
            }
        }

        var (availability, availabilityReason) = DecodeAvailability(statusPayload);
        var completeness = requestFailed || (availability is null && values.Values.All(value => value is null))
            ? VolvoTelemetryCompleteness.Unavailable
            : rateLimited ? VolvoTelemetryCompleteness.Partial
                : VolvoTelemetry.AssessCompleteness(false, false, [.. answered]);
        // The availability answer rides the same numeric snapshot Polestar uses, so the Now
        // exceptions card, the scheduler cadence and the Car connectivity row can all read it.
        // It is added only after completeness, whose all-null test must not see it.
        if (availability is { } available)
        {
            values[NowTelemetry.VehicleAvailable] = available ? 1d : 0d;
        }

        if (WrappedTime(statusPayload, NowTelemetry.AvailabilityStatusField) is { } availabilityAt)
        {
            values[NowTelemetry.AvailabilityReportedAt] = availabilityAt;
        }

        if (availabilityReason is not null)
        {
            reasons[NowTelemetry.AvailabilityStatusField] = availabilityReason;
        }

        var snapshot = new ReadingSnapshot(clock(), values, missing)
        {
            Acquisition = completeness switch
            {
                VolvoTelemetryCompleteness.Unavailable => ReadingAcquisition.Unavailable,
                VolvoTelemetryCompleteness.Partial => ReadingAcquisition.Degraded,
                _ => ReadingAcquisition.Normal
            },
            Reasons = reasons
        };
        return new VolvoTelemetryRead(
            completeness, snapshot, chargingState, availability,
            retryAfter, errorCode)
        {
            Details = details,
            AvailabilityReason = availabilityReason
        };
    }

    /// <summary>Diagnostics' two workshop strings, decoded from the same payload that feeds the
    /// numeric service readings. Volvo serialises some absent values as "null"; those stay absent.</summary>
    private static VolvoVehicleDetails? CaptureDetails(
        string endpoint, JsonElement payload, VolvoVehicleDetails? current)
    {
        if (endpoint != "diagnostics")
        {
            return current;
        }

        var name = Meaningful(WrappedString(payload, "workshopName"));
        var id = Meaningful(WrappedString(payload, "workshopId"));
        return new VolvoVehicleDetails(name, id);
    }

    private static string? Meaningful(string? value) =>
        value?.Trim() is { Length: > 0 } trimmed
        && !string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(trimmed, "undefined", StringComparison.OrdinalIgnoreCase)
            ? trimmed : null;

    private static IEnumerable<string> NowStatusEndpoints(
        IReadOnlySet<string> features, bool hasFuel, bool locationAllowed)
    {
        bool Enabled(AppFeature feature) => features.Contains(AppFeatures.Id(feature));
        if (Enabled(AppFeature.ExteriorStatus) || Enabled(AppFeature.RemoteLocks))
        {
            yield return "doors";
        }

        if (Enabled(AppFeature.ExteriorStatus) || Enabled(AppFeature.RemoteWindows))
        {
            yield return "windows";
        }

        if (Enabled(AppFeature.TyreAndWarnings))
        {
            yield return "tyres";
        }

        if (Enabled(AppFeature.VehicleHealth) || Enabled(AppFeature.TyreAndWarnings))
        {
            yield return "diagnostics";
            yield return "warnings";
            yield return "brakes";
            yield return "engine-diagnostics";
        }

        if (Enabled(AppFeature.TripMeters) || Enabled(AppFeature.VehicleHealth)
            || Enabled(AppFeature.BatteryDiagnostics))
        {
            yield return "statistics";
        }

        if (Enabled(AppFeature.ChargingDetails) || Enabled(AppFeature.RemoteCharging)
            || Enabled(AppFeature.BatteryDiagnostics))
        {
            yield return "energy-capabilities";
        }

        if (hasFuel)
        {
            yield return "engine-status";
        }

        // A session without `location:read` gets a hard 403; asking only when the grant is
        // known to carry it keeps that refusal off the wire. No recorded scopes still reads.
        if (locationAllowed && Enabled(AppFeature.VehicleLocation))
        {
            yield return "location";
        }
    }

    private bool LocationGranted(string accountId)
    {
        lock (gate)
        {
            if (readScopes.TryGetValue(accountId, out var scopes))
            {
                return scopes.Contains("location:read");
            }
        }

        var record = scopeStore.Read(accountId);
        return record is null || record.HasGranted("location:read");
    }

    /// <summary>The recorded read scopes, grant time and tier. A relaunch reads the durable
    /// record; a process that signed in but has not written yet still answers from memory.</summary>
    public VolvoScopeRecord? ScopeRecord(string accountId)
    {
        accountId = CanonicalAccount(accountId);
        lock (gate)
        {
            if (readScopeRecords.TryGetValue(accountId, out var record))
            {
                return record;
            }
        }

        return scopeStore.Read(accountId);
    }

    /// <summary>The macOS optional-telemetry cadence: operational state fast, multi-day
    /// diagnostics and static capability lists slow.</summary>
    private static TimeSpan? OptionalEndpointTtl(string endpoint) => endpoint switch
    {
        "statistics" or "brakes" or "location" => TimeSpan.FromMinutes(15),
        "tyres" or "diagnostics" or "warnings" or "engine-diagnostics" => TimeSpan.FromMinutes(5),
        "energy-capabilities" or "voc-subscription" => TimeSpan.FromHours(1),
        _ => null
    };

    /// <summary>A restricted, removed or unexposed resource stays settled for an hour; a
    /// transient failure is retried after five minutes.</summary>
    private static TimeSpan OptionalStandDownDuration(int statusCode) =>
        statusCode is 403 or 404 or 410 ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(5);

    private static void ApplyOptional(
        string endpoint, JsonElement payload, Dictionary<string, double?> values)
    {
        switch (endpoint)
        {
            case "location":
                AddNowLocation(values, payload);
                break;
            case "statistics":
                AddNowStatistics(values, payload);
                break;
            case "brakes":
                AddNowBrakes(values, payload);
                break;
            case "warnings":
                AddNowWarnings(values, payload);
                break;
            case "energy-capabilities":
                AddEnergyCapabilities(values, payload);
                break;
            case "voc-subscription":
                if (DecodePremiumSubscription(payload) is { } subscribed)
                {
                    values[PremiumSubscriptionKey] = subscribed ? 1d : 0d;
                }
                break;
            default:
                AddNowReadings(values, default, payload);
                break;
        }
    }

    /// <summary>
    /// The premium flag from a voc-subscription payload. The flat
    /// <c>hasPremiumSubscription</c> at the root or under a <c>data</c> object wins when
    /// present (the shape Windows has always read); the nested <c>vocSubscription</c> object
    /// macOS decodes is the fallback, at the root or under <c>data</c>. Absent everywhere
    /// stays unknown.
    /// </summary>
    private static bool? DecodePremiumSubscription(JsonElement payload)
    {
        var unwrapped = Payload(payload);
        return Bool(Property(payload, "hasPremiumSubscription"))
            ?? Bool(Property(unwrapped, "hasPremiumSubscription"))
            ?? NestedPremium(payload)
            ?? NestedPremium(unwrapped);
    }

    private static bool? NestedPremium(JsonElement parent) =>
        Nested(parent, "vocSubscription") is { } subscription
            ? Bool(subscription, "hasPremiumSubscription")
            : null;

    private static void AddNowStatistics(Dictionary<string, double?> values, JsonElement stats)
    {
        void Add(string key, string field, VolvoTelemetry.ReadingUnitKind kind)
        {
            var reading = WrappedNumber(stats, field);
            var number = VolvoTelemetry.ReadNumber(reading.Value, reading.Status, reading.Unit, kind);
            if (number is { } value)
            {
                values[key] = value;
            }
        }

        void AddConsumption(string key, string field)
        {
            var reading = WrappedNumber(stats, field);
            if (VolvoTelemetry.ConsumptionKwhPer100Km(reading.Value, reading.Unit) is { } value)
            {
                values[key] = value;
            }
        }

        Add("tripMeterManualKm", "tripMeterManual", VolvoTelemetry.ReadingUnitKind.Length);
        Add("tripMeterAutomaticKm", "tripMeterAutomatic", VolvoTelemetry.ReadingUnitKind.Length);
        if (values.GetValueOrDefault(ElectricRangeKey) is null)
        {
            Add(ElectricRangeKey, "distanceToEmptyBattery", VolvoTelemetry.ReadingUnitKind.Length);
        }

        if (values.GetValueOrDefault(NowTelemetry.FuelRange) is null)
        {
            Add(NowTelemetry.FuelRange, "distanceToEmptyTank", VolvoTelemetry.ReadingUnitKind.Length);
        }

        AddConsumption("averageEnergyConsumptionKwhPer100Km", "averageEnergyConsumption");
        AddConsumption("averageEnergyConsumptionAutomaticKwhPer100Km", "averageEnergyConsumptionAutomatic");
        AddConsumption("averageEnergyConsumptionSinceChargeKwhPer100Km", "averageEnergyConsumptionSinceCharge");
        Add("averageFuelConsumptionLPer100Km", "averageFuelConsumption", VolvoTelemetry.ReadingUnitKind.None);
        Add("averageFuelConsumptionAutomaticLPer100Km", "averageFuelConsumptionAutomatic",
            VolvoTelemetry.ReadingUnitKind.None);
        Add("averageSpeedKmh", "averageSpeed", VolvoTelemetry.ReadingUnitKind.Speed);
        Add("averageSpeedAutomaticKmh", "averageSpeedAutomatic", VolvoTelemetry.ReadingUnitKind.Speed);
        Add("electricDistanceKm", "electricDistance", VolvoTelemetry.ReadingUnitKind.Length);
        Add("fuelDistanceKm", "fuelDistance", VolvoTelemetry.ReadingUnitKind.Length);
        var regenerated = WrappedNumber(stats, "regeneratedEnergy");
        if (VolvoTelemetry.ReadNumber(regenerated.Value, regenerated.Status, regenerated.Unit,
                VolvoTelemetry.ReadingUnitKind.None) is { } energy)
        {
            values["regeneratedEnergyKwh"] =
                VolvoTelemetry.Meaningful(regenerated.Unit)?.ToLowerInvariant() is "wh" or "watt-hour" or "watt-hours"
                    ? energy / 1000 : energy;
        }
    }

    private static void AddNowBrakes(Dictionary<string, double?> values, JsonElement brakes)
    {
        AddWarningKey(values, "brakeFluidWarning", WrappedString(brakes, "brakeFluidLevelWarning"));
        AddBrakePad(values, "frontBrakePadStatus", WrappedString(brakes, "frontBrakePadStatus"));
        AddBrakePad(values, "rearBrakePadStatus", WrappedString(brakes, "rearBrakePadStatus"));
        var parking = WrappedString(brakes, "parkingBrakeStatus")?.Trim().ToUpperInvariant();
        var engaged = parking switch
        {
            "ENGAGED" or "APPLIED" or "ON" => 1d,
            "DISENGAGED" or "RELEASED" or "OFF" => 0d,
            _ => (double?)null
        };
        if (engaged is { } value)
        {
            values["parkingBrakeEngaged"] = value;
        }
    }

    private static void AddBrakePad(Dictionary<string, double?> values, string key, string? token)
    {
        var code = token?.Trim().ToUpperInvariant() switch
        {
            "OK" or "NORMAL" or "NO_WARNING" => 0d,
            "LOW" => 1d,
            _ => (double?)null
        };
        if (code is { } value)
        {
            values[key] = value;
        }
    }

    private static void AddNowWarnings(Dictionary<string, double?> values, JsonElement warnings)
    {
        (string Key, string Field)[] fields =
        [
            ("brakeLightCenterWarning", "brakeLightCenterWarning"),
            ("brakeLightLeftWarning", "brakeLightLeftWarning"),
            ("brakeLightRightWarning", "brakeLightRightWarning"),
            ("fogLightFrontWarning", "fogLightFrontWarning"),
            ("fogLightRearWarning", "fogLightRearWarning"),
            ("positionLightFrontLeftWarning", "positionLightFrontLeftWarning"),
            ("positionLightFrontRightWarning", "positionLightFrontRightWarning"),
            ("positionLightRearLeftWarning", "positionLightRearLeftWarning"),
            ("positionLightRearRightWarning", "positionLightRearRightWarning"),
            ("highBeamLeftWarning", "highBeamLeftWarning"),
            ("highBeamRightWarning", "highBeamRightWarning"),
            ("lowBeamLeftWarning", "lowBeamLeftWarning"),
            ("lowBeamRightWarning", "lowBeamRightWarning"),
            ("daytimeRunningLightLeftWarning", "daytimeRunningLightLeftWarning"),
            ("daytimeRunningLightRightWarning", "daytimeRunningLightRightWarning"),
            ("turnIndicationFrontLeftWarning", "turnIndicationFrontLeftWarning"),
            ("turnIndicationFrontRightWarning", "turnIndicationFrontRightWarning"),
            ("turnIndicationRearLeftWarning", "turnIndicationRearLeftWarning"),
            ("turnIndicationRearRightWarning", "turnIndicationRearRightWarning"),
            ("registrationPlateLightWarning", "registrationPlateLightWarning"),
            ("sideMarkLightsWarning", "sideMarkLightsWarning"),
            ("hazardLightsWarning", "hazardLightsWarning"),
            ("reverseLightsWarning", "reverseLightsWarning")
        ];
        var reported = false;
        var active = false;
        foreach (var (key, field) in fields)
        {
            var token = WrappedString(warnings, field);
            if (WarningFlag(token) is not { } flag)
            {
                continue;
            }

            reported = true;
            values[key] = flag;
            active |= flag > 0;
        }

        if (reported)
        {
            values["exteriorLightWarning"] = active ? 1d : 0d;
        }
    }

    private static void AddEnergyCapabilities(Dictionary<string, double?> values, JsonElement payload)
    {
        var source = Property(payload, "getEnergyState") is { ValueKind: JsonValueKind.Object } nested
            ? nested : payload;
        string[] keys =
        [
            "batteryChargeLevel", "electricRange", "chargerConnectionStatus", "chargingSystemStatus",
            "chargingStatus", "chargingType", "chargerPowerStatus", "chargingPower",
            "estimatedChargingTimeToTargetBatteryChargeLevel", "chargingCurrentLimit",
            "targetBatteryChargeLevel", "targetBatteryLevel"
        ];
        foreach (var key in keys)
        {
            var element = Property(source, key);
            if (element is null)
            {
                continue;
            }

            var supported = element is { ValueKind: JsonValueKind.Object } wrapped
                ? Bool(wrapped, "isSupported") : Bool(element.Value);
            if (supported is { } value)
            {
                values["energyCapability." + key] = value ? 1d : 0d;
            }
        }
    }

    private static void AddWarningKey(Dictionary<string, double?> values, string key, string? token)
    {
        if (WarningFlag(token) is { } flag)
        {
            values[key] = flag;
        }
    }

    private static double? WarningFlag(string? token) => token?.Trim().ToUpperInvariant() switch
    {
        null or "" => null,
        "NO_WARNING" or "NONE" or "NORMAL" or "OK" => 0d,
        "UNSPECIFIED" => null,
        _ => 1d
    };

    private static void AddNowLocation(Dictionary<string, double?> values, JsonElement payload)
    {
        if (Property(payload, "geometry") is { } geometry
            && Property(geometry, "coordinates") is { ValueKind: JsonValueKind.Array } coordinates
            && coordinates.GetArrayLength() >= 2
            && FiniteNumber(coordinates[0]) is >= -180 and <= 180 and { } longitude
            && FiniteNumber(coordinates[1]) is >= -90 and <= 90 and { } latitude)
        {
            values["latitude"] = latitude;
            values["longitude"] = longitude;

            // Volvo writes 0 in the third coordinate when it has no altitude to report.
            var altitude = coordinates.GetArrayLength() >= 3 ? FiniteNumber(coordinates[2]) : null;
            if (altitude is { } meters && meters != 0)
            {
                values[CarTelemetry.AltitudeKey] = meters;
            }
        }

        if (Property(payload, "properties") is { } properties
            && HeadingOf(properties) is { } heading)
        {
            values[CarTelemetry.HeadingKey] = heading;
        }

        // The location read carries its own speed beside geometry; it is fresher than the
        // status reading and uses the same unit convention.
        var speed = WrappedNumber(payload, "speed");
        if (VolvoTelemetry.ReadNumber(speed.Value, speed.Status, speed.Unit,
                VolvoTelemetry.ReadingUnitKind.Speed) is { } speedKmh)
        {
            values[CarTelemetry.SpeedKey] = speedKmh;
        }
    }

    /// <summary>The location heading is a string in the captured payload and a number in some
    /// fixtures; both are degrees from true north.</summary>
    private static double? HeadingOf(JsonElement properties)
    {
        var wrapped = WrappedNumber(properties, "heading");
        if (wrapped.Value is { } numeric)
        {
            return numeric;
        }

        var text = WrappedString(properties, "heading");
        return double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed) ? parsed : null;
    }

    private static void AddNowReadings(Dictionary<string, double?> values, JsonElement energy, JsonElement status)
    {
        void Add(string key, double? value)
        {
            if (value is { } reading && double.IsFinite(reading))
            {
                values[key] = reading;
            }
        }

        var connector = WrappedString(energy, "chargerConnectionStatus")?.ToUpperInvariant();
        var connection = connector switch
        {
            "CONNECTED" or "PLUGGED_IN" or "CONNECTION_STATUS_CONNECTED" or "CHARGER_CONNECTION_STATUS_CONNECTED"
                => DomainChargerConnection.Connected,
            "DISCONNECTED" or "NOT_CONNECTED" or "UNPLUGGED"
                or "CONNECTION_STATUS_DISCONNECTED" or "CHARGER_CONNECTION_STATUS_DISCONNECTED"
                => DomainChargerConnection.Disconnected,
            "FAULT" or "ERROR" or "CONNECTION_ERROR" or "CHARGER_CONNECTION_STATUS_FAULT" => DomainChargerConnection.Fault,
            _ => DomainChargerConnection.Unknown
        };
        if (connection != DomainChargerConnection.Unknown)
        {
            Add(NowTelemetry.ChargerConnection, (int)connection);
            Add(TraySignals.PluggedInKey, connection == DomainChargerConnection.Connected ? 1d : 0d);
        }

        Add(NowTelemetry.ChargingCurrent, WrappedNumber(energy, "chargingCurrent").Value);
        Add(NowTelemetry.ChargingVoltage, WrappedNumber(energy, "chargingVoltage").Value);
        var distance = WrappedNumber(status, "distanceToEmpty");
        if (distance.Value is null)
        {
            distance = WrappedNumber(status, "distanceToEmptyTank");
        }

        Add(NowTelemetry.FuelRange, VolvoTelemetry.ReadNumber(
            distance.Value, distance.Status, distance.Unit, VolvoTelemetry.ReadingUnitKind.Length));

        Add(NowTelemetry.EngineRunning, WrappedString(status, "engineStatus")?.ToUpperInvariant() switch
        {
            "RUNNING" => 1d,
            "STOPPED" => 0d,
            _ => null
        });
        Add(NowTelemetry.Locked, WrappedString(status, "centralLock")?.ToUpperInvariant() switch
        {
            "LOCKED" => 1d,
            "UNLOCKED" => 0d,
            _ => null
        });
        Add("reportedAtUnixSeconds", WrappedTime(energy, "batteryChargeLevel"));
        Add("fuelReportedAtUnixSeconds", WrappedTime(status, "fuelLevelPercent"));
        Add("locksReportedAtUnixSeconds", WrappedTime(status, "centralLock"));
        Add("openingsReportedAtUnixSeconds", NowTelemetry.Openings.Select(key => WrappedTime(status, key)).Max());
        Add("healthReportedAtUnixSeconds", WrappedTime(status, "serviceWarning")
            ?? NowTelemetry.Wheels.Select(key => WrappedTime(status, key)).Max());

        foreach (var panel in NowTelemetry.Openings)
        {
            var opening = WrappedString(status, panel)?.ToUpperInvariant() switch
            {
                "OPEN" => (int)DomainOpeningState.Open,
                "CLOSED" => (int)DomainOpeningState.Closed,
                "AJAR" => (int)DomainOpeningState.Ajar,
                _ => (int?)null
            };
            if (opening is not null)
            {
                Add(panel, opening);
                values[NowTelemetry.OpeningReportedAt(panel)] = WrappedTime(status, panel);
            }
        }

        foreach (var wheel in NowTelemetry.Wheels)
        {
            Add(NowTelemetry.TyreWarning(wheel), WrappedString(status, wheel)?.ToUpperInvariant() switch
            {
                string token when token.Contains("NO_WARNING", StringComparison.Ordinal) => (int)NowTyreWarning.None,
                string token when token.Contains("SENSOR", StringComparison.Ordinal)
                    || token.Contains("FAULT", StringComparison.Ordinal) => (int)NowTyreWarning.SensorFault,
                string token when token.Contains("VERY_LOW", StringComparison.Ordinal) => (int)NowTyreWarning.VeryLow,
                string token when token.Contains("LOW", StringComparison.Ordinal) => (int)NowTyreWarning.Low,
                string token when token.Contains("HIGH", StringComparison.Ordinal) => (int)NowTyreWarning.High,
                _ => null
            });
        }

        foreach (var (key, field) in new[]
        {
            ("serviceWarning", "serviceWarning"), ("brakeFluidWarning", "brakeFluidLevelWarning"),
            ("coolantWarning", "engineCoolantLevelWarning"), ("oilWarning", "oilLevelWarning"),
            ("washerFluidWarning", "washerFluidLevelWarning"), ("lowVoltageBatteryWarning", "batteryChargeLevelWarning")
        })
        {
            Add(key, WrappedString(status, field)?.ToUpperInvariant() switch
            {
                "NO_WARNING" or "NONE" or "NORMAL" => 0d,
                "WARNING" or "LOW" or "TOO_LOW" or "VERY_LOW" or "HIGH" or "CRITICAL" or "SERVICE_REQUIRED"
                    or "MAINTENANCE_REQUIRED" or "MAINTENANCE_OVERDUE" => 1d,
                _ => null
            });
        }

        var serviceDistance = WrappedNumber(status, "distanceToService");
        Add("distanceToServiceKm", VolvoTelemetry.ReadNumber(
            serviceDistance.Value, serviceDistance.Status, serviceDistance.Unit, VolvoTelemetry.ReadingUnitKind.Length));
        var timeToService = WrappedNumber(status, "timeToService");
        if (VolvoTelemetry.ReadNumber(timeToService.Value, timeToService.Status, timeToService.Unit,
                VolvoTelemetry.ReadingUnitKind.None) is { } serviceTime)
        {
            // Volvo may report a service interval in days or months.
            Add("daysToService", VolvoTelemetry.Meaningful(timeToService.Unit)?.ToLowerInvariant() is
                "month" or "months" ? serviceTime * 30 : serviceTime);
        }

        var engineHours = WrappedNumber(status, "engineHoursToService");
        Add("engineHoursToService", VolvoTelemetry.ReadNumber(engineHours.Value, engineHours.Status));
    }

    private static double? WrappedTime(JsonElement parent, string key)
    {
        var stamp = Property(parent, key) is { ValueKind: JsonValueKind.Object } wrapped
            ? ReadString(wrapped, "timestamp") ?? ReadString(wrapped, "updatedAt") : null;
        return DateTimeOffset.TryParse(stamp, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var instant)
            ? instant.ToUnixTimeSeconds() : null;
    }

    /// <summary>
    /// Captures the account's refresh tokens, clears the in-memory session and purges every
    /// stored grant, then fires a bounded background revocation (Volvo ID clients only) with
    /// the captured token strings. Sign-out never waits on the network, and the returned
    /// count is the purge's alone; if the app exits before the background work finishes, the
    /// tokens simply stay unrevoked, as on macOS.
    /// </summary>
    public int SignOut(string accountId)
    {
        accountId = CanonicalAccount(accountId);
        List<string> refreshTokens;
        int removed;
        lock (gate)
        {
            epoch++;
            // Capture the tokens to revoke before the session is cleared. The epoch bump
            // stops a grant already in flight from landing a replacement token afterwards.
            refreshTokens = RevocationTokens(accountId);
            tokens.CancelInFlightGrant();
            tokens.Reset();
            tokenOwner = null;
            unstored.Remove(accountId);
            unstoredCommandGrants.Remove(accountId);
            readScopes.Remove(accountId);
            readScopeRecords.Remove(accountId);
            optionalCache.Clear();
            optionalStandDown.Clear();
            vehicleDetails.Clear();
            commandLists.Clear();
            powertrains.Clear();
            scopeStore.Remove(accountId);
            authority.Invalidate(options.ProviderName, accountId);
            foreach (var state in pendingFlows.Where(pair => pair.Value.AccountId == accountId)
                         .Select(pair => pair.Key).ToArray())
            {
                pendingFlows.Remove(state);
            }
        }

        lock (gate)
        {
            // A sign-in begun while the session was being cleared must not resurrect a
            // stored grant after the purge; the background revocation below only ever
            // touches the token strings captured above, never the credential store.
            epoch++;
            removed = credentials.DeleteAccount(options.ProviderName, accountId);
        }

        RevokeBestEffortInBackground(refreshTokens);
        return removed;
    }

    private bool IsVolvoIdClient =>
        options.ClientId.Trim().StartsWith("vid-", StringComparison.Ordinal);

    /// <summary>
    /// The refresh tokens sign-out should revoke, read grant first. Empty for legacy clients,
    /// which have no documented revocation endpoint (the macOS condition). Windows splits its
    /// grants where macOS keeps one session token, so both stored tokens are revoked.
    /// Caller holds <see cref="gate"/>.
    /// </summary>
    private List<string> RevocationTokens(string accountId)
    {
        var captured = new List<string>(2);
        if (!IsVolvoIdClient)
        {
            return captured;
        }

        // An unstored read token is newer than its slot copy: the store refused the rotation.
        var read = unstored.GetValueOrDefault(accountId)
            ?? StoredRefreshToken(new CredentialScope(options.ProviderName, accountId, CredentialGrant.Read));
        if (!string.IsNullOrWhiteSpace(read))
        {
            captured.Add(read);
        }

        var writeRaw = credentials.Read(
            new CredentialScope(options.ProviderName, accountId, CredentialGrant.Write));
        string? write = null;
        if (!string.IsNullOrWhiteSpace(writeRaw))
        {
            try { write = JsonSerializer.Deserialize<VolvoCommandGrant>(writeRaw)?.RefreshToken; }
            catch (JsonException)
            {
                // A corrupt write grant has no token to revoke. Only the type is logged: the
                // stored text is a credential and never reaches a log.
                System.Diagnostics.Debug.WriteLine("Volvo: write grant unreadable during revocation (JsonException)");
            }
        }

        if (!string.IsNullOrWhiteSpace(write))
        {
            captured.Add(write);
        }

        return captured;
    }

    /// <summary>
    /// Sends one revocation per captured token off the caller's thread, each independent and
    /// bounded by <see cref="RevocationTimeout"/> in total. Sign-out does not wait on it.
    /// Failures are reported stage-only (HTTP status or exception type, never a token value).
    /// </summary>
    private void RevokeBestEffortInBackground(IReadOnlyList<string> refreshTokens)
    {
        if (refreshTokens.Count == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(RevocationTimeout);
                await RevokeStoredTokensAsync(refreshTokens, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                ReportRevokeFailure(new InvalidOperationException(
                    $"Volvo token revocation failed ({exception.GetType().Name})."));
            }
        });
    }

    private async Task RevokeStoredTokensAsync(
        IReadOnlyList<string> refreshTokens, CancellationToken cancellationToken)
    {
        foreach (var refreshToken in refreshTokens)
        {
            try
            {
                var body = string.Join('&',
                    $"token={Uri.EscapeDataString(refreshToken)}",
                    "token_type_hint=refresh_token");
                var response = await SendRawAsync(RevokePath, TokenHeaders(), body, cancellationToken)
                    .ConfigureAwait(false);
                if (!IsSuccess(response))
                {
                    ReportRevokeFailure(new InvalidOperationException(
                        $"Volvo token revocation failed (HTTP {response.StatusCode})."));
                }
            }
            catch (Exception exception)
            {
                // Stage-only reporting: the caught message is never forwarded, so no token
                // value a transport might echo can reach the report callback or a log.
                ReportRevokeFailure(new InvalidOperationException(
                    $"Volvo token revocation failed ({exception.GetType().Name})."));
            }
        }
    }

    private void ReportRevokeFailure(Exception failure)
    {
        try
        {
            report?.Invoke(failure);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Reports a purged dead read grant stage-only. The message carries the parsed
    /// OAuth error <em>code</em> validated against the known dead set, never the body or a
    /// token value; a throwing callback never masks the sign-in-required outcome.</summary>
    private void ReportDeadGrant(string? code)
    {
        try
        {
            report?.Invoke(new InvalidOperationException(
                $"volvo-dead-grant: oauth:{SafeOAuthErrorCode(code)}"));
        }
        catch (Exception)
        {
        }
    }

    private static string SafeOAuthErrorCode(string? code) =>
        code is "invalid_grant" or "expired_token" ? code : "unparseable";

    public bool HasUnstoredGrant(string accountId, CredentialGrant grant)
    {
        accountId = CanonicalAccount(accountId);
        lock (gate)
        {
            return grant switch
            {
                CredentialGrant.Read => unstored.ContainsKey(accountId),
                CredentialGrant.Write => unstoredCommandGrants.Contains(accountId),
                _ => false
            };
        }
    }

    private void Forget(string state)
    {
        lock (gate)
        {
            pendingFlows.Remove(state);
        }
    }

    /// <summary>
    /// The bearer for one account, renewed from its stored grant when due. Null means no session
    /// is on file; the request then goes without a bearer and the server refuses it.
    /// </summary>
    private async Task<string?> AccessTokenAsync(
        string accountId, string? rejectedToken, CancellationToken cancellationToken)
    {
        accountId = CanonicalAccount(accountId);
        var slot = new CredentialScope(options.ProviderName, accountId, CredentialGrant.Read);
        long capturedEpoch;
        lock (gate)
        {
            capturedEpoch = epoch;
            if (tokenOwner is not null && tokenOwner != accountId)
            {
                tokens.CancelInFlightGrant();
                tokens.Reset();
            }

            tokenOwner = accountId;
            var refresh = StoredRefreshToken(slot);
            if (string.IsNullOrEmpty(tokens.AccessToken) && tokens.RefreshToken is null && refresh is not null)
            {
                tokens.PrepareForRestore(refresh);
            }

            if (tokens.RefreshToken is null && refresh is null)
            {
                return tokens.AccessToken;
            }
        }

        try
        {
            await tokens.Refresh(
                rejectedToken is null
                    ? TokenLifecycle.Reason.RenewalWindow
                    : TokenLifecycle.Reason.ServerRefused,
                clock(),
                () => Volatile.Read(ref epoch) == capturedEpoch,
                () => RotateAsync(slot, capturedEpoch, cancellationToken),
                rejectedToken, cancellationToken).ConfigureAwait(false);
        }
        catch (VolvoSignInRequiredException)
        {
            lock (gate)
            {
                if (tokenOwner == accountId)
                {
                    tokens.Reset();
                }
            }

            throw;
        }

        lock (gate)
        {
            return epoch == capturedEpoch && tokenOwner == accountId
                ? tokens.AccessToken
                : throw new OperationCanceledException("The Volvo session changed while renewing a grant.");
        }
    }

    /// <summary>Renews the grant and stores the rotated token before anything uses it.</summary>
    private async Task<TokenLifecycle.Grant> RotateAsync(
        CredentialScope slot, long capturedEpoch, CancellationToken cancellationToken)
    {
        string presented;
        lock (gate)
        {
            presented = unstored.GetValueOrDefault(slot.AccountId)
                ?? StoredRefreshToken(slot) ?? tokens.RefreshToken ?? string.Empty;
        }

        var body = string.Join('&',
            "grant_type=refresh_token",
            $"refresh_token={Uri.EscapeDataString(presented)}",
            $"client_id={Uri.EscapeDataString(options.ClientId)}");
        var response = await SendRawAsync(options.TokenPath, TokenHeaders(), body, cancellationToken)
            .ConfigureAwait(false);
        // Dead grants (invalid_grant / expired_token, the macOS OAuthErrorBody set) purge
        // the stored read grant; other token errors keep it and surface generically below.
        // The match is field-exact on the OAuth `error` member: a dead-grant code mentioned
        // only in a description, or in an unparseable body, never purges the grant.
        var deadGrantCode = IsSuccess(response) ? null : DeadGrantCode(response.JsonBody);
        if (deadGrantCode is not null)
        {
            var purged = false;
            lock (gate)
            {
                if (epoch == capturedEpoch)
                {
                    unstored.Remove(slot.AccountId);
                    credentials.Delete(slot);
                    purged = true;
                }
            }

            if (purged)
            {
                ReportDeadGrant(deadGrantCode);
            }

            throw new VolvoSignInRequiredException();
        }

        var grant = ReadTokenResponse(response);
        lock (gate)
        {
            if (epoch == capturedEpoch && grant.RefreshToken is { Length: > 0 } rotated)
            {
                try
                {
                    credentials.Write(slot, rotated);
                    unstored.Remove(slot.AccountId);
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

                    unstored[slot.AccountId] = rotated;
                }
            }
        }

        return new TokenLifecycle.Grant(grant.AccessToken, grant.RefreshToken, grant.ExpiresIn);
    }

    /// <summary>Earlier builds stored a JSON document in this slot; its refresh token still counts.</summary>
    private string? StoredRefreshToken(CredentialScope slot)
    {
        var stored = credentials.Read(slot);
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        return VolvoStoredGrant.TryParse(stored, out var legacy) ? legacy.RefreshToken : stored;
    }

    private static Dictionary<string, string> TokenHeaders() =>
        new() { ["content-type"] = "application/x-www-form-urlencoded" };

    private async Task<TokenGrant> ExchangeCodeAsync(
        string accountId, string code, string? verifier, string redirectUri, CancellationToken cancellationToken)
    {
        var body = string.Join('&',
            "grant_type=authorization_code",
            $"code={Uri.EscapeDataString(code)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            $"code_verifier={Uri.EscapeDataString(verifier ?? string.Empty)}",
            $"client_id={Uri.EscapeDataString(options.ClientId)}");
        var response = await SendRawAsync(options.TokenPath, TokenHeaders(), body, cancellationToken)
            .ConfigureAwait(false);
        if (!IsSuccess(response))
        {
            if (response.ErrorCode?.Contains("invalid_scope", StringComparison.OrdinalIgnoreCase) == true
                || response.JsonBody?.Contains("invalid_scope", StringComparison.OrdinalIgnoreCase) == true)
            {
                throw new VolvoInvalidScopeException();
            }

        }

        return ReadTokenResponse(response);
    }

    private async Task<string> ReadSubjectAsync(string accessToken, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string> { ["authorization"] = "Bearer " + accessToken };
        var response = await SendRawAsync("/oauth/userinfo", headers, null, cancellationToken).ConfigureAwait(false);
        if (!IsSuccess(response)) throw new InvalidOperationException("Volvo identity could not be verified.");
        using var document = TryParse(response.JsonBody);
        var subject = document is null ? null : MeaningfulString(document.RootElement, "sub");
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 512)
            throw new InvalidOperationException("Volvo identity could not be verified.");
        return CanonicalSubject(subject);
    }

    internal async Task<string?> CommandAccessTokenAsync(
        string accountId, string requiredScope, CancellationToken cancellationToken)
    {
        accountId = CanonicalAccount(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requiredScope);
        await commandTokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var slot = new CredentialScope(options.ProviderName, accountId, CredentialGrant.Write);
            VolvoCommandGrant? stored;
            string? original;
            long capturedEpoch;
            lock (gate)
            {
                capturedEpoch = epoch;
                if (unstoredCommandGrants.Contains(accountId))
                {
                    throw new VolvoCredentialPreparationException(
                        "The Volvo command grant must be authorized again.");
                }

                original = credentials.Read(slot);
                try { stored = original is null ? null : JsonSerializer.Deserialize<VolvoCommandGrant>(original); }
                catch (JsonException) { return null; }
                var subject = credentials.Read(new CredentialScope(options.ProviderName, accountId, CredentialGrant.Identity));
                if (stored is null || string.IsNullOrWhiteSpace(stored.RefreshToken)
                    || stored.Scopes is null || !stored.Scopes.Contains(requiredScope, StringComparer.Ordinal)
                    || !IdentityMatches(stored.Subject, subject)) return null;
            }

            var body = string.Join('&', "grant_type=refresh_token",
                $"refresh_token={Uri.EscapeDataString(stored.RefreshToken)}",
                $"client_id={Uri.EscapeDataString(options.ClientId)}");
            var response = await SendRawAsync(options.TokenPath, TokenHeaders(), body, cancellationToken).ConfigureAwait(false);
            if (!IsSuccess(response)) return null;
            var refreshed = ReadTokenResponse(response);
            var scopes = refreshed.Scopes.Count == 0 ? stored.Scopes
                : refreshed.Scopes.Where(scope => stored.Scopes.Contains(scope, StringComparer.Ordinal)).ToArray();
            if (!scopes.Contains(requiredScope, StringComparer.Ordinal)) return null;
            var subjectAfter = await ReadSubjectAsync(refreshed.AccessToken, cancellationToken).ConfigureAwait(false);
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (epoch != capturedEpoch || credentials.Read(slot) != original
                    || !IdentityMatches(subjectAfter, stored.Subject)
                    || !IdentityMatches(credentials.Read(new CredentialScope(options.ProviderName, accountId,
                        CredentialGrant.Identity)), stored.Subject)) return null;
                var nextRefresh = refreshed.RefreshToken ?? stored.RefreshToken;
                if (nextRefresh != stored.RefreshToken)
                {
                    try
                    {
                        credentials.Write(slot, JsonSerializer.Serialize(new VolvoCommandGrant(
                            nextRefresh, stored.Subject, scopes)));
                        unstoredCommandGrants.Remove(accountId);
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                        or System.Security.Cryptography.CryptographicException)
                    {
                        _ = exception;
                        // The provider has retired the refresh token that is still on disk.
                        // Mark this process fail-closed, then purge the retired copy so a restart
                        // cannot replay it as if the rotation had never happened.
                        unstoredCommandGrants.Add(accountId);
                        try
                        {
                            credentials.Delete(slot);
                        }
                        catch (Exception deletion) when (deletion is IOException
                            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        {
                            try
                            {
                                report?.Invoke(deletion);
                            }
                            catch (Exception)
                            {
                            }
                        }

                        throw new VolvoCredentialPreparationException(
                            "The rotated Volvo command grant could not be stored.");
                    }
                }

                return refreshed.AccessToken;
            }
        }
        finally { commandTokenGate.Release(); }
    }

    private static TokenGrant ReadTokenResponse(VolvoHttpResponse response)
    {
        if (!IsSuccess(response))
        {
            throw new InvalidOperationException(
                $"Volvo token request failed (HTTP {response.StatusCode}, {response.ErrorCode ?? "no-error-code"}).");
        }

        using var document = TryParse(response.JsonBody);
        if (document is null)
        {
            throw new JsonException("The Volvo token response was not JSON.");
        }

        var payload = Payload(document.RootElement);
        var access = MeaningfulString(payload, "access_token");
        if (access is null)
        {
            throw new JsonException("The Volvo token response carried no access token.");
        }

        var lifetime = FiniteNumber(Property(payload, "expires_in")) ?? 0;
        if (!TokenLifetimePolicy.IsValid(lifetime))
        {
            throw new JsonException("The Volvo token response carried no usable lifetime.");
        }

        return new TokenGrant(
            access, VolvoTelemetry.Meaningful(ReadString(payload, "refresh_token")), lifetime,
            ParseScopes(ReadString(payload, "scope")));
    }

    private static string CanonicalSubject(string value)
    {
        var canonical = value.Trim().Normalize(NormalizationForm.FormC);
        if (canonical.Length is < 1 or > 512 || canonical.Any(char.IsControl))
        {
            throw new InvalidOperationException("Volvo identity could not be verified.");
        }

        return canonical;
    }

    private static bool IdentityMatches(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        try
        {
            return string.Equals(
                CanonicalSubject(left), CanonicalSubject(right), StringComparison.Ordinal);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string CanonicalAccount(string accountId) =>
        new CredentialScope(
            VolvoProviderOptions.DefaultProviderName, accountId, CredentialGrant.Read).AccountId;

    private async Task<JsonElement?> ReadDetailsAsync(
        string vin, VolvoRequestScope scope, CancellationToken cancellationToken)
    {
        var path = $"{VehiclesPath}/{Uri.EscapeDataString(vin)}";
        var response = await SendAsync(path, scope, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!IsSuccess(response))
        {
            return null;
        }

        using var document = TryParse(response.JsonBody);
        return document is null ? null : Payload(document.RootElement).Clone();
    }

    private static VolvoDiscoveredVehicle DecodeVehicle(string vin, JsonElement summary, JsonElement? detail)
    {
        var source = detail ?? summary;
        var descriptions = Nested(source, "descriptions");
        var specifications = Nested(source, "specifications");
        var images = Nested(source, "images");
        var fuel = FirstMeaningful(source, specifications, "fuelType", "fuel");
        var drive = FirstMeaningful(source, specifications, "driveType");
        var model = FirstMeaningful(descriptions, source, "model", "modelName");
        var brand = FirstMeaningful(source, descriptions, "brand", "make", "manufacturer");
        int? year = FirstNumber(source, "modelYear", "year") is { } rawYear && rawYear is >= 1900 and <= 2100
            ? (int)rawYear
            : null;
        var capacity = VolvoTelemetry.ReadNumber(FirstNumber(source, "batteryCapacityKWH"), null);

        var drivetrain = VolvoDrivetrain.Discover(
            new VolvoVehicleDescriptor(fuel, drive, model, year, capacity));
        var capabilities = new Dictionary<string, VolvoCapabilityFlag>(StringComparer.Ordinal);
        foreach (var key in KnownCapabilityKeys)
        {
            capabilities[key] = new VolvoCapabilityFlag(null);
        }

        var capabilitySource = Nested(source, "capabilities") ?? source;
        capabilitySource = Nested(capabilitySource, "getEnergyState") ?? capabilitySource;
        foreach (var key in KnownCapabilityKeys)
        {
            var element = Property(capabilitySource, key);
            if (element is { ValueKind: JsonValueKind.Object } wrapped
                && Bool(wrapped, "isSupported") is { } supported)
            {
                capabilities[key] = new VolvoCapabilityFlag(supported);
            }
            else if (Bool(element) is { } bare)
            {
                capabilities[key] = new VolvoCapabilityFlag(bare);
            }
        }

        var seats = specifications is { } seatSpecs
            && FirstNumber(seatSpecs, "numberOfSeats") is >= 1 and <= 9 and { } seatCount
                ? (int)seatCount : (int?)null;
        var doors = FirstNumber(source, "numberOfDoors") is >= 1 and <= 7 and { } doorCount
            ? (int)doorCount
            : specifications is { } doorSpecs
                && FirstNumber(doorSpecs, "numberOfDoors") is >= 1 and <= 7 and { } specDoorCount
                    ? (int)specDoorCount : (int?)null;
        var grossWeight = specifications is { } weightSpecs
            && FirstNumber(weightSpecs, "grossWeightKg") is > 0 and { } kg && double.IsFinite(kg)
                ? kg : (double?)null;

        return new VolvoDiscoveredVehicle(
            vin, brand, model, year, fuel, drive, capacity, drivetrain, capabilities)
        {
            ExteriorColour = ExteriorColourOf(source),
            EnginePowerKw = specifications is { } specs && FirstNumber(specs, "enginePowerKw") is > 0 and { } power
                && double.IsFinite(power) ? power : null,
            Gearbox = FirstMeaningful(source, specifications, "gearbox"),
            SteeringOrientation = FirstMeaningful(descriptions, null, "steering"),
            Upholstery = Meaningful(FirstMeaningful(descriptions, null, "upholstery")),
            GrossWeightKg = grossWeight,
            NumberOfSeats = seats,
            NumberOfDoors = doors,
            ExteriorImageUrl = FirstMeaningful(images, null, "exteriorImageUrl"),
            InteriorImageUrl = FirstMeaningful(
                images, null, "interiorImageUrl", "internalImageUrl")
        };
    }

    private static string? ExteriorColourOf(JsonElement source)
    {
        var flat = FirstMeaningful(source, null, "externalColour");
        if (flat is not null || Property(source, "externalColours") is not { ValueKind: JsonValueKind.Array } colours)
        {
            return flat;
        }

        foreach (var colour in colours.EnumerateArray())
        {
            var label = colour.ValueKind == JsonValueKind.String
                ? VolvoTelemetry.Meaningful(colour.GetString()) : FirstMeaningful(colour, null, "value", "name");
            if (label is not null) return label;
        }
        return null;
    }

    private static void AddNumber(
        Dictionary<string, double?> values, List<string> missing, List<bool> answered,
        Dictionary<string, string> reasons,
        string key, string field, (double? Value, string? Status, string? Unit, string? Reason) reading,
        VolvoTelemetry.ReadingUnitKind unitKind)
    {
        var usable = VolvoTelemetry.ReadNumber(reading.Value, reading.Status, reading.Unit, unitKind);
        values[key] = usable;
        answered.Add(usable is not null);
        if (usable is null)
        {
            missing.Add(key);
        }

        if (reading.Reason is { } reason)
        {
            reasons[field] = reason;
        }
    }

    private static (double? Value, string? Status, string? Unit, string? Reason) WrappedNumber(
        JsonElement parent, string name)
    {
        var element = Property(parent, name);
        if (element is null)
        {
            return (null, null, null, null);
        }

        if (element is { ValueKind: JsonValueKind.Object } wrapped)
        {
            return (FiniteNumber(Property(wrapped, "value")),
                ReadString(wrapped, "status"), ReadString(wrapped, "unit"),
                UnavailableReasonOf(wrapped));
        }

        return (FiniteNumber(element), null, null, null);
    }

    /// <summary>The reason a wrapped field carries instead of a value, following macOS
    /// <c>VolvoField</c>: an explicit <c>unavailableReason</c> wins, and an error-state field
    /// (a present non-OK <c>status</c>) falls back to its <c>code</c>.</summary>
    private static string? UnavailableReasonOf(JsonElement wrapped)
    {
        if (SanitizedReasonCode(ReadString(wrapped, "unavailableReason")) is { } explicitReason)
        {
            return explicitReason;
        }

        var status = ReadString(wrapped, "status");
        var isErrorState = status is not null
            && !string.Equals(status.Trim(), "OK", StringComparison.OrdinalIgnoreCase);
        return isErrorState ? SanitizedReasonCode(ReadString(wrapped, "code")) : null;
    }

    /// <summary>Reason codes are enum-like tokens. Anything outside that class (free text,
    /// markup, an over-long token) is dropped rather than carried toward a view or a log.</summary>
    private static string? SanitizedReasonCode(string? raw)
    {
        var meaningful = VolvoTelemetry.Meaningful(raw);
        if (meaningful is null || meaningful.Length > 64)
        {
            return null;
        }

        var upper = meaningful.ToUpperInvariant();
        return upper.All(character => character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
            ? upper : null;
    }

    private static string? WrappedString(JsonElement parent, string name)
    {
        var element = Property(parent, name);
        if (element is { ValueKind: JsonValueKind.Object } wrapped)
        {
            return ReadString(wrapped, "value");
        }

        return element is { } scalar ? ReadString(scalar) : null;
    }

    private static (bool? Available, string? Reason) DecodeAvailability(JsonElement parent)
    {
        var element = Property(parent, "availabilityStatus");
        var value = element is { ValueKind: JsonValueKind.Object } wrapped
            ? Property(wrapped, "value")
            : element;
        bool? available;
        if (value is { ValueKind: JsonValueKind.String } text)
        {
            // VolvoCommandAccessibilityDTO sends AVAILABLE/UNAVAILABLE, not a JSON boolean. An
            // unrecognised token stays null rather than being reported as a refusal.
            available = VolvoTelemetry.Meaningful(text.GetString())?.ToUpperInvariant() switch
            {
                "AVAILABLE" => true,
                "UNAVAILABLE" => false,
                _ => null
            };
        }
        else
        {
            available = Bool(value);
        }

        // macOS suppresses the reason on an error-state field: its code describes a failed
        // read, not why the car is unavailable (VolvoCommandAccessibilityDTO.reason).
        string? reason = null;
        if (element is { ValueKind: JsonValueKind.Object } availability)
        {
            var status = ReadString(availability, "status");
            var isErrorState = status is not null
                && !string.Equals(status.Trim(), "OK", StringComparison.OrdinalIgnoreCase);
            if (!isErrorState)
            {
                var code = SanitizedReasonCode(ReadString(availability, "unavailableReason"));
                reason = code is "UNSPECIFIED" ? null : code;
            }
        }

        return (available, reason);
    }

    public Task<VolvoHttpResponse> ReadCommandListAsync(VolvoRequestScope scope, CancellationToken cancellationToken = default) =>
        SendAsync("/command-list", scope, cancellationToken);

    /// <summary>
    /// The car's advertised commands. A fresh list is reused for fifteen minutes; a failed
    /// refresh returns the last known list marked stale instead of turning every control off.
    /// The provider's command budget is ten requests per minute, so this is also quota protection.
    /// </summary>
    public async Task<IReadOnlySet<CommandCase>> DiscoverCommandsAsync(VolvoRequestScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Vin is null) throw new ArgumentException("A selected vehicle is required.", nameof(scope));
        var vin = scope.Vin;
        var cached = commandLists.GetValueOrDefault(vin);
        if (cached is { IsStale: false } && clock() < cached.FetchedAt + CommandListFreshness)
        {
            return cached.Commands;
        }

        VolvoHttpResponse response;
        try
        {
            response = await ReadCommandListAsync(scope, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (cached is not null
            && !cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException)
        {
            commandLists[vin] = cached with { IsStale = true };
            return cached.Commands;
        }

        if (!IsSuccess(response))
        {
            if (cached is not null)
            {
                commandLists[vin] = cached with { IsStale = true };
                return cached.Commands;
            }

            throw new VolvoDiscoveryException(response.StatusCode, "Volvo command discovery failed.");
        }

        var commands = VolvoCommandCapabilities.Decode(response.JsonBody)
            ?? throw new InvalidDataException("The Volvo command list was unreadable.");
        commandLists[vin] = new CommandListCacheEntry(commands, clock(), false);
        return commands;
    }

    /// <summary>True when the last command-list refresh failed and the answers are last-known.</summary>
    public bool CommandListIsStale(string vin) =>
        !string.IsNullOrWhiteSpace(vin)
        && commandLists.GetValueOrDefault(vin) is { IsStale: true };

    public async Task<IReadOnlySet<CommandCase>> DiscoverAuthorizedCommandsAsync(
        VolvoRequestScope scope, CancellationToken cancellationToken = default)
    {
        var grantedScopes = StoredCommandScopes(scope.AccountId);
        var advertised = await DiscoverCommandsAsync(scope, cancellationToken).ConfigureAwait(false);
        // Cabin climate rides on the standard read scope, which every Volvo sign-in carries.
        // A restricted scope still needs its separately approved command grant.
        return advertised.Where(command =>
            command is CommandCase.StartClimate or CommandCase.StopClimate
            || (CommandScope(command) is { } required
                && grantedScopes.Contains(required, StringComparer.Ordinal))).ToHashSet();
    }

    public IReadOnlyList<string> StoredCommandScopes(string accountId)
    {
        accountId = CanonicalAccount(accountId);
        lock (gate)
        {
            if (unstoredCommandGrants.Contains(accountId))
            {
                return [];
            }

            var raw = credentials.Read(new CredentialScope(options.ProviderName, accountId, CredentialGrant.Write));
            var identity = credentials.Read(new CredentialScope(options.ProviderName, accountId, CredentialGrant.Identity));
            VolvoCommandGrant? grant;
            try { grant = raw is null ? null : JsonSerializer.Deserialize<VolvoCommandGrant>(raw); }
            catch (JsonException) { return []; }
            if (grant?.Scopes is null || string.IsNullOrWhiteSpace(identity)
                || !IdentityMatches(grant.Subject, identity)
                || string.IsNullOrWhiteSpace(grant.RefreshToken))
            {
                return [];
            }
            return grant.Scopes.ToArray();
        }
    }

    public async Task<IReadOnlyList<string>> GetCommandAuthorizationScopesAsync(
        string accountId, string vin, CancellationToken cancellationToken)
    {
        accountId = CanonicalAccount(accountId);
        var commands = await DiscoverCommandsAsync(new VolvoRequestScope(accountId, vin), cancellationToken)
            .ConfigureAwait(false);
        return commands.Select(CommandScope).OfType<string>().Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToArray();
    }

    private static string? CommandScope(CommandCase command) => command switch
    {
        CommandCase.Lock or CommandCase.LockReducedGuard => "conve:lock",
        CommandCase.Unlock => "conve:unlock",
        CommandCase.StartClimate or CommandCase.StopClimate => "conve:climatization_start_stop",
        CommandCase.StartEngine or CommandCase.StopEngine => "conve:engine_start_stop",
        CommandCase.HonkAndFlash or CommandCase.HonkHorn or CommandCase.FlashLights => "conve:honk_flash",
        _ => null
    };

    public IProviderCommandSink CreateCommandSink() => new VolvoCommandSink(VolvoCommandSink.KnownEndpoints,
        async (endpoint, scope, parameters, cancellationToken) =>
        {
            var match = VolvoCommandSink.KnownEndpoints.FirstOrDefault(pair => pair.Value == endpoint);
            if (match.Value != endpoint || scope.Provider != options.ProviderName)
                return new ProviderDelivery(false, null, "unsupported");
            var required = CommandScope(match.Key);
            if (required is null) return new ProviderDelivery(false, null, "unsupported");
            var body = "{}";
            if (match.Key == CommandCase.StartEngine)
            {
                if (!parameters.TryGetValue("minutes", out var input)
                    || !int.TryParse(input, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var minutes)
                    || minutes is < 1 or > 15)
                    return new ProviderDelivery(false, null, "invalid_runtime");
                body = JsonSerializer.Serialize(new { runtimeMinutes = minutes });
            }

            var advertised = await DiscoverCommandsAsync(new VolvoRequestScope(scope.AccountId, scope.Vin),
                cancellationToken).ConfigureAwait(false);
            if (!advertised.Contains(match.Key)) return new ProviderDelivery(false, null, "unsupported");
            var requiresWrite = match.Key is not (CommandCase.StartClimate or CommandCase.StopClimate);
            var token = requiresWrite
                ? await CommandAccessTokenAsync(scope.AccountId, required, cancellationToken).ConfigureAwait(false)
                : await AccessTokenAsync(scope.AccountId, null, cancellationToken).ConfigureAwait(false);
            if (token is null)
                return new ProviderDelivery(false, null,
                    requiresWrite ? "write_grant_required" : "read_grant_required");
            long capturedEpoch;
            lock (gate) { capturedEpoch = epoch; }
            await commandSendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (lastCommandTimestamp != 0)
                {
                    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(lastCommandTimestamp);
                    if (elapsed < TimeSpan.FromSeconds(6))
                        await Task.Delay(TimeSpan.FromSeconds(6) - elapsed, cancellationToken).ConfigureAwait(false);
                }
                lock (gate)
                {
                    if (epoch != capturedEpoch || credentials.Read(new CredentialScope(options.ProviderName,
                            scope.AccountId, requiresWrite ? CredentialGrant.Write : CredentialGrant.Read)) is null)
                        return new ProviderDelivery(false, null, "session_changed");
                }
                cancellationToken.ThrowIfCancellationRequested();
                lastCommandTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                var response = await SendRawAsync("/command/" + endpoint.Path,
                    ReadHeaders(new VolvoRequestScope(scope.AccountId, scope.Vin), token), body, cancellationToken)
                    .ConfigureAwait(false);
                if (response.StatusCode is 0 or 408 or >= 500)
                    throw new CommandOutcomeUnknownException("Volvo did not confirm whether the vehicle acted.");
                if (!IsSuccess(response))
                {
                    // Volvo's 422 says it understood the request and declined it for this vehicle
                    // or state. Its own detail is the useful answer; "rejected" would send the
                    // reader looking for a setting that cannot fix it.
                    var detail = CommandErrorDetail(response.JsonBody);
                    return new ProviderDelivery(false, null,
                        detail is null ? "rejected" : "rejected: " + detail);
                }

                using var document = TryParse(response.JsonBody);
                if (document is null || Property(document.RootElement, "data") is not { ValueKind: JsonValueKind.Object } data)
                    throw new CommandOutcomeUnknownException("Volvo returned an unreadable command result.");
                if (MeaningfulString(data, "failureReason", "failure_reason") is { } failureReason)
                {
                    // The receipt store keeps a "rejected:" prefix as words that are safe to show.
                    return new ProviderDelivery(false, null, "rejected: " + failureReason);
                }

                if (Bool(data, "readyToUnlock") == true)
                {
                    // A Volvo unlock can be delivered as a timed ready-to-unlock state without a
                    // normal invokeStatus. It is an accepted delivery, not an uncertain outcome.
                    return new ProviderDelivery(
                        true, "volvo-ready-to-unlock-" + Guid.NewGuid().ToString("N"), null,
                        ProviderCommandStage.Delivered);
                }

                var status = MeaningfulString(data, "invokeStatus")?.ToUpperInvariant();
                if (status is "REJECTED" or "NOT_ALLOWED" or "FAILED" or "NOT_SUPPORTED"
                    or "EXPIRED" or "CAR_IN_SLEEP_MODE" or "VEHICLE_IN_SLEEP" or "CAR_ERROR"
                    or "NOT_ALLOWED_PRIVACY_ENABLED" or "NOT_ALLOWED_WRONG_USAGE_MODE"
                    or "UNABLE_TO_LOCK_DOOR_OPEN" or "UNLOCK_TIME_FRAME_PASSED"
                    or "INVOCATION_SPECIFIC_ERROR")
                {
                    return new ProviderDelivery(false, null, "rejected");
                }

                if (status is "UNKNOWN" or "TIMEOUT" or "CONNECTION_FAILURE"
                    or "DELIVERY_TIMEOUT" or "CAR_TIMEOUT")
                {
                    throw new CommandOutcomeUnknownException(
                        "Volvo could not confirm the vehicle outcome.");
                }

                var stage = status switch
                {
                    "COMPLETED" or "SUCCESS" => ProviderCommandStage.Completed,
                    "DELIVERED" => ProviderCommandStage.Delivered,
                    "RUNNING" or "WAITING" or "ACCEPTED" or "SENT" => ProviderCommandStage.Accepted,
                    _ => (ProviderCommandStage?)null
                };
                return stage is { } mapped
                    ? new ProviderDelivery(true, "volvo-acknowledged-" + Guid.NewGuid().ToString("N"), null, mapped)
                    : throw new CommandOutcomeUnknownException(
                        "Volvo returned an unrecognized command outcome.");
            }
            finally { commandSendGate.Release(); }
        });

    /// <summary>An authenticated read. A refused bearer is renewed and the read replayed once.</summary>
    private async Task<VolvoHttpResponse> SendAsync(
        string path, VolvoRequestScope scope, CancellationToken cancellationToken = default)
    {
        var token = await AccessTokenAsync(scope.AccountId, null, cancellationToken).ConfigureAwait(false);
        var response = await SendRawAsync(path, ReadHeaders(scope, token), null, cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode != 401 || token is null)
        {
            return response;
        }

        var renewed = await AccessTokenAsync(scope.AccountId, token, cancellationToken).ConfigureAwait(false);
        return renewed is null || renewed == token
            ? response
            : await SendRawAsync(path, ReadHeaders(scope, renewed), null, cancellationToken)
                .ConfigureAwait(false);
    }

    private static Dictionary<string, string> ReadHeaders(VolvoRequestScope scope, string? token)
    {
        var headers = new Dictionary<string, string>();
        if (scope.Vin is { } vin)
        {
            headers["vin"] = vin;
        }

        if (token is not null)
        {
            headers["authorization"] = $"Bearer {token}";
        }

        return headers;
    }

    private async Task<VolvoHttpResponse> SendRawAsync(
        string path, IReadOnlyDictionary<string, string> extraHeaders, string? body,
        CancellationToken cancellationToken)
    {
        if (fixtureMode && !IsFixturePath(path))
        {
            throw new InvalidOperationException($"Fixture mode refuses unlisted path '{path}'.");
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["accept"] = "application/json",
            ["vcc-api-key"] = options.ApiKey,
            ["user-agent"] = "Hisingen-Windows/1.0"
        };
        if (fixtureMode)
        {
            headers["x-hisingen-fixture"] = "1";
        }

        foreach (var (key, value) in extraHeaders)
        {
            headers[key] = value;
        }

        if (path == StatusPath && headers.TryGetValue("vin", out var vin)
            && powertrains.GetValueOrDefault(vin) == VolvoDrivetrainKind.Bev)
        {
            headers["x-hisingen-skip-fuel"] = "1";
        }

        return await transport.SendAsync(path, headers, body, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsFixturePath(string path) =>
        path is VehiclesPath or EnergyPath or StatusPath or "/oauth/token" or RevokePath or "/oauth/userinfo"
            or "/command-list" or SubscriptionPath
        || (path.StartsWith("/command/", StringComparison.Ordinal)
            && VolvoCommandSink.AllowedEndpoint(path[9..], VolvoCommandSink.KnownEndpoints))
        || IsNowStatusPath(path)
        || (path.StartsWith($"{VehiclesPath}/", StringComparison.Ordinal)
            && path.Length > VehiclesPath.Length + 1
            && !path.Contains("?", StringComparison.Ordinal)
            && !path.Contains("..", StringComparison.Ordinal));

    private static bool IsSuccess(VolvoHttpResponse response) =>
        response.StatusCode is >= 200 and <= 299;

    private static bool IsRateLimited(VolvoHttpResponse response) => response.StatusCode == 429;

    /// <summary>Volvo's command error body carries <c>error.description</c>, <c>message</c>,
    /// <c>detail</c> or <c>text</c>. Keep one bounded, single-line reason for the receipt.</summary>
    private static string? CommandErrorDetail(string? json)
    {
        using var document = TryParse(json);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var root = document.RootElement;
        string? text = MeaningfulString(root, "message", "detail", "text", "description");
        if (text is null && Property(root, "error") is { ValueKind: JsonValueKind.Object } error)
        {
            text = MeaningfulString(error, "message", "detail", "text", "description");
        }

        if (text is null)
        {
            return null;
        }

        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 240 ? text : text[..240];
    }

    private static JsonDocument? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The OAuth `error` member of a token-endpoint body (RFC 6749 section 5.2), or
    /// null when the body is unparseable or carries no such string field. Mirrors macOS
    /// `OAuthErrorBody.code`: only the top-level field counts, never a description.</summary>
    private static string? ParseOAuthErrorCode(string? json)
    {
        using var document = TryParse(json);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var code = ReadString(document.RootElement, "error");
        return string.IsNullOrEmpty(code) ? null : code;
    }

    /// <summary>The parsed code when it names a permanently dead grant (the macOS
    /// `OAuthErrorBody.deadGrantCodes` set), else null so the stored grant is kept.</summary>
    private static string? DeadGrantCode(string? json) =>
        ParseOAuthErrorCode(json) is { } code && code is "invalid_grant" or "expired_token"
            ? code
            : null;

    private static JsonElement Payload(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)
        && data.ValueKind == JsonValueKind.Object ? data : root;

    private static IEnumerable<JsonElement> Entries(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            return [.. root.EnumerateArray().Select(element => element.Clone())];
        }

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Array)
        {
            return [.. data.EnumerateArray().Select(element => element.Clone())];
        }

        return [];
    }

    private static JsonElement? Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : null;

    private static JsonElement? Nested(JsonElement parent, string name)
    {
        var element = Property(parent, name);
        return element is { ValueKind: JsonValueKind.Object } ? element : null;
    }

    private static string? ReadString(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private static string? ReadString(JsonElement parent, string name)
    {
        var element = Property(parent, name);
        return element is null ? null : ReadString(element.Value);
    }

    private static string? MeaningfulString(JsonElement parent, params string[] names)
    {
        foreach (var name in names)
        {
            var meaningful = VolvoTelemetry.Meaningful(ReadString(parent, name));
            if (meaningful is not null)
            {
                return meaningful;
            }
        }

        return null;
    }

    private static string? FirstMeaningful(JsonElement? first, JsonElement? second, params string[] names) =>
        (first is { } leading ? MeaningfulString(leading, names) : null)
        ?? (second is { } fallback ? MeaningfulString(fallback, names) : null);

    private static double? FiniteNumber(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Number } value
        && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    private static double? FirstNumber(JsonElement parent, params string[] names)
    {
        foreach (var name in names)
        {
            if (FiniteNumber(Property(parent, name)) is { } number)
            {
                return number;
            }
        }

        return null;
    }

    private static bool? Bool(JsonElement parent, string name)
    {
        var element = Property(parent, name);
        return element is null ? null : Bool(element.Value);
    }

    private static bool? Bool(JsonElement? element) => element is { } value ? Bool(value) : null;

    private static bool? Bool(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private static IReadOnlyList<string> ParseScopes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return [.. raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)];
    }

    private static (VolvoScopeTier Tier, bool DropsLocation)? NextCascadeStep(PendingFlow flow)
    {
        if (flow.Tier is not { } current)
        {
            return null;
        }

        for (var index = 0; index < CascadeSteps.Length - 1; index++)
        {
            if (CascadeSteps[index].Tier == current && CascadeSteps[index].DropsLocation == flow.DropsLocation)
            {
                return CascadeSteps[index + 1];
            }
        }

        return null;
    }

    private readonly record struct PendingFlow(
        string AccountId,
        string RedirectUri,
        IReadOnlyList<string> Scopes,
        CredentialGrant Grant,
        VolvoScopeTier? Tier,
        bool DropsLocation,
        bool RestrictedWanted);

    private readonly record struct OptionalEndpointEntry(DateTimeOffset ExpiresAt, JsonElement Payload);

    private sealed record CommandListCacheEntry(
        IReadOnlySet<CommandCase> Commands, DateTimeOffset FetchedAt, bool IsStale);

    private readonly record struct TokenGrant(
        string AccessToken, string? RefreshToken, double ExpiresIn, IReadOnlyList<string> Scopes);

    private sealed record VolvoCommandGrant(string RefreshToken, string Subject, string[] Scopes);
}
