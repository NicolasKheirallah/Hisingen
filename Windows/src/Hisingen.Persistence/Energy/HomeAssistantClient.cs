using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Energy;

/// <summary>Why a Home Assistant request did not produce a usable answer.</summary>
public enum HomeAssistantFailure
{
    InvalidAddress,
    Unauthorized,
    Forbidden,
    NotFound,
    ShuttingDown,
    RateLimited,
    Rejected,
    Unreachable,
    MalformedResponse
}

/// <summary>
/// A failure description. It never carries the access token, request headers or a request body.
/// </summary>
public readonly record struct HomeAssistantError(HomeAssistantFailure Kind, int StatusCode = 0, string Message = "")
{
    public static HomeAssistantError InvalidAddress => new(HomeAssistantFailure.InvalidAddress);

    public static HomeAssistantError Unauthorized => new(HomeAssistantFailure.Unauthorized);

    public static HomeAssistantError Forbidden => new(HomeAssistantFailure.Forbidden);

    public static HomeAssistantError NotFound => new(HomeAssistantFailure.NotFound);

    public static HomeAssistantError ShuttingDown => new(HomeAssistantFailure.ShuttingDown);

    public static HomeAssistantError RateLimited => new(HomeAssistantFailure.RateLimited, 429);

    public static HomeAssistantError MalformedResponse => new(HomeAssistantFailure.MalformedResponse);

    public static HomeAssistantError Unreachable => new(HomeAssistantFailure.Unreachable);

    public static HomeAssistantError Rejected(int status, string message) =>
        new(HomeAssistantFailure.Rejected, status, message);

    public bool IsTransient => Kind is HomeAssistantFailure.Unreachable or HomeAssistantFailure.ShuttingDown
        or HomeAssistantFailure.RateLimited ||
        (Kind == HomeAssistantFailure.Rejected && StatusCode >= 500);

    public string Description => Kind switch
    {
        HomeAssistantFailure.InvalidAddress => "The Home Assistant address is not valid.",
        HomeAssistantFailure.Unauthorized => "Home Assistant rejected the access token.",
        HomeAssistantFailure.Forbidden =>
            "This token cannot use that part of Home Assistant. Use a token from an administrator.",
        HomeAssistantFailure.NotFound => "Home Assistant does not know that item.",
        HomeAssistantFailure.ShuttingDown => "Home Assistant is restarting.",
        HomeAssistantFailure.RateLimited => "Home Assistant is rate limiting requests.",
        HomeAssistantFailure.Rejected => string.IsNullOrEmpty(Message)
            ? "Home Assistant rejected the request."
            : Message,
        HomeAssistantFailure.Unreachable => "Home Assistant could not be reached.",
        _ => "Home Assistant sent an answer Hisingen could not read."
    };

    public override string ToString() => Description;
}

public sealed class HomeAssistantException(HomeAssistantError error) : Exception(error.Description)
{
    public HomeAssistantError Error { get; } = error;
}

/// <summary>One outbound request. The library never constructs or owns an HTTP client.</summary>
public readonly record struct HomeAssistantRequest(
    string Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string? Body);

/// <summary>One response from the caller-supplied transport.</summary>
public readonly record struct HomeAssistantResponse(int StatusCode, string? Body);

/// <summary>
/// The only network seam of the adapter. Frame delivery is part of the same seam so a fixture can
/// script both REST answers and the socket without opening a connection.
/// </summary>
public interface IHomeAssistantTransport
{
    Task<HomeAssistantResponse> SendAsync(HomeAssistantRequest request, CancellationToken cancellationToken);

    IHomeAssistantSocket OpenSocket(Uri url);
}

/// <summary>One websocket. A fixture answers <see cref="ReceiveAsync"/> from a frame queue.</summary>
public interface IHomeAssistantSocket : IDisposable
{
    Task<string?> ReceiveAsync(CancellationToken cancellationToken);

    Task SendAsync(string frame, CancellationToken cancellationToken);
}

/// <summary>Time and waiting, injected so reconnect backoff can be checked without sleeping.</summary>
public interface IHomeAssistantTiming
{
    DateTimeOffset Now { get; }

    Task DelayAsync(TimeSpan duration, CancellationToken cancellationToken);
}

public sealed class SystemHomeAssistantTiming : IHomeAssistantTiming
{
    public DateTimeOffset Now => DateTimeOffset.UtcNow;

    public Task DelayAsync(TimeSpan duration, CancellationToken cancellationToken) =>
        Task.Delay(duration, cancellationToken);
}

/// <summary>What a successful setup leaves behind. It carries no credential material.</summary>
public sealed record HomeAssistantSetup(
    string AccountId, string LocationName, string TimeZone, string Version, bool HasTibber);

/// <summary>One entity as the states endpoint and the state_changed event deliver it.</summary>
public sealed record HomeAssistantEntityState(
    string EntityId,
    string State,
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyList<string> Options,
    DateTimeOffset? ReportedAt)
{
    public string Domain => EntityId.Split('.', 2)[0];

    public string? FriendlyName => Attribute("friendly_name");

    public string? Unit => Attribute("unit_of_measurement");

    public string? DeviceClass => Attribute("device_class");

    public string? StateClass => Attribute("state_class");

    public bool IsUnavailable => State is "unavailable" or "unknown";

    public double? Number => double.TryParse(
        State.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private string? Attribute(string key) => Attributes.TryGetValue(key, out var value) ? value : null;
}

/// <summary>A live state_changed event, with the frame's arrival time.</summary>
public sealed record HomeAssistantEntityChange(
    string EntityId, HomeAssistantEntityState? NewState, DateTimeOffset ReceivedAt);

/// <summary>The entities that make one charger readable and writeable.</summary>
public sealed record HomeChargerEntityMap
{
    public string? ChargingState { get; set; }
    public string? Power { get; set; }
    public string? SessionEnergy { get; set; }
    public string? LifetimeEnergy { get; set; }
    public string? CurrentLimit { get; set; }
    public string? CurrentLimitNumber { get; set; }
    public string? ChargingSwitch { get; set; }
    public string? ChargingEnabled { get; set; }
    public string? CableLock { get; set; }
    public string? VehicleBattery { get; set; }

    public IReadOnlyList<string> MissingRequired
    {
        get
        {
            var missing = new List<string>();
            if (string.IsNullOrEmpty(ChargingState)) missing.Add("charging state");
            if (string.IsNullOrEmpty(Power)) missing.Add("power");
            if (string.IsNullOrEmpty(SessionEnergy)) missing.Add("session energy");
            if (string.IsNullOrEmpty(ChargingSwitch)) missing.Add("charging switch");
            return missing;
        }
    }

    public bool IsUsable => MissingRequired.Count == 0;

    public IReadOnlyList<string> AllEntityIds => new[]
    {
        ChargingState, Power, SessionEnergy, LifetimeEnergy, CurrentLimit, CurrentLimitNumber,
        ChargingSwitch, ChargingEnabled, CableLock, VehicleBattery
    }.Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).ToArray();
}

public sealed record HomeAssistantDiscoveredCharger(
    string Id, string Name, ChargerKind Kind, HomeChargerEntityMap Entities);

public sealed record HomeAssistantEntityDescriptor(string Id, string Name, string Domain);

public sealed record HomeAssistantBatterySensor(
    string EntityId, string Name, double? Percent, DateTimeOffset? ReportedAt);

/// <summary>Everything setup needs to offer the reader a charger to pair.</summary>
public sealed record HomeAssistantDiscovery(
    IReadOnlyList<HomeAssistantDiscoveredCharger> Chargers,
    IReadOnlyList<HomeAssistantEntityDescriptor> Entities,
    IReadOnlyList<HomeAssistantBatterySensor> BatterySensors,
    string TimeZone,
    string Version,
    bool HasTibber,
    bool UsedDeviceRegistry);

/// <summary>
/// One charger reduced to the domain's normalized state. Every reading carries the connection
/// generation so a value delivered before a reconnect cannot confirm a later claim.
/// </summary>
public sealed record HomeAssistantChargerSnapshot(
    string ChargerId,
    ChargerKind Kind,
    ChargerState State,
    double? PowerKw,
    double? SessionEnergyKwh,
    double? LifetimeEnergyKwh,
    DateTimeOffset ObservedAt,
    bool HasStatus,
    IReadOnlyList<string> UnavailableEntities,
    int Generation,
    bool HasReportedTime = true,
    double? CurrentLimitAmps = null,
    bool HasVerifiedControl = false,
    bool? ControlSwitchOn = null,
    DateTimeOffset? ControlSwitchReportedAt = null,
    DateTimeOffset? PowerReportedAt = null,
    DateTimeOffset? SessionEnergyReportedAt = null,
    DateTimeOffset? CurrentLimitReportedAt = null,
    bool? ChargingEnabled = null,
    DateTimeOffset? ChargingEnabledReportedAt = null,
    bool? CableLocked = null,
    DateTimeOffset? CableLockedReportedAt = null,
    double? VehicleBatteryPercent = null,
    DateTimeOffset? VehicleBatteryReportedAt = null);

public enum HomeAssistantClaimResult
{
    Claimed,
    AlreadyOwned,
    AlreadyClaimed,
    UnknownReceipt,
    StaleReceipt,
    Unconfirmed
}

/// <summary>Bounds, identities and timeouts for one client instance.</summary>
public sealed record HomeAssistantClientOptions
{
    public const string DefaultProviderName = "home-assistant";
    public const string DefaultAccountId = "home-charging";

    public string ProviderName { get; init; } = DefaultProviderName;
    public string AccountId { get; init; } = DefaultAccountId;
    public TimeSpan BaseReconnectDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxReconnectAttempts { get; init; } = 4;
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public int MaxReadRetries { get; init; } = 1;
    public TimeSpan ReadRetryDelay { get; init; } = TimeSpan.FromMilliseconds(250);
}

/// <summary>
/// Home Assistant's documented REST and websocket endpoints, limited to what home charging needs.
/// The access token is kept only in the protected credential store under the API-key grant; setup
/// validation happens before it is written, and no preferences store is involved.
/// </summary>
public sealed class HomeAssistantClient
{
    private static readonly HashSet<string> NexBlueStateOptions = new(StringComparer.Ordinal)
    {
        "idle", "connected", "charging", "finished", "error", "lb_waiting", "delay_waiting", "ev_waiting"
    };

    private static readonly HashSet<string> MappableDomains = new(StringComparer.Ordinal)
    {
        "sensor", "switch", "binary_sensor", "number"
    };

    private const string DeviceRegistryTemplate =
        "{% set ns = namespace(items=[]) %}" +
        "{% for domain in ['nexblue', 'easee', 'zaptec'] %}" +
        "{% for e in integration_entities(domain) %}" +
        "{% set d = device_id(e) %}" +
        "{% set ns.items = ns.items + [{'entity_id': e, 'device_id': d, " +
        "'name': (device_attr(d, 'name') if d else none), " +
        "'manufacturer': (device_attr(d, 'manufacturer') if d else none), " +
        "'model': (device_attr(d, 'model') if d else none), " +
        "'serial': (device_attr(d, 'serial_number') if d else none)}] %}" +
        "{% endfor %}{% endfor %}{{ ns.items | tojson }}";

    private readonly object gate = new();
    private readonly IProtectedCredentialStore credentials;
    private readonly IHomeAssistantTransport transport;
    private readonly IHomeAssistantTiming timing;
    private readonly HomeAssistantClientOptions options;
    private readonly Dictionary<string, HomeAssistantEntityState> stateTable = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HomeChargerEntityMap> mappedChargers = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, HomeAssistantDeviceEntity>? discoveredDevices;
    private readonly Dictionary<string, ChargerKind> chargerKinds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> owners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> consumedReceipts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> receiptGenerations = new(StringComparer.Ordinal);

    private Uri? baseUri;
    private string? accountId;
    private IHomeAssistantSocket? socket;
    private int generation;

    public HomeAssistantClient(
        IProtectedCredentialStore credentials,
        IHomeAssistantTransport transport,
        HomeAssistantClientOptions? options = null,
        IHomeAssistantTiming? timing = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(transport);
        this.credentials = credentials;
        this.transport = transport;
        this.options = options ?? new HomeAssistantClientOptions();
        if (this.options.MaxReconnectAttempts < 0
            || this.options.MaxReadRetries < 0
            || this.options.CommandTimeout <= TimeSpan.Zero
            || this.options.ReadRetryDelay < TimeSpan.Zero
            || this.options.BaseReconnectDelay < TimeSpan.Zero
            || this.options.MaxReconnectDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Home Assistant timings and retry counts must be valid.");
        }

        this.timing = timing ?? new SystemHomeAssistantTiming();
    }

    /// <summary>A client printed into a log must not leak its token.</summary>
    public override string ToString() =>
        $"HomeAssistantClient({(baseUri is null ? "unknown host" : baseUri.Host)}, {options.ProviderName})";

    public bool IsConfigured => baseUri is not null && !string.IsNullOrEmpty(accountId);

    public int Generation
    {
        get { lock (gate) { return generation; } }
    }

    public TimeSpan? LastBackoff { get; private set; }

    public IReadOnlyDictionary<string, string> Owners
    {
        get { lock (gate) { return new Dictionary<string, string>(owners, StringComparer.Ordinal); } }
    }

    /// <summary>Validates the address and token, then stores the token as an API-key grant.</summary>
    public async Task<HomeAssistantSetup> SetUpAsync(
        Uri address, string token, string? accountId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ValidateAddress(address);
        var trimmed = token.Trim();

        // The token travels in this one header and is never written to preferences or diagnostics.
        await RequestAsync(address, "GET", "/api/", null, trimmed, cancellationToken);
        var setup = await ReadConfigAsync(address, trimmed, accountId ?? options.AccountId, cancellationToken);

        var scope = ScopeFor(setup.AccountId);
        credentials.Write(scope, trimmed);
        lock (gate)
        {
            baseUri = address;
            this.accountId = setup.AccountId;
        }

        return setup;
    }

    /// <summary>Re-checks the stored token. A rejected token is false; other answers still surface.</summary>
    public async Task<bool> ValidateTokenAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var token = credentials.Read(ScopeFor(accountId!));
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        try
        {
            await RequestAsync(baseUri!, "GET", "/api/", null, token, cancellationToken);
            return true;
        }
        catch (HomeAssistantException error) when (error.Error.Kind is
            HomeAssistantFailure.Unauthorized or HomeAssistantFailure.Forbidden)
        {
            return false;
        }
    }

    /// <summary>Reads config, the state table and, best effort, the administrator device registry.</summary>
    public async Task<HomeAssistantDiscovery> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var token = CurrentToken();
        var statesJson = await RequestAsync(baseUri!, "GET", "/api/states", null, token, cancellationToken);
        var configJson = await RequestAsync(baseUri!, "GET", "/api/config", null, token, cancellationToken);
        var states = ParseStates(statesJson);
        foreach (var state in states)
        {
            Apply(state);
        }

        var components = ParseComponents(configJson);
        var registry = await DeviceRegistryAsync(token, cancellationToken);
        var byPrefix = ChargersByPrefix(states, registry);
        var byDevice = registry is null
            ? new List<HomeAssistantDiscoveredCharger>()
            : ChargersByDevice(states, registry);
        var chargers = Merge(byDevice, byPrefix);

        lock (gate)
        {
            discoveredDevices = registry;
            mappedChargers.Clear();
            chargerKinds.Clear();
            foreach (var charger in chargers)
            {
                mappedChargers[charger.Id] = charger.Entities;
                chargerKinds[charger.Id] = charger.Kind;
            }
        }

        var entities = states
            .Where(state => MappableDomains.Contains(state.Domain))
            .Select(state => new HomeAssistantEntityDescriptor(
                state.EntityId, state.FriendlyName ?? state.EntityId, state.Domain))
            .OrderBy(entity => entity.Id, StringComparer.Ordinal)
            .ToArray();
        var batteries = states
            .Where(state => state.Domain == "sensor" && state.DeviceClass == "battery" && state.Unit == "%")
            .Select(state => new HomeAssistantBatterySensor(
                state.EntityId, state.FriendlyName ?? state.EntityId, state.Number, state.ReportedAt))
            .OrderBy(sensor => sensor.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new HomeAssistantDiscovery(
            chargers,
            entities,
            batteries,
            ReadString(ParseObject(configJson), "time_zone") ?? "UTC",
            ReadString(ParseObject(configJson), "version") ?? string.Empty,
            components.Contains("tibber", StringComparer.Ordinal),
            registry is not null);
    }

    /// <summary>
    /// Opens the websocket and authenticates. Failures are retried with exponential backoff capped
    /// at <see cref="HomeAssistantClientOptions.MaxReconnectDelay"/> and a fixed attempt limit.
    /// </summary>
    public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) =>
        ConnectWithBackoffAsync(firstAttempt: true, cancellationToken);

    /// <summary>
    /// Reads one watched state change. An older reading for the same entity is dropped instead of
    /// overwriting a newer one; a dropped socket triggers a bounded reconnect.
    /// </summary>
    public async Task<HomeAssistantEntityChange?> ReadChangeAsync(CancellationToken cancellationToken = default)
    {
        if (socket is null && !await ConnectAsync(cancellationToken))
        {
            return null;
        }

        var hops = 0;
        while (hops <= options.MaxReconnectAttempts && !cancellationToken.IsCancellationRequested)
        {
            string? frame;
            try
            {
                frame = await socket!.ReceiveAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                frame = null;
            }

            if (frame is not null)
            {
                var change = ParseStateChange(frame);
                if (change is null)
                {
                    continue;
                }

                if (change.NewState is { } state && !Apply(state))
                {
                    hops++;
                    continue;
                }

                return change;
            }

            hops++;
            if (hops > options.MaxReconnectAttempts ||
                !await ConnectWithBackoffAsync(firstAttempt: false, cancellationToken))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Records a state, refusing a value older than the newest one already held.</summary>
    public bool Apply(HomeAssistantEntityState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (gate)
        {
            if (stateTable.TryGetValue(state.EntityId, out var previous))
            {
                if (state.ReportedAt is null && previous.ReportedAt is not null)
                {
                    return false;
                }

                if (state.ReportedAt is { } received && previous.ReportedAt is { } held && received <= held)
                {
                    return false;
                }
            }

            stateTable[state.EntityId] = state;
            return true;
        }
    }

    public IReadOnlyList<HomeAssistantEntityState> States
    {
        get { lock (gate) { return stateTable.Values.ToArray(); } }
    }

    /// <summary>Maps the charger's sensors into the domain's normalized charger state.</summary>
    public HomeAssistantChargerSnapshot Normalize(
        string chargerId, IReadOnlyList<HomeAssistantEntityState> states, DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chargerId);
        ArgumentNullException.ThrowIfNull(states);
        lock (gate)
        {
            return NormalizeCore(
                chargerId, states, now ?? timing.Now,
                chargerKinds.GetValueOrDefault(chargerId, ChargerKind.HomeAssistant),
                mappedChargers.GetValueOrDefault(chargerId), generation);
        }
    }

    /// <summary>Maps sensors with an explicit kind and connection generation, for replayed events.</summary>
    public HomeAssistantChargerSnapshot Normalize(
        string chargerId, IReadOnlyList<HomeAssistantEntityState> states, DateTimeOffset now, ChargerKind kind) =>
        NormalizeCore(chargerId, states, now, kind, null, Generation);

    internal HomeAssistantChargerSnapshot NormalizePair(
        HomeAssistantDiscoveredCharger charger, HomeChargerEntityMap entities)
    {
        lock (gate)
        {
            var reading = NormalizeCore(charger.Id, stateTable.Values.ToArray(), timing.Now, charger.Kind, entities, generation);
            if (!HasVerifiedControl(charger.Id, entities))
            {
                return reading;
            }

            var actuator = stateTable[entities.ChargingSwitch!];
            return reading with
            {
                HasVerifiedControl = true,
                ControlSwitchOn = actuator.State switch { "on" => true, "off" => false, _ => null },
                ControlSwitchReportedAt = actuator.ReportedAt
            };
        }
    }

    private string[] ChargerIds()
    {
        lock (gate)
        {
            return mappedChargers.Values.SelectMany(map => map.AllEntityIds).Distinct(StringComparer.Ordinal).ToArray();
        }
    }

    internal async Task RefreshChargerStatesAsync(CancellationToken cancellationToken, HomeChargerEntityMap? entities = null)
    {
        var token = CurrentToken();
        var address = baseUri!;
        var ids = entities?.AllEntityIds ?? ChargerIds();
        foreach (var group in ids.Distinct(StringComparer.Ordinal).Chunk(4))
        {
            await Task.WhenAll(group.Select(async id =>
            {
                string json;
                try
                {
                    json = await RequestAsync(address, "GET", "/api/states/" + Uri.EscapeDataString(id),
                        null, token, cancellationToken).ConfigureAwait(false);
                }
                catch (HomeAssistantException failure) when (failure.Error.Kind == HomeAssistantFailure.NotFound)
                {
                    // A renamed or disabled entity is absent. Its last value must not pass for a current one.
                    lock (gate) { stateTable.Remove(id); }
                    return;
                }

                var state = ParseEntity(ParseObject(json));
                if (state.EntityId == id)
                {
                    Apply(state);
                }
            })).ConfigureAwait(false);
        }
    }

    /// <summary>Confirms a service acceptance with a reading stamped after its receipt.</summary>
    public SessionConfirmation Confirm(
        ActionReceipt receipt, HomeAssistantChargerSnapshot observation, DateTimeOffset? now = null) =>
        ConfirmCore(receipt, observation, now ?? timing.Now);

    /// <summary>
    /// Posts one Home Assistant service call and returns the answer verbatim. A call that wants the
    /// action's own data must use <see cref="CallServiceForResponseAsync"/>: Home Assistant takes
    /// <c>return_response</c> as a query flag, never as a body key. No success is inferred from the
    /// HTTP status alone, and a thrown failure never carries the token or the request body.
    /// </summary>
    public async Task<string> CallServiceAsync(
        string domain, string service, string? jsonBody, CancellationToken cancellationToken)
    {
        EnsureServiceName(domain, service);
        EnsureConfigured();
        return await RequestAsync(
            baseUri!, "POST", $"/api/services/{domain}/{service}", jsonBody, CurrentToken(), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Posts one service call that asks Home Assistant for the action's own data. The
    /// <c>return_response</c> flag is the only query the transport allows, and the client adds it
    /// here so a caller cannot send any other query. The answer keeps Home Assistant's envelope;
    /// the caller decodes <c>service_response</c> inside it.
    /// </summary>
    public async Task<string> CallServiceForResponseAsync(
        string domain, string service, string? jsonBody, CancellationToken cancellationToken)
    {
        EnsureServiceName(domain, service);
        EnsureConfigured();
        return await RequestAsync(
            baseUri!, "POST", $"/api/services/{domain}/{service}?return_response", jsonBody,
            CurrentToken(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a charger's current limit through Home Assistant's writable number entity. The
    /// entity's own range wins when the caller supplies it; the value is otherwise capped at the
    /// same outer bound the source app uses. No read is needed for the write itself.
    /// </summary>
    public async Task<double> SetCurrentLimitAsync(
        string entityId, double amps, double minimumAmps = 0, double maximumAmps = 32,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        if (!entityId.StartsWith("number.", StringComparison.Ordinal)
            || !IsServicePart(entityId["number.".Length..]))
        {
            throw new ArgumentException("A current-limit entity id is not valid.", nameof(entityId));
        }

        if (!double.IsFinite(amps))
        {
            throw new ArgumentOutOfRangeException(nameof(amps), "The current limit must be a real number.");
        }

        if (!double.IsFinite(minimumAmps) || !double.IsFinite(maximumAmps)
            || minimumAmps < 0 || maximumAmps < minimumAmps)
        {
            minimumAmps = 0;
            maximumAmps = 32;
        }

        var clamped = ClampCurrentLimit(amps, minimumAmps, maximumAmps);
        var body = JsonSerializer.Serialize(new { entity_id = entityId, value = clamped });
        await CallServiceAsync("number", "set_value", body, cancellationToken).ConfigureAwait(false);
        return clamped;
    }

    /// <summary>The value a write would send: rounded to whole amperes and kept inside the
    /// entity's own bounds, then inside the outer bound this app always enforces.</summary>
    public static double ClampCurrentLimit(double amps, double minimumAmps, double maximumAmps)
    {
        var lower = Math.Max(0, Math.Min(minimumAmps, 64));
        var upper = Math.Max(lower, Math.Min(maximumAmps, 64));
        return Math.Clamp(Math.Round(amps, MidpointRounding.AwayFromZero), lower, upper);
    }

    private static void EnsureServiceName(string domain, string service)
    {
        if (!IsServicePart(domain) || !IsServicePart(service))
        {
            throw new ArgumentException("A Home Assistant service name is not valid.");
        }
    }

    private static bool IsServicePart(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character is not (>= 'a' and <= 'z') and not (>= '0' and <= '9') and not '_')
            {
                return false;
            }
        }

        return true;
    }

    internal SessionConfirmation ConfirmPaired(ActionReceipt receipt, HomeAssistantChargerSnapshot observation)
    {
        lock (gate)
        {
            if (!receiptGenerations.TryGetValue(ReceiptKey(receipt), out var issuedGeneration)
                || issuedGeneration != generation || observation.Generation != generation
                || !observation.HasVerifiedControl || observation.ControlSwitchReportedAt is not { } reportedAt
                || observation.ControlSwitchOn != (receipt.Action == ChargerAction.Start)
                || observation.State is ChargerState.Error or ChargerState.Finished or ChargerState.Unplugged)
            {
                return SessionConfirmation.Unconfirmed;
            }

            var now = timing.Now;
            return HomeChargingConfirmation.Evaluate(receipt, reportedAt, now) == SessionConfirmation.Confirmed
                ? ConfirmCore(receipt, observation, now) : SessionConfirmation.Unconfirmed;
        }
    }

    /// <summary>
    /// Builds a normalized session from the charger's session-energy sensor. A receipt only marks
    /// the session confirmed when a later reading agrees with the action it acknowledged.
    /// </summary>
    public NormalizedChargingSession NormalizeSession(
        string chargerId,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt,
        IReadOnlyList<HomeAssistantEntityState> states,
        ActionReceipt? receipt = null,
        DateTimeOffset? now = null)
    {
        var snapshot = Normalize(chargerId, states, now);
        var session = snapshot.SessionEnergyKwh is { } measured
            ? NormalizedChargingSession.Measured(snapshot.Kind, chargerId, startedAt, endedAt, measured)
            : NormalizedChargingSession.Estimated(
                snapshot.Kind, chargerId, startedAt, endedAt,
                EstimateEnergy(snapshot.PowerKw, startedAt, endedAt));
        if (receipt is null)
        {
            return session;
        }

        return session.WithConfirmation(ConfirmCore(receipt.Value, snapshot, now ?? timing.Now));
    }

    /// <summary>Sends start or pause and returns the receipt that a later reading must confirm.</summary>
    public Task<ActionReceipt> SendChargeCommandAsync(
        string chargerId, ChargerAction action, DateTimeOffset? issuedAt = null, CancellationToken cancellationToken = default) =>
        SendChargeCommandAsync(chargerId, action, null, issuedAt, cancellationToken);

    internal async Task<ActionReceipt> SendChargeCommandAsync(
        string chargerId, ChargerAction action, HomeChargerEntityMap? pairedEntities,
        DateTimeOffset? issuedAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chargerId);
        EnsureConfigured();
        HomeChargerEntityMap map;
        int sentGeneration;
        ActionReceipt receipt;
        lock (gate)
        {
            if (!mappedChargers.TryGetValue(chargerId, out var mapped))
            {
                throw new InvalidOperationException("The charger has no known charging switch.");
            }

            map = pairedEntities ?? mapped;
            if (!HasVerifiedControl(chargerId, map))
            {
                throw new InvalidOperationException("The charging switch and state sensor are not verified for this charger.");
            }

            sentGeneration = generation;
            receipt = new ActionReceipt(chargerId, action, issuedAt ?? timing.Now);
        }

        var service = action == ChargerAction.Start ? "turn_on" : "turn_off";
        var body = JsonSerializer.Serialize(new { entity_id = map.ChargingSwitch });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.CommandTimeout);
        try
        {
            await RequestAsync(
                baseUri!, "POST", $"/api/services/switch/{service}", body, CurrentToken(), timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HomeAssistantException(HomeAssistantError.Unreachable);
        }

        lock (gate)
        {
            if (generation == sentGeneration)
            {
                receiptGenerations[ReceiptKey(receipt)] = sentGeneration;
            }
        }

        return receipt;
    }

    private bool HasVerifiedControl(string chargerId, HomeChargerEntityMap map)
    {
        if (!mappedChargers.TryGetValue(chargerId, out var discovered)
            || map.ChargingState is not { } sensor || sensor != discovered.ChargingState
            || map.ChargingSwitch is not { } actuator
            || !actuator.StartsWith("switch.", StringComparison.Ordinal)
            || !stateTable.ContainsKey(sensor) || !stateTable.ContainsKey(actuator))
        {
            return false;
        }

        if (discoveredDevices?.TryGetValue(sensor, out var sensorDevice) == true)
        {
            return discoveredDevices.TryGetValue(actuator, out var actuatorDevice)
                && sensorDevice.DeviceId == actuatorDevice.DeviceId;
        }

        return actuator == discovered.ChargingSwitch;
    }

    /// <summary>
    /// Claims schedule ownership for one charger. A receipt must be confirmed by a fresh, matching
    /// reading from this connection; a replayed receipt or a second claimant is refused.
    /// </summary>
    public HomeAssistantClaimResult ClaimScheduleOwner(
        string chargerId, string vin, ActionReceipt receipt, HomeAssistantChargerSnapshot observation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chargerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        var key = ReceiptKey(receipt);
        var now = timing.Now;
        lock (gate)
        {
            if (!receiptGenerations.TryGetValue(key, out var issuedGeneration))
            {
                return HomeAssistantClaimResult.UnknownReceipt;
            }

            if (issuedGeneration != generation || observation.Generation != generation)
            {
                return HomeAssistantClaimResult.StaleReceipt;
            }

            if (consumedReceipts.TryGetValue(key, out var usedFor))
            {
                return HomeAssistantClaimResult.AlreadyClaimed;
            }

            if (owners.TryGetValue(chargerId, out var existing))
            {
                return string.Equals(existing, vin, StringComparison.Ordinal)
                    ? HomeAssistantClaimResult.AlreadyClaimed
                    : HomeAssistantClaimResult.AlreadyOwned;
            }

            if (ConfirmCore(receipt, observation, now) != SessionConfirmation.Confirmed)
            {
                return HomeAssistantClaimResult.Unconfirmed;
            }

            owners[chargerId] = vin;
            consumedReceipts[key] = chargerId;
            return HomeAssistantClaimResult.Claimed;
        }
    }

    public bool ReleaseScheduleOwner(string chargerId, string vin)
    {
        lock (gate)
        {
            if (!owners.TryGetValue(chargerId, out var existing) ||
                !string.Equals(existing, vin, StringComparison.Ordinal))
            {
                return false;
            }

            owners.Remove(chargerId);
            return true;
        }
    }

    /// <summary>Drops the token, closes the socket and clears every ownership and receipt.</summary>
    public Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IHomeAssistantSocket? closing;
        string? account;
        lock (gate)
        {
            closing = socket;
            socket = null;
            account = accountId;
            owners.Clear();
            consumedReceipts.Clear();
            receiptGenerations.Clear();
            stateTable.Clear();
            mappedChargers.Clear();
            discoveredDevices = null;
            chargerKinds.Clear();
            generation++;
            baseUri = null;
            accountId = null;
        }

        closing?.Dispose();
        if (account is not null)
        {
            credentials.DeleteAccount(options.ProviderName, account);
        }

        return Task.CompletedTask;
    }

    // MARK: - Transport

    private async Task<string> RequestAsync(
        Uri address, string method, string path, string? body, string? token, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json"
        };
        if (!string.IsNullOrEmpty(token))
        {
            headers["Authorization"] = $"Bearer {token}";
        }

        if (body is not null)
        {
            headers["Content-Type"] = "application/json";
        }

        var retryable = string.Equals(method, "GET", StringComparison.Ordinal);
        var maximumRetries = retryable ? Math.Min(options.MaxReadRetries, 3) : 0;
        for (var attempt = 0; ; attempt++)
        {
            var request = new HomeAssistantRequest(method, Endpoint(address, path), headers, body);
            HomeAssistantResponse response;
            try
            {
                response = await transport.SendAsync(request, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                if (attempt < maximumRetries)
                {
                    await timing.DelayAsync(ReadRetryDelay(attempt), cancellationToken);
                    continue;
                }

                throw new HomeAssistantException(HomeAssistantError.Unreachable);
            }

            if (response.StatusCode is >= 200 and <= 299)
            {
                return response.Body ?? string.Empty;
            }

            if (attempt < maximumRetries && IsRetryableReadStatus(response.StatusCode))
            {
                await timing.DelayAsync(ReadRetryDelay(attempt), cancellationToken);
                continue;
            }

            throw new HomeAssistantException(response.StatusCode switch
            {
                401 => HomeAssistantError.Unauthorized,
                403 => HomeAssistantError.Forbidden,
                404 => HomeAssistantError.NotFound,
                408 or 429 => HomeAssistantError.RateLimited,
                503 => HomeAssistantError.ShuttingDown,
                _ => HomeAssistantError.Rejected(response.StatusCode, ErrorMessage(response.Body))
            });
        }
    }

    private async Task<HomeAssistantSetup> ReadConfigAsync(Uri address, string token, string account, CancellationToken ct)
    {
        var json = await RequestAsync(address, "GET", "/api/config", null, token, ct);
        var config = ParseObject(json);
        var components = ParseComponents(json);
        return new HomeAssistantSetup(
            account,
            ReadString(config, "location_name") ?? string.Empty,
            ReadString(config, "time_zone") ?? "UTC",
            ReadString(config, "version") ?? string.Empty,
            components.Contains("tibber", StringComparer.Ordinal));
    }

    private async Task<bool> ConnectWithBackoffAsync(bool firstAttempt, CancellationToken cancellationToken)
    {
        var token = CurrentToken();
        for (var attempt = 0; attempt <= options.MaxReconnectAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!firstAttempt || attempt > 0)
            {
                var delay = Backoff(attempt - 1);
                LastBackoff = delay;
                await timing.DelayAsync(delay, cancellationToken);
            }

            try
            {
                await OpenOnceAsync(token, cancellationToken);
                lock (gate)
                {
                    generation++;
                }

                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // A refused token, a dropped frame or a closed socket all lead to another bounded try.
            }
        }

        return false;
    }

    private async Task OpenOnceAsync(string token, CancellationToken cancellationToken)
    {
        EnsureConfigured();
        var socketUri = SocketUri(baseUri!);
        var connection = transport.OpenSocket(socketUri);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.CommandTimeout);
        try
        {
            var greeting = await connection.ReceiveAsync(timeout.Token);
            if (FrameType(greeting) != "auth_required")
            {
                throw new HomeAssistantException(HomeAssistantError.MalformedResponse);
            }

            await connection.SendAsync(
                JsonSerializer.Serialize(new { type = "auth", access_token = token }), timeout.Token);
            var reply = await connection.ReceiveAsync(timeout.Token);
            switch (FrameType(reply))
            {
                case "auth_ok":
                    break;
                case "auth_invalid":
                    throw new HomeAssistantException(HomeAssistantError.Unauthorized);
                default:
                    throw new HomeAssistantException(HomeAssistantError.MalformedResponse);
            }

            var ids = ChargerIds();
            var subscription = ids.Length == 0
                ? JsonSerializer.Serialize(new { id = 1, type = "subscribe_events", event_type = "state_changed" })
                : JsonSerializer.Serialize(new
                {
                    id = 1,
                    type = "subscribe_trigger",
                    trigger = new { platform = "state", entity_id = ids }
                });
            await connection.SendAsync(subscription, timeout.Token);
            if (ids.Length > 0 && !await SubscriptionAcceptedAsync(connection, 1, timeout.Token))
            {
                // Home Assistant reserves triggers for administrators; every user may read state changes.
                await connection.SendAsync(JsonSerializer.Serialize(
                    new { id = 2, type = "subscribe_events", event_type = "state_changed" }), timeout.Token);
                if (!await SubscriptionAcceptedAsync(connection, 2, timeout.Token))
                {
                    throw new HomeAssistantException(HomeAssistantError.Unauthorized);
                }
            }

            lock (gate)
            {
                socket?.Dispose();
                socket = connection;
            }
        }
        catch (Exception)
        {
            connection.Dispose();
            throw;
        }
    }

    private static async Task<bool> SubscriptionAcceptedAsync(
        IHomeAssistantSocket connection, int id, CancellationToken cancellationToken)
    {
        while (await connection.ReceiveAsync(cancellationToken) is { } frame)
        {
            using var document = JsonDocument.Parse(frame);
            var root = document.RootElement;
            if (ReadString(root, "type") == "result"
                && root.TryGetProperty("id", out var answered) && answered.TryGetInt32(out var number) && number == id)
            {
                return root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
            }
        }

        throw new HomeAssistantException(HomeAssistantError.MalformedResponse);
    }

    private async Task<Dictionary<string, HomeAssistantDeviceEntity>?> DeviceRegistryAsync(
        string token, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new { template = DeviceRegistryTemplate });
        try
        {
            var json = await RequestAsync(baseUri!, "POST", "/api/template", body, token, cancellationToken);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var devices = new Dictionary<string, HomeAssistantDeviceEntity>(StringComparer.Ordinal);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                var entity = ReadString(item, "entity_id");
                var device = ReadString(item, "device_id");
                if (string.IsNullOrEmpty(entity) || string.IsNullOrEmpty(device))
                {
                    continue;
                }

                devices[entity] = new HomeAssistantDeviceEntity(
                    entity, device, ReadString(item, "name"), ReadString(item, "manufacturer"),
                    ReadString(item, "model"), ReadString(item, "serial"));
            }

            return devices;
        }
        catch (HomeAssistantException)
        {
            // An administrator-only template on a reader token is best effort, not a setup failure.
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // MARK: - Discovery

    private static List<HomeAssistantDiscoveredCharger> ChargersByPrefix(
        IReadOnlyList<HomeAssistantEntityState> states,
        IReadOnlyDictionary<string, HomeAssistantDeviceEntity>? registry)
    {
        var anchors = states.Where(state =>
            state.Domain == "sensor" && state.Options.Count(option => NexBlueStateOptions.Contains(option)) >= 5);
        var found = new List<HomeAssistantDiscoveredCharger>();
        foreach (var anchor in anchors)
        {
            var dot = anchor.EntityId.IndexOf('.');
            var objectId = dot < 0 ? anchor.EntityId : anchor.EntityId[(dot + 1)..];
            const string suffix = "_charging_state";
            if (!objectId.EndsWith(suffix, StringComparison.Ordinal))
            {
                continue;
            }

            var prefix = objectId[..^suffix.Length];
            if (prefix.Length == 0)
            {
                continue;
            }

            var map = new HomeChargerEntityMap { ChargingState = anchor.EntityId };
            foreach (var member in states.Where(state =>
                state.EntityId != anchor.EntityId && ObjectId(state.EntityId).StartsWith(prefix, StringComparison.Ordinal)))
            {
                Classify(member, map);
            }

            // The device registry's serial is the same identity the device-grouped pass uses.
            // Only when the registry has none does the NexBlue entity prefix identify the charger.
            var known = registry is not null && registry.TryGetValue(anchor.EntityId, out var device)
                ? device : null;
            var serial = FirstNonEmpty(known?.Serial)?.Trim();
            if (serial is { Length: 0 })
            {
                serial = null;
            }

            var display = FirstNonEmpty(known?.DeviceName) ?? serial
                ?? prefix.Trim('_').ToUpperInvariant();
            var name = known?.Manufacturer is { Length: > 0 } brand ? $"{brand} {display}" : $"NexBlue {display}";
            found.Add(new HomeAssistantDiscoveredCharger(
                serial ?? prefix.Trim('_'), name, ChargerKind.NexBlue, map));
        }

        return found;
    }

    private static List<HomeAssistantDiscoveredCharger> ChargersByDevice(
        IReadOnlyList<HomeAssistantEntityState> states, IReadOnlyDictionary<string, HomeAssistantDeviceEntity> devices)
    {
        var statesById = states.ToDictionary(state => state.EntityId, StringComparer.Ordinal);
        var found = new List<HomeAssistantDiscoveredCharger>();
        foreach (var group in devices.Values.GroupBy(device => device.DeviceId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var entries = group.ToArray();
            var deviceStates = entries
                .Select(entry => statesById.GetValueOrDefault(entry.EntityId))
                .Where(state => state is not null)
                .Select(state => state!)
                .OrderBy(state => state.EntityId, StringComparer.Ordinal)
                .ToArray();
            var anchor = StateAnchor(deviceStates);
            if (anchor is null)
            {
                continue;
            }

            var map = new HomeChargerEntityMap { ChargingState = anchor.EntityId };
            foreach (var state in deviceStates.Where(state => state.EntityId != anchor.EntityId))
            {
                Classify(state, map);
            }

            if (map.Power is null || map.SessionEnergy is null)
            {
                continue;
            }

            if (!IsConfirmable(anchor))
            {
                map.ChargingSwitch = null;
            }

            var identity = entries[0];
            var serial = FirstNonEmpty(identity.Serial)?.Trim();
            if (serial is { Length: 0 })
            {
                serial = null;
            }

            var display = FirstNonEmpty(identity.DeviceName, serial, identity.DeviceId, anchor.EntityId);
            var brand = FirstNonEmpty(identity.Manufacturer);
            found.Add(new HomeAssistantDiscoveredCharger(
                FirstNonEmpty(serial, identity.DeviceId, anchor.EntityId)!,
                brand is null ? display! : $"{brand} {display}",
                KindFor(entries.Select(entry => entry.EntityId), brand), map));
        }

        return found;
    }

    private static HomeAssistantEntityState? StateAnchor(IReadOnlyList<HomeAssistantEntityState> states)
    {
        var sensors = states.Where(state => state.Domain == "sensor").ToArray();
        var enumAnchor = sensors.FirstOrDefault(state =>
            state.Options.Count >= 2 && state.Options.Count(IsKnownStatus) >= 2);
        if (enumAnchor is not null)
        {
            return enumAnchor;
        }

        return sensors.FirstOrDefault(state =>
        {
            var name = (state.FriendlyName ?? state.EntityId).ToLowerInvariant();
            return (name.Contains("status", StringComparison.Ordinal) ||
                    name.Contains("state", StringComparison.Ordinal)) && IsKnownStatus(state.State);
        });
    }

    private static bool IsKnownStatus(string raw) => ChargerStates.FromRaw(raw) != ChargerState.Unrecognised;

    private static bool IsConfirmable(HomeAssistantEntityState anchor) =>
        anchor.Options.Count > 0 && anchor.Options.All(IsKnownStatus);

    private static void Classify(HomeAssistantEntityState state, HomeChargerEntityMap map)
    {
        var name = (state.FriendlyName ?? state.EntityId).ToLowerInvariant();
        switch (state.Domain)
        {
            case "switch":
                map.ChargingSwitch ??= state.EntityId;
                break;
            case "binary_sensor":
                if (state.DeviceClass == "lock" || name.Contains("lock", StringComparison.Ordinal))
                {
                    map.CableLock ??= state.EntityId;
                }
                else if (name.Contains("enabled", StringComparison.Ordinal) ||
                         name.Contains("disable", StringComparison.Ordinal))
                {
                    map.ChargingEnabled ??= state.EntityId;
                }

                break;
            case "sensor":
                switch (state.DeviceClass)
                {
                    case "power" when state.Unit?.Trim().ToLowerInvariant() is "w" or "kw":
                        map.Power ??= state.EntityId;
                        break;
                    case "energy":
                        if (state.StateClass == "total_increasing")
                        {
                            map.LifetimeEnergy ??= state.EntityId;
                        }
                        else if (state.StateClass is "total" or null)
                        {
                            map.SessionEnergy ??= state.EntityId;
                        }

                        break;
                    case "current" when name.Contains("limit", StringComparison.Ordinal) &&
                                       !name.Contains("cable", StringComparison.Ordinal):
                        map.CurrentLimit ??= state.EntityId;
                        break;
                    case "battery" when state.Unit == "%":
                        map.VehicleBattery ??= state.EntityId;
                        break;
                }

                break;
            case "number" when name.Contains("limit", StringComparison.Ordinal) &&
                               !name.Contains("cable", StringComparison.Ordinal):
                map.CurrentLimitNumber ??= state.EntityId;
                break;
        }
    }

    private static List<HomeAssistantDiscoveredCharger> Merge(
        IReadOnlyList<HomeAssistantDiscoveredCharger> primary,
        IReadOnlyList<HomeAssistantDiscoveredCharger> fallback)
    {
        var result = new List<HomeAssistantDiscoveredCharger>(primary);
        var anchors = primary.Select(charger => charger.Entities.ChargingState)
            .Where(id => id is not null).Select(id => id!).ToHashSet(StringComparer.Ordinal);
        foreach (var charger in fallback.Where(charger =>
            charger.Entities.ChargingState is null || !anchors.Contains(charger.Entities.ChargingState)))
        {
            result.Add(charger);
        }

        return result.OrderBy(charger => charger.Id, StringComparer.Ordinal).ToList();
    }

    private static ChargerKind KindFor(IEnumerable<string> entityIds, string? manufacturer)
    {
        var brand = manufacturer?.ToLowerInvariant();
        if (brand?.Contains("easee", StringComparison.Ordinal) == true ||
            entityIds.Any(id => id.Contains("easee", StringComparison.OrdinalIgnoreCase)))
        {
            return ChargerKind.Easee;
        }

        if (brand?.Contains("zaptec", StringComparison.Ordinal) == true ||
            entityIds.Any(id => id.Contains("zaptec", StringComparison.OrdinalIgnoreCase)))
        {
            return ChargerKind.Zaptec;
        }

        if (brand?.Contains("nexblue", StringComparison.Ordinal) == true)
        {
            return ChargerKind.NexBlue;
        }

        return ChargerKind.HomeAssistant;
    }

    // MARK: - Normalization

    private static HomeAssistantChargerSnapshot NormalizeCore(
        string chargerId,
        IReadOnlyList<HomeAssistantEntityState> states,
        DateTimeOffset now,
        ChargerKind kind,
        HomeChargerEntityMap? knownMap,
        int generation)
    {
        var byId = states.ToDictionary(state => state.EntityId, StringComparer.Ordinal);
        var map = knownMap ?? InferMap(byId);
        var unavailable = new List<string>();
        HomeAssistantEntityState? statusState = null;
        if (map.ChargingState is { } statusId && byId.TryGetValue(statusId, out var foundStatus))
        {
            statusState = foundStatus;
            if (foundStatus.IsUnavailable)
            {
                unavailable.Add(statusId);
            }
        }

        var state = statusState is null
            ? ChargerState.Unavailable
            : statusState.IsUnavailable
                ? ChargerState.Unavailable
                : ChargerStates.FromRaw(statusState.State);
        var observed = statusState?.ReportedAt ?? now;
        var power = ReadStamped(byId, map.Power, unavailable, reading =>
            reading.Number is { } value ? value / (IsWatts(reading.Unit) ? 1_000 : 1) : null);
        var sessionEnergy = ReadStamped(byId, map.SessionEnergy, unavailable, reading =>
            reading.Number is { } value ? value / (IsWattHours(reading.Unit) ? 1_000 : 1) : null);
        var lifetimeEnergy = ReadStamped(byId, map.LifetimeEnergy, unavailable, reading =>
            reading.Number is { } value ? value / (IsWattHours(reading.Unit) ? 1_000 : 1) : null);
        var limit = ReadStamped(byId, map.CurrentLimit ?? map.CurrentLimitNumber, unavailable, reading =>
            reading.Number is >= 0 and <= 1000 and { } value ? value : null);
        var enabled = ReadBinary(byId, map.ChargingEnabled, unavailable, unlockedIsOn: false);
        var cable = ReadBinary(byId, map.CableLock, unavailable,
            unlockedIsOn: map.CableLock is { } cableId && byId.TryGetValue(cableId, out var lockState)
                && lockState.DeviceClass == "lock");
        var vehicleBattery = ReadStamped(byId, map.VehicleBattery, unavailable, reading =>
            reading.Number is >= 0 and <= 100 and { } value ? value : null);

        return new HomeAssistantChargerSnapshot(
            chargerId, kind, state, power.Value, sessionEnergy.Value, lifetimeEnergy.Value, observed,
            statusState is not null, unavailable, generation, statusState?.ReportedAt is not null, limit.Value,
            PowerReportedAt: power.At, SessionEnergyReportedAt: sessionEnergy.At, CurrentLimitReportedAt: limit.At,
            ChargingEnabled: enabled.Value, ChargingEnabledReportedAt: enabled.At,
            CableLocked: cable.Value, CableLockedReportedAt: cable.At,
            VehicleBatteryPercent: vehicleBattery.Value, VehicleBatteryReportedAt: vehicleBattery.At);
    }

    private static (bool? Value, DateTimeOffset? At) ReadBinary(
        IReadOnlyDictionary<string, HomeAssistantEntityState> byId, string? entityId,
        List<string> unavailable, bool unlockedIsOn)
    {
        if (entityId is null || !byId.TryGetValue(entityId, out var state))
        {
            return default;
        }

        if (state.IsUnavailable)
        {
            unavailable.Add(entityId);
            return default;
        }

        var on = state.State switch { "on" => true, "off" => false, _ => (bool?)null };
        return on is { } value
            ? (unlockedIsOn ? !value : value, state.ReportedAt)
            : default;
    }

    private static (double? Value, DateTimeOffset? At) ReadStamped(
        IReadOnlyDictionary<string, HomeAssistantEntityState> byId,
        string? entityId,
        List<string> unavailable,
        Func<HomeAssistantEntityState, double?> read)
    {
        if (entityId is null || !byId.TryGetValue(entityId, out var state))
        {
            return default;
        }

        if (state.IsUnavailable)
        {
            unavailable.Add(entityId);
            return default;
        }

        return read(state) is { } value && double.IsFinite(value) ? (value, state.ReportedAt) : default;
    }

    private static HomeChargerEntityMap InferMap(IReadOnlyDictionary<string, HomeAssistantEntityState> byId)
    {
        var map = new HomeChargerEntityMap();
        foreach (var state in byId.Values)
        {
            var id = ObjectId(state.EntityId).ToLowerInvariant();
            if (id.EndsWith("_charging_state", StringComparison.Ordinal))
            {
                map.ChargingState ??= state.EntityId;
            }
            else if (id.Contains("session_energy", StringComparison.Ordinal))
            {
                map.SessionEnergy ??= state.EntityId;
            }
            else if (id.Contains("lifetime_energy", StringComparison.Ordinal))
            {
                map.LifetimeEnergy ??= state.EntityId;
            }
            else
            {
                Classify(state, map);
            }
        }

        return map;
    }

    private static SessionConfirmation ConfirmCore(
        ActionReceipt receipt, HomeAssistantChargerSnapshot observation, DateTimeOffset now)
    {
        if (!string.Equals(receipt.ChargerId, observation.ChargerId, StringComparison.Ordinal))
        {
            return SessionConfirmation.Unconfirmed;
        }

        if (!observation.HasReportedTime)
        {
            return SessionConfirmation.Unconfirmed;
        }

        var confirmation = HomeChargingConfirmation.Evaluate(receipt, observation.ObservedAt, now);
        if (confirmation != SessionConfirmation.Confirmed)
        {
            return confirmation;
        }

        if (observation.State is ChargerState.Unavailable or ChargerState.Unrecognised)
        {
            return SessionConfirmation.Unconfirmed;
        }

        var enabled = ChargerStates.IsChargingEnabled(observation.State);
        return receipt.Action == ChargerAction.Start ? enabled ? confirmation : SessionConfirmation.Unconfirmed
            : !enabled ? confirmation : SessionConfirmation.Unconfirmed;
    }

    // MARK: - Frames and payloads

    private HomeAssistantEntityChange? ParseStateChange(string frame)
    {
        try
        {
            using var document = JsonDocument.Parse(frame);
            var root = document.RootElement;
            if (ReadString(root, "type") != "event")
            {
                return null;
            }

            // Home Assistant nests the event under "event"; accept a flat frame as well so a
            // fixture or a simplified bridge that puts event_type/data at the root still reads.
            var eventValue = root.TryGetProperty("event", out var nested) &&
                nested.ValueKind == JsonValueKind.Object ? nested : root;
            var triggered = eventValue.TryGetProperty("variables", out var variables)
                && variables.ValueKind == JsonValueKind.Object;
            if (!triggered && ReadString(eventValue, "event_type") != "state_changed")
            {
                return null;
            }

            if (!(triggered ? variables : eventValue).TryGetProperty(triggered ? "trigger" : "data", out var data)
                || data.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var entityId = ReadString(data, "entity_id");
            if (entityId is null)
            {
                return null;
            }

            HomeAssistantEntityState? newState = null;
            if (data.TryGetProperty(triggered ? "to_state" : "new_state", out var value) && value.ValueKind == JsonValueKind.Object)
            {
                newState = ParseEntity(value);
            }

            return new HomeAssistantEntityChange(entityId, newState, timing.Now);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? FrameType(string? frame)
    {
        if (frame is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(frame);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? ReadString(document.RootElement, "type")
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<HomeAssistantEntityState> ParseStates(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new HomeAssistantException(HomeAssistantError.MalformedResponse);
        }

        var states = new List<HomeAssistantEntityState>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            states.Add(ParseEntity(item));
        }

        return states;
    }

    private static HomeAssistantEntityState ParseEntity(JsonElement element)
    {
        var entityId = ReadString(element, "entity_id");
        if (entityId is null)
        {
            throw new HomeAssistantException(HomeAssistantError.MalformedResponse);
        }

        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.TryGetProperty("attributes", out var raw) && raw.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in raw.EnumerateObject())
            {
                attributes[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString() ?? string.Empty,
                    JsonValueKind.Array => string.Join(",", property.Value.EnumerateArray()
                        .Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString() ?? string.Empty)),
                    JsonValueKind.Null => string.Empty,
                    _ => property.Value.GetRawText()
                };
            }
        }

        var options = attributes.TryGetValue("options", out var rawOptions)
            ? rawOptions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : Array.Empty<string>();
        var stamp = FirstNonEmpty(
            ReadString(element, "last_reported"), ReadString(element, "last_updated"),
            ReadString(element, "last_changed"));
        DateTimeOffset? reported = null;
        if (stamp is not null && DateTimeOffset.TryParse(
                stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            reported = parsed;
        }

        return new HomeAssistantEntityState(
            entityId, ReadString(element, "state") ?? string.Empty, attributes, options, reported);
    }

    private static JsonElement ParseObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.Clone()
                : default;
        }
        catch (JsonException)
        {
            throw new HomeAssistantException(HomeAssistantError.MalformedResponse);
        }
    }

    private static HashSet<string> ParseComponents(string json)
    {
        var config = ParseObject(json);
        if (config.ValueKind != JsonValueKind.Object ||
            !config.TryGetProperty("components", out var components) ||
            components.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return components.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string? ReadString(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string ErrorMessage(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (ReadString(document.RootElement, "message") is { } message)
            {
                return DiagnosticRedaction.SingleLine(message);
            }
        }
        catch (JsonException)
        {
            // Home Assistant answers some action errors with plain text instead.
        }

        return DiagnosticRedaction.SingleLine(body.Trim());
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static bool IsWatts(string? unit) => unit is "W" or "w";

    private static bool IsWattHours(string? unit) => unit is "Wh" or "wh";

    private static string ObjectId(string entityId)
    {
        var dot = entityId.IndexOf('.');
        return dot < 0 ? entityId : entityId[(dot + 1)..];
    }

    private static Uri Endpoint(Uri baseUri, string path) => new(baseUri.AbsoluteUri.TrimEnd('/') + path);

    private static Uri SocketUri(Uri baseUri)
    {
        var path = baseUri.AbsolutePath.TrimEnd('/') + "/api/websocket";
        var builder = new UriBuilder(baseUri)
        {
            Scheme = baseUri.Scheme == "https" ? "wss" : "ws",
            Path = path,
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri;
    }

    private static void ValidateAddress(Uri address)
    {
        if (!address.IsAbsoluteUri ||
            address.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(address.Host) ||
            !string.IsNullOrEmpty(address.UserInfo) ||
            !string.IsNullOrEmpty(address.Query) ||
            !string.IsNullOrEmpty(address.Fragment) ||
            address.AbsolutePath.Contains('\\') ||
            address.AbsolutePath.Contains("..", StringComparison.Ordinal))
        {
            throw new HomeAssistantException(HomeAssistantError.InvalidAddress);
        }

        // The bearer token must not cross the network in clear text.
        HomeAssistantHttpTransport.ThrowIfPlainHttpRemote(address);
    }

    private TimeSpan Backoff(int attempt)
    {
        var milliseconds = options.BaseReconnectDelay.TotalMilliseconds * Math.Pow(2, Math.Max(0, attempt));
        return TimeSpan.FromMilliseconds(Math.Min(milliseconds, options.MaxReconnectDelay.TotalMilliseconds));
    }

    private TimeSpan ReadRetryDelay(int attempt)
    {
        var milliseconds = options.ReadRetryDelay.TotalMilliseconds * Math.Pow(2, Math.Max(0, attempt));
        return TimeSpan.FromMilliseconds(Math.Min(milliseconds, options.MaxReconnectDelay.TotalMilliseconds));
    }

    private static bool IsRetryableReadStatus(int status) =>
        status is 408 or 429 || status is >= 500 and <= 599;

    private static double EstimateEnergy(double? powerKw, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        if (powerKw is not { } power || !double.IsFinite(power) || power <= 0 || endedAt <= startedAt)
        {
            return 0;
        }

        return power * (endedAt - startedAt).TotalHours;
    }

    private CredentialScope ScopeFor(string account) =>
        new(options.ProviderName, account, CredentialGrant.ApiKey);

    private void EnsureConfigured()
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("Home Assistant has not been set up.");
        }
    }

    private string CurrentToken()
    {
        EnsureConfigured();
        return credentials.Read(ScopeFor(accountId!))
            ?? throw new HomeAssistantException(HomeAssistantError.Unauthorized);
    }

    private static string ReceiptKey(ActionReceipt receipt) =>
        $"{receipt.ChargerId}|{(int)receipt.Action}|{receipt.IssuedAt.UtcTicks}";

    private sealed record HomeAssistantDeviceEntity(
        string EntityId,
        string DeviceId,
        string? DeviceName,
        string? Manufacturer,
        string? Model,
        string? Serial);
}
