using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hisingen.Domain;

/// <summary>The three ways Polestar telemetry can be wired, mirroring the source's connection mode.</summary>
/// <remarks>
/// Consumer is the Polestar ID GraphQL/gRPC surface. Data Portal is the read-only EU Data Act
/// M2M surface. Augmented pairs the two: the portal serves read telemetry and the consumer
/// adapter supplies identity, software, connectivity and remote controls.
/// </remarks>
public enum PolestarTelemetryMode
{
    Consumer,
    DataPortal,
    Augmented
}

/// <summary>Which transport answered a field, so a mode can decide whether it is live or an overlay.</summary>
public enum TelemetryChannel
{
    ConsumerGraphQL,
    ConsumerGrpc,
    DataPortal,
    FallbackOverlay
}

/// <summary>Where a decoded value came from. Never infer this from the value itself.</summary>
public enum ReadingProvenance
{
    Unavailable,
    Cached,
    Observed
}

/// <summary>
/// One decoded reading and its provenance. <see cref="Value"/> is null exactly when the
/// provenance is <see cref="ReadingProvenance.Unavailable"/>: a missing, null or unknown wire
/// field is never represented by 0 or false.
/// </summary>
public readonly record struct ProvenanceValue<T>(T? Value, ReadingProvenance Provenance)
{
    public static ProvenanceValue<T> Observed(T value) => new(value, ReadingProvenance.Observed);

    public static ProvenanceValue<T> Cached(T value) => new(value, ReadingProvenance.Cached);

    public static ProvenanceValue<T> Unavailable() => new(default, ReadingProvenance.Unavailable);

    public bool IsAvailable => Provenance != ReadingProvenance.Unavailable && Value is not null;

    public bool IsObserved => Provenance == ReadingProvenance.Observed;

    public bool IsCached => Provenance == ReadingProvenance.Cached;
}

/// <summary>A vehicle from <c>getConsumerCarsV2</c>, with provenance on every field.</summary>
public readonly record struct ConsumerCarTelemetry(
    ProvenanceValue<string> Vin,
    ProvenanceValue<string> InternalVehicleIdentifier,
    ProvenanceValue<string> ModelName,
    ProvenanceValue<string> ModelYear,
    ProvenanceValue<string> RegistrationNo,
    ProvenanceValue<string> Pno34,
    ProvenanceValue<string> StructureWeek);

/// <summary>Pure Polestar decoding primitives shared by the Windows port.</summary>
public static class PolestarTelemetry
{
    /// <summary>
    /// Whether a present field from <paramref name="channel"/> is a live reading under
    /// <paramref name="mode"/>. The portal is the telemetry primary on Data Portal and Augmented;
    /// the consumer surface is the primary only in Consumer mode. Anything else is an overlay.
    /// </summary>
    public static ReadingProvenance ProvenanceFor(PolestarTelemetryMode mode, TelemetryChannel channel)
    {
        if (channel == TelemetryChannel.FallbackOverlay)
        {
            return ReadingProvenance.Cached;
        }

        return mode switch
        {
            PolestarTelemetryMode.Consumer => channel == TelemetryChannel.DataPortal
                ? ReadingProvenance.Cached
                : ReadingProvenance.Observed,
            _ => channel == TelemetryChannel.DataPortal
                ? ReadingProvenance.Observed
                : ReadingProvenance.Cached
        };
    }

    public static GraphQLFieldDecoder Decoder(PolestarTelemetryMode mode, TelemetryChannel channel) =>
        new(mode, channel);

    /// <summary>
    /// Reads the <c>data.getConsumerCarsV2</c> array of a GraphQL response. A missing, null or
    /// non-array payload yields no cars; individual fields are decoded independently so one
    /// unknown field does not discard the rest of the vehicle.
    /// </summary>
    public static IReadOnlyList<ConsumerCarTelemetry> DecodeConsumerCars(
        JsonElement response, GraphQLFieldDecoder decoder)
    {
        if (response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("getConsumerCarsV2", out var cars)
            || cars.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<ConsumerCarTelemetry>();
        foreach (var car in cars.EnumerateArray())
        {
            result.Add(new ConsumerCarTelemetry(
                decoder.String(car, "vin"),
                decoder.String(car, "internalVehicleIdentifier"),
                decoder.String(car, "modelName"),
                decoder.FlexibleString(car, "modelYear"),
                decoder.String(car, "registrationNo"),
                decoder.String(car, "pno34"),
                decoder.FlexibleString(car, "structureWeek")));
        }

        return result;
    }
}

/// <summary>How a GraphQL <c>errors</c> array affects the response.</summary>
public enum GraphQLErrorClass
{
    None,
    Partial,
    Authentication,
    Fatal
}

/// <summary>
/// Classified GraphQL errors. Summaries carry only a code and path: the backend has echoed
/// account details in free-text messages before, so message text never leaves this decoder.
/// </summary>
public readonly record struct GraphQLErrorSummary(
    GraphQLErrorClass Class, IReadOnlyList<string> Summaries)
{
    public bool IsAuthentication => Class == GraphQLErrorClass.Authentication;

    public bool IsFatal => Class == GraphQLErrorClass.Fatal;

    public bool IsPartial => Class == GraphQLErrorClass.Partial;
}

/// <summary>
/// The source's GraphQL error rule: an authentication error with no data is a dead bearer and
/// earns one forced refresh; other no-data errors are fatal; with data present, each field is
/// decoded independently and the rejected fields are reported as a partial warning.
/// </summary>
public static class GraphQLResponseInspector
{
    private const int MaxSummaries = 5;

    private static readonly HashSet<string> AuthenticationCodes =
        new(["UNAUTHENTICATED", "UNAUTHORIZED", "UNAUTHORIZED_EXCEPTION", "401"],
            StringComparer.OrdinalIgnoreCase);

    public static GraphQLErrorSummary Inspect(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("errors", out var errors)
            || errors.ValueKind != JsonValueKind.Array)
        {
            return new GraphQLErrorSummary(GraphQLErrorClass.None, []);
        }

        var summaries = new List<string>();
        var authentication = false;
        var count = 0;
        foreach (var error in errors.EnumerateArray())
        {
            if (error.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            count++;
            var code = Text(error, "code") ?? Code(error, "extensions");
            var path = Path(error, "path");
            if (summaries.Count < MaxSummaries)
            {
                summaries.Add(string.IsNullOrEmpty(path)
                    ? $"code:{code ?? "unknown"}"
                    : $"code:{code ?? "unknown"}@path:{path}");
            }

            // A field-scoped rejection is not a dead session: GraphQL reuses the same wording
            // for a newly restricted field, so only root errors may end the bearer.
            if (string.IsNullOrEmpty(path) && IsAuthentication(code, Text(error, "message")))
            {
                authentication = true;
            }
        }

        if (count == 0)
        {
            return new GraphQLErrorSummary(GraphQLErrorClass.None, []);
        }

        var hasData = response.TryGetProperty("data", out var data)
            && data.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        var classification = hasData
            ? GraphQLErrorClass.Partial
            : authentication
                ? GraphQLErrorClass.Authentication
                : GraphQLErrorClass.Fatal;
        return new GraphQLErrorSummary(classification, summaries);
    }

    private static bool IsAuthentication(string? code, string? message)
    {
        if (!string.IsNullOrEmpty(code) && AuthenticationCodes.Contains(code))
        {
            return true;
        }

        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        return message.Contains("not authenticated", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unauthenticated", StringComparison.OrdinalIgnoreCase)
            || message.Contains("not authorized", StringComparison.OrdinalIgnoreCase)
            || message.Contains("invalid token", StringComparison.OrdinalIgnoreCase)
            || message.Contains("token has expired", StringComparison.OrdinalIgnoreCase);
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? Code(JsonElement error, string container)
    {
        if (!error.TryGetProperty(container, out var extensions)
            || extensions.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return Text(extensions, "code");
    }

    private static string? Path(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var part in value.EnumerateArray())
        {
            parts.Add(part.ValueKind switch
            {
                JsonValueKind.String => part.GetString() ?? string.Empty,
                JsonValueKind.Number => part.GetRawText(),
                _ => string.Empty
            });
        }

        return parts.Count == 0 ? null : string.Join('.', parts);
    }
}

/// <summary>
/// Decodes GraphQL JSON fields from a sanitized <see cref="JsonElement"/>. Missing, null and
/// type-mismatched fields produce <see cref="ReadingProvenance.Unavailable"/> with a null value;
/// no zero or false is ever used as a stand-in.
/// </summary>
public sealed class GraphQLFieldDecoder
{
    private readonly ReadingProvenance _present;

    public GraphQLFieldDecoder(PolestarTelemetryMode mode, TelemetryChannel channel)
        : this(PolestarTelemetry.ProvenanceFor(mode, channel))
    {
    }

    public GraphQLFieldDecoder(ReadingProvenance presentProvenance)
    {
        _present = presentProvenance;
    }

    private ProvenanceValue<T> Present<T>(T value) => new(value, _present);

    private static ProvenanceValue<T> Missing<T>() => ProvenanceValue<T>.Unavailable();

    public ProvenanceValue<string> String(JsonElement parent, string field)
    {
        if (!TryField(parent, field, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return Missing<string>();
        }

        var value = element.GetString();
        return value is null ? Missing<string>() : Present(value);
    }

    public ProvenanceValue<int> Int(JsonElement parent, string field)
    {
        if (!TryField(parent, field, out var element) || element.ValueKind != JsonValueKind.Number)
        {
            return Missing<int>();
        }

        return element.TryGetInt32(out var value) ? Present(value) : Missing<int>();
    }

    public ProvenanceValue<double> Double(JsonElement parent, string field)
    {
        if (!TryField(parent, field, out var element) || element.ValueKind != JsonValueKind.Number
            || !element.TryGetDouble(out var value) || !double.IsFinite(value))
        {
            return Missing<double>();
        }

        return Present(value);
    }

    public ProvenanceValue<bool> Bool(JsonElement parent, string field)
    {
        if (!TryField(parent, field, out var element))
        {
            return Missing<bool>();
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => Present(true),
            JsonValueKind.False => Present(false),
            _ => Missing<bool>()
        };
    }

    /// <summary>The source's StringOrInt wire shape: a string, or an integer rendered as text.</summary>
    public ProvenanceValue<string> FlexibleString(JsonElement parent, string field)
    {
        if (!TryField(parent, field, out var element))
        {
            return Missing<string>();
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var value = element.GetString();
            return value is null ? Missing<string>() : Present(value);
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number))
        {
            return Present(number.ToString(CultureInfo.InvariantCulture));
        }

        return Missing<string>();
    }

    /// <summary>
    /// The source's FlexibleInt wire shape: an integer, a finite number truncated toward zero,
    /// or a parseable string. Anything else stays unavailable.
    /// </summary>
    public ProvenanceValue<int> FlexibleInt(JsonElement parent, string field)
    {
        if (!TryField(parent, field, out var element))
        {
            return Missing<int>();
        }

        if (element.ValueKind == JsonValueKind.Number)
        {
            if (element.TryGetInt32(out var number))
            {
                return Present(number);
            }

            if (element.TryGetDouble(out var value) && double.IsFinite(value))
            {
                var truncated = Math.Truncate(value);
                if (truncated >= int.MinValue && truncated <= int.MaxValue)
                {
                    return Present((int)truncated);
                }
            }

            return Missing<int>();
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            return text is not null
                && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? Present(parsed)
                : Missing<int>();
        }

        return Missing<int>();
    }

    private static bool TryField(JsonElement parent, string field, out JsonElement element)
    {
        element = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(field, out element);
    }
}

/// <summary>Outcome of one bounded gRPC frame read.</summary>
public enum GrpcFrameStatus
{
    Success,
    Incomplete,
    Compressed,
    Oversized,
    Invalid
}

/// <summary>The message bytes from one frame and whether the frame carried a trailer.</summary>
public readonly record struct GrpcFrameResult(GrpcFrameStatus Status, byte[] Message, bool HasTrailer)
{
    public bool IsSuccess => Status == GrpcFrameStatus.Success;
}

/// <summary>
/// Bounded decoder for gRPC-style framing: one compressed flag, four big-endian length bytes,
/// then the message. A declared length beyond <see cref="MaxFrameBytes"/> is rejected before any
/// message buffer is allocated, mirroring the source's frame and protobuf codecs.
/// </summary>
public static class GrpcFrameDecoder
{
    public const int PrefixLength = 5;
    public const int MaxFrameBytes = 2_000_000;
    public const byte CompressedFlag = 0x01;
    public const byte TrailerFlag = 0x80;

    public static GrpcFrameResult Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < PrefixLength)
        {
            return new GrpcFrameResult(GrpcFrameStatus.Incomplete, [], false);
        }

        var flags = bytes[0];
        if ((flags & unchecked((byte)~(CompressedFlag | TrailerFlag))) != 0)
        {
            return new GrpcFrameResult(GrpcFrameStatus.Invalid, [], false);
        }

        // The client advertises identity encoding, so a compressed frame means the server
        // ignored it and nothing in this decoder can be trusted to be a plain message.
        if ((flags & CompressedFlag) != 0)
        {
            return new GrpcFrameResult(GrpcFrameStatus.Compressed, [], false);
        }

        var declared = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(1, 4));
        if (declared > MaxFrameBytes)
        {
            return new GrpcFrameResult(GrpcFrameStatus.Oversized, [], false);
        }

        var length = (int)declared;
        if (bytes.Length - PrefixLength < length)
        {
            return new GrpcFrameResult(GrpcFrameStatus.Incomplete, [], false);
        }

        var message = bytes.Slice(PrefixLength, length).ToArray();
        return new GrpcFrameResult(GrpcFrameStatus.Success, message, (flags & TrailerFlag) != 0);
    }
}

/// <summary>One terminal gRPC status decoded from a trailer frame.</summary>
public readonly record struct GrpcTrailer(
    int? Status, string? Message, IReadOnlyDictionary<string, string> Fields)
{
    public bool HasStatus => Status is not null;

    public bool IsSuccess => Status == 0;
}

/// <summary>
/// Bounded decoder for the sanitized HTTP/2 trailer text carried in a trailers-only frame.
/// Keys are lower-cased, <c>grpc-message</c> is percent-decoded, and an absent or out-of-range
/// status is left unset so the caller rejects the exchange instead of treating trailer bytes as
/// a message.
/// </summary>
public static class GrpcTrailerDecoder
{
    public const int MaxTrailerBytes = 16 * 1024;
    public const int MaxFields = 32;
    public const int MaxStatus = 16;

    public static GrpcTrailer Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxTrailerBytes)
        {
            return new GrpcTrailer(null, null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var text = Encoding.UTF8.GetString(bytes);
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (fields.Count >= MaxFields)
            {
                break;
            }

            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            var name = line[..separator].Trim().ToLowerInvariant();
            var value = line[(separator + 1)..].Trim();
            if (name.Length == 0 || value.Length == 0)
            {
                continue;
            }

            fields[name] = value.Length > 512 ? value[..512] : value;
        }

        int? status = null;
        if (fields.TryGetValue("grpc-status", out var raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)
            && code is >= 0 and <= MaxStatus)
        {
            status = code;
        }

        string? message = null;
        if (fields.TryGetValue("grpc-message", out var encoded) && encoded.Length > 0)
        {
            try
            {
                message = Uri.UnescapeDataString(encoded);
            }
            catch (UriFormatException)
            {
                message = encoded;
            }
        }

        return new GrpcTrailer(status, message, fields);
    }
}

/// <summary>
/// Streaming counterpart to <see cref="GrpcFrameDecoder"/>. Stages at most one prefix plus the
/// largest frame the decoder would accept, so a hostile length cannot grow the buffer without
/// bound.
/// </summary>
public sealed class GrpcFrameReader
{
    private readonly List<byte> _buffer = new(GrpcFrameDecoder.PrefixLength);

    public int BufferedBytes => _buffer.Count;

    public void Push(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if (_buffer.Count >= GrpcFrameDecoder.PrefixLength + GrpcFrameDecoder.MaxFrameBytes)
            {
                break;
            }

            _buffer.Add(value);
        }
    }

    /// <summary>
    /// Returns true when a frame completed or was rejected; false while more bytes are needed.
    /// On a rejection the prefix is consumed so a later push is not blocked by the bad frame.
    /// </summary>
    public bool TryRead(out GrpcFrameResult result)
    {
        result = GrpcFrameDecoder.Decode(_buffer.ToArray());
        if (result.Status == GrpcFrameStatus.Incomplete)
        {
            return false;
        }

        var consumed = GrpcFrameDecoder.PrefixLength;
        if (result.IsSuccess)
        {
            consumed += result.Message.Length;
        }

        _buffer.RemoveRange(0, Math.Min(consumed, _buffer.Count));
        return true;
    }
}

/// <summary>The counter state a caller may persist between runs. An older day simply refills
/// on the next reservation, so restoring yesterday's snapshot is safe.</summary>
public readonly record struct PolestarQuotaBudgetState(
    string Day, int UsedCalls, DateTimeOffset? RetryAfterUntil);

/// <summary>
/// The portal's 10,000-calls-per-UTC-day budget. The counter is bounded: a reserved call is
/// never returned, a spent day hard-stops until the next UTC midnight, and a captured
/// Retry-After holds the counter even if the day has not rolled over. The provider owns the
/// counter but the caller may persist its <see cref="Snapshot"/> so a restart does not reset
/// the day's spend.
/// </summary>
public sealed class PolestarQuotaBudget
{
    public const int DailyCallLimit = 10_000;
    public const int MaxRetryAfterSeconds = 86_400;

    private readonly object gate = new();
    private string day = string.Empty;
    private int used;
    private DateTimeOffset? retryAfterUntil;

    public PolestarQuotaBudget()
    {
    }

    /// <summary>Continues from a state read back from the preference or state store.</summary>
    public PolestarQuotaBudget(PolestarQuotaBudgetState state)
    {
        day = state.Day ?? string.Empty;
        used = Math.Clamp(state.UsedCalls, 0, DailyCallLimit);
        retryAfterUntil = state.RetryAfterUntil;
    }

    /// <summary>A consistent copy for persistence. The UTC day travels with the count so a
    /// restored budget from an earlier day is refilled rather than treated as spent.</summary>
    public PolestarQuotaBudgetState Snapshot()
    {
        lock (gate)
        {
            return new PolestarQuotaBudgetState(day, used, retryAfterUntil);
        }
    }

    public int UsedCalls
    {
        get { lock (gate) return used; }
    }

    public int RemainingCalls => DailyCallLimit - UsedCalls;

    public DateTimeOffset? RetryAfterUntil
    {
        get { lock (gate) return retryAfterUntil; }
    }

    /// <summary>Reserves one metered call, or reports why the budget refused it.</summary>
    public bool TryReserve(DateTimeOffset now, out TimeSpan retryAfter)
    {
        var today = DayKey(now);
        lock (gate)
        {
            if (!string.Equals(day, today, StringComparison.Ordinal))
            {
                day = today;
                used = 0;
                retryAfterUntil = null;
            }

            if (retryAfterUntil is { } until && now < until)
            {
                retryAfter = until - now;
                return false;
            }

            retryAfterUntil = null;
            if (used >= DailyCallLimit)
            {
                retryAfter = NextReset(now) - now;
                return false;
            }

            used++;
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    /// <summary>Records a server-supplied Retry-After, clamped to one day.</summary>
    public void Block(TimeSpan retryAfter, DateTimeOffset now)
    {
        var seconds = Math.Clamp(Math.Ceiling(retryAfter.TotalSeconds), 0, MaxRetryAfterSeconds);
        lock (gate)
        {
            retryAfterUntil = now.AddSeconds(seconds);
        }
    }

    private static string DayKey(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset NextReset(DateTimeOffset now) =>
        new(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
}

/// <summary>
/// Which portal domains a refresh asks for under a call budget. Battery and odometer are the
/// decoder's core; the remaining domains rotate by hour so a thin budget does not starve one
/// vehicle subsystem for the whole day. When the reader's enabled features are known, domains
/// no enabled feature consumes are not requested at all.
/// </summary>
public static class PolestarPortalFetchPlan
{
    public const int MaximumCost = 14;

    public static readonly string[] CoreDomains = ["battery", "odometer"];

    public static readonly string[] RotatingDomains =
    [
        "exterior", "health", "location", "availability", "climate", "target-soc",
        "amp-limit", "charge-now", "charge-locations", "global-charge-timer",
        "parking-climate-timer", "pre-cleaning"
    ];

    /// <summary>The domains an enabled feature set can consume, in priority order.</summary>
    public static IReadOnlyList<string> WantedDomains(IReadOnlySet<string> enabledFeatures)
    {
        ArgumentNullException.ThrowIfNull(enabledFeatures);
        bool On(AppFeature feature) => enabledFeatures.Contains(AppFeatures.Id(feature));
        var wanted = new List<string>(MaximumCost);
        if (On(AppFeature.ChargingDetails) || On(AppFeature.BatteryDiagnostics))
        {
            wanted.Add("battery");
        }

        if (On(AppFeature.VehicleHealth) || On(AppFeature.TripMeters))
        {
            wanted.Add("odometer");
        }

        if (On(AppFeature.ExteriorStatus))
        {
            wanted.Add("exterior");
        }

        if (On(AppFeature.VehicleHealth) || On(AppFeature.TyreAndWarnings))
        {
            wanted.Add("health");
        }

        if (On(AppFeature.VehicleLocation) || On(AppFeature.VehicleWeather))
        {
            wanted.Add("location");
        }

        if (On(AppFeature.VehicleAvailability))
        {
            wanted.Add("availability");
        }

        if (On(AppFeature.ClimateStatus) || On(AppFeature.RemoteClimate))
        {
            wanted.Add("climate");
        }

        if (On(AppFeature.ChargingDetails) || On(AppFeature.RemoteCharging))
        {
            wanted.Add("target-soc");
            wanted.Add("amp-limit");
            wanted.Add("charge-now");
        }

        if (On(AppFeature.ChargeLocations) || On(AppFeature.ChargingDetails)
            || On(AppFeature.ChargingSchedule) || On(AppFeature.RemoteSchedules)
            || On(AppFeature.VehicleLocation))
        {
            wanted.Add("charge-locations");
        }

        if (On(AppFeature.ChargingDetails) || On(AppFeature.ChargingSchedule)
            || On(AppFeature.RemoteSchedules))
        {
            wanted.Add("global-charge-timer");
        }

        if (On(AppFeature.ClimateStatus) || On(AppFeature.RemoteClimate)
            || On(AppFeature.ChargingSchedule) || On(AppFeature.RemoteSchedules))
        {
            wanted.Add("parking-climate-timer");
        }

        if (On(AppFeature.AirQuality) || On(AppFeature.RemotePreCleaning))
        {
            wanted.Add("pre-cleaning");
        }

        return wanted;
    }

    public static IReadOnlyList<string> ForBudget(int budget, int rotationHour)
    {
        var allowed = Math.Clamp(budget, 0, MaximumCost);
        if (allowed == 0)
        {
            return [];
        }

        var ordered = new List<string>(MaximumCost) { CoreDomains[0] };
        var start = ((rotationHour % RotatingDomains.Length) + RotatingDomains.Length) % RotatingDomains.Length;
        ordered.AddRange(RotatingDomains.Skip(start));
        ordered.AddRange(RotatingDomains.Take(start));
        // The second core domain is requested whenever the budget allows two calls.
        if (allowed >= CoreDomains.Length)
        {
            ordered.Insert(1, CoreDomains[1]);
        }

        return ordered.Take(allowed).ToArray();
    }

    /// <summary>
    /// The domains enabled features consume under a budget. Battery and odometer stay ahead of
    /// the rotating optional domains so a thin day still refreshes the core readings.
    /// </summary>
    public static IReadOnlyList<string> ForBudget(
        IReadOnlySet<string>? enabledFeatures, int budget, int rotationHour)
    {
        if (enabledFeatures is null)
        {
            return ForBudget(budget, rotationHour);
        }

        var allowed = Math.Clamp(budget, 0, MaximumCost);
        if (allowed == 0)
        {
            return [];
        }

        var wanted = WantedDomains(enabledFeatures);
        if (wanted.Count == 0)
        {
            return [];
        }

        var core = CoreDomains.Where(wanted.Contains).ToArray();
        var optional = wanted.Where(domain => !CoreDomains.Contains(domain)).ToArray();
        if (optional.Length == 0)
        {
            return core.Take(allowed).ToArray();
        }

        var start = ((rotationHour % optional.Length) + optional.Length) % optional.Length;
        var ordered = new List<string>(MaximumCost);
        ordered.AddRange(core);
        ordered.AddRange(optional.Skip(start));
        ordered.AddRange(optional.Take(start));
        return ordered.Take(allowed).ToArray();
    }

    /// <summary>
    /// How many portal GETs one refresh may spend. The portal allows 10,000 calls per UTC day,
    /// so a fast refresh cadence would otherwise exhaust the meter before evening. Spreading
    /// the remaining calls across the refreshes left in the day keeps the core readings alive
    /// and thins the optional domains instead.
    /// </summary>
    public static int RefreshCallBudget(int remainingCalls, TimeSpan untilUtcMidnight)
    {
        var remaining = Math.Max(0, remainingCalls);
        if (remaining == 0)
        {
            return 0;
        }

        // 120 s is the fastest cadence any feature asks for; do not budget for more refreshes
        // than can actually happen.
        var seconds = Math.Max(60, untilUtcMidnight.TotalSeconds);
        var refreshesLeft = Math.Max(1, (int)(seconds / 120));
        return Math.Max(1, Math.Min(MaximumCost, remaining / refreshesLeft));
    }
}

/// <summary>A decoded response and the quota marker that decides whether it may be applied.</summary>
public sealed class DecodedTelemetryResponse
{
    private readonly Dictionary<string, ProvenanceValue<object?>> _values = new(StringComparer.Ordinal);

    public bool QuotaExhausted { get; set; }

    /// <summary>The provider's usage-mode word when this response was the availability read.</summary>
    public string? UsageMode { get; set; }

    /// <summary>Payload fields this build did not decode, kept for the diagnostics cards.</summary>
    public IReadOnlyList<string>? RawFields { get; set; }

    public IReadOnlyDictionary<string, ProvenanceValue<object?>> Values => _values;

    public DecodedTelemetryResponse With<T>(string key, ProvenanceValue<T> value)
    {
        _values[key] = new ProvenanceValue<object?>(value.Value, value.Provenance);
        return this;
    }

    public ProvenanceValue<T> Get<T>(string key)
    {
        if (!_values.TryGetValue(key, out var stored) || stored.Value is not T typed)
        {
            return ProvenanceValue<T>.Unavailable();
        }

        return new ProvenanceValue<T>(typed, stored.Provenance);
    }
}

/// <summary>
/// Accumulates decoded readings. A quota-exhausted response changes only the exhaustion state;
/// it never overwrites a previously observed value with a fallback or a missing reading.
/// </summary>
public sealed class TelemetryState
{
    private readonly Dictionary<string, ProvenanceValue<object?>> _values = new(StringComparer.Ordinal);

    public bool QuotaExhausted { get; private set; }

    public ProvenanceValue<T> Get<T>(string key)
    {
        if (!_values.TryGetValue(key, out var stored) || stored.Value is not T typed)
        {
            return ProvenanceValue<T>.Unavailable();
        }

        return new ProvenanceValue<T>(typed, stored.Provenance);
    }

    /// <summary>
    /// Marks the cycle as quota-limited after successful responses have been applied, so one
    /// blocked domain does not discard the domains that did answer.
    /// </summary>
    public void MarkQuotaExhausted() => QuotaExhausted = true;

    public void Apply(DecodedTelemetryResponse response)
    {
        if (response.QuotaExhausted)
        {
            QuotaExhausted = true;
            return;
        }

        QuotaExhausted = false;
        foreach (var (key, incoming) in response.Values)
        {
            var current = _values.TryGetValue(key, out var existing)
                ? existing
                : ProvenanceValue<object?>.Unavailable();
            _values[key] = Merge(current, incoming);
        }
    }

    /// <summary>Observed outranks cached, and neither is replaced by unavailable.</summary>
    private static ProvenanceValue<object?> Merge(
        ProvenanceValue<object?> current, ProvenanceValue<object?> incoming)
    {
        if (!incoming.IsAvailable)
        {
            return current;
        }

        if (!current.IsAvailable)
        {
            return incoming;
        }

        if (current.IsObserved && incoming.IsCached)
        {
            return current;
        }

        return incoming;
    }
}
