using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hisingen.Domain;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Providers;

/// <summary>
/// Real Volvo HTTP transport for explicit read-only verification. It maps the provider's logical
/// paths onto the documented Connected Vehicle v2 and Energy v2 endpoints, never sends a vehicle
/// command, and keeps credentials and grants in memory for the lifetime of this instance.
/// </summary>
public sealed class VolvoHttpTransport : IVolvoTransport, IDisposable
{
    public const string ClientIdVariable = "VOLVO_CLIENT_ID";
    public const string ClientSecretVariable = "VOLVO_CLIENT_SECRET";
    public const string ApiKeyVariable = "VOLVO_VCC_API_KEY";
    public const string VinVariable = "VOLVO_VIN";

    public const string TokenPath = "/oauth/token";
    public const string RevokePath = "/oauth/revoke";
    public const string VehiclesPath = "/vehicles";
    public const string EnergyPath = "/energy";
    public const string StatusPath = "/status";
    public const string DefaultRedirectUri =
        "https://nicolaskheirallah.github.io/Hisingen/oauth-callback.html";

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    private const string ApiBase = "https://api.volvocars.com";
    private const string LegacyAuthorizeUrl = "https://volvoid.eu.volvocars.com/as/authorization.oauth2";
    private const string LegacyTokenUrl = "https://volvoid.eu.volvocars.com/as/token.oauth2";
    private const string VolvoIdAuthorizeUrl =
        "https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/auth";
    private const string VolvoIdTokenUrl =
        "https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/token";
    private const string VolvoIdRevokeUrl =
        "https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/revoke";
    private const string UserAgent = "Hisingen-Windows/1.0";

    private readonly HttpClient client;
    private readonly bool ownsClient;
    private readonly string clientId;
    private readonly string clientSecret;
    private readonly string apiKey;
    private readonly string? vin;
    private readonly Uri authorizationEndpoint;
    private readonly Uri tokenEndpoint;
    private readonly Uri? revocationEndpoint;
    private readonly bool isVolvoId;
    private readonly object gate = new();
    private TokenSet? tokens;
    private int requestCount;
    private int loginCount;
    private int revocationCount;
    private int vehicleListCount;
    private int detailCount;
    private int telemetryCount;

    /// <summary>Reads the client settings from the environment. Missing values fail closed; a VIN
    /// is optional because discovery is how the app learns one.</summary>
    public VolvoHttpTransport()
        : this(TypedHttpClientFactory.Default.CreateClient(ClientNames.Volvo), ownsClient: false,
            Required(ClientIdVariable), Required(ClientSecretVariable),
            Required(ApiKeyVariable), Environment.GetEnvironmentVariable(VinVariable))
    {
    }

    /// <summary>Uses the client policy selects for Volvo. The factory keeps ownership of it.</summary>
    public VolvoHttpTransport(
        Func<string, HttpClient> clientFactory,
        string clientId, string clientSecret, string apiKey, string? vin = null)
        : this((clientFactory ?? throw new ArgumentNullException(nameof(clientFactory)))(ClientNames.Volvo),
            ownsClient: false, clientId, clientSecret, apiKey, vin)
    {
    }

    /// <summary>True when the three client settings are present.</summary>
    public static bool IsConfigured =>
        new[] { ClientIdVariable, ClientSecretVariable, ApiKeyVariable }
            .All(name => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)));

    /// <summary>Injectable transport for tests and callers that supply their own settings.</summary>
    public VolvoHttpTransport(
        HttpMessageHandler handler, TimeSpan timeout,
        string clientId, string clientSecret, string apiKey, string? vin = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (timeout <= TimeSpan.Zero || timeout == System.Threading.Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSecret);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

        this.clientId = clientId.Trim();
        this.clientSecret = clientSecret.Trim();
        this.apiKey = apiKey.Trim();
        this.vin = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();

        var volvoId = this.clientId.StartsWith("vid-", StringComparison.Ordinal);
        isVolvoId = volvoId;
        authorizationEndpoint = new Uri(volvoId ? VolvoIdAuthorizeUrl : LegacyAuthorizeUrl, UriKind.Absolute);
        tokenEndpoint = new Uri(volvoId ? VolvoIdTokenUrl : LegacyTokenUrl, UriKind.Absolute);
        revocationEndpoint = volvoId ? new Uri(VolvoIdRevokeUrl, UriKind.Absolute) : null;
        client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        ownsClient = true;
    }

    private VolvoHttpTransport(
        HttpClient client, bool ownsClient, string clientId, string clientSecret, string apiKey, string? vin)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSecret);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

        this.client = client;
        this.ownsClient = ownsClient;
        this.clientId = clientId.Trim();
        this.clientSecret = clientSecret.Trim();
        this.apiKey = apiKey.Trim();
        this.vin = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();

        var volvoId = this.clientId.StartsWith("vid-", StringComparison.Ordinal);
        isVolvoId = volvoId;
        authorizationEndpoint = new Uri(volvoId ? VolvoIdAuthorizeUrl : LegacyAuthorizeUrl, UriKind.Absolute);
        tokenEndpoint = new Uri(volvoId ? VolvoIdTokenUrl : LegacyTokenUrl, UriKind.Absolute);
        revocationEndpoint = volvoId ? new Uri(VolvoIdRevokeUrl, UriKind.Absolute) : null;
    }

    public Uri AuthorizationEndpoint => authorizationEndpoint;

    public Uri TokenEndpoint => tokenEndpoint;

    /// <summary>The revocation endpoint for Volvo ID clients; null for legacy clients, which have none.</summary>
    public Uri? RevocationEndpoint => revocationEndpoint;

    public string ClientId => clientId;

    public string? Vin => vin;

    public int HttpRequestCount => Volatile.Read(ref requestCount);

    public int LoginCount => Volatile.Read(ref loginCount);

    public int RevocationCount => Volatile.Read(ref revocationCount);

    public int VehicleListRequests => Volatile.Read(ref vehicleListCount);

    public int VehicleDetailRequests => Volatile.Read(ref detailCount);

    public int TelemetryRequests => Volatile.Read(ref telemetryCount);

    /// <summary>
    /// The in-memory grant in the shape TokenLifecycle accepts. It is never persisted or logged.
    /// </summary>
    public TokenLifecycle.Grant? AdoptableGrant
    {
        get
        {
            var snapshot = ReadTokens();
            return snapshot is null
                ? null
                : new TokenLifecycle.Grant(snapshot.AccessToken, snapshot.RefreshToken, snapshot.ExpiresIn);
        }
    }

    public int GrantedScopeCount => ReadTokens()?.Scopes.Count ?? 0;

    /// <summary>Options that point the unmodified provider at the real sign-in and gateway hosts.</summary>
    public VolvoProviderOptions CreateProviderOptions() => new()
    {
        ClientId = clientId,
        AuthorizationEndpoint = authorizationEndpoint.AbsoluteUri,
        TokenPath = TokenPath,
        ApiKey = apiKey
    };

    /// <summary>
    /// One Volvo ID authorization-code exchange. The PKCE verifier comes from the provider's
    /// pending sign-in request; only the grant's metadata is returned, never the token itself.
    /// </summary>
    public async Task<LiveLoginResult> LoginAsync(
        string code, string verifier, string redirectUri, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(verifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);

        var body = string.Join('&',
            "grant_type=authorization_code",
            $"code={Uri.EscapeDataString(code)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            $"code_verifier={Uri.EscapeDataString(verifier)}",
            $"client_id={Uri.EscapeDataString(clientId)}");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var response = await SendAsync(TokenPath, headers, body, cancellationToken).ConfigureAwait(false);
        if (!IsSuccess(response.StatusCode))
        {
            throw new InvalidOperationException(
                $"Volvo login failed (HTTP {response.StatusCode}, {Redact(response.ErrorCode ?? "no-error-code")}).");
        }

        var snapshot = ReadTokens();
        if (snapshot is null)
        {
            throw new InvalidOperationException(
                $"Volvo login failed ({Redact(response.ErrorCode ?? "invalid-token-response")}).");
        }

        return new LiveLoginResult(snapshot.ExpiresIn, snapshot.Scopes.Count);
    }

    public async Task<VolvoHttpResponse> SendAsync(
        string path, IReadOnlyDictionary<string, string> headers, string? body,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.Equals(path, TokenPath, StringComparison.Ordinal))
        {
            return await SendTokenAsync(body, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(path, RevokePath, StringComparison.Ordinal))
        {
            return await SendRevokeAsync(body, cancellationToken).ConfigureAwait(false);
        }

        var requestVin = FindHeader(headers, "vin") ?? vin;
        // The provider owns the session; its bearer wins over this instance's own login.
        var bearer = FindHeader(headers, "authorization");
        if (string.Equals(path, "/oauth/userinfo", StringComparison.Ordinal))
        {
            var userInfo = authorizationEndpoint.Host.Equals("auth.volvocars.com", StringComparison.OrdinalIgnoreCase)
                ? "https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/userinfo"
                : "https://volvoid.eu.volvocars.com/idp/userinfo.openid";
            return await GetAsync(new Uri(userInfo), null, bearer, cancellationToken).ConfigureAwait(false);
        }
        if (string.Equals(path, VehiclesPath, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref vehicleListCount);
            return await GetAsync(
                Absolute($"{ApiBase}/connected-vehicle/v2/vehicles"), requestVin, bearer, cancellationToken)
                .ConfigureAwait(false);
        }

        if (string.Equals(path, EnergyPath, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref telemetryCount);
            if (!HasVin(requestVin))
            {
                return MissingVin();
            }

            return await GetAsync(
                Absolute($"{ApiBase}/energy/v2/vehicles/{Escape(requestVin!)}/state"),
                requestVin, bearer, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(path, StatusPath, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref telemetryCount);
            return await GetStatusAsync(requestVin, bearer, FindHeader(headers, "x-hisingen-skip-fuel") == "1", cancellationToken).ConfigureAwait(false);
        }

        if (VolvoProvider.IsNowStatusPath(path) && HasVin(requestVin))
        {
            Interlocked.Increment(ref telemetryCount);
            var endpoint = path[VolvoProvider.NowStatusPrefix.Length..];
            var resource = endpoint switch
            {
                "location" => $"location/v1/vehicles/{Escape(requestVin!)}/location",
                "energy-capabilities" => $"energy/v2/vehicles/{Escape(requestVin!)}/capabilities",
                "engine-diagnostics" => $"connected-vehicle/v2/vehicles/{Escape(requestVin!)}/engine",
                _ => $"connected-vehicle/v2/vehicles/{Escape(requestVin!)}/{endpoint}"
            };
            return await GetAsync(
                Absolute($"{ApiBase}/{resource}"),
                requestVin, bearer, cancellationToken).ConfigureAwait(false);
        }

        if (path == "/command-list" && HasVin(requestVin))
        {
            return await GetAsync(Absolute($"{ApiBase}/connected-vehicle/v2/vehicles/{Escape(requestVin!)}/commands"),
                requestVin, bearer, cancellationToken).ConfigureAwait(false);
        }

        if (path == VolvoProvider.SubscriptionPath && HasVin(requestVin))
        {
            Interlocked.Increment(ref telemetryCount);
            return await GetAsync(
                Absolute($"{ApiBase}/energy/v2/vehicles/{Escape(requestVin!)}/voc-subscription"),
                requestVin, bearer, cancellationToken).ConfigureAwait(false);
        }

        if (path.StartsWith("/command/", StringComparison.Ordinal) && HasVin(requestVin)
            && VolvoCommandSink.AllowedEndpoint(path[9..], VolvoCommandSink.KnownEndpoints)
            && !string.IsNullOrWhiteSpace(bearer))
        {
            var url = Absolute($"{ApiBase}/connected-vehicle/v2/vehicles/{Escape(requestVin!)}/commands/{path[9..]}");
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body ?? "{}", Encoding.UTF8, "application/json")
            };
            ApplyHeaders(request.Headers, requestVin, basic: false, bearer);
            return await ExchangeAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (path.StartsWith($"{VehiclesPath}/", StringComparison.Ordinal)
            && path.Length > VehiclesPath.Length + 1)
        {
            Interlocked.Increment(ref detailCount);
            var detailVin = Uri.UnescapeDataString(path[(VehiclesPath.Length + 1)..]);
            return await GetAsync(
                Absolute($"{ApiBase}/connected-vehicle/v2/vehicles/{Escape(detailVin)}"),
                requestVin, bearer, cancellationToken).ConfigureAwait(false);
        }

        return new VolvoHttpResponse(400, null, null, "unsupported_path");
    }

    public void Dispose()
    {
        fuelCache = null;
        if (ownsClient)
        {
            client.Dispose();
        }
    }

    private async Task<VolvoHttpResponse> SendTokenAsync(string? body, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return new VolvoHttpResponse(400, null, null, "missing_token_request");
        }

        Interlocked.Increment(ref loginCount);
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded")
        };
        ApplyHeaders(request.Headers, vin: null, basic: true);
        var response = await ExchangeAsync(request, cancellationToken).ConfigureAwait(false);
        if (!IsSuccess(response.StatusCode))
        {
            return response;
        }

        if (TryReadGrant(response.JsonBody, out var grant) && grant is not null)
        {
            lock (gate)
            {
                tokens = grant;
            }

            return response;
        }

        return response with { ErrorCode = "malformed_json" };
    }

    /// <summary>
    /// Best-effort refresh-token revocation for Volvo ID clients, mirroring the macOS sign-out:
    /// the same Basic client credentials as the token endpoint, the form body the caller built.
    /// Legacy clients have no documented revocation endpoint, so none is guessed or called.
    /// </summary>
    private async Task<VolvoHttpResponse> SendRevokeAsync(string? body, CancellationToken cancellationToken)
    {
        if (!isVolvoId || revocationEndpoint is null)
        {
            return new VolvoHttpResponse(400, null, null, "revocation_unsupported");
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return new VolvoHttpResponse(400, null, null, "missing_revoke_request");
        }

        Interlocked.Increment(ref revocationCount);
        using var request = new HttpRequestMessage(HttpMethod.Post, revocationEndpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded")
        };
        ApplyHeaders(request.Headers, vin: null, basic: true);
        return await ExchangeAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private sealed record FuelEntry(string Vin, string? Session, DateTimeOffset Until, VolvoHttpResponse Response);
    private volatile FuelEntry? fuelCache;

    private async Task<VolvoHttpResponse> GetStatusAsync(
        string? vin, string? providerBearer, bool skipFuel, CancellationToken cancellationToken)
    {
        if (!HasVin(vin))
        {
            return MissingVin();
        }

        var vehicle = $"{ApiBase}/connected-vehicle/v2/vehicles/{Escape(vin!)}";
        string[] endpoints =
        [
            $"{vehicle}/odometer",
            $"{vehicle}/fuel",
            $"{vehicle}/command-accessibility"
        ];

        JsonObject? merged = null;
        VolvoHttpResponse? blocking = null;
        VolvoHttpResponse? firstFailure = null;
        foreach (var text in endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fuel = text.EndsWith("/fuel", StringComparison.Ordinal);
            if (fuel && skipFuel)
            {
                continue;
            }

            var session = fuel && providerBearer is not null
                ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(providerBearer)))
                : null;
            var cached = fuelCache;
            var hit = fuel && cached is not null && cached.Vin == vin && cached.Session == session
                && cached.Until > DateTimeOffset.UtcNow;
            var response = hit ? cached!.Response
                : await GetAsync(Absolute(text), vin, providerBearer, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is 401 or 429)
            {
                blocking = response;
                break;
            }

            if (!IsSuccess(response.StatusCode))
            {
                firstFailure ??= response;
                continue;
            }

            if (!TryPayload(response.JsonBody, out var payload))
            {
                continue;
            }

            if (fuel && !hit)
            {
                fuelCache = new FuelEntry(vin!, session, DateTimeOffset.UtcNow.AddMinutes(5), response);
            }

            merged ??= new JsonObject();
            foreach (var (key, value) in payload)
            {
                merged[key] = value?.DeepClone();
            }
        }

        if (blocking is { } refused)
        {
            return refused;
        }

        return merged is not null
            ? new VolvoHttpResponse(200, merged.ToJsonString(), null, null)
            : firstFailure ?? new VolvoHttpResponse(503, null, null, "no_status_data");
    }

    private async Task<VolvoHttpResponse> GetAsync(
        Uri? url, string? vin, string? providerBearer, CancellationToken cancellationToken)
    {
        if (url is null)
        {
            return new VolvoHttpResponse(400, null, null, "invalid_path");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyHeaders(request.Headers, vin, basic: false, providerBearer);
        return await ExchangeAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<VolvoHttpResponse> ExchangeAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            Interlocked.Increment(ref requestCount);
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            var body = response.Content is { } content
                ? await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
                : string.Empty;
            return Map(response, body);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new VolvoHttpResponse(408, null, null, "request_timeout");
        }
        catch (HttpRequestException)
        {
            return new VolvoHttpResponse(0, null, null, "network_error");
        }
    }

    private void ApplyHeaders(
        HttpRequestHeaders headers, string? vin, bool basic, string? providerBearer = null)
    {
        headers.TryAddWithoutValidation("accept", "application/json");
        headers.TryAddWithoutValidation("user-agent", UserAgent);
        var operationId = Guid.NewGuid();
        var traceId = operationId.ToString("N");
        headers.TryAddWithoutValidation("traceparent", $"00-{traceId}-{traceId[..16]}-01");
        headers.TryAddWithoutValidation("vcc-api-operationid", operationId.ToString());

        if (basic)
        {
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}"));
            headers.TryAddWithoutValidation("authorization", $"Basic {credentials}");
            return;
        }

        headers.TryAddWithoutValidation("vcc-api-key", apiKey);
        var own = ReadTokens()?.AccessToken;
        var authorization = !string.IsNullOrEmpty(providerBearer) ? providerBearer
            : !string.IsNullOrEmpty(own) ? $"Bearer {own}" : null;
        if (authorization is not null)
        {
            headers.TryAddWithoutValidation("authorization", authorization);
        }
    }

    private VolvoHttpResponse Map(HttpResponseMessage response, string body)
    {
        var status = (int)response.StatusCode;
        var retryAfter = status == 429 ? RetryAfter(response.Headers.RetryAfter) : null;
        var errorCode = status switch
        {
            400 => "bad_request",
            401 => "unauthorized",
            403 => "forbidden",
            429 => "rate_limited",
            >= 500 => "server_error",
            >= 300 => "http_error",
            _ => null
        };
        return new VolvoHttpResponse(status, errorCode is null ? body : Redact(body), retryAfter, errorCode);
    }

    private static TimeSpan? RetryAfter(RetryConditionHeaderValue? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Delta is { } delta)
        {
            return delta;
        }

        if (value.Date is { } date)
        {
            var remaining = date - DateTimeOffset.UtcNow;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return null;
    }

    private static bool TryPayload(string? json, out JsonObject payload)
    {
        payload = new JsonObject();
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            var node = JsonNode.Parse(json);
            var source = node is JsonObject obj && obj["data"] is JsonObject data ? data : node as JsonObject;
            if (source is null)
            {
                return false;
            }

            foreach (var (key, value) in source)
            {
                payload[key] = value?.DeepClone();
            }

            return payload.Count > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadGrant(string? json, out TokenSet? grant)
    {
        grant = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var payload = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object ? data : root;
            var access = ReadString(payload, "access_token");
            var lifetime = ReadNumber(payload, "expires_in");
            if (string.IsNullOrWhiteSpace(access)
                || lifetime is not { } seconds
                || !TokenLifetimePolicy.IsValid(seconds))
            {
                return false;
            }

            grant = new TokenSet(
                access, Meaningful(ReadString(payload, "refresh_token")), seconds,
                ParseScopes(ReadString(payload, "scope")));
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

    private static string? Meaningful(string? raw)
    {
        var value = raw?.Trim();
        return string.IsNullOrEmpty(value) || value.Equals("null", StringComparison.OrdinalIgnoreCase)
            ? null
            : value;
    }

    private static IReadOnlyList<string> ParseScopes(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? []
            : [.. raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal)];

    private TokenSet? ReadTokens()
    {
        lock (gate)
        {
            return tokens;
        }
    }

    private string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;
        var snapshot = ReadTokens();
        string?[] secrets = [clientSecret, apiKey, snapshot?.AccessToken, snapshot?.RefreshToken];
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                result = result.Replace(secret, "[redacted]", StringComparison.Ordinal);
            }
        }

        return result;
    }

    private static string? FindHeader(IReadOnlyDictionary<string, string> headers, string name)
    {
        foreach (var (key, value) in headers)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static Uri? Absolute(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null;

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private static bool HasVin(string? vin) => !string.IsNullOrWhiteSpace(vin);

    private static VolvoHttpResponse MissingVin() => new(400, null, null, "missing_vin");

    private static bool IsSuccess(int status) => status is >= 200 and <= 299;

    private static string Required(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Missing required environment variable {name}.");
        }

        return value.Trim();
    }

    private sealed record TokenSet(
        string AccessToken, string? RefreshToken, double ExpiresIn, IReadOnlyList<string> Scopes);
}

/// <summary>Login metadata only; it carries no credential material.</summary>
public readonly record struct LiveLoginResult(double ExpiresIn, int GrantedScopeCount);

/// <summary>
/// A redacted read-only verification result. Counts and completeness only: no token, code,
/// verifier, VIN or secret is present.
/// </summary>
public sealed record LiveVolvoVerificationSummary(
    int LoginCount,
    int VehicleCount,
    int VehicleDetailRequests,
    int TelemetryHttpRequests,
    int AnsweredReadingCount,
    int MissingReadingCount,
    VolvoTelemetryCompleteness Completeness,
    TimeSpan? RetryAfter,
    string? ErrorCode)
{
    public bool IsComplete => Completeness == VolvoTelemetryCompleteness.Complete && ErrorCode is null;
}

/// <summary>
/// Opt-in helper for one explicit live read. With <c>allowLive</c> false it refuses before any
/// environment read or network call. With true it performs one login, one discovery and one
/// telemetry read, and never issues a vehicle command.
/// </summary>
public static class LiveVolvoVerifier
{
    public static async Task<LiveVolvoVerificationSummary> VerifyAsync(
        string code,
        string verifier,
        string redirectUri,
        bool allowLive,
        VolvoHttpTransport? transport = null,
        string? vin = null,
        string? accountId = null,
        CancellationToken cancellationToken = default)
    {
        if (!allowLive)
        {
            throw new InvalidOperationException(
                "Live Volvo verification is opt-in and requires allowLive: true.");
        }

        var active = transport ?? new VolvoHttpTransport();
        await active.LoginAsync(code, verifier, redirectUri, cancellationToken).ConfigureAwait(false);

        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        var grant = active.AdoptableGrant
            ?? throw new InvalidOperationException("Volvo login produced no adoptable grant.");
        lifecycle.Adopt(grant, DateTimeOffset.UtcNow);

        var provider = new VolvoProvider(
            active, new MemoryCredentialStore(), lifecycle, () => DateTimeOffset.UtcNow,
            options: active.CreateProviderOptions());

        var owner = string.IsNullOrWhiteSpace(accountId) ? "live-verification" : accountId.Trim();
        var discoveryScope = new VolvoRequestScope(owner, vin ?? active.Vin);
        var vehicles = await provider.DiscoverAsync(discoveryScope, cancellationToken).ConfigureAwait(false);

        var telemetryVin = discoveryScope.Vin
            ?? (vehicles.Count > 0 ? vehicles[0].Vin : null);
        var telemetryScope = new VolvoRequestScope(owner, telemetryVin);
        var telemetry = await provider.ReadTelemetryDetailedAsync(telemetryScope, cancellationToken)
            .ConfigureAwait(false);

        return new LiveVolvoVerificationSummary(
            active.LoginCount,
            vehicles.Count,
            active.VehicleDetailRequests,
            active.TelemetryRequests,
            telemetry.Snapshot.Values.Count(pair => pair.Value is not null),
            telemetry.Snapshot.Missing.Count,
            telemetry.Completeness,
            telemetry.RetryAfter,
            telemetry.ErrorCode);
    }

    // A provider needs a credential store; the verifier's store never touches disk.
    private sealed class MemoryCredentialStore : IProtectedCredentialStore
    {
        private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);

        public void Write(CredentialScope scope, string secret) => values[scope.Key] = secret;

        public string? Read(CredentialScope scope) =>
            values.TryGetValue(scope.Key, out var value) ? value : null;

        public bool Delete(CredentialScope scope) => values.Remove(scope.Key);

        public int DeleteAccount(string provider, string accountId)
        {
            var prefix = $"{provider}:{accountId}:";
            var keys = values.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            foreach (var key in keys)
            {
                values.Remove(key);
            }

            return keys.Length;
        }
    }
}
