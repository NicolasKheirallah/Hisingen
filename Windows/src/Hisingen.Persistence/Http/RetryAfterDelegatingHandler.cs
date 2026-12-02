using System.Net;
using System.Net.Http.Headers;

namespace Hisingen.Persistence.Http;

/// <summary>
/// The single Retry-After policy. It retries one GET after a 429 that carries a usable
/// Retry-After within the named client's delay budget. Writes, gRPC commands and responses
/// without a usable Retry-After pass through untouched, so command outcomes do not change.
/// </summary>
internal sealed class RetryAfterDelegatingHandler : DelegatingHandler
{
    private readonly TimeSpan maxDelay;

    public RetryAfterDelegatingHandler(HttpMessageHandler innerHandler, TimeSpan maxDelay)
        : base(innerHandler) => this.maxDelay = maxDelay;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!ShouldRetry(request, response, out var delay))
        {
            return response;
        }

        response.Dispose();
        using var retry = Clone(request);
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }

        return await base.SendAsync(retry, cancellationToken).ConfigureAwait(false);
    }

    private bool ShouldRetry(HttpRequestMessage request, HttpResponseMessage response, out TimeSpan delay)
    {
        delay = default;
        if (request.Method != HttpMethod.Get || request.Content is not null
            || response.StatusCode != HttpStatusCode.TooManyRequests || maxDelay <= TimeSpan.Zero)
        {
            return false;
        }

        var parsed = ParseRetryAfter(response.Headers, DateTimeOffset.UtcNow);
        if (parsed is not { } value || value < TimeSpan.Zero || value > maxDelay)
        {
            return false;
        }

        delay = value;
        return true;
    }

    /// <summary>Delta or HTTP-date form; an elapsed date is an immediate retry.</summary>
    internal static TimeSpan? ParseRetryAfter(HttpResponseHeaders headers, DateTimeOffset now)
    {
        var retry = headers.RetryAfter;
        if (retry?.Delta is { } delta)
        {
            return delta;
        }

        if (retry?.Date is { } date)
        {
            var remaining = date - now;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return null;
    }

    private static HttpRequestMessage Clone(HttpRequestMessage request)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy
        };
        foreach (var (name, values) in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(name, values);
        }

        foreach (var option in request.Options)
        {
            copy.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        }

        return copy;
    }
}
