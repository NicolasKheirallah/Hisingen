using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hisingen.Domain;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Providers;

/// <summary>Runtime settings for the live transport. Secret halves are read from the environment
/// and live only in this object; the redacted text keeps a settings dump safe.</summary>
public sealed record PolestarLiveOptions(
    Uri OidcProvider,
    Uri? TokenEndpoint,
    Uri? AuthorizationEndpoint,
    Uri PortalBase,
    Uri M2mTokenEndpoint,
    string MobileClientId,
    string ClientId,
    string ClientSecret,
    string? AccountId,
    string RedirectUri)
{
    public static PolestarLiveOptions FromEnvironment()
    {
        var portal = new Uri("https://pc-api.polestar.com/eu-north-1/data-portal/m2m/");
        return new PolestarLiveOptions(
            OidcProvider: new Uri("https://polestarid.eu.polestar.com"),
            TokenEndpoint: null,
            AuthorizationEndpoint: null,
            PortalBase: portal,
            M2mTokenEndpoint: Https(
                "POLESTAR_M2M_TOKEN_ENDPOINT", new Uri(portal, "token").AbsoluteUri),
            MobileClientId: "l3oopkc_10",
            ClientId: Environment.GetEnvironmentVariable("POLESTAR_CLIENT_ID") ?? string.Empty,
            ClientSecret: Environment.GetEnvironmentVariable("POLESTAR_CLIENT_SECRET") ?? string.Empty,
            AccountId: Trimmed("POLESTAR_ACCOUNT_ID"),
            RedirectUri: "https://www.polestar.com/sign-in-callback");
    }

    public override string ToString() =>
        $"PolestarLiveOptions(OidcProvider={OidcProvider}, ClientId=<redacted>, " +
        "ClientSecret=<redacted>, AccountId=<redacted>)";

    private static string? Trimmed(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && value.Trim().Length > 0 ? value.Trim() : null;

    private static Uri Https(string name, string value)
    {
        var uri = new Uri(value, UriKind.Absolute);
        return uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : throw new ArgumentException($"{name} must be an https URI.");
    }
}

/// <summary>Credentials for the headless password sign-in, supplied at run time only.</summary>
internal sealed record PolestarLiveCredentials(string Login, string Password, string Vin, string AccountId)
{
    public static PolestarLiveCredentials FromEnvironment() => new(
        Required("POLESTAR_LOGIN"),
        Required("POLESTAR_PASS"),
        Required("POLESTAR_VIN"),
        Required("POLESTAR_ACCOUNT_ID"));

    public override string ToString() => "PolestarLiveCredentials(<redacted>)";

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Missing required environment variable {name}.");
}

/// <summary>
/// A real HTTP adapter for <see cref="IPolestarTransport"/>. The two OAuth grants are kept apart:
/// the headless password flow yields the consumer token, the Data Portal yields an M2M token.
/// Tokens stay in memory and are never written to disk or logged.
/// </summary>
public sealed class PolestarHttpTransport : IPolestarTransport, IDisposable
{
    private const string UserAgent = "Hisingen/windows";
    private const string ConsumerScope = "openid profile email customer:attributes customer:attributes:write";
    private const string ErrorBody = "{\"error\":\"http\"}";
    private const int MaxResponseBytes = 1_000_000;
    private const int MaxRetryAfterSeconds = 86_400;

    private static readonly string[] ResumeKeys =
        ["resume", "resumePath", "pf.resumePath", "url", "action", "continue", "target"];

    private static readonly Regex ResumeValuePattern = new(
        @"""?(?:url|action|resumePath|pf\.resumePath|resume|continue|target)""?\s*[:=]\s*([""'])(?<value>.+?)\1",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InputPattern = new(
        @"<input\b[^>]*>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex InputAttributePattern = new(
        @"(name|value)\s*=\s*([""'])(?<value>.*?)\2",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex UrlPattern = new(
        @"https?://[^\s""'<>\\]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ResumeTokenPattern = new(
        @"/as/[\w\-./]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MetaRefreshPattern = new(
        @"url\s*=\s*([""'])(?<value>.+?)\1",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly HttpClient client;
    private readonly bool ownsClient;
    private readonly PolestarLiveOptions options;
    private readonly object gate = new();
    private Uri? tokenEndpoint;
    private Uri? authorizationEndpoint;
    private TokenLifecycle.Grant? mobileTokens;
    private TokenLifecycle.Grant? portalTokens;
    private TokenLifecycle.Grant? latestTokens;
    private int? lastRetryAfterSeconds;

    /// <summary>Uses the Polestar client from the shared policy and the environment for every
    /// endpoint and secret.</summary>
    public PolestarHttpTransport()
        : this(TypedHttpClientFactory.Default.CreateClient(ClientNames.Polestar), ownsClient: false, null) { }

    /// <summary>Uses settings supplied by the app instead of reading the environment again.</summary>
    public PolestarHttpTransport(PolestarLiveOptions options)
        : this(TypedHttpClientFactory.Default.CreateClient(ClientNames.Polestar), ownsClient: false,
            options ?? throw new ArgumentNullException(nameof(options)))
    { }

    /// <summary>Uses the Polestar client supplied by a factory. The factory keeps ownership.</summary>
    public PolestarHttpTransport(Func<string, HttpClient> clientFactory, PolestarLiveOptions? options = null)
        : this((clientFactory ?? throw new ArgumentNullException(nameof(clientFactory)))(ClientNames.Polestar),
            ownsClient: false, options)
    {
    }

    public PolestarHttpTransport(
        HttpMessageHandler handler,
        TimeSpan timeout,
        PolestarLiveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "Timeout must be positive.");
        }

        this.options = options ?? PolestarLiveOptions.FromEnvironment();
        client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        ownsClient = true;
    }

    private PolestarHttpTransport(HttpClient client, bool ownsClient, PolestarLiveOptions? options)
    {
        ArgumentNullException.ThrowIfNull(client);
        this.client = client;
        this.ownsClient = ownsClient;
        this.options = options ?? PolestarLiveOptions.FromEnvironment();
    }

    /// <summary>The latest grant, as a value a caller can hand to TokenLifecycle.Adopt.</summary>
    public TokenLifecycle.Grant? Tokens
    {
        get { lock (gate) return latestTokens; }
    }

    public TokenLifecycle.Grant? MobileTokens
    {
        get { lock (gate) return mobileTokens; }
    }

    public TokenLifecycle.Grant? PortalTokens
    {
        get { lock (gate) return portalTokens; }
    }

    public int? LastRetryAfterSeconds
    {
        get { lock (gate) return lastRetryAfterSeconds; }
    }

    /// <summary>Portal discovery GET, matching the M2M resource path and headers.</summary>
    public Task<PolestarHttpResponse> GetDiscoveryAsync(Uri portalBase, string token, CancellationToken cancellationToken = default) =>
        SendAsync(new Uri(portalBase, "v1/vehicles"), PortalHeaders(token), null, cancellationToken);

    /// <summary>One portal telemetry GET. Only paths and headers are built here; the body is
    /// decoded by the provider so provenance stays with the reading.</summary>
    public Task<PolestarHttpResponse> GetTelemetryAsync(
        Uri portalBase, string vin, string domain, string token, CancellationToken cancellationToken = default) =>
        SendAsync(
            new Uri(portalBase, $"v1/vehicles/{Uri.EscapeDataString(vin)}/telemetry/{domain}"),
            PortalHeaders(token), null, cancellationToken);

    /// <summary>The only network entry point the provider sees. Error and rate-limit bodies are
    /// replaced with a canonical, secret-free document; successful bodies pass through in memory.</summary>
    public async Task<PolestarHttpResponse> SendAsync(
        Uri uri, IReadOnlyDictionary<string, string> headers, string? body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(headers);

        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, uri);
        StringContent? content = null;
        if (body is not null)
        {
            content = new StringContent(body, Encoding.UTF8);
            request.Content = content;
        }

        foreach (var (name, value) in headers)
        {
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                if (content is not null)
                {
                    content.Headers.Remove("Content-Type");
                    content.Headers.TryAddWithoutValidation("Content-Type", value);
                }
            }
            else
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        request.Headers.Remove("User-Agent");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (uri.AbsolutePath.Contains("/data-portal/", StringComparison.Ordinal)
            && !string.IsNullOrEmpty(options.AccountId))
        {
            request.Headers.Remove("x-client-id");
            request.Headers.TryAddWithoutValidation("x-client-id", options.AccountId!);
        }

        var result = await SendRawAsync(request, cancellationToken).ConfigureAwait(false);
        if (result.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var seconds = result.RetryAfterSeconds ?? 0;
            lock (gate)
            {
                lastRetryAfterSeconds = seconds;
            }

            return PolestarHttpResponse.Json(429, JsonSerializer.Serialize(new { retryAfterSeconds = seconds }), seconds);
        }

        if (!result.IsSuccess)
        {
            return PolestarHttpResponse.Json((int)result.StatusCode, ScrubbedError(result.Content));
        }

        return PolestarHttpResponse.Bytes((int)result.StatusCode, result.Content);
    }

    /// <summary>Keeps only a well-formed OAuth error code, which tells a retired grant from an
    /// outage. Descriptions and every other field are dropped.</summary>
    private static string ScrubbedError(byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                && error.GetString() is { Length: > 0 and <= 40 } code
                && code.All(character => character is >= 'a' and <= 'z' or '_'))
            {
                return JsonSerializer.Serialize(new { error = code });
            }
        }
        catch (JsonException)
        {
            // Not JSON, so there is no code to keep.
        }

        return ErrorBody;
    }

    /// <summary>Headless password sign-in. The authorization endpoint now hands the login over to
    /// a Keycloak realm on auth.polestar.com: the page's own login action (with its own query) is
    /// used verbatim and the post-login redirect chain is walked to the callback. The older
    /// PingFederate resume form stays as a fallback when no Keycloak context is present.
    /// One call, one login. Internal: no production caller exists, and the password path is
    /// reachable only from the live verifier.</summary>
    internal async Task<TokenLifecycle.Grant> LoginAsync(
        string login, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var (token, authorization) = await EndpointsAsync(cancellationToken).ConfigureAwait(false);
        var verifier = RandomToken();
        var state = RandomToken();
        var query = AuthorizationQuery(state, verifier);
        var response = await SendRawAsync(Get(authorization.WithQuery(query)), cancellationToken)
            .ConfigureAwait(false);
        Uri? lastTarget = null;
        string? code = null;
        var keycloakPosted = false;
        for (var step = 0; step < 5 && code is null; step++)
        {
            code = ExtractAuthorizationCode(response, state);
            if (code is not null)
            {
                break;
            }

            if (CredentialRejected(response))
            {
                throw new PolestarProviderException("Polestar rejected the supplied credentials.");
            }

            if (KeycloakContext.TryDecode(response.Content) is { } context)
            {
                code = await KeycloakLoginAsync(context, login, password, state, cancellationToken)
                    .ConfigureAwait(false);
                break;
            }

            var target = ResumeTarget(response) ?? lastTarget;
            if (target is null)
            {
                throw new PolestarProviderException("Polestar sign-in did not expose a resume target.");
            }

            if (IsRealmPage(lastTarget) && IsLoginAction(target))
            {
                target = target.WithQuery(Query(lastTarget));
            }

            lastTarget = target;
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            if (IsLoginAction(target))
            {
                if (!keycloakPosted)
                {
                    fields["username"] = login;
                    fields["password"] = password;
                    keycloakPosted = true;
                }
            }
            else if (step == 0 && !IsRealmPage(target))
            {
                fields["pf.username"] = login;
                fields["pf.pass"] = password;
            }
            else if (ExtractUid(response) is { Length: > 0 } uid)
            {
                fields["pf.submit"] = "true";
                fields["subject"] = uid;
            }

            // A realm handoff owns its query (its client_id is the bridge client, not ours).
            response = fields.Count > 0
                ? await PostFormAsync(target.WithQuery(query), fields, cancellationToken).ConfigureAwait(false)
                : await SendRawAsync(Get(IsRealmPage(target) ? target : target.WithQuery(query)), cancellationToken)
                    .ConfigureAwait(false);
        }

        code ??= ExtractAuthorizationCode(response, state);
        if (code is null)
        {
            throw new PolestarProviderException("Polestar sign-in did not return an authorization code.");
        }

        var grant = await ExchangeCodeAsync(token, code, verifier, cancellationToken).ConfigureAwait(false);
        lock (gate)
        {
            mobileTokens = grant;
            latestTokens = grant;
        }

        return grant;
    }

    /// <summary>Keycloak owns the password page now. Post to the exact action from kcContext —
    /// including its own query — then walk the 302 chain (Keycloak -> /sp/.../cb.openid ->
    /// /as/resume/... -> callback) without auto-redirect, resolving relative Locations against
    /// the previous response URL. The OIDC client query is never merged into these requests.</summary>
    private async Task<string> KeycloakLoginAsync(
        KeycloakContext context, string login, string password, string state, CancellationToken cancellationToken)
    {
        var action = new Uri(context.LoginAction, UriKind.Absolute);
        var response = await PostFormAsync(action, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["username"] = login,
            ["password"] = password,
            ["credentialId"] = string.Empty
        }, cancellationToken).ConfigureAwait(false);

        if (!IsRedirect(response.StatusCode))
        {
            var text = Encoding.UTF8.GetString(response.Content);
            if (text.Contains("Invalid username or password", StringComparison.OrdinalIgnoreCase))
            {
                throw new PolestarProviderException("Polestar rejected the supplied credentials.");
            }

            if (KeycloakContext.ReadPageId(response.Content) is { Length: > 0 } pageId
                && !string.Equals(pageId, "login", StringComparison.OrdinalIgnoreCase))
            {
                throw new PolestarProviderException(
                    "MFA required — sign in once at polestar.com, then retry.");
            }

            throw new PolestarProviderException(
                $"Polestar Keycloak login failed with HTTP {(int)response.StatusCode}.");
        }

        var current = action;
        Uri? location = null;
        for (var hop = 0; hop < 10; hop++)
        {
            if (response.Location is null)
            {
                break;
            }

            location = UpgradeTrustedRedirect(new Uri(current, response.Location));
            if (IsCallback(location) || !IsFetchable(location))
            {
                break;
            }

            if (!TrustedEndpoint(location.AbsoluteUri))
            {
                throw new PolestarProviderException("Polestar sign-in redirected to an untrusted host.");
            }

            current = location;
            response = await SendRawAsync(Get(location), cancellationToken).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
            {
                break;
            }
        }

        var code = location is not null ? CodeFromUrl(location, state) : null;
        code ??= ExtractAuthorizationCode(response, state);
        if (code is null)
        {
            throw new PolestarProviderException("Polestar sign-in did not return an authorization code.");
        }

        return code;
    }

    private bool IsCallback(Uri uri) => SameEndpoint(uri, new Uri(options.RedirectUri));

    private static bool IsFetchable(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp;

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>Data Portal client-credentials grant. The secret is sent once in the POST body and
    /// never retained; the resulting bearer token is memory-only.</summary>
    public bool SupportsPortalTokens => true;

    public async Task<TokenLifecycle.Grant> RequestPortalTokenAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.ClientId) || string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            throw new InvalidOperationException("POLESTAR_CLIENT_ID and POLESTAR_CLIENT_SECRET are required.");
        }

        var body = JsonSerializer.Serialize(new { clientId = options.ClientId, clientSecret = options.ClientSecret });
        using var request = new HttpRequestMessage(HttpMethod.Post, options.M2mTokenEndpoint);
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.Remove("Content-Type");
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        request.Content = content;
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        var response = await SendRawAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            throw new PolestarProviderException(
                $"Polestar Data Portal token request failed with HTTP {(int)response.StatusCode}",
                (int)response.StatusCode);
        }

        var grant = ParseGrant(response.Content);
        lock (gate)
        {
            portalTokens = grant;
            latestTokens = grant;
        }

        return grant;
    }

    public void Dispose()
    {
        if (ownsClient)
        {
            client.Dispose();
        }
    }

    private IReadOnlyDictionary<string, string> PortalHeaders(string token) =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Authorization"] = $"Bearer {token}",
            ["Accept"] = "application/json",
            ["x-client-id"] = string.IsNullOrEmpty(options.AccountId) ? options.ClientId : options.AccountId!
        };

    private async Task<(Uri Token, Uri Authorization)> EndpointsAsync(CancellationToken cancellationToken)
    {
        if (tokenEndpoint is { } cached && authorizationEndpoint is { } cachedAuthorization)
        {
            return (cached, cachedAuthorization);
        }

        if (options.TokenEndpoint is { } configuredToken
            && options.AuthorizationEndpoint is { } configuredAuthorization)
        {
            tokenEndpoint = configuredToken;
            authorizationEndpoint = configuredAuthorization;
            return (configuredToken, configuredAuthorization);
        }

        var response = await SendRawAsync(Get(new Uri(options.OidcProvider, ".well-known/openid-configuration")), cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            throw new PolestarProviderException(
                $"Polestar OIDC discovery failed with HTTP {(int)response.StatusCode}", (int)response.StatusCode);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(response.Content);
        }
        catch (JsonException)
        {
            throw new PolestarProviderException("Polestar OIDC discovery was malformed.");
        }

        using (document)
        {
            var root = document.RootElement;
            var token = Property(root, "token_endpoint");
            var authorization = Property(root, "authorization_endpoint");
            if (token is null || authorization is null
                || !TrustedEndpoint(token) || !TrustedEndpoint(authorization))
            {
                throw new PolestarProviderException("Polestar OIDC discovery was malformed.");
            }

            tokenEndpoint = new Uri(token);
            authorizationEndpoint = new Uri(authorization);
            return (tokenEndpoint, authorizationEndpoint);
        }
    }

    private static HttpRequestMessage Get(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        return request;
    }

    private Task<RawResponse> PostFormAsync(
        Uri uri, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, uri);
        var content = new StringContent(Form(fields), Encoding.UTF8);
        content.Headers.Remove("Content-Type");
        content.Headers.TryAddWithoutValidation("Content-Type", "application/x-www-form-urlencoded");
        request.Content = content;
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        return SendRawAsync(request, cancellationToken);
    }

    private async Task<TokenLifecycle.Grant> ExchangeCodeAsync(
        Uri token, string code, string verifier, CancellationToken cancellationToken)
    {
        var response = await PostFormAsync(token, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = options.MobileClientId,
            ["code"] = code,
            ["redirect_uri"] = options.RedirectUri,
            ["code_verifier"] = verifier
        }, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccess)
        {
            throw new PolestarProviderException(
                $"Polestar token exchange failed with HTTP {(int)response.StatusCode}",
                (int)response.StatusCode);
        }

        return ParseGrant(response.Content);
    }

    private async Task<RawResponse> SendRawAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false))
        {
            var content = await ReadBoundedAsync(response.Content, MaxResponseBytes, cancellationToken).ConfigureAwait(false);
            return new RawResponse(
                response.StatusCode,
                response.Headers.Location,
                content,
                RetryAfterSeconds(response));
        }
    }

    /// <summary>Reads the authorization code from a redirect, a JSON response or a URL embedded
    /// in markup. Every candidate still has to carry the state this flow generated.</summary>
    private string? ExtractAuthorizationCode(RawResponse response, string expectedState)
    {
        var fromHeader = CodeFromUrl(response.Location, expectedState);
        if (fromHeader is not null)
        {
            return fromHeader;
        }

        var text = WebUtility.HtmlDecode(Encoding.UTF8.GetString(response.Content));
        if (text.TrimStart().StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = document.RootElement;
                    var code = JsonString(root, "code")
                        ?? JsonString(root, "authorization_code")
                        ?? JsonString(root, "authorizationCode");
                    if (!string.IsNullOrEmpty(code))
                    {
                        var state = JsonString(root, "state");
                        if (string.IsNullOrEmpty(state) || !FixedEquals(state, expectedState))
                        {
                            throw new PolestarProviderException("Polestar callback state did not match.");
                        }

                        return code;
                    }

                    foreach (var key in new[] { "url", "redirectUri", "redirect_url", "location" })
                    {
                        if (JsonString(root, key) is { } url
                            && Uri.TryCreate(url, UriKind.Absolute, out var location))
                        {
                            var found = CodeFromUrl(location, expectedState);
                            if (found is not null)
                            {
                                return found;
                            }
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Not a JSON document; the URL scan below still applies.
            }
        }

        foreach (var url in CandidateUrls(text))
        {
            var found = CodeFromUrl(url, expectedState);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private string? CodeFromUrl(Uri? location, string expectedState)
    {
        if (location is null || !SameEndpoint(location, new Uri(options.RedirectUri)))
        {
            return null;
        }

        var values = Query(location);
        if (!values.TryGetValue("state", out var state) || !FixedEquals(state, expectedState))
        {
            throw new PolestarProviderException("Polestar callback state did not match.");
        }

        return values.GetValueOrDefault("code") is { Length: > 0 } code ? code : null;
    }

    private static bool IsRealmPage(Uri? uri) =>
        uri is not null
        && uri.AbsolutePath.StartsWith("/realms/", StringComparison.OrdinalIgnoreCase);

    private static bool IsLoginAction(Uri? uri) =>
        uri is not null
        && uri.AbsolutePath.Contains("/login-actions/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Finds the next sign-in page from a Location parameter, a JSON value, a form
    /// action, a hidden input or a bare OAuth path. Only trusted https URLs are accepted.</summary>
    private Uri? ResumeTarget(RawResponse response)
    {
        if (response.Location is { } realmLocation
            && TrustedEndpoint(realmLocation.AbsoluteUri)
            && IsRealmPage(realmLocation))
        {
            return realmLocation;
        }

        if (response.Location is { } location)
        {
            var values = Query(location);
            foreach (var key in ResumeKeys)
            {
                if (values.GetValueOrDefault(key) is { Length: > 0 } value
                    && TryResolveTarget(value, location, out var headerTarget))
                {
                    return headerTarget;
                }
            }
        }

        var text = WebUtility.HtmlDecode(Encoding.UTF8.GetString(response.Content));
        if (text.TrimStart().StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var key in ResumeKeys)
                    {
                        if (JsonString(document.RootElement, key) is { Length: > 0 } value
                            && TryResolveTarget(value, response.Location, out var jsonTarget))
                        {
                            return jsonTarget;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Not a JSON document; the markup scan below still applies.
            }
        }

        foreach (Match match in ResumeValuePattern.Matches(text))
        {
            if (TryResolveTarget(match.Groups["value"].Value, response.Location, out var valueTarget))
            {
                return valueTarget;
            }
        }

        foreach (var (name, value) in HiddenInputs(text))
        {
            if (name.Contains("resume", StringComparison.OrdinalIgnoreCase)
                && TryResolveTarget(value, response.Location, out var inputTarget))
            {
                return inputTarget;
            }
        }

        foreach (Match match in ResumeTokenPattern.Matches(text))
        {
            if (TryResolveTarget(match.Value, response.Location, out var tokenTarget))
            {
                return tokenTarget;
            }
        }

        foreach (Match match in MetaRefreshPattern.Matches(text))
        {
            if (TryResolveTarget(match.Groups["value"].Value, response.Location, out var metaTarget))
            {
                return metaTarget;
            }
        }

        return null;
    }

    private bool TryResolveTarget(string value, Uri? baseUri, out Uri? target)
    {
        target = null;
        var candidate = value.Trim();
        if (candidate.Length == 0 || candidate.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (candidate.StartsWith("//", StringComparison.Ordinal))
        {
            candidate = "https:" + candidate;
        }

        Uri uri;
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var absolute))
        {
            uri = absolute;
        }
        else if (Uri.TryCreate(baseUri ?? options.OidcProvider, candidate, out var relative))
        {
            uri = relative;
        }
        else
        {
            return false;
        }

        var path = uri.AbsolutePath;
        if (!TrustedEndpoint(uri.AbsoluteUri)
            || (!path.Contains("/resume", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("/as/", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("/realms/", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        target = uri;
        return true;
    }

    private static string? ExtractUid(RawResponse response)
    {
        var fromHeader = Query(response.Location).GetValueOrDefault("uid");
        if (!string.IsNullOrEmpty(fromHeader))
        {
            return fromHeader;
        }

        var text = WebUtility.HtmlDecode(Encoding.UTF8.GetString(response.Content));
        if (text.TrimStart().StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var uid = JsonString(document.RootElement, "uid")
                        ?? JsonString(document.RootElement, "subject");
                    if (!string.IsNullOrEmpty(uid))
                    {
                        return uid;
                    }
                }
            }
            catch (JsonException)
            {
                // Not a JSON document; hidden inputs are checked below.
            }
        }

        foreach (var (name, value) in HiddenInputs(text))
        {
            if (string.Equals(name, "uid", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "subject", StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    private static bool CredentialRejected(RawResponse response) =>
        Encoding.UTF8.GetString(response.Content).Contains("ERR001", StringComparison.Ordinal);

    private static string? JsonString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static IEnumerable<Uri> CandidateUrls(string text)
    {
        foreach (Match match in UrlPattern.Matches(text))
        {
            if (Uri.TryCreate(match.Value, UriKind.Absolute, out var uri))
            {
                yield return uri;
            }
        }
    }

    private static IEnumerable<(string Name, string Value)> HiddenInputs(string text)
    {
        foreach (Match input in InputPattern.Matches(text))
        {
            string? name = null;
            string? value = null;
            foreach (Match attribute in InputAttributePattern.Matches(input.Value))
            {
                var key = attribute.Groups[1].Value;
                var attributeValue = attribute.Groups["value"].Value;
                if (string.Equals(key, "name", StringComparison.OrdinalIgnoreCase))
                {
                    name = attributeValue;
                }
                else if (string.Equals(key, "value", StringComparison.OrdinalIgnoreCase))
                {
                    value = attributeValue;
                }
            }

            if (!string.IsNullOrEmpty(name) && value is not null)
            {
                yield return (name, value);
            }
        }
    }

    private static TokenLifecycle.Grant ParseGrant(byte[] body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            throw new PolestarProviderException("The Polestar token response was malformed.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryProperty(root, out var access, "access_token", "accessToken")
                || access.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(access.GetString()))
            {
                throw new PolestarProviderException("The Polestar token response had no access token.");
            }

            if (TryProperty(root, out var kind, "token_type", "tokenType")
                && kind.ValueKind == JsonValueKind.String
                && !string.Equals(kind.GetString(), "Bearer", StringComparison.OrdinalIgnoreCase))
            {
                throw new PolestarProviderException("The Polestar token response used an unsupported token type.");
            }

            if (!TryProperty(root, out var lifetime, "expires_in", "expiresIn")
                || lifetime.ValueKind != JsonValueKind.Number
                || !lifetime.TryGetDouble(out var expires)
                || !TokenLifetimePolicy.IsValid(expires))
            {
                throw new PolestarProviderException("The Polestar token response was malformed.");
            }

            string? refresh = null;
            if (TryProperty(root, out var rotated, "refresh_token", "refreshToken")
                && rotated.ValueKind == JsonValueKind.String)
            {
                var text = rotated.GetString();
                refresh = string.IsNullOrWhiteSpace(text)
                    || string.Equals(text, "null", StringComparison.OrdinalIgnoreCase) ? null : text;
            }

            return new TokenLifecycle.Grant(access.GetString()!, refresh, expires);
        }
    }

    /// <summary>The consumer grant is OAuth snake_case; the Data Portal M2M endpoint answers
    /// camelCase. Both shapes are the same grant and are accepted explicitly.</summary>
    private static bool TryProperty(
        JsonElement root, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out value))
            {
                return true;
            }
        }

        value = default;
        return false;
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content, int limit, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var collected = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (collected.Length + read > limit)
            {
                throw new PolestarProviderException("Polestar response exceeded the size limit.");
            }

            collected.Write(chunk, 0, read);
        }

        return collected.ToArray();
    }

    private static int RetryAfterSeconds(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        var seconds = retry?.Delta?.TotalSeconds ?? 0;
        if (retry?.Date is { } date)
        {
            seconds = (date - DateTimeOffset.UtcNow).TotalSeconds;
        }

        return (int)Math.Clamp(Math.Ceiling(seconds), 0, MaxRetryAfterSeconds);
    }

    private Dictionary<string, string> AuthorizationQuery(string state, string verifier) => new(StringComparer.Ordinal)
    {
        ["client_id"] = options.MobileClientId,
        ["redirect_uri"] = options.RedirectUri,
        ["response_type"] = "code",
        ["scope"] = ConsumerScope,
        ["state"] = state,
        ["code_challenge"] = Challenge(verifier),
        ["code_challenge_method"] = "S256",
        ["response_mode"] = "query"
    };

    private static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string RandomToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Form(IReadOnlyDictionary<string, string> fields) => string.Join("&",
        fields.Select(field => $"{Uri.EscapeDataString(field.Key)}={Uri.EscapeDataString(field.Value)}"));

    private static Dictionary<string, string> Query(Uri? uri)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (uri is null)
        {
            return result;
        }

        foreach (var segment in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = segment.Split('=', 2);
            if (pair.Length == 2)
            {
                result[Uri.UnescapeDataString(pair[0])] = Uri.UnescapeDataString(pair[1]);
            }
        }

        return result;
    }

    // A callback is only ours when scheme, host, port, path and userinfo all match. Ignoring the
    // port or accepting userinfo would let a look-alike location hand a code to token exchange.
    internal static bool SameEndpoint(Uri actual, Uri expected) =>
        actual.UserInfo.Length == 0
        && actual.Port == expected.Port
        && string.Equals(actual.Scheme, expected.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(actual.Host, expected.Host, StringComparison.OrdinalIgnoreCase)
        && string.Equals(actual.AbsolutePath.TrimEnd('/'), expected.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal);

    private static bool FixedEquals(string left, string right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        var different = 0;
        for (var index = 0; index < left.Length; index++)
        {
            different |= left[index] ^ right[index];
        }

        return different == 0;
    }

    private static string? Property(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    internal static bool TrustedEndpoint(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        return string.Equals(uri.Host, "polestar.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".polestar.com", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keycloak can emit an <c>http</c> hop on a trusted Polestar host. Upgrade the
    /// scheme instead of following a downgrade or losing an otherwise valid sign-in.</summary>
    internal static Uri UpgradeTrustedRedirect(Uri location)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (location.Scheme != Uri.UriSchemeHttp)
        {
            return location;
        }

        var upgraded = new UriBuilder(location)
        {
            Scheme = Uri.UriSchemeHttps,
            Port = -1
        }.Uri;
        return TrustedEndpoint(upgraded.AbsoluteUri) ? upgraded : location;
    }

    private readonly record struct RawResponse(
        HttpStatusCode StatusCode, Uri? Location, byte[] Content, int? RetryAfterSeconds)
    {
        public bool IsSuccess => (int)StatusCode is >= 200 and < 300;
    }
}

/// <summary>The bounded decoder for the Keycloak login page's <c>kcContext</c>. Only an
/// absolute, trusted login action with an <c>/login-actions/</c> path is accepted; JS slash
/// escapes and HTML entities are undone before use. Malformed or oversized fields fail closed.</summary>
internal sealed record KeycloakContext(string LoginAction, string? PageId)
{
    private const int MaxLoginActionLength = 4096;
    private const int MaxPageIdLength = 128;

    private static readonly Regex LoginActionPattern = new(
        "\"loginAction\"\\s*:\\s*\"(?<value>[^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PageIdPattern = new(
        "\"pageId\"\\s*:\\s*\"(?<value>[^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static KeycloakContext? TryDecode(byte[] content)
    {
        if (content.Length == 0)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(content);
        var action = LoginActionPattern.Match(text);
        if (!action.Success)
        {
            return null;
        }

        var rawAction = action.Groups["value"].Value;
        if (rawAction.Length is 0 or > MaxLoginActionLength)
        {
            return null;
        }

        var loginAction = Unescape(rawAction);
        if (loginAction.Length > MaxLoginActionLength
            || !Uri.TryCreate(loginAction, UriKind.Absolute, out var uri)
            || !PolestarHttpTransport.TrustedEndpoint(uri.AbsoluteUri)
            || !uri.AbsolutePath.Contains("/login-actions/", StringComparison.OrdinalIgnoreCase)
            || !TryPageId(text, out var pageId))
        {
            return null;
        }

        return new KeycloakContext(loginAction, pageId);
    }

    internal static string? ReadPageId(byte[] content) =>
        content.Length > 0 && TryPageId(Encoding.UTF8.GetString(content), out var pageId) ? pageId : null;

    private static bool TryPageId(string text, out string? pageId)
    {
        pageId = null;
        var match = PageIdPattern.Match(text);
        if (!match.Success)
        {
            return true;
        }

        var raw = match.Groups["value"].Value;
        if (raw.Length is 0 or > MaxPageIdLength)
        {
            return false;
        }

        pageId = Unescape(raw);
        return pageId.Length is > 0 and <= MaxPageIdLength;
    }

    private static string Unescape(string value) =>
        WebUtility.HtmlDecode(value.Replace("\\/", "/", StringComparison.Ordinal));
}

internal static class PolestarUriExtensions
{
    public static Uri WithQuery(this Uri uri, IReadOnlyDictionary<string, string> values)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var segment in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = segment.Split('=', 2);
            if (pair.Length == 2)
            {
                merged[Uri.UnescapeDataString(pair[0])] = Uri.UnescapeDataString(pair[1]);
            }
        }

        foreach (var value in values)
        {
            merged[value.Key] = value.Value;
        }

        var builder = new UriBuilder(uri);
        builder.Query = string.Join("&",
            merged.Select(value => $"{Uri.EscapeDataString(value.Key)}={Uri.EscapeDataString(value.Value)}"));
        return builder.Uri;
    }
}

/// <summary>A redacted result: counts and provenance only, never a token, VIN or response body.</summary>
public sealed record PolestarLiveSummary(
    int LoginCount,
    int DiscoveryVehicleCount,
    int ObservedReadingCount,
    IReadOnlyList<string> MissingReadings,
    IReadOnlyDictionary<string, ReadingProvenance> Provenance,
    bool QuotaExhausted)
{
    public override string ToString() =>
        $"Polestar live verification: login={LoginCount}, vehicles={DiscoveryVehicleCount}, " +
        $"observed={ObservedReadingCount}, missing={MissingReadings.Count}, quotaExhausted={QuotaExhausted}";
}

/// <summary>Opt-in, read-only live check. One login and one discovery/telemetry read through the
/// provider; it never calls a command surface and never persists a credential.</summary>
internal sealed class LivePolestarVerifier(PolestarHttpTransport transport, PolestarLiveCredentials? credentials = null)
{
    private static readonly TokenLifecycle.Policy Policy = new(_ => 60, TimeSpan.Zero);
    private readonly PolestarHttpTransport transport = transport ?? throw new ArgumentNullException(nameof(transport));
    private readonly PolestarLiveCredentials credentials = credentials ?? PolestarLiveCredentials.FromEnvironment();

    public async Task<PolestarLiveSummary> VerifyAsync(
        bool allowLive, CancellationToken cancellationToken = default)
    {
        if (!allowLive)
        {
            throw new InvalidOperationException("Live Polestar verification requires allowLive: true.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var mobile = await transport.LoginAsync(credentials.Login, credentials.Password, cancellationToken)
            .ConfigureAwait(false);
        var portal = await transport.RequestPortalTokenAsync(cancellationToken).ConfigureAwait(false);
        var tokens = new TokenLifecycle(Policy);
        tokens.Adopt(new TokenLifecycle.Grant(portal.AccessToken, null, portal.ExpiresIn), DateTimeOffset.UtcNow);

        var provider = new PolestarProvider(
            transport, new InMemoryCredentialStore(), tokens, () => DateTimeOffset.UtcNow, PolestarMode.DataPortal);
        var scope = new TripHistoryScope(
            PolestarProvider.ProviderName, credentials.AccountId, credentials.Vin);

        var discovery = await provider.DiscoverAsync(scope, cancellationToken).ConfigureAwait(false);
        var telemetry = await provider.ReadTelemetryAsync(scope, cancellationToken).ConfigureAwait(false);
        return new PolestarLiveSummary(
            LoginCount: string.IsNullOrEmpty(mobile.AccessToken) ? 0 : 1,
            DiscoveryVehicleCount: discovery.Cars.Count,
            ObservedReadingCount: telemetry.Values.Count(reading => reading.Value.HasValue),
            MissingReadings: telemetry.Missing,
            Provenance: telemetry.Provenance,
            QuotaExhausted: telemetry.QuotaExhausted);
    }
}
