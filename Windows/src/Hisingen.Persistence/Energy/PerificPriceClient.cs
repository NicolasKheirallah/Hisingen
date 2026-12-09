using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Energy;

public sealed record PerificMeter(string Id, string Name, string? TimeZoneIdentifier);

public sealed record PerificTokenInfo(string Token, DateTimeOffset? Created, DateTimeOffset? ValidTo);

/// <summary>One cumulative register reading. A missing register stays null; it is not a zero.</summary>
public sealed record PerificRegisterPoint(
    DateTimeOffset At, double? ImportedKwh, double? ExportedKwh);

public sealed record PerificPhase(double Amps, double Volts);

public sealed record PerificLatestReading(
    DateTimeOffset ObservedAt,
    IReadOnlyList<PerificPhase> Phases,
    bool VoltageAssumed,
    double? ImportedKwh,
    double? ExportedKwh,
    double? DayImportedKwh,
    double? DayExportedKwh)
{
    /// <summary>The sum of the phase powers. Signed: negative means the meter is exporting.</summary>
    public double NetWatts => Phases.Sum(phase => phase.Amps * phase.Volts);

    public double ImportKw => Math.Max(0, NetWatts) / 1_000;

    public double ExportKw => Math.Max(0, -NetWatts) / 1_000;

    /// <summary>A live meter line needs a timestamp and at least one finite phase pair.</summary>
    public bool HasLiveReading => ObservedAt != default && Phases.Any(phase =>
        double.IsFinite(phase.Amps) && double.IsFinite(phase.Volts) && phase.Volts > 0);

    public bool IsCurrent(DateTimeOffset now, TimeSpan? staleAfter = null) =>
        ObservedAt != default && now >= ObservedAt
        && now - ObservedAt <= (staleAfter ?? TimeSpan.FromSeconds(180));
}

/// <summary>A metered hour priced from a series the caller actually fetched. A missing register
/// or a missing price leaves that figure null, so no hour turns into a guessed cost.</summary>
public sealed record PerificPricedHour(
    DateTimeOffset Start,
    DateTimeOffset End,
    double? ImportedKwh,
    double? ExportedKwh,
    double? PricePerKwh,
    double? CostSek,
    string Source)
{
    public PlannerPriceSlot? ToPlannerSlot() =>
        PricePerKwh is { } price ? new PlannerPriceSlot(Start, End, price) : null;
}

/// <summary>A day of meter hours rolled up for the supplier card. The cost is only reported when
/// every hour that imported energy carries a price; an hour without a price leaves the total
/// unknown instead of turning it into a cheaper figure.</summary>
public readonly record struct PerificPriceSummary(
    int MeteredHours,
    int MissingPriceHours,
    double ImportedKwh,
    double ExportedKwh,
    double? CostSek,
    string Currency)
{
    public bool HasCost => CostSek is not null;

    /// <summary>Whether the meter imported energy in the window. Export alone is not consumption.</summary>
    public bool HasEnergy => MeteredHours > 0 && ImportedKwh > 0;
}

public static class PerificPriceSummaryExtensions
{
    public const string DefaultCurrency = "SEK";

    /// <summary>Sums the priced hours a caller actually fetched. Hours with no register reading
    /// contribute nothing; an imported hour without a price clears the cost.</summary>
    public static PerificPriceSummary Summarize(
        IEnumerable<PerificPricedHour> hours, string? currency = null)
    {
        ArgumentNullException.ThrowIfNull(hours);
        var metered = 0;
        var missingPrice = 0;
        var imported = 0.0;
        var exported = 0.0;
        var cost = 0.0;
        var priced = true;
        foreach (var hour in hours)
        {
            double? importedKwh = hour.ImportedKwh;
            double? exportedKwh = hour.ExportedKwh;
            if (importedKwh is null && exportedKwh is null)
            {
                continue;
            }

            if (hour.End <= hour.Start)
            {
                continue;
            }

            metered++;
            if (importedKwh is { } used && used > 0)
            {
                imported += used;
                if (hour.CostSek is { } hourCost)
                {
                    cost += hourCost;
                }
                else
                {
                    priced = false;
                    missingPrice++;
                }
            }

            if (exportedKwh is { } sold && sold > 0)
            {
                exported += sold;
            }
        }

        return new PerificPriceSummary(
            metered, missingPrice, imported, exported, priced && metered > 0 ? cost : null,
            string.IsNullOrWhiteSpace(currency) ? DefaultCurrency : currency.Trim());
    }
}

public sealed record PerificSetup(string AccountId, IReadOnlyList<PerificMeter> Meters);

/// <summary>Bounds and identities for one client instance. The vendor token is kept only in the
/// protected credential store under the API-key grant; the account password is never stored.</summary>
public sealed record PerificPriceClientOptions
{
    public const string DefaultProviderName = "perific";
    public const string DefaultAccountId = "perific-meter";
    public static Uri DefaultEndpoint => new("https://api.enegic.com");
    public const string TokenPath = "/createtoken";
    public const string MetersPath = "/getaccountoverview";
    public const string LatestPath = "/getlatestpackets";
    public const string PhaseDataPath = "/getphasedata";

    public string ProviderName { get; init; } = DefaultProviderName;
    public string AccountId { get; init; } = DefaultAccountId;
    public Uri Endpoint { get; init; } = DefaultEndpoint;
}

/// <summary>Enegic's time conventions: UTC timestamps with seven fractional digits and history
/// labels written in the device's own zone with no offset. A label in a repeated autumn hour
/// takes its first occurrence, the rule the grid clock uses too.</summary>
public static class PerificTime
{
    public static string RequestString(DateTimeOffset date) =>
        date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    public static DateTimeOffset? Utc(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateTimeOffset.TryParseExact(
            Trim(text!), "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value
            : null;
    }

    public static DateTimeOffset? Local(string? text, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (string.IsNullOrWhiteSpace(text)
            || !DateTimeOffset.TryParseExact(Trim(text!), "yyyy-MM-dd'T'HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return null;
        }

        var wall = new DateTime(parsed.Year, parsed.Month, parsed.Day, parsed.Hour, parsed.Minute,
            parsed.Second, DateTimeKind.Unspecified);
        return GridTariffZones.ResolveWallTime(wall, zone);
    }

    private static string Trim(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.EndsWith('Z'))
        {
            trimmed = trimmed[..^1];
        }

        var dot = trimmed.IndexOf('.');
        return dot < 0 ? trimmed : trimmed[..dot];
    }
}

/// <summary>
/// The house-meter side of energy costing. Perific's cloud publishes meter packets, not prices:
/// this client reads them and joins them to a real price series supplied by the caller. It never
/// produces a price of its own, and it never writes a setting or touches Perific's load balancer.
/// </summary>
public sealed class PerificPriceClient
{
    private static readonly TimeSpan MaximumRegisterGap = TimeSpan.FromMinutes(90);
    private readonly IProtectedCredentialStore credentials;
    private readonly IPriceTransport transport;
    private readonly PerificPriceClientOptions options;
    private readonly Func<DateTimeOffset> now;
    private CredentialScope scope;

    private Uri? endpoint;
    private string? accountId;
    private readonly Dictionary<string, PerificMeter> meters = new(StringComparer.Ordinal);

    public PerificPriceClient(
        IProtectedCredentialStore credentials,
        IPriceTransport transport,
        PerificPriceClientOptions? options = null,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(transport);
        this.credentials = credentials;
        this.transport = transport;
        this.options = options ?? new PerificPriceClientOptions();
        ValidateEndpoint(this.options.Endpoint);
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        scope = new CredentialScope(this.options.ProviderName, this.options.AccountId, CredentialGrant.ApiKey);
    }

    public bool IsConfigured => endpoint is not null && accountId is not null;
    public string? AccountId => accountId;

    /// <summary>A client printed into a log must not leak its token or the account password.</summary>
    public override string ToString() =>
        $"PerificPriceClient({(IsConfigured ? accountId : "not configured")}, {options.ProviderName})";

    /// <summary>Exchanges the account credentials once, stores only the resulting token as an
    /// API-key grant, and checks which meters the account actually owns.</summary>
    public async Task<PerificSetup> SetUpAsync(
        string email, string password, string? accountId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        var account = string.IsNullOrWhiteSpace(accountId) ? options.AccountId : accountId.Trim();
        var body = JsonSerializer.Serialize(new
        {
            username = email.Trim(),
            password
        });
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json",
            ["Content-Type"] = "application/json"
        };
        var uri = new Uri(options.Endpoint, PerificPriceClientOptions.TokenPath);
        var json = await SendAsync(uri, "PUT", headers, body, cancellationToken, rejectAsUnauthorized: true)
            .ConfigureAwait(false);
        var token = ParseToken(json);

        var found = await FetchMetersAsync(token.Token, cancellationToken).ConfigureAwait(false);
        var verifiedGrant = new CredentialScope(options.ProviderName, account, CredentialGrant.ApiKey);
        credentials.Write(verifiedGrant, token.Token);
        FinishSetup(verifiedGrant, found);
        return new PerificSetup(account, found);
    }

    public async Task<PerificSetup?> RestoreAsync(CancellationToken cancellationToken = default)
    {
        var configured = new CredentialScope(options.ProviderName, options.AccountId, CredentialGrant.ApiKey);
        if (credentials.Read(configured) is not { Length: > 0 } token)
        {
            return null;
        }

        var found = await FetchMetersAsync(token, cancellationToken).ConfigureAwait(false);
        FinishSetup(configured, found);
        return new PerificSetup(configured.AccountId, found);
    }

    private void FinishSetup(CredentialScope configured, IReadOnlyList<PerificMeter> found)
    {
        scope = configured;
        endpoint = options.Endpoint;
        accountId = configured.AccountId;
        ReplaceMeters(found);
    }

    private void ReplaceMeters(IReadOnlyList<PerificMeter> found)
    {
        meters.Clear();
        foreach (var meter in found)
        {
            meters[meter.Id] = meter;
        }
    }

    /// <summary>The meters on the account. Signs in on the way, so this doubles as a check that
    /// the stored token still works.</summary>
    public async Task<IReadOnlyList<PerificMeter>> FetchMetersAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var found = await FetchMetersAsync(CurrentToken(), cancellationToken).ConfigureAwait(false);
        ReplaceMeters(found);
        return found;
    }

    private async Task<IReadOnlyList<PerificMeter>> FetchMetersAsync(string token, CancellationToken cancellationToken)
    {
        var json = await SendAsync(
            new Uri(options.Endpoint, PerificPriceClientOptions.MetersPath), "GET", AuthHeaders(token), null, cancellationToken)
            .ConfigureAwait(false);
        return ParseMeters(json);
    }

    /// <summary>The newest whole-meter packet, or null when the answer does not list the meter.</summary>
    public async Task<PerificLatestReading?> FetchLatestAsync(
        string meterId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(meterId);
        EnsureConfigured();
        EnsureMeterKnown(meterId);
        var json = await SendAsync(
            new Uri(endpoint!, PerificPriceClientOptions.LatestPath), "PUT", AuthHeaders(), "{}", cancellationToken)
            .ConfigureAwait(false);
        return ParseLatest(json, meterId);
    }

    /// <summary>Cumulative register readings for [from, to]. The request is written as UTC, the
    /// answer is labelled in the device's zone without an offset.</summary>
    public async Task<IReadOnlyList<PerificRegisterPoint>> FetchRegistersAsync(
        string meterId,
        DateTimeOffset from,
        DateTimeOffset to,
        string? timeZoneIdentifier = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(meterId);
        EnsureConfigured();
        EnsureMeterKnown(meterId);
        var zone = ZoneForMeter(meterId, timeZoneIdentifier);
        var body = JsonSerializer.Serialize(new
        {
            itemId = MeterIdentifier(meterId),
            startTime = PerificTime.RequestString(from),
            endTime = PerificTime.RequestString(to)
        });
        var json = await SendAsync(
            new Uri(endpoint!, PerificPriceClientOptions.PhaseDataPath), "PUT", AuthHeaders(), body, cancellationToken)
            .ConfigureAwait(false);
        return ParseRegisters(json, zone);
    }

    /// <summary>Reads the meter's hours for today and tomorrow and prices each one from the
    /// caller's real price series. An hour without a register or without a price keeps that
    /// figure null, so a missing reading is never shown as a zero-cost hour.</summary>
    public Task<IReadOnlyList<PerificPricedHour>> FetchTodayTomorrowAsync(
        string meterId,
        IEnumerable<PriceSlot> prices,
        string? timeZoneIdentifier = null,
        CancellationToken cancellationToken = default)
    {
        var zone = ZoneForMeter(meterId, timeZoneIdentifier);
        var local = TimeZoneInfo.ConvertTime(now(), zone);
        var midnight = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
        var from = GridTariffZones.ResolveHour(midnight, zone).Start;
        var to = GridTariffZones.ResolveHour(midnight.AddDays(2), zone).Start;
        return FetchTodayTomorrowAsync(meterId, from, to, prices, timeZoneIdentifier, cancellationToken);
    }

    /// <summary>Reads the meter's hours for an explicit window, priced from real slots only.</summary>
    public async Task<IReadOnlyList<PerificPricedHour>> FetchTodayTomorrowAsync(
        string meterId,
        DateTimeOffset from,
        DateTimeOffset to,
        IEnumerable<PriceSlot> prices,
        string? timeZoneIdentifier = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prices);
        var zone = ZoneForMeter(meterId, timeZoneIdentifier);
        // One hour earlier is fetched so the first hour in the window has the previous hour's
        // register to subtract from. That earlier hour is dropped from the result below.
        var baselineFrom = from > DateTimeOffset.MinValue.AddHours(1) ? from.AddHours(-1) : from;
        var registers = await FetchRegistersAsync(
                meterId, baselineFrom, to, timeZoneIdentifier, cancellationToken)
            .ConfigureAwait(false);
        var priced = PriceRegisters(registers, prices, PriceProvenance.PerificMeter, zone);
        return priced.Where(hour => hour.End > from && hour.Start < to).ToArray();
    }

    /// <summary>Joins hourly register deltas to price slots by the meter's real hour. The last
    /// reading in an hour wins because the registers are cumulative; resets, gaps and missing
    /// readings leave consumption unknown. A cost needs both consumption and a price.</summary>
    public static IReadOnlyList<PerificPricedHour> PriceRegisters(
        IEnumerable<PerificRegisterPoint> points,
        IEnumerable<PriceSlot> prices,
        string source,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(prices);
        var timeZone = zone ?? GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        var priceList = prices.ToArray();
        var byHour = new Dictionary<DateTimeOffset, PerificRegisterPoint>();
        foreach (var point in points.OrderBy(point => point.At))
        {
            byHour[GridTariffZones.ResolveHour(point.At, timeZone).Start] = point;
        }

        var result = new List<PerificPricedHour>(byHour.Count);
        PerificRegisterPoint? previous = null;
        DateTimeOffset? previousHourStart = null;
        foreach (var (hourStart, point) in byHour.OrderBy(entry => entry.Key))
        {
            var hour = GridTariffZones.ResolveHour(hourStart, timeZone);
            var price = PriceSlots.PriceAt(priceList, point.At);
            var gap = previous is { } prior ? point.At - prior.At : TimeSpan.Zero;
            var adjacentHour = previousHourStart is { } previousStart
                && hourStart - previousStart == TimeSpan.FromHours(1);
            var continuous = adjacentHour && gap > TimeSpan.Zero && gap <= MaximumRegisterGap;
            var imported = RegisterDelta(point.ImportedKwh, previous?.ImportedKwh, continuous);
            var exported = RegisterDelta(point.ExportedKwh, previous?.ExportedKwh, continuous);

            double? cost = price is { } value && imported is { } kwh ? value * kwh : null;
            result.Add(new PerificPricedHour(
                hour.Start, hour.End, imported, exported, price, cost, source));
            previous = point.ImportedKwh is null && point.ExportedKwh is null ? null : point;
            previousHourStart = hourStart;
        }

        return result;
    }

    /// <summary>The change in a cumulative register over one continuous hour. Null without both
    /// readings, after a reset, or across a gap, because none of those is an hour of use.</summary>
    private static double? RegisterDelta(double? current, double? previous, bool continuous) =>
        continuous && current is { } currentValue && previous is { } previousValue
            && currentValue >= previousValue
                ? currentValue - previousValue
                : null;

    /// <summary>The login answer: a bare token in X-Authorization and its vendor lifetime.</summary>
    public static PerificTokenInfo ParseToken(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = ParseDocument(json);
        var info = Property(document.RootElement, "TokenInfo");
        var token = ReadString(info, "Token");
        if (string.IsNullOrEmpty(token))
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }

        return new PerificTokenInfo(
            token!, PerificTime.Utc(ReadString(info, "Created")), PerificTime.Utc(ReadString(info, "ValidTo")));
    }

    /// <summary>Both documented account-overview shapes: an object with Items or a bare array.
    /// The account also lists chargers and stubs; only items of type Phase are meters.</summary>
    public static IReadOnlyList<PerificMeter> ParseMeters(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = ParseDocument(json);
        var root = document.RootElement;
        var items = root.ValueKind == JsonValueKind.Array
            ? root
            : Property(root, "Items");
        if (items.ValueKind != JsonValueKind.Array)
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }

        var result = new List<PerificMeter>();
        foreach (var item in items.EnumerateArray())
        {
            var kind = ReadString(item, "ItemType");
            var id = Identifier(Property(item, "ItemId"));
            if (!string.Equals(kind, "Phase", StringComparison.OrdinalIgnoreCase) || id is null)
            {
                continue;
            }

            var named = FirstNonEmpty(ReadString(item, "Name"), ReadString(item, "SystemName")) ?? id;
            result.Add(new PerificMeter(id!, named!, NonEmpty(ReadString(item, "TimeZone"))));
        }

        return result;
    }

    /// <summary>One-minute register points. Groups and flat arrays read the same; a row without
    /// a usable label or both registers is skipped, never filled with zeros.</summary>
    public static IReadOnlyList<PerificRegisterPoint> ParseRegisters(string json, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(zone);
        using var document = ParseDocument(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }

        var points = new List<PerificRegisterPoint>();
        foreach (var group in root.EnumerateArray())
        {
            var rows = Property(group, "data");
            IEnumerable<JsonElement> list = rows.ValueKind == JsonValueKind.Array
                ? rows.EnumerateArray().ToArray()
                : new[] { group };
            foreach (var row in list)
            {
                var label = ReadString(row, "ts");
                var at = label is null ? null : PerificTime.Local(label, zone);
                var data = Property(row, "data");
                if (at is null || data.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                points.Add(new PerificRegisterPoint(
                    at.Value, Register(data, "hwi"), Register(data, "hwo")));
            }
        }

        return points.OrderBy(point => point.At).ToArray();
    }

    /// <summary>The newest packet of a meter: live currents, optional voltages and the registers
    /// carried by the minute packet. A clamp sensor sends no voltage, so 230 V is assumed and
    /// flagged rather than presented as measured.</summary>
    public static PerificLatestReading? ParseLatest(string json, string meterId)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(meterId);
        using var document = ParseDocument(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new PriceProviderException(PriceError.MalformedResponse);
        }

        JsonElement item = default;
        var found = false;
        foreach (var candidate in root.EnumerateArray())
        {
            if (string.Equals(Identifier(Property(candidate, "ItemId")), meterId, StringComparison.Ordinal))
            {
                item = candidate;
                found = true;
                break;
            }
        }

        if (!found)
        {
            return null;
        }

        var packets = Property(item, "LatestPackets");
        var live = ReadPacket(Property(packets, "PhaseRealTime"));
        var minute = ReadPacket(Property(packets, "PhaseMinute"));
        var day = ReadPacket(Property(packets, "PhaseDay"));
        var chosen = live.Data.ValueKind == JsonValueKind.Object ? live : minute;
        var currents = Numbers(Property(chosen.Data, "hiavg").ValueKind == JsonValueKind.Undefined
            ? Property(chosen.Data, "iavg")
            : Property(chosen.Data, "hiavg"));
        var voltages = Numbers(Property(chosen.Data, "huavg").ValueKind == JsonValueKind.Undefined
            ? Property(chosen.Data, "uavg")
            : Property(chosen.Data, "huavg"));
        if (currents.Count == 0 || (voltages.Count > 0 && voltages.Count != currents.Count))
        {
            return null;
        }

        var assumed = voltages.Count == 0;
        var phases = currents.Select((amps, index) =>
            new PerificPhase(amps, assumed ? 230 : voltages[index])).ToArray();
        return new PerificLatestReading(
            chosen.At,
            phases,
            assumed,
            minute.Data.ValueKind == JsonValueKind.Object ? Register(minute.Data, "hwi") : null,
            minute.Data.ValueKind == JsonValueKind.Object ? Register(minute.Data, "hwo") : null,
            day.Data.ValueKind == JsonValueKind.Object ? Register(day.Data, "hwi") : null,
            day.Data.ValueKind == JsonValueKind.Object ? Register(day.Data, "hwo") : null);
    }

    /// <summary>Drops the token and forgets the configuration. The account password was never held.</summary>
    public Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var account = accountId;
        endpoint = null;
        accountId = null;
        meters.Clear();
        if (account is not null)
        {
            credentials.DeleteAccount(options.ProviderName, account);
        }

        return Task.CompletedTask;
    }

    // MARK: - Transport

    private IReadOnlyDictionary<string, string> AuthHeaders() => AuthHeaders(CurrentToken());

    private static IReadOnlyDictionary<string, string> AuthHeaders(string token) =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json",
            ["X-Authorization"] = token
        };

    private async Task<string> SendAsync(
        Uri uri,
        string method,
        IReadOnlyDictionary<string, string> headers,
        string? body,
        CancellationToken cancellationToken,
        bool rejectAsUnauthorized = false)
    {
        PriceResponse response;
        try
        {
            response = await transport.SendAsync(
                new PriceRequest(method, uri, headers, body), cancellationToken).ConfigureAwait(false);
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
            400 or 401 or 403 or 404 when rejectAsUnauthorized => PriceError.Unauthorized,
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

    private void EnsureConfigured()
    {
        if (endpoint is null || accountId is null)
        {
            throw new PriceProviderException(PriceError.NotConfigured);
        }
    }

    private void EnsureMeterKnown(string meterId)
    {
        if (!meters.ContainsKey(meterId))
        {
            throw new PriceProviderException(PriceError.NotFound);
        }
    }

    private TimeZoneInfo ZoneForMeter(string meterId, string? timeZoneIdentifier)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneIdentifier))
        {
            return GridTariffZones.TryZoneFor(timeZoneIdentifier, out var zone)
                ? zone
                : throw new PriceProviderException(PriceError.MalformedResponse);
        }

        return meters.TryGetValue(meterId, out var meter) && meter.TimeZoneIdentifier is { } stored
            ? GridTariffZones.TryZoneFor(stored, out var storedZone)
                ? storedZone
                : throw new PriceProviderException(PriceError.MalformedResponse)
            : GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
    }

    private static object MeterIdentifier(string meterId) =>
        long.TryParse(meterId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric)
            ? (object)numeric
            : (object)meterId;

    // MARK: - Decoding

    private readonly record struct Packet(DateTimeOffset At, JsonElement Data)
    {
        public static Packet Empty => default;
    }

    private static Packet ReadPacket(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("ts", out var stamp)
            || stamp.ValueKind != JsonValueKind.Number
            || !stamp.TryGetDouble(out var milliseconds)
            || milliseconds <= 0
            || milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            return Packet.Empty;
        }

        return new Packet(DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds), data);
    }

    private static IReadOnlyList<double> Numbers(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<double>();
        }

        var result = new List<double>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var number)
                || !double.IsFinite(number) || number < 0)
            {
                return Array.Empty<double>();
            }

            result.Add(number);
        }

        return result;
    }

    private static double? Register(JsonElement data, string key)
    {
        var value = Property(data, key);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number)
            || !double.IsFinite(number) || number < 0)
        {
            return null;
        }

        return number;
    }

    private static string? Identifier(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => NonEmpty(value.GetString()),
        JsonValueKind.Number when value.TryGetInt64(out var number) =>
            number.ToString(CultureInfo.InvariantCulture),
        _ => null
    };

    private static JsonElement Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            ? value
            : default;

    private static string? ReadString(JsonElement parent, string name)
    {
        var value = Property(parent, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrEmpty(value));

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
            // A vendor error answer may be plain text instead.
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
            || !string.Equals(endpoint.IdnHost, PerificPriceClientOptions.DefaultEndpoint.IdnHost,
                StringComparison.OrdinalIgnoreCase)
            || endpoint.AbsolutePath.TrimEnd('/') != string.Empty)
        {
            throw new PriceProviderException(PriceError.InvalidAddress);
        }
    }
}
