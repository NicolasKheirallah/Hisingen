using System.Globalization;
using System.Text;

namespace Hisingen.Persistence.Energy;

/// <summary>One vendor token and the lifetime the vendor gave it. A token printed into a log must
/// not leak its value, so <see cref="ToString"/> names only the lifetime.</summary>
public readonly record struct DirectChargerToken(string Value, TimeSpan Lifetime)
{
    public override string ToString() => $"DirectChargerToken({Lifetime.TotalSeconds:0}s)";
}

/// <summary>
/// Signs in once, reuses the token until shortly before it expires, and signs in again once when
/// the vendor says the token is no longer good. Every request goes through the same price/HTTP
/// seam the other energy adapters use, so tests answer from a route table and nothing real is
/// called.
/// </summary>
internal sealed class DirectChargerSession
{
    /// <summary>A token is renewed this long before the vendor says it ends, so a request in
    /// flight does not carry one that dies on the way.</summary>
    public static readonly TimeSpan RenewalMargin = TimeSpan.FromMinutes(2);

    /// <summary>How long a refused sign-in is not repeated. Charger refreshes run every few
    /// seconds to minutes, and repeating a wrong password that often locks vendor accounts.</summary>
    public static readonly TimeSpan RefusedSignInBackoff = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan ThrottledSignInBackoff = TimeSpan.FromMinutes(5);

    private readonly Uri baseUrl;
    private readonly IPriceTransport transport;
    private readonly Func<DateTimeOffset> now;
    private readonly Func<CancellationToken, Task<DirectChargerToken>> authenticate;
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? token;
    private DateTimeOffset expiry;
    private (DirectChargerFailure Failure, DateTimeOffset Until, TimeSpan Duration)? refusal;

    public DirectChargerSession(
        Uri baseUrl, IPriceTransport transport, Func<DateTimeOffset> now,
        Func<CancellationToken, Task<DirectChargerToken>> authenticate)
    {
        this.baseUrl = baseUrl ?? throw new ArgumentNullException(nameof(baseUrl));
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.now = now ?? throw new ArgumentNullException(nameof(now));
        this.authenticate = authenticate ?? throw new ArgumentNullException(nameof(authenticate));
    }

    public Uri BaseUrl => baseUrl;

    public async Task<string> DataAsync(
        string method, string path, IReadOnlyList<(string Name, string Value)>? query = null,
        string? jsonBody = null, CancellationToken cancellationToken = default)
    {
        var bearer = await CurrentTokenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await PerformAsync(method, path, query, jsonBody, bearer, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DirectChargerException error) when (error.Failure == DirectChargerFailure.Unauthorized)
        {
            Forget(bearer);
            var refreshed = await CurrentTokenAsync(cancellationToken).ConfigureAwait(false);
            return await PerformAsync(method, path, query, jsonBody, refreshed, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public void SignOut()
    {
        token = null;
        expiry = default;
        refusal = null;
    }

    private async Task<string> CurrentTokenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (token is { Length: > 0 } held && expiry > now())
        {
            return held;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (token is { Length: > 0 } raced && expiry > now())
            {
                return raced;
            }

            // The upper bound keeps a clock stepped backwards from extending the wait.
            if (refusal is { } held2 && held2.Until > now() && held2.Until - now() <= held2.Duration)
            {
                throw new DirectChargerException(held2.Failure);
            }

            DirectChargerToken fresh;
            try
            {
                fresh = await authenticate(cancellationToken).ConfigureAwait(false);
            }
            catch (DirectChargerException error)
            {
                TimeSpan? wait = error.Failure switch
                {
                    DirectChargerFailure.Unauthorized or DirectChargerFailure.Forbidden => RefusedSignInBackoff,
                    DirectChargerFailure.RateLimited => error.RetryAfter ?? ThrottledSignInBackoff,
                    _ => null
                };
                refusal = wait is { } pause ? (error.Failure, now() + pause, pause) : null;
                throw;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                throw new DirectChargerException(DirectChargerFailure.Unreachable);
            }

            if (string.IsNullOrEmpty(fresh.Value) || fresh.Lifetime <= TimeSpan.Zero)
            {
                throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
            }

            refusal = null;
            token = fresh.Value;
            var margin = TimeSpan.FromTicks(Math.Min(fresh.Lifetime.Ticks / 2, RenewalMargin.Ticks));
            expiry = now() + fresh.Lifetime - margin;
            return fresh.Value;
        }
        finally
        {
            gate.Release();
        }
    }

    private void Forget(string used)
    {
        if (string.Equals(token, used, StringComparison.Ordinal))
        {
            token = null;
            expiry = default;
        }
    }

    private async Task<string> PerformAsync(
        string method, string path, IReadOnlyList<(string Name, string Value)>? query,
        string? jsonBody, string bearer, CancellationToken cancellationToken)
    {
        var request = BuildRequest(method, path, query, jsonBody, bearer);
        var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        Check(response.StatusCode, response.Body, response.RetryAfter);
        return response.Body ?? string.Empty;
    }

    private PriceRequest BuildRequest(
        string method, string path, IReadOnlyList<(string Name, string Value)>? query,
        string? jsonBody, string bearer)
    {
        var address = BuildUri(baseUrl, path, query);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json",
            ["Authorization"] = "Bearer " + bearer
        };
        if (jsonBody is not null)
        {
            headers["Content-Type"] = "application/json";
        }

        return new PriceRequest(method, address, headers, jsonBody);
    }

    /// <summary>A request stays on the vendor's own host and https. A path cannot change either.</summary>
    internal static Uri BuildUri(
        Uri baseUrl, string path, IReadOnlyList<(string Name, string Value)>? query = null)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith('/') || path.Contains("//", StringComparison.Ordinal)
            || path.Contains("..", StringComparison.Ordinal))
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        var queryText = query is { Count: > 0 }
            ? "?" + string.Join("&", query.Select(item =>
                Uri.EscapeDataString(item.Name) + "=" + Uri.EscapeDataString(item.Value)))
            : string.Empty;
        if (!Uri.TryCreate(baseUrl.AbsoluteUri.TrimEnd('/') + path + queryText, UriKind.Absolute, out var address)
            || !string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            || !string.Equals(address.IdnHost, baseUrl.IdnHost, StringComparison.OrdinalIgnoreCase)
            || address.IsDefaultPort != baseUrl.IsDefaultPort)
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        return address;
    }

    private async Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new DirectChargerException(DirectChargerFailure.Unreachable);
        }
    }

    /// <summary>Maps a vendor answer to a failure without echoing a header or a body.</summary>
    internal static void Check(int statusCode, string? body, TimeSpan? retryAfter = null)
    {
        switch (statusCode)
        {
            case >= 200 and <= 299:
                return;
            case 401:
                throw new DirectChargerException(DirectChargerFailure.Unauthorized);
            case 403:
                throw new DirectChargerException(DirectChargerFailure.Forbidden);
            case 404:
                throw new DirectChargerException(DirectChargerFailure.NotFound);
            case 429:
                throw new DirectChargerException(DirectChargerFailure.RateLimited, statusCode: 429,
                    retryAfter: retryAfter > TimeSpan.Zero ? retryAfter : null);
            default:
                throw new DirectChargerException(
                    DirectChargerFailure.Rejected, VendorMessage(body), statusCode);
        }
    }

    /// <summary>Only the vendor's own detail, title or message text is passed on.</summary>
    internal static string VendorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                foreach (var name in new[] { "detail", "title", "message", "Message" })
                {
                    if (root.TryGetProperty(name, out var value)
                        && value.ValueKind == System.Text.Json.JsonValueKind.String
                        && value.GetString() is { Length: > 0 } text)
                    {
                        return text.Length <= 240 ? text : text[..240];
                    }
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // A vendor error can be plain text; it is still not repeated verbatim.
        }

        return string.Empty;
    }

    internal static string FormatDate(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static DateTimeOffset? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return parsed;
        }

        // The vendors sometimes leave the zone off. They mean UTC.
        var trimmed = text.Trim();
        if (!trimmed.EndsWith('Z') && !trimmed.Contains('+', StringComparison.Ordinal))
        {
            var bare = trimmed.Split('.')[0];
            if (DateTimeOffset.TryParse(bare + "Z", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var implied))
            {
                return implied;
            }
        }

        return null;
    }

    internal static double? Double(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : null;

    internal static int? Integer(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : null;

    internal static string FormBody(IReadOnlyList<(string Name, string Value)> fields)
    {
        var body = new StringBuilder();
        foreach (var (name, value) in fields)
        {
            if (body.Length > 0)
            {
                body.Append('&');
            }

            body.Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value));
        }

        return body.ToString();
    }
}

/// <summary>Lenient reading of values the vendors send as a string, a number or a boolean.</summary>
internal static class DirectChargerJson
{
    public static double? Double(System.Text.Json.JsonElement value) => value.ValueKind switch
    {
        System.Text.Json.JsonValueKind.Number when value.TryGetDouble(out var number)
            && double.IsFinite(number) => number,
        System.Text.Json.JsonValueKind.String => DirectChargerSession.Double(value.GetString()),
        _ => null
    };

    public static bool? Bool(System.Text.Json.JsonElement value) => value.ValueKind switch
    {
        System.Text.Json.JsonValueKind.True => true,
        System.Text.Json.JsonValueKind.False => false,
        System.Text.Json.JsonValueKind.Number when value.TryGetInt32(out var number) => number != 0,
        System.Text.Json.JsonValueKind.String => value.GetString()?.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "on" => true,
            "false" or "0" or "off" => false,
            _ => null
        },
        _ => null
    };

    public static DateTimeOffset? Date(System.Text.Json.JsonElement value) => value.ValueKind switch
    {
        System.Text.Json.JsonValueKind.String => DirectChargerSession.ParseDate(value.GetString()),
        System.Text.Json.JsonValueKind.Number when value.TryGetInt64(out var epoch) => Epoch(epoch),
        _ => null
    };

    public static DateTimeOffset? Epoch(long value)
    {
        if (value <= 0)
        {
            return null;
        }

        var seconds = value >= 10_000_000_000 ? value / 1_000d : value;
        return seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1_000))
            : null;
    }

    public static string? String(System.Text.Json.JsonElement value) =>
        value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;

    public static System.Text.Json.JsonElement Property(
        System.Text.Json.JsonElement parent, string name) =>
        parent.ValueKind == System.Text.Json.JsonValueKind.Object
        && parent.TryGetProperty(name, out var value) ? value : default;

    /// <summary>Zaptec's own documentation is PascalCase in places and its schema camelCase.</summary>
    public static System.Text.Json.JsonElement AnyProperty(
        System.Text.Json.JsonElement parent, string name)
    {
        if (parent.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return default;
        }

        if (parent.TryGetProperty(name, out var direct))
        {
            return direct;
        }

        foreach (var property in parent.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return default;
    }
}
