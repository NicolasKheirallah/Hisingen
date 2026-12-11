using System.Net;
using System.Text;
using Hisingen.Persistence.Http;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// Production REST and socket transport for <see cref="IHomeAssistantTransport"/>. The access token
/// lives only in this object, is sent as one bearer header and is never logged, persisted or copied
/// into a response body.
/// </summary>
public sealed class HomeAssistantHttpTransport : IHomeAssistantTransport, IDisposable
{
    public const int MaxResponseBytes = 1_048_576;

    /// <summary>Per-request ceiling, enforced even when the supplied client has a longer timeout.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private const string UserAgent = "Hisingen/windows";
    private const string RejectedBody = "{\"message\":\"Home Assistant rejected the request.\"}";

    private readonly Uri baseUri;
    private readonly string token;
    private readonly HttpClient client;
    private readonly TimeSpan requestTimeout;
    private readonly bool ownsClient;
    private readonly string apiPrefix;
    private readonly Uri socketUri;
    private readonly Action<Exception>? report;
    private int disposed;

    /// <summary>Uses the shared policy's Home Assistant client. Callers that manage their own
    /// client pass it in and keep ownership.</summary>
    public HomeAssistantHttpTransport(Uri baseUri, string token, HttpClient? client = null,
        Action<Exception>? report = null)
        : this(baseUri, token,
            client ?? TypedHttpClientFactory.Default.CreateClient(ClientNames.HomeAssistant),
            RequestTimeout, ownsClient: false, report)
    {
    }

    /// <summary>Uses the Home Assistant client supplied by a factory. The factory keeps ownership.</summary>
    public HomeAssistantHttpTransport(Uri baseUri, string token, Func<string, HttpClient> clientFactory,
        Action<Exception>? report = null)
        : this(baseUri, token,
            (clientFactory ?? throw new ArgumentNullException(nameof(clientFactory)))(ClientNames.HomeAssistant),
            RequestTimeout, ownsClient: false, report)
    {
    }

    /// <summary>Exposes the timeout for deterministic tests; the default is <see cref="RequestTimeout"/>.</summary>
    public HomeAssistantHttpTransport(Uri baseUri, string token, HttpClient? client, TimeSpan requestTimeout,
        Action<Exception>? report = null)
        : this(baseUri, token, client, requestTimeout, ownsClient: client is null, report)
    {
    }

    private HomeAssistantHttpTransport(
        Uri baseUri, string token, HttpClient? client, TimeSpan requestTimeout, bool ownsClient,
        Action<Exception>? report = null)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (requestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout), requestTimeout, "Timeout must be positive.");
        }

        ThrowIfPlainHttpRemote(baseUri);
        if (!IsSafeBase(baseUri))
        {
            throw new HomeAssistantException(HomeAssistantError.InvalidAddress);
        }

        this.baseUri = baseUri;
        this.token = token;
        this.requestTimeout = requestTimeout;
        this.ownsClient = ownsClient;
        this.report = report;
        this.client = client ?? new HttpClient { Timeout = requestTimeout };
        apiPrefix = baseUri.AbsolutePath.TrimEnd('/');
        socketUri = WebSocketUri(baseUri);
    }

    /// <summary>Derives the documented websocket endpoint, switching http to ws and https to wss.</summary>
    public static Uri WebSocketUri(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        ThrowIfPlainHttpRemote(address);
        if (!IsSafeBase(address))
        {
            throw new HomeAssistantException(HomeAssistantError.InvalidAddress);
        }

        var path = address.AbsolutePath.TrimEnd('/') + "/api/websocket";
        var builder = new UriBuilder(address)
        {
            Scheme = address.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
            Path = path,
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri;
    }

    /// <summary>A client printed into a log must not leak its token.</summary>
    public override string ToString() => $"HomeAssistantHttpTransport({baseUri.Host}, token=<redacted>)";

    /// <summary>
    /// Sends one REST request. Only the configured host and the Home Assistant API tree are
    /// reachable. HTTP errors become a typed status and a fixed, upstream-free error body; transport
    /// failures throw so the client can classify them as unreachable.
    /// </summary>
    public async Task<HomeAssistantResponse> SendAsync(
        HomeAssistantRequest request, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(HomeAssistantHttpTransport));
        }

        if (!IsAllowedTarget(request.Uri, request.Method))
        {
            return new HomeAssistantResponse(400, RejectedBody);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        try
        {
            using var message = Build(request);
            using var response = await client.SendAsync(
                message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is < 200 or > 299)
            {
                // A rejected HA body is normally replaced so no upstream text can leak a token.
                // The one exception is the component-missing message, which is what lets the plan
                // editor offer installation instead of a generic failure.
                var errorBody = await ReadBoundedAsync(response.Content, MaxResponseBytes, timeout.Token)
                    .ConfigureAwait(false);
                return new HomeAssistantResponse(status, SafeErrorBody(errorBody));
            }

            var body = await ReadBoundedAsync(response.Content, MaxResponseBytes, timeout.Token)
                .ConfigureAwait(false);
            return new HomeAssistantResponse(status, body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A timeout, DNS failure or oversized answer must not surface an upstream message.
            throw new HttpRequestException("Home Assistant could not be reached.");
        }
    }

    private static string SafeErrorBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return RejectedBody;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object
                || !document.RootElement.TryGetProperty("message", out var message)
                || message.ValueKind != System.Text.Json.JsonValueKind.String
                || message.GetString() is not { Length: > 0 } text
                || !text.Contains("service", StringComparison.OrdinalIgnoreCase)
                || (!text.Contains("not found", StringComparison.OrdinalIgnoreCase)
                    && !text.Contains("not_found", StringComparison.OrdinalIgnoreCase)))
            {
                return RejectedBody;
            }

            var safe = new string(text.Where(character => !char.IsControl(character)).Take(200).ToArray());
            return "{\"message\":\"" + System.Text.Json.JsonEncodedText.Encode(safe).ToString() + "\"}";
        }
        catch (System.Text.Json.JsonException)
        {
            return RejectedBody;
        }
    }

    /// <summary>Opens the websocket derived from the configured base address, never an arbitrary URL.</summary>
    public IHomeAssistantSocket OpenSocket(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (Volatile.Read(ref disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(HomeAssistantHttpTransport));
        }

        if (!url.IsAbsoluteUri || !url.Equals(socketUri))
        {
            throw new HomeAssistantException(HomeAssistantError.InvalidAddress);
        }

        return new HomeAssistantWebSocket(url, token, report: report);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        if (ownsClient)
        {
            client.Dispose();
        }
    }

    private HttpRequestMessage Build(HomeAssistantRequest request)
    {
        var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Uri);
        message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        StringContent? content = null;
        if (request.Body is not null)
        {
            content = new StringContent(request.Body, Encoding.UTF8);
            content.Headers.Remove("Content-Type");
            content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
            message.Content = content;
        }

        foreach (var (name, value) in request.Headers)
        {
            if (string.IsNullOrEmpty(value) ||
                name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            message.Headers.TryAddWithoutValidation(name, value);
        }

        // The transport owns the credential. A caller-supplied header is replaced, never forwarded.
        message.Headers.Remove("Authorization");
        message.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        return message;
    }

    private bool IsAllowedTarget(Uri uri, string method)
    {
        if (uri is null || !uri.IsAbsoluteUri || method is not ("GET" or "POST"))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != baseUri.Port ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var path = uri.GetComponents(UriComponents.Path, UriFormat.Unescaped);
        var prefix = apiPrefix.Length == 0 ? string.Empty : apiPrefix;
        var expected = prefix + "/api/";
        if (path.Contains('\\') || path.Contains("..", StringComparison.Ordinal)
            || path.Contains("%", StringComparison.Ordinal))
        {
            return false;
        }

        var comparable = "/" + path.TrimStart('/');
        var insideApi = comparable.StartsWith(expected, StringComparison.Ordinal) ||
            comparable.Equals(expected.TrimEnd('/'), StringComparison.Ordinal);
        if (!insideApi)
        {
            return false;
        }

        if (uri.Query.Length == 0)
        {
            return true;
        }

        // Home Assistant takes return_response as a query flag on a service POST, never as a body
        // key. Allow exactly that query on a service path; every other query stays refused.
        return string.Equals(method, "POST", StringComparison.Ordinal)
            && comparable.StartsWith(expected + "services/", StringComparison.Ordinal)
            && IsServiceResponseQuery(uri.Query);
    }

    private static bool IsServiceResponseQuery(string query) =>
        string.Equals(query, "?return_response", StringComparison.Ordinal) ||
        string.Equals(query, "?return_response=", StringComparison.Ordinal);

    /// <summary>
    /// Plain http would send the bearer token in clear text. It is allowed only when the host is
    /// this computer (localhost, 127.0.0.1 or ::1); any other host must use https.
    /// </summary>
    internal static void ThrowIfPlainHttpRemote(Uri address)
    {
        if (address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttp && !IsLoopbackHost(address))
        {
            throw new HomeAssistantException(HomeAssistantError.Rejected(
                0, "Home Assistant needs an https address unless it runs on this computer."));
        }
    }

    private static bool IsLoopbackHost(Uri address)
    {
        var host = address.Host.Trim('[', ']');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static bool IsSafeBase(Uri address) =>
        address.IsAbsoluteUri &&
        address.Scheme is "http" or "https" &&
        !string.IsNullOrEmpty(address.Host) &&
        string.IsNullOrEmpty(address.UserInfo) &&
        string.IsNullOrEmpty(address.Query) &&
        string.IsNullOrEmpty(address.Fragment) &&
        !address.AbsolutePath.Contains('\\') &&
        !address.AbsolutePath.Contains("..", StringComparison.Ordinal);

    private static async Task<string> ReadBoundedAsync(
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
                throw new HttpRequestException("Home Assistant response exceeded the size limit.");
            }

            collected.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(collected.GetBuffer(), 0, (int)collected.Length);
    }
}
