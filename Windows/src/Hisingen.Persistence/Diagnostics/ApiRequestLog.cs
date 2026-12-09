using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Hisingen.Persistence.Diagnostics;

/// <summary>One redacted request line. Vehicle tags are hashes and never rendered.</summary>
public sealed record ApiLogEntry(
    DateTimeOffset At,
    string Method,
    string Path,
    int Status,
    TimeSpan Duration,
    IReadOnlyList<string> VehicleTags)
{
    public string Line => string.Create(
        CultureInfo.InvariantCulture,
        $"{At.ToLocalTime():HH:mm:ss} {Method} {Path} {Status} {Duration.TotalMilliseconds:0} ms");
}

/// <summary>
/// A bounded, thread-safe ring of API request outcomes for the Settings inspector. The visible
/// line contains only method, path, status and duration. Query strings are discarded before the
/// entry exists; VIN-shaped path segments are replaced with <c>[vin]</c> and their keyed hashes are
/// kept only to erase a vehicle's rows. No token, header, body, coordinate or address is stored.
/// </summary>
public sealed class ApiRequestLog
{
    public const int DefaultCapacity = 256;

    private static readonly Regex VinSegment = new(
        @"^[A-HJ-NPR-Z0-9]{17}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex CoordinateSegment = new(
        @"^-?\d{1,3}(?:\.\d{2,})?(?:_|,|%2C)?-?\d{1,3}(?:\.\d{2,})?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly object gate = new();
    private readonly Queue<ApiLogEntry> entries;
    private readonly int capacity;

    public ApiRequestLog(int capacity = DefaultCapacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be positive.");
        }

        this.capacity = capacity;
        entries = new Queue<ApiLogEntry>(capacity);
    }

    /// <summary>The process instance the Settings inspector clears; tests use their own log.</summary>
    public static ApiRequestLog? Current { get; set; }

    public int Count
    {
        get { lock (gate) return entries.Count; }
    }

    /// <summary>Oldest-to-newest renderings, safe to show without further masking.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (gate)
            {
                return entries.Select(entry => entry.Line).ToArray();
            }
        }
    }

    public void Record(
        string method,
        Uri? requestUri,
        int statusCode,
        TimeSpan duration,
        string? vehicleVin = null)
    {
        if (string.IsNullOrWhiteSpace(method))
        {
            return;
        }

        var tags = new List<string>();
        var path = SafePath(requestUri, tags);
        if (!string.IsNullOrWhiteSpace(vehicleVin))
        {
            tags.Add(VehicleTag(vehicleVin));
        }

        var entry = new ApiLogEntry(
            DateTimeOffset.UtcNow,
            method.Trim().ToUpperInvariant(),
            path,
            statusCode,
            duration < TimeSpan.Zero ? TimeSpan.Zero : duration,
            tags.Distinct(StringComparer.Ordinal).ToArray());
        lock (gate)
        {
            entries.Enqueue(entry);
            while (entries.Count > capacity)
            {
                entries.Dequeue();
            }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
        }
    }

    /// <summary>Removes every request whose path named this VIN. Returns the removed count.</summary>
    public int EraseVehicle(string vin)
    {
        if (string.IsNullOrWhiteSpace(vin))
        {
            return 0;
        }

        var tag = VehicleTag(vin);
        lock (gate)
        {
            var keep = entries.Where(entry =>
                !entry.VehicleTags.Contains(tag, StringComparer.Ordinal)).ToArray();
            var removed = entries.Count - keep.Length;
            entries.Clear();
            foreach (var entry in keep)
            {
                entries.Enqueue(entry);
            }

            return removed;
        }
    }

    /// <summary>A stable, non-reversible selection key; it never appears in a rendered line.</summary>
    public static string VehicleTag(string vin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        var normalized = vin.Trim().ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static string SafePath(Uri? requestUri, List<string> tags)
    {
        if (requestUri is null)
        {
            return "/";
        }

        var raw = requestUri.IsAbsoluteUri
            ? requestUri.AbsolutePath
            : requestUri.OriginalString.Split('?', '#')[0];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "/";
        }

        var segments = raw.Split('/');
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            if (VinSegment.IsMatch(segment))
            {
                tags.Add(VehicleTag(segment));
                segments[index] = "[vin]";
                continue;
            }

            // A coordinate pair, a long identifier or an opaque token segment keeps its shape
            // only; none of these values may reach the visible line.
            if (CoordinateSegment.IsMatch(segment) || segment.Length > 48
                || segment.Length >= 20 && segment.All(character =>
                    char.IsAsciiLetterOrDigit(character)
                    || character is '_' or '+' or '.' or '/' or '=' or '-'))
            {
                segments[index] = "[redacted]";
            }
        }

        var path = string.Join('/', segments);
        return path.Length <= 240 ? path : path[..240] + "…";
    }
}

/// <summary>
/// Records one line per request without reading headers, bodies or query strings. A failed send is
/// recorded with status 0 so the inspector shows the attempt, not an exception message.
/// </summary>
public sealed class ApiRequestLogHandler : DelegatingHandler
{
    private readonly ApiRequestLog log;

    public ApiRequestLogHandler(ApiRequestLog log)
    {
        this.log = log ?? throw new ArgumentNullException(nameof(log));
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            log.Record(
                request.Method.Method,
                request.RequestUri,
                (int)response.StatusCode,
                Elapsed(started));
            return response;
        }
        catch
        {
            log.Record(request.Method.Method, request.RequestUri, 0, Elapsed(started));
            throw;
        }
    }

    private static TimeSpan Elapsed(long started) =>
        Stopwatch.GetElapsedTime(started);
}
