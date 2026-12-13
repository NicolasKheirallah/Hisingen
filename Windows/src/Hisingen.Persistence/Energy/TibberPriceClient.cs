using System.Globalization;
using System.Collections.ObjectModel;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Energy;

/// <summary>Names that travel with a price series. They say where the numbers came from, never
/// what the numbers should be, and match the macOS source strings so exported costs still read
/// the same on both platforms.</summary>
public static class PriceProvenance
{
    public const string TibberHomeAssistant = "Tibber import prices via Home Assistant (tibber.get_prices)";
    public const string TibberApi = "Tibber import prices from the Tibber API";
    public const string PerificMeter = "Perific house meter readings (api.enegic.com)";
}

/// <summary>Tibber's five-step reading of a slot against the prices around it.</summary>
public enum PriceLevel
{
    VeryCheap = 0,
    Cheap = 1,
    Normal = 2,
    Expensive = 3,
    VeryExpensive = 4
}

public static class PriceLevels
{
    public static PriceLevel? Parse(string? raw) => raw switch
    {
        "VERY_CHEAP" => PriceLevel.VeryCheap,
        "CHEAP" => PriceLevel.Cheap,
        "NORMAL" => PriceLevel.Normal,
        "EXPENSIVE" => PriceLevel.Expensive,
        "VERY_EXPENSIVE" => PriceLevel.VeryExpensive,
        _ => null
    };

    public static string Raw(PriceLevel level) => level switch
    {
        PriceLevel.VeryCheap => "VERY_CHEAP",
        PriceLevel.Cheap => "CHEAP",
        PriceLevel.Expensive => "EXPENSIVE",
        PriceLevel.VeryExpensive => "VERY_EXPENSIVE",
        _ => "NORMAL"
    };
}

/// <summary>A price this app actually received. <see cref="Source"/> is the provenance label;
/// <see cref="ToPlannerSlot"/> is the shape ChargingPlanner already consumes.</summary>
public sealed record PriceSlot(
    DateTimeOffset Start,
    DateTimeOffset End,
    double SekPerKwh,
    PriceLevel? Level,
    string Source)
{
    public PlannerPriceSlot ToPlannerSlot() => new(Start, End, SekPerKwh);
}

public static class PriceSlots
{
    /// <summary>Builds slots from starts already in order. Each slot lasts one nominal step: the
    /// shortest gap between consecutive starts, or the default step when there is only one start.
    /// A missing slot therefore stays a gap instead of stretching the slot before it. Non-finite
    /// prices are dropped; negative ones are kept, because a spot price can really be negative.
    /// No price is ever inferred for a missing slot.</summary>
    public static IReadOnlyList<PriceSlot> FromOrdered(
        IReadOnlyList<(DateTimeOffset Start, double Price, PriceLevel? Level)> ordered,
        string source,
        double defaultStepSeconds = 900)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        var slots = new List<PriceSlot>(ordered.Count);
        var step = defaultStepSeconds > 0 && double.IsFinite(defaultStepSeconds) ? defaultStepSeconds : 900;
        var byStart = new Dictionary<DateTimeOffset, (double Price, PriceLevel? Level)>();
        foreach (var item in ordered)
        {
            if (double.IsFinite(item.Price))
            {
                byStart[item.Start] = (item.Price, item.Level);
            }
        }

        var settled = byStart.OrderBy(item => item.Key)
            .Where(item => double.IsFinite(item.Value.Price))
            .Select(item => (Start: item.Key, Price: item.Value.Price, Level: item.Value.Level))
            .ToArray();
        var shortestGap = double.PositiveInfinity;
        for (var index = 0; index + 1 < settled.Length; index++)
        {
            var gap = (settled[index + 1].Start - settled[index].Start).TotalSeconds;
            if (gap > 0 && gap < shortestGap)
            {
                shortestGap = gap;
            }
        }

        if (double.IsFinite(shortestGap))
        {
            step = shortestGap;
        }

        for (var index = 0; index < settled.Length; index++)
        {
            var (start, price, level) = settled[index];
            slots.Add(new PriceSlot(start, start.AddSeconds(step), price, level, source));
        }

        return slots;
    }

    /// <summary>Sorts and de-duplicates by start (the latest reading of a slot wins), then keeps
    /// only the slots overlapping [from, to). A gap stays a gap.</summary>
    public static IReadOnlyList<PriceSlot> Normalize(
        IEnumerable<(DateTimeOffset Start, double Price, PriceLevel? Level)> prices,
        DateTimeOffset from,
        DateTimeOffset to,
        string source,
        TimeSpan? defaultStep = null)
    {
        ArgumentNullException.ThrowIfNull(prices);
        var byStart = new Dictionary<DateTimeOffset, (double Price, PriceLevel? Level)>();
        foreach (var (start, price, level) in prices)
        {
            if (double.IsFinite(price))
            {
                byStart[start] = (price, level);
            }
        }

        var ordered = byStart.OrderBy(entry => entry.Key)
            .Select(entry => (entry.Key, entry.Value.Price, entry.Value.Level))
            .ToArray();
        var slots = FromOrdered(ordered, source, (defaultStep ?? TimeSpan.FromSeconds(900)).TotalSeconds);
        return slots.Where(slot => slot.End > from && slot.Start < to).ToArray();
    }

    /// <summary>Price covering an instant, or null when the series has no slot for it.</summary>
    public static double? PriceAt(IEnumerable<PriceSlot> prices, DateTimeOffset at)
    {
        if (prices is null)
        {
            return null;
        }

        return prices
            .Where(slot => slot.Start <= at && slot.End > at && double.IsFinite(slot.SekPerKwh))
            .OrderByDescending(slot => slot.Start)
            .Select(slot => (double?)slot.SekPerKwh)
            .FirstOrDefault();
    }

    /// <summary>Adds a grid tariff's transfer fee to each slot's own span.</summary>
    public static IReadOnlyList<PriceSlot> AddFee(IEnumerable<PriceSlot> slots, GridTariff tariff)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(tariff);
        if (!tariff.HasFee)
        {
            return slots.ToArray();
        }

        return slots
            .Where(slot => slot.End > slot.Start && double.IsFinite(slot.SekPerKwh))
            .Select(slot => slot with
            {
                SekPerKwh = slot.SekPerKwh + tariff.AverageFeePerKwh(slot.Start, slot.End)
            })
            .ToArray();
    }

    /// <summary>Adds a flat network fee, in öre per kWh, to each slot.</summary>
    public static IReadOnlyList<PriceSlot> AddFlatFee(IEnumerable<PriceSlot> slots, double orePerKwh)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var fee = double.IsFinite(orePerKwh) ? Math.Max(0, orePerKwh) / 100 : 0;
        if (fee == 0)
        {
            return slots.ToArray();
        }

        return slots
            .Where(slot => slot.End > slot.Start && double.IsFinite(slot.SekPerKwh))
            .Select(slot => slot with { SekPerKwh = slot.SekPerKwh + fee })
            .ToArray();
    }
}

public enum PriceFailure
{
    NotConfigured,
    InvalidAddress,
    Unauthorized,
    Forbidden,
    NotFound,
    RateLimited,
    Rejected,
    Unreachable,
    MalformedResponse
}

public readonly record struct PriceError(PriceFailure Kind, int StatusCode = 0, string Message = "")
{
    public static PriceError NotConfigured => new(PriceFailure.NotConfigured);
    public static PriceError InvalidAddress => new(PriceFailure.InvalidAddress);
    public static PriceError Unauthorized => new(PriceFailure.Unauthorized);
    public static PriceError Forbidden => new(PriceFailure.Forbidden);
    public static PriceError NotFound => new(PriceFailure.NotFound);
    public static PriceError RateLimited => new(PriceFailure.RateLimited, 429);
    public static PriceError Unreachable => new(PriceFailure.Unreachable);
    public static PriceError MalformedResponse => new(PriceFailure.MalformedResponse);
    public static PriceError Rejected(int status, string message) =>
        new(PriceFailure.Rejected, status, message);

    public bool IsTransient => Kind is PriceFailure.Unreachable or PriceFailure.RateLimited
        || (Kind == PriceFailure.Rejected && StatusCode >= 500);

    public string Description => Kind switch
    {
        PriceFailure.NotConfigured => "The price provider has not been set up.",
        PriceFailure.InvalidAddress => "The provider address is not valid.",
        PriceFailure.Unauthorized => "The provider rejected the saved credential.",
        PriceFailure.Forbidden => "This credential cannot read those prices.",
        PriceFailure.NotFound => "The provider does not know that home or meter.",
        PriceFailure.RateLimited => "The provider is rate limiting requests.",
        PriceFailure.Rejected => string.IsNullOrEmpty(Message)
            ? "The provider rejected the request."
            : Message,
        PriceFailure.Unreachable => "The provider could not be reached.",
        _ => "The provider sent an answer Hisingen could not read."
    };

    public override string ToString() => Description;
}

public sealed class PriceProviderException(PriceError error) : Exception(error.Description)
{
    public PriceError Error { get; } = error;
}

/// <summary>One outbound request. The library never constructs or owns an HTTP client.</summary>
public readonly record struct PriceRequest(
    string Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string? Body);

public readonly record struct PriceResponse(int StatusCode, string? Body)
{
    // Allow a fixture's JSON literal to stand in for a recorded transport response; it always
    // carries an implicit 200 OK so the response's body is the whole story.
    public static implicit operator PriceResponse(string? body) => new(200, body);
}

public interface IPriceTransport
{
    Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken);
}

/// <summary>A Tibber home the token can read, as the source app picks it during setup.</summary>
public sealed record TibberHome(
    string Id,
    string Name,
    string? TimeZone = null,
    string? Currency = null,
    string? PriceArea = null,
    string? GridCompany = null,
    int? MainFuseSize = null)
{
    public PlannerZone? PriceZone => GridTariffZones.PriceZoneFor(PriceArea);
}

public sealed record TibberSetup(string AccountId, IReadOnlyList<TibberHome> Homes);

/// <summary>Bounds and identities for one client instance. The token is kept only in the protected
/// credential store under the API-key grant; it is never written to preferences or diagnostics.</summary>
public sealed record TibberPriceClientOptions
{
    public const string DefaultProviderName = "tibber";
    public const string DefaultAccountId = "tibber-prices";
    public static Uri DefaultEndpoint => new("https://api.tibber.com");
    public const string GraphQLPath = "/v1-beta/gql";

    public string ProviderName { get; init; } = DefaultProviderName;
    public string AccountId { get; init; } = DefaultAccountId;
    public Uri Endpoint { get; init; } = DefaultEndpoint;
    public int MaximumPages { get; init; } = 10;
}

/// <summary>
/// The supplier side of home charging. Reads Tibber's own GraphQL API with a personal token, or
/// the prices Home Assistant publishes through <c>tibber.get_prices</c>. Both answers become the
/// planner's price slots with the source named beside them. Missing slots are never filled in.
/// </summary>
public sealed class TibberPriceClient
{
    private const string HomesQuery =
        "{ viewer { homes { id timeZone appNickname mainFuseSize address { address1 } " +
        "meteringPointData { priceAreaCode gridCompany } " +
        "currentSubscription { priceInfo { current { currency } } } } } }";

    private const string PriceRangeQuery =
        "query ($homeId: ID!, $last: Int!, $before: String) { viewer { home(id: $homeId) { " +
        "currentSubscription { priceInfoRange(resolution: QUARTER_HOURLY, last: $last, before: $before) { " +
        "edges { cursor node { total startsAt level } } } } } } }";

    private const string UpcomingQuery =
        "query ($homeId: ID!) { viewer { home(id: $homeId) { currentSubscription { " +
        "priceInfo(resolution: QUARTER_HOURLY) { today { total startsAt level } " +
        "tomorrow { total startsAt level } } } } } }";

    private const string HomeAssistantPricesPath = "/api/services/tibber/get_prices";

    private readonly IProtectedCredentialStore credentials;
    private readonly IPriceTransport transport;
    private readonly TibberPriceClientOptions options;
    private readonly Func<DateTimeOffset> now;
    private readonly object homeZonesGate = new();
    private static readonly IReadOnlyDictionary<string, TimeZoneInfo> EmptyHomeZones =
        new ReadOnlyDictionary<string, TimeZoneInfo>(
            new Dictionary<string, TimeZoneInfo>(StringComparer.Ordinal));
    private IReadOnlyDictionary<string, TimeZoneInfo> homeZones = EmptyHomeZones;
    private CredentialScope scope;

    private Uri? apiBase;
    private Uri? homeAssistantBase;
    private string? accountId;

    public TibberPriceClient(
        IProtectedCredentialStore credentials,
        IPriceTransport transport,
        TibberPriceClientOptions? options = null,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(transport);
        this.credentials = credentials;
        this.transport = transport;
        this.options = options ?? new TibberPriceClientOptions();
        ValidateEndpoint(this.options.Endpoint);
        if (this.options.MaximumPages is < 1 or > 1_000)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Tibber paging must be bounded.");
        }

        this.now = now ?? (() => DateTimeOffset.UtcNow);
        scope = new CredentialScope(this.options.ProviderName, this.options.AccountId, CredentialGrant.ApiKey);
    }

    public bool IsConfigured => apiBase is not null || homeAssistantBase is not null;
    public bool UsesHomeAssistant => homeAssistantBase is not null && apiBase is null;
    public string? AccountId => accountId;

    /// <summary>The label a caller shows next to a series from this client.</summary>
    public string SourceLabel => UsesHomeAssistant ? PriceProvenance.TibberHomeAssistant : PriceProvenance.TibberApi;

    /// <summary>A client printed into a log must not leak its token.</summary>
    public override string ToString() =>
        $"TibberPriceClient({(IsConfigured ? accountId : "not configured")}, {options.ProviderName})";

    /// <summary>Validates a personal token with a homes query, then stores it as an API-key grant.</summary>
    public async Task<TibberSetup> SetUpAsync(
        string token, string? accountId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var trimmed = token.Trim();
        var account = string.IsNullOrWhiteSpace(accountId) ? options.AccountId : accountId.Trim();
        var homes = await HomesWithTokenAsync(trimmed, cancellationToken).ConfigureAwait(false);
        scope = new CredentialScope(options.ProviderName, account, CredentialGrant.ApiKey);
        credentials.Write(scope, trimmed);
        apiBase = options.Endpoint;
        homeAssistantBase = null;
        this.accountId = account;
        return new TibberSetup(account, homes);
    }

    /// <summary>Uses an existing Home Assistant token instead of a Tibber one. The price service
    /// is read only; the token is stored as an API-key grant like the Home Assistant client's.</summary>
    public async Task<TibberSetup> SetUpHomeAssistantAsync(
        Uri address, string token, string? accountId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (!address.IsAbsoluteUri
            || address.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(address.UserInfo)
            || !string.IsNullOrEmpty(address.Query)
            || !string.IsNullOrEmpty(address.Fragment)
            || address.AbsolutePath.Contains('\\')
            || address.AbsolutePath.Contains("..", StringComparison.Ordinal))
        {
            throw new PriceProviderException(PriceError.InvalidAddress);
        }

        try
        {
            HomeAssistantHttpTransport.ThrowIfPlainHttpRemote(address);
        }
        catch (HomeAssistantException)
        {
            throw new PriceProviderException(PriceError.InvalidAddress);
        }
        var trimmed = token.Trim();
        var account = string.IsNullOrWhiteSpace(accountId) ? options.AccountId : accountId.Trim();
        await RequestAsync(address, "GET", "/api/", null, trimmed, cancellationToken).ConfigureAwait(false);
        scope = new CredentialScope(options.ProviderName, account, CredentialGrant.ApiKey);
        credentials.Write(scope, trimmed);
        homeAssistantBase = address;
        apiBase = null;
        this.accountId = account;
        return new TibberSetup(account, Array.Empty<TibberHome>());
    }

    /// <summary>The homes a token can read. Doubles as a credential check.</summary>
    public async Task<IReadOnlyList<TibberHome>> FetchHomesAsync(CancellationToken cancellationToken = default)
    {
        EnsureDirect();
        return await HomesWithTokenAsync(CurrentToken(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Quarter-hour prices covering [from, to). Pages are read back from the newest until
    /// one reaches <paramref name="from"/>, then today/tomorrow are added for the future part.</summary>
    public async Task<IReadOnlyList<PriceSlot>> FetchPricesAsync(
        string homeId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeId);
        EnsureDirect();
        if (to <= from)
        {
            return [];
        }

        var collected = new Dictionary<DateTimeOffset, (double Price, PriceLevel? Level)>();
        string? before = null;
        for (var page = 0; page < options.MaximumPages; page++)
        {
            var variables = new Dictionary<string, object?>
            {
                ["homeId"] = homeId,
                ["last"] = 384
            };
            if (before is not null)
            {
                variables["before"] = before;
            }

            var data = await GraphQLAsync(PriceRangeQuery, variables, CurrentToken(), cancellationToken)
                .ConfigureAwait(false);
            var edges = ReadEdges(Subscription(data), fromRange: true).ToArray();
            if (edges.Length == 0)
            {
                break;
            }

            foreach (var edge in edges)
            {
                collected[edge.Start] = (edge.Price, edge.Level);
            }

            var oldest = edges.OrderBy(edge => edge.Start).First();
            if (oldest.Start <= from || string.Equals(oldest.Cursor, before, StringComparison.Ordinal))
            {
                break;
            }

            before = oldest.Cursor;
        }

        if (to > now())
        {
            foreach (var edge in await UpcomingEdgesAsync(homeId, cancellationToken).ConfigureAwait(false))
            {
                collected[edge.Start] = (edge.Price, edge.Level);
            }
        }

        return PriceSlots.Normalize(
            collected.Select(entry => (entry.Key, entry.Value.Price, entry.Value.Level)),
            from, to, PriceProvenance.TibberApi);
    }

    /// <summary>The prices published for today and tomorrow, fetched on their own so a reader of
    /// the current levels need not page back through the quarter-hours.</summary>
    public async Task<IReadOnlyList<PriceSlot>> FetchTodayTomorrowAsync(
        string homeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeId);
        EnsureDirect();
        var edges = await UpcomingEdgesAsync(homeId, cancellationToken).ConfigureAwait(false);
        UpcomingWindow(now(), HomeZone(homeId), out var from, out var to);
        return PriceSlots.Normalize(
            edges.Select(edge => (edge.Start, edge.Price, edge.Level)),
            from, to, PriceProvenance.TibberApi);
    }

    /// <summary>
    /// Whole-home consumption totals for a day, month or hour window. Pages are read back from the
    /// newest period until one reaches <paramref name="from"/>; a period the meter did not report
    /// stays missing instead of becoming a zero.
    /// </summary>
    public Task<IReadOnlyList<TibberConsumptionPeriod>> FetchConsumptionAsync(
        string homeId, TibberEnergyResolution resolution, DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken = default) =>
        FetchEnergyAsync(homeId, resolution, from, to, consumption: true, cancellationToken);

    /// <summary>Whole-home production totals, read the same way as consumption. A home without a
    /// production meter returns no periods, not zeros.</summary>
    public Task<IReadOnlyList<TibberProductionPeriod>> FetchProductionAsync(
        string homeId, TibberEnergyResolution resolution, DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken = default) =>
        FetchProductionCoreAsync(homeId, resolution, from, to, cancellationToken);

    /// <summary>The API's live-stream metadata. A home without a live reader reports
    /// <see cref="TibberLiveStream.RealTimeEnabled"/> false, so no subscription is attempted.</summary>
    public async Task<TibberLiveStream> FetchLiveStreamAsync(
        string homeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeId);
        EnsureDirect();
        var data = await GraphQLAsync(LiveStreamQuery, new Dictionary<string, object?> { ["homeId"] = homeId },
            CurrentToken(), cancellationToken).ConfigureAwait(false);
        var viewer = Property(data, "viewer");
        var home = Property(viewer, "home");
        var features = Property(home, "features");
        var enabled = Property(features, "realTimeConsumptionEnabled").ValueKind == JsonValueKind.True;
        var url = ReadString(viewer, "websocketSubscriptionUrl");
        return new TibberLiveStream(enabled,
            Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            && TibberLiveClient.IsAllowedSubscriptionUrl(parsed)
                ? parsed : null);
    }

    /// <summary>The documented subscription query. Only the fields a card reads are selected.</summary>
    public static string LiveSubscriptionQuery(string homeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeId);
        var escaped = homeId.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        return "subscription { liveMeasurement(homeId: \"" + escaped + "\") { timestamp power powerProduction "
            + "currentL1 currentL2 currentL3 voltagePhase1 voltagePhase2 voltagePhase3 "
            + "accumulatedConsumption accumulatedCost currency } }";
    }

    /// <summary>
    /// Decodes one graphql-transport-ws `next` frame into a measurement. Other protocol frames
    /// (<c>ping</c>, <c>complete</c>, <c>error</c>) return null; a frame without a timestamp or
    /// power reading is not a measurement and is skipped.
    /// </summary>
    public static TibberLiveMeasurement? ParseLiveFrame(string? frame)
    {
        if (string.IsNullOrWhiteSpace(frame))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(frame);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || ReadString(root, "type") != "next"
                || Property(root, "payload") is not { ValueKind: JsonValueKind.Object } payload
                || Property(payload, "data") is not { ValueKind: JsonValueKind.Object } data
                || Property(data, "liveMeasurement") is not { ValueKind: JsonValueKind.Object } measurement
                || !TryInstant(ReadString(measurement, "timestamp"), out var observedAt)
                || ReadNumber(measurement, "power") is not { } power || !double.IsFinite(power))
            {
                return null;
            }

            static IReadOnlyDictionary<int, double>? Phases(JsonElement source, string prefix)
            {
                var values = new Dictionary<int, double>();
                for (var phase = 1; phase <= 3; phase++)
                {
                    if (ReadNumber(source, prefix + phase.ToString(CultureInfo.InvariantCulture)) is { } value
                        && double.IsFinite(value))
                    {
                        values[phase] = value;
                    }
                }

                return values.Count == 0 ? null : values;
            }

            var currency = ReadString(measurement, "currency");
            return new TibberLiveMeasurement(
                observedAt, power,
                ReadNumber(measurement, "powerProduction"),
                Phases(measurement, "currentL"),
                Phases(measurement, "voltagePhase"),
                ReadNumber(measurement, "accumulatedConsumption"),
                ReadNumber(measurement, "accumulatedCost"),
                string.IsNullOrWhiteSpace(currency) ? null : currency);
        }
    }

    private async Task<IReadOnlyList<TibberConsumptionPeriod>> FetchEnergyAsync(
        string homeId, TibberEnergyResolution resolution, DateTimeOffset from, DateTimeOffset to,
        bool consumption, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeId);
        EnsureDirect();
        if (to <= from)
        {
            return [];
        }

        var (pageSize, maximumPages) = resolution switch
        {
            TibberEnergyResolution.Hourly => (744, 2),
            TibberEnergyResolution.Daily => (90, 2),
            _ => (24, 2)
        };
        var query = EnergyQuery(resolution, consumption);
        var collected = new Dictionary<DateTimeOffset, TibberConsumptionPeriod>();
        string? before = null;
        for (var page = 0; page < maximumPages; page++)
        {
            var variables = new Dictionary<string, object?>
            {
                ["homeId"] = homeId,
                ["last"] = pageSize
            };
            if (before is not null)
            {
                variables["before"] = before;
            }

            var data = await GraphQLAsync(query, variables, CurrentToken(), cancellationToken)
                .ConfigureAwait(false);
            var rows = EnergyEdges(data, consumption).ToArray();
            if (rows.Length == 0)
            {
                break;
            }

            foreach (var row in rows)
            {
                if (row.Consumption is { } period)
                {
                    collected[row.Start] = period;
                }
            }

            var oldest = rows.OrderBy(row => row.Start).First();
            if (oldest.Start <= from || string.Equals(oldest.Cursor, before, StringComparison.Ordinal))
            {
                break;
            }

            before = oldest.Cursor;
        }

        return collected.Values
            .Where(period => period.End > from && period.Start < to)
            .OrderBy(period => period.Start)
            .ToArray();
    }

    private async Task<IReadOnlyList<TibberProductionPeriod>> FetchProductionCoreAsync(
        string homeId, TibberEnergyResolution resolution, DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        // The production query returns the same envelopes with a `production` field instead of
        // `consumption`; read it through the same paging loop and keep the vendor's totals.
        ArgumentException.ThrowIfNullOrWhiteSpace(homeId);
        EnsureDirect();
        if (to <= from)
        {
            return [];
        }

        var (pageSize, maximumPages) = resolution switch
        {
            TibberEnergyResolution.Hourly => (744, 2),
            TibberEnergyResolution.Daily => (90, 2),
            _ => (24, 2)
        };
        var query = EnergyQuery(resolution, consumption: false);
        var collected = new Dictionary<DateTimeOffset, TibberProductionPeriod>();
        string? before = null;
        for (var page = 0; page < maximumPages; page++)
        {
            var variables = new Dictionary<string, object?>
            {
                ["homeId"] = homeId,
                ["last"] = pageSize
            };
            if (before is not null)
            {
                variables["before"] = before;
            }

            var data = await GraphQLAsync(query, variables, CurrentToken(), cancellationToken)
                .ConfigureAwait(false);
            var rows = EnergyEdges(data, consumption: false).ToArray();
            if (rows.Length == 0)
            {
                break;
            }

            foreach (var row in rows)
            {
                if (row.Production is { } production)
                {
                    collected[row.Start] = production;
                }
            }

            var oldest = rows.OrderBy(row => row.Start).First();
            if (oldest.Start <= from || string.Equals(oldest.Cursor, before, StringComparison.Ordinal))
            {
                break;
            }

            before = oldest.Cursor;
        }

        return collected.Values
            .Where(period => period.End > from && period.Start < to)
            .OrderBy(period => period.Start)
            .ToArray();
    }

    private static string EnergyQuery(TibberEnergyResolution resolution, bool consumption)
    {
        var name = resolution switch
        {
            TibberEnergyResolution.Hourly => "HOURLY",
            TibberEnergyResolution.Daily => "DAILY",
            _ => "MONTHLY"
        };
        var field = consumption ? "consumption" : "production";
        var value = consumption ? "consumption cost currency" : "production";
        return "query ($homeId: ID!, $last: Int!, $before: String) { viewer { home(id: $homeId) { "
            + field + "(resolution: " + name + ", last: $last, before: $before) { "
            + "edges { cursor node { from to " + value + " } } } } } }";
    }

    private readonly record struct EnergyEdge(
        string Cursor, DateTimeOffset Start, TibberConsumptionPeriod? Consumption,
        TibberProductionPeriod? Production);

    private static IEnumerable<EnergyEdge> EnergyEdges(JsonElement data, bool consumption)
    {
        var field = consumption ? "consumption" : "production";
        var holder = Property(Property(Property(data, "viewer"), "home"), field);
        var edges = Property(holder, "edges");
        if (edges.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var row in edges.EnumerateArray())
        {
            var cursor = ReadString(row, "cursor") ?? string.Empty;
            var node = Property(row, "node");
            if (node.ValueKind != JsonValueKind.Object
                || !TryInstant(ReadString(node, "from"), out var start)
                || !TryInstant(ReadString(node, "to"), out var end)
                || end <= start)
            {
                continue;
            }

            if (consumption)
            {
                // A null consumption is an hour without a reading, not an hour of zero.
                if (ReadNumber(node, "consumption") is not { } kwh || !double.IsFinite(kwh) || kwh < 0)
                {
                    continue;
                }

                double? cost = ReadNumber(node, "cost") is { } billed && double.IsFinite(billed)
                    ? billed : null;
                var currency = ReadString(node, "currency");
                yield return new EnergyEdge(cursor, start,
                    new TibberConsumptionPeriod(start, end, kwh, cost,
                        string.IsNullOrWhiteSpace(currency) ? null : currency), null);
            }
            else
            {
                if (ReadNumber(node, "production") is not { } kwh || !double.IsFinite(kwh) || kwh < 0)
                {
                    continue;
                }

                yield return new EnergyEdge(cursor, start, null,
                    new TibberProductionPeriod(start, end, kwh));
            }
        }
    }

    private static bool TryInstant(string? text, out DateTimeOffset value) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value);

    private static double? ReadNumber(JsonElement parent, string name)
    {
        var value = Property(parent, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number : null;
    }

    private const string LiveStreamQuery =
        "query ($homeId: ID!) { viewer { websocketSubscriptionUrl home(id: $homeId) { " +
        "features { realTimeConsumptionEnabled } } } }";

    /// <summary>Asks Home Assistant for <c>tibber.get_prices</c> and decodes its service response.
    /// A refused service yields no prices, never a fabricated flat series.</summary>
    public async Task<IReadOnlyList<PriceSlot>> FetchHomeAssistantPricesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        string? home = null,
        CancellationToken cancellationToken = default)
    {
        EnsureHomeAssistant();
        var zone = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        var body = JsonSerializer.Serialize(new
        {
            start = TimeZoneInfo.ConvertTime(from, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            end = TimeZoneInfo.ConvertTime(to, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        });
        var json = await RequestAsync(
            homeAssistantBase!, "POST", HomeAssistantPricesPath + "?return_response", body,
            CurrentToken(), cancellationToken)
            .ConfigureAwait(false);
        return ParseHomeAssistantResponse(json, home);
    }

    /// <summary>Decodes the sanitized Home Assistant service response, including the nested
    /// <c>service_response</c> wrapper. A home can be named; otherwise the first sorted one is
    /// read, matching the source app's fallback. The last real gap sizes the final slot.</summary>
    public static IReadOnlyList<PriceSlot> ParseHomeAssistantResponse(string json, string? home = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = ParseDocument(json);
        var container = document.RootElement;
        if (container.ValueKind != JsonValueKind.Object)
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }

        if (container.TryGetProperty("service_response", out var wrapped)
            && wrapped.ValueKind == JsonValueKind.Object)
        {
            container = wrapped;
        }

        if (container.TryGetProperty("response", out var response)
            && response.ValueKind == JsonValueKind.Object)
        {
            container = response;
        }

        if (!container.TryGetProperty("prices", out var prices))
        {
            return Array.Empty<PriceSlot>();
        }

        JsonElement entries;
        if (prices.ValueKind == JsonValueKind.Array)
        {
            entries = prices;
        }
        else if (prices.ValueKind == JsonValueKind.Object)
        {
            JsonElement chosen;
            if (!string.IsNullOrEmpty(home))
            {
                if (!prices.TryGetProperty(home!, out var named) || named.ValueKind != JsonValueKind.Array)
                {
                    return Array.Empty<PriceSlot>();
                }

                chosen = named;
            }
            else
            {
                var key = prices.EnumerateObject()
                    .Where(property => property.Value.ValueKind == JsonValueKind.Array)
                    .Select(property => property.Name)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (key is null)
                {
                    return Array.Empty<PriceSlot>();
                }

                chosen = prices.GetProperty(key);
            }

            entries = chosen;
        }
        else
        {
            return Array.Empty<PriceSlot>();
        }

        var raw = new List<(DateTimeOffset Start, double Price, PriceLevel? Level)>();
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("start_time", out var startValue)
                || startValue.ValueKind != JsonValueKind.String
                || !entry.TryGetProperty("price", out var priceValue)
                || priceValue.ValueKind != JsonValueKind.Number
                || !priceValue.TryGetDouble(out var price)
                || !double.IsFinite(price))
            {
                continue;
            }

            if (!DateTimeOffset.TryParse(startValue.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var start))
            {
                continue;
            }

            raw.Add((start, price, PriceLevels.Parse(ReadString(entry, "level"))));
        }

        var ordered = raw.OrderBy(item => item.Start).ToArray();
        return PriceSlots.FromOrdered(ordered, PriceProvenance.TibberHomeAssistant);
    }

    /// <summary>Decodes a direct GraphQL payload. Both the paged range and the today/tomorrow
    /// answer are accepted; slots without a finite total are dropped.</summary>
    public static IReadOnlyList<PriceSlot> ParseApiResponse(string json, string? source = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = ParseDocument(json);
        var root = document.RootElement;
        var data = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var payload)
            && payload.ValueKind == JsonValueKind.Object ? payload : root;
        var subscription = Subscription(data);
        var edges = ReadEdges(subscription, fromRange: true)
            .Concat(ReadEdges(Property(subscription, "priceInfo"), fromRange: false))
            .OrderBy(edge => edge.Start)
            .ToArray();
        var ordered = edges.Select(edge => (edge.Start, edge.Price, edge.Level)).ToArray();
        return PriceSlots.FromOrdered(ordered, source ?? PriceProvenance.TibberApi);
    }

    /// <summary>Removes the token and forgets the configuration. A later setup can start fresh.</summary>
    public Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var account = accountId;
        apiBase = null;
        homeAssistantBase = null;
        accountId = null;
        lock (homeZonesGate)
        {
            homeZones = EmptyHomeZones;
        }
        if (account is not null)
        {
            credentials.DeleteAccount(options.ProviderName, account);
        }

        return Task.CompletedTask;
    }

    // MARK: - GraphQL and transport

    private async Task<IReadOnlyList<TibberHome>> HomesWithTokenAsync(
        string token, CancellationToken cancellationToken)
    {
        var data = await GraphQLAsync(HomesQuery, new Dictionary<string, object?>(), token, cancellationToken)
            .ConfigureAwait(false);
        var viewer = Property(data, "viewer");
        var homes = Property(viewer, "homes");
        if (homes.ValueKind != JsonValueKind.Array)
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }

        var result = new List<TibberHome>();
        foreach (var row in homes.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = ReadString(row, "id");
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            var address = Property(row, "address");
            var metering = Property(row, "meteringPointData");
            var subscription = Property(row, "currentSubscription");
            var info = Property(subscription, "priceInfo");
            var current = Property(info, "current");
            var nickname = ReadString(row, "appNickname");
            var name = !string.IsNullOrEmpty(nickname) ? nickname
                : ReadString(address, "address1") ?? id;
            result.Add(new TibberHome(
                id!, name,
                ReadString(row, "timeZone"),
                ReadString(current, "currency"),
                NonEmpty(ReadString(metering, "priceAreaCode")),
                NonEmpty(ReadString(metering, "gridCompany")),
                ReadInt(row, "mainFuseSize")));
        }

        var zones = new Dictionary<string, TimeZoneInfo>(StringComparer.Ordinal);
        foreach (var home in result)
        {
            if (!string.IsNullOrWhiteSpace(home.TimeZone)
                && GridTariffZones.TryZoneFor(home.TimeZone, out var zone))
            {
                zones[home.Id] = zone;
            }
        }

        lock (homeZonesGate)
        {
            homeZones = new ReadOnlyDictionary<string, TimeZoneInfo>(zones);
        }

        return result;
    }

    private async Task<IReadOnlyList<GraphEdge>> UpcomingEdgesAsync(
        string homeId, CancellationToken cancellationToken)
    {
        var variables = new Dictionary<string, object?> { ["homeId"] = homeId };
        var data = await GraphQLAsync(UpcomingQuery, variables, CurrentToken(), cancellationToken)
            .ConfigureAwait(false);
        var viewer = Property(data, "viewer");
        var home = Property(viewer, "home");
        var subscription = Property(home, "currentSubscription");
        var info = Property(subscription, "priceInfo");
        return ReadEdges(info, fromRange: false).ToArray();
    }

    private async Task<JsonElement> GraphQLAsync(
        string query, Dictionary<string, object?> variables, string token, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new { query, variables });
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json",
            ["Content-Type"] = "application/json",
            ["Authorization"] = $"Bearer {token}"
        };
        var json = await SendAsync(
            new Uri(options.Endpoint, TibberPriceClientOptions.GraphQLPath), "POST", headers, body, cancellationToken)
            .ConfigureAwait(false);
        using var document = ParseDocument(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }

        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
            && errors.GetArrayLength() > 0)
        {
            throw GraphQLError(errors[0]);
        }

        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }

        return data.Clone();
    }

    private async Task<string> RequestAsync(
        Uri address, string method, string path, string? body, string token, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json",
            ["Authorization"] = $"Bearer {token}"
        };
        if (body is not null)
        {
            headers["Content-Type"] = "application/json";
        }

        return await SendAsync(new Uri(address, path), method, headers, body, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<string> SendAsync(
        Uri uri, string method, IReadOnlyDictionary<string, string> headers, string? body,
        CancellationToken cancellationToken)
    {
        PriceResponse response;
        try
        {
            response = await transport.SendAsync(new PriceRequest(method, uri, headers, body), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new PriceProviderException(PriceError.Unreachable);
        }

        if (response.StatusCode is >= 200 and <= 299)
        {
            return response.Body ?? string.Empty;
        }

        throw new PriceProviderException(response.StatusCode switch
        {
            401 => PriceError.Unauthorized,
            403 => PriceError.Forbidden,
            404 => PriceError.NotFound,
            429 => PriceError.RateLimited,
            >= 500 => PriceError.Unreachable,
            _ => PriceError.Rejected(response.StatusCode, ErrorMessage(response.Body))
        });
    }

    private string CurrentToken()
    {
        if (accountId is null)
        {
            throw new PriceProviderException(PriceError.NotConfigured);
        }

        var token = credentials.Read(scope);
        if (string.IsNullOrEmpty(token))
        {
            throw new PriceProviderException(PriceError.NotConfigured);
        }

        return token!;
    }

    private void EnsureDirect()
    {
        if (apiBase is null)
        {
            throw new PriceProviderException(PriceError.NotConfigured);
        }
    }

    private void EnsureHomeAssistant()
    {
        if (homeAssistantBase is null)
        {
            throw new PriceProviderException(PriceError.NotConfigured);
        }
    }

    private static void UpcomingWindow(
        DateTimeOffset now, TimeZoneInfo zone, out DateTimeOffset from, out DateTimeOffset to)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var midnight = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
        from = GridTariffZones.ResolveHour(midnight, zone).Start;
        to = GridTariffZones.ResolveHour(midnight.AddDays(2), zone).Start;
    }

    private TimeZoneInfo HomeZone(string homeId)
    {
        lock (homeZonesGate)
        {
            return homeZones.TryGetValue(homeId, out var zone)
                ? zone
                : GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        }
    }

    /// <summary>viewer -&gt; home -&gt; currentSubscription, the only wrapper the two price
    /// queries share. Missing levels stay a default JsonElement rather than throwing.</summary>
    private static JsonElement Subscription(JsonElement data) =>
        Property(Property(Property(data, "viewer"), "home"), "currentSubscription");

    // MARK: - Decoding

    private readonly record struct GraphEdge(string Cursor, DateTimeOffset Start, double Price, PriceLevel? Level);

    private static IEnumerable<GraphEdge> ReadEdges(JsonElement parent, bool fromRange)
    {
        var holder = parent;
        if (fromRange)
        {
            holder = Property(holder, "priceInfoRange");
        }
        else
        {
            foreach (var day in new[] { "today", "tomorrow" })
            {
                var rows = Property(parent, day);
                if (rows.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var node in rows.EnumerateArray())
                {
                    if (TryEdge(node, string.Empty, out var edge))
                    {
                        yield return edge;
                    }
                }
            }

            yield break;
        }

        var edges = Property(holder, "edges");
        if (edges.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var row in edges.EnumerateArray())
        {
            var cursor = ReadString(row, "cursor") ?? string.Empty;
            if (TryEdge(Property(row, "node"), cursor, out var edge))
            {
                yield return edge;
            }
        }
    }

    private static bool TryEdge(JsonElement node, string cursor, out GraphEdge edge)
    {
        edge = default;
        if (node.ValueKind != JsonValueKind.Object
            || !node.TryGetProperty("startsAt", out var startValue)
            || startValue.ValueKind != JsonValueKind.String
            || !node.TryGetProperty("total", out var totalValue)
            || totalValue.ValueKind != JsonValueKind.Number
            || !totalValue.TryGetDouble(out var price)
            || !double.IsFinite(price)
            || !DateTimeOffset.TryParse(startValue.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var start))
        {
            return false;
        }

        edge = new GraphEdge(cursor, start, price, PriceLevels.Parse(ReadString(node, "level")));
        return true;
    }

    private static PriceProviderException GraphQLError(JsonElement error)
    {
        var code = ReadString(Property(error, "extensions"), "code") ?? string.Empty;
        var message = ReadString(error, "message") ?? string.Empty;
        var haystack = $"{code} {message}".ToLowerInvariant();
        if (haystack.Contains("rate_limit", StringComparison.Ordinal)
            || haystack.Contains("rate limit", StringComparison.Ordinal))
        {
            return new PriceProviderException(PriceError.RateLimited);
        }

        if (haystack.Contains("unauthenticated", StringComparison.Ordinal)
            || haystack.Contains("unauthorized", StringComparison.Ordinal)
            || haystack.Contains("invalid token", StringComparison.Ordinal)
            || haystack.Contains("access token", StringComparison.Ordinal))
        {
            return new PriceProviderException(PriceError.Unauthorized);
        }

        return new PriceProviderException(
            PriceError.Rejected(200, DiagnosticRedaction.SingleLine(message)));
    }

    private static JsonElement Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            ? value
            : default;

    private static string? ReadString(JsonElement parent, string name)
    {
        var value = Property(parent, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int? ReadInt(JsonElement parent, string name)
    {
        var value = Property(parent, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed) ? parsed : null;
    }

    private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string ErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var message = ReadString(document.RootElement, "message");
            if (!string.IsNullOrEmpty(message))
            {
                return DiagnosticRedaction.SingleLine(message);
            }
        }
        catch (JsonException)
        {
            // Some providers answer errors with plain text instead.
        }

        return DiagnosticRedaction.SingleLine(body.Trim());
    }

    private static JsonDocument ParseDocument(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }
    }

    private static void ValidateEndpoint(Uri endpoint)
    {
        if (!endpoint.IsAbsoluteUri
            || endpoint.Scheme != Uri.UriSchemeHttps
            || !endpoint.IsDefaultPort
            || !string.IsNullOrEmpty(endpoint.UserInfo)
            || !string.IsNullOrEmpty(endpoint.Query)
            || !string.IsNullOrEmpty(endpoint.Fragment)
            || !string.Equals(endpoint.IdnHost, TibberPriceClientOptions.DefaultEndpoint.IdnHost,
                StringComparison.OrdinalIgnoreCase)
            || endpoint.AbsolutePath.TrimEnd('/') != string.Empty)
        {
            throw new PriceProviderException(PriceError.InvalidAddress);
        }
    }
}
