using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>The tokens a NexBlue sign-in leaves behind. The refresh token is the durable half.</summary>
public sealed record NexBlueSetup(
    DirectChargerToken Bearer, string RefreshToken, IReadOnlyList<DirectChargerSummary> Chargers)
{
    public override string ToString() =>
        $"NexBlueSetup({Chargers.Count} chargers, token redacted)";
}

/// <summary>
/// NexBlue's owner OpenAPI. A myNexBlue account signs in with a password grant once and then keeps
/// the separate refresh grant, which is why the first setup and every later start use different
/// calls. The refresh token is rotated when the service says so.
/// </summary>
public sealed class NexBlueProvider : IDirectChargerProvider, IDirectChargerScheduleProvider
{
    public static readonly Uri DefaultBaseUrl = new("https://api.nexblue.com");
    public const string Root = "/third_party/openapi";

    private readonly DirectChargerSession session;
    private readonly object rotationGate = new();
    private readonly Action<string>? persistRefreshToken;
    private string? refreshToken;

    /// <summary>
    /// <paramref name="persistRefreshToken"/> receives every refresh token the service issues, before
    /// the bearer built from that grant is returned. A storage failure stops the grant, so a token
    /// the service has already rotated away from is never used again.
    /// </summary>
    public NexBlueProvider(
        IPriceTransport transport, string? refreshToken = null, DirectChargerCredentials? credentials = null,
        Uri? baseUrl = null, Func<DateTimeOffset>? now = null,
        Action<string>? persistRefreshToken = null)
    {
        var root = RootUri(baseUrl);
        this.refreshToken = string.IsNullOrWhiteSpace(refreshToken) ? null : refreshToken;
        this.persistRefreshToken = persistRefreshToken;
        session = new DirectChargerSession(root, transport, now ?? (() => DateTimeOffset.UtcNow),
            token => AuthenticateAsync(transport, root, credentials, token));
    }

    private static Uri RootUri(Uri? baseUrl)
    {
        var root = baseUrl ?? DefaultBaseUrl;
        if (!string.Equals(root.IdnHost, DefaultBaseUrl.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("NexBlue requests must go to the NexBlue cloud.", nameof(baseUrl));
        }

        return root;
    }

    public ChargerKind Kind => ChargerKind.NexBlue;

    public TimeSpan SessionLookback => TimeSpan.FromDays(30);

    /// <summary>Signs in with the account's own myNexBlue credentials and returns the refresh token.</summary>
    public static async Task<NexBlueSetup> SignInAsync(
        DirectChargerCredentials credentials, IPriceTransport transport, Uri? baseUrl = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var root = RootUri(baseUrl);
        var tokens = await GrantAsync(transport, root, "login", new Dictionary<string, string>
        {
            ["username"] = credentials.Username.Trim(),
            ["password"] = credentials.Password,
            ["account_type"] = "0"
        }, invalidGrantCode: 1501, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(tokens.RefreshToken))
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        // Use the just-issued bearer directly. Constructing a provider would refresh the token to
        // list chargers, rotating it away from the value returned to the caller.
        var login = new DirectChargerSession(root, transport, () => DateTimeOffset.UtcNow,
            _ => Task.FromResult(tokens.Bearer));
        var json = await login.DataAsync("GET", Root + "/chargers", null, null, cancellationToken)
            .ConfigureAwait(false);
        return new NexBlueSetup(tokens.Bearer, tokens.RefreshToken!, ParseChargers(json));
    }

    public static Task<DirectChargerToken> RefreshAsync(
        string refreshToken, IPriceTransport transport, Uri? baseUrl = null,
        CancellationToken cancellationToken = default,
        Action<string>? persistRefreshToken = null) =>
        RefreshCoreAsync(transport, RootUri(baseUrl), refreshToken, cancellationToken, persistRefreshToken);

    private static async Task<DirectChargerToken> RefreshCoreAsync(
        IPriceTransport transport, Uri root, string refreshToken, CancellationToken cancellationToken,
        Action<string>? persistRefreshToken = null)
    {
        var tokens = await GrantAsync(transport, root, "refresh_token", new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["account_type"] = "0"
        }, invalidGrantCode: 1502, cancellationToken).ConfigureAwait(false);
        if (tokens.RefreshToken is { Length: > 0 } rotated)
        {
            persistRefreshToken?.Invoke(rotated);
        }

        return tokens.Bearer;
    }

    private async Task<DirectChargerToken> AuthenticateAsync(
        IPriceTransport transport, Uri root, DirectChargerCredentials? credentials,
        CancellationToken cancellationToken)
    {
        string? stored;
        lock (rotationGate)
        {
            stored = refreshToken;
        }

        if (stored is null)
        {
            if (credentials is null)
            {
                throw new DirectChargerException(DirectChargerFailure.Unauthorized);
            }

            var setup = await SignInAsync(credentials, transport, root, cancellationToken)
                .ConfigureAwait(false);
            AdoptRefreshToken(setup.RefreshToken);

            return setup.Bearer;
        }

        try
        {
            var tokens = await GrantAsync(transport, root, "refresh_token", new Dictionary<string, string>
            {
                ["refresh_token"] = stored,
                ["account_type"] = "0"
            }, invalidGrantCode: 1502, cancellationToken).ConfigureAwait(false);
            if (tokens.RefreshToken is { Length: > 0 } rotated)
            {
                AdoptRefreshToken(rotated);
            }

            return tokens.Bearer;
        }
        catch (DirectChargerException error) when (error.Failure == DirectChargerFailure.Unauthorized)
        {
            if (credentials is null)
            {
                throw;
            }

            // A revoked refresh token with a working password is a new setup, not a dead account.
            var setup = await SignInAsync(credentials, transport, root, cancellationToken)
                .ConfigureAwait(false);
            AdoptRefreshToken(setup.RefreshToken);

            return setup.Bearer;
        }
    }

    private void AdoptRefreshToken(string token)
    {
        persistRefreshToken?.Invoke(token);
        lock (rotationGate)
        {
            refreshToken = token;
        }
    }

    public async Task<IReadOnlyList<DirectChargerSummary>> ChargersAsync(
        CancellationToken cancellationToken = default)
    {
        var json = await session.DataAsync("GET", Root + "/chargers", null, null, cancellationToken)
            .ConfigureAwait(false);
        return ParseChargers(json);
    }

    public static IReadOnlyList<DirectChargerSummary> ParseChargers(string json)
    {
        using var document = EaseeProvider.Parse(json);
        var rows = DirectChargerJson.Property(document.RootElement, "data");
        if (rows.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<DirectChargerSummary>();
        }

        var result = new List<DirectChargerSummary>();
        foreach (var item in rows.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || DirectChargerJson.String(DirectChargerJson.AnyProperty(item, "serial_number"))
                    is not { Length: > 0 } serial)
            {
                continue;
            }

            result.Add(new DirectChargerSummary(serial, serial));
        }

        return result;
    }

    public async Task<HomeChargerTelemetry> TelemetryAsync(
        string chargerId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var json = await session.DataAsync(
            "GET", CommandPath(chargerId, "status"), null, null, cancellationToken).ConfigureAwait(false);
        return ParseTelemetry(json, now);
    }

    public static HomeChargerTelemetry ParseTelemetry(string json, DateTimeOffset now)
    {
        using var document = EaseeProvider.Parse(json);
        var root = document.RootElement;
        if (DirectChargerJson.Double(DirectChargerJson.AnyProperty(root, "charging_state")) is not { } state)
        {
            return new HomeChargerTelemetry();
        }

        var status = MapStatus((int)state);
        HomeChargerReading<double>? Reading(string name, double floor = 0)
        {
            var value = DirectChargerJson.Double(DirectChargerJson.AnyProperty(root, name));
            return value is { } number && double.IsFinite(number) && number >= floor
                ? new HomeChargerReading<double>(number, now)
                : null;
        }

        var phases = new List<HomeChargerPhase>();
        var volts = DirectChargerJson.AnyProperty(root, "voltage_list");
        var amps = DirectChargerJson.AnyProperty(root, "current_list");
        if (volts.ValueKind == JsonValueKind.Array && amps.ValueKind == JsonValueKind.Array)
        {
            var ampsCount = amps.GetArrayLength();
            var index = 0;
            foreach (var volt in volts.EnumerateArray())
            {
                if (index >= ampsCount)
                {
                    break;
                }

                var current = amps[index];
                if (DirectChargerJson.Double(volt) is { } v && DirectChargerJson.Double(current) is { } a
                    && v >= 0 && a >= 0)
                {
                    phases.Add(new HomeChargerPhase(v, a));
                }

                index++;
            }
        }

        var disabled = DirectChargerJson.Bool(DirectChargerJson.AnyProperty(root, "is_disable"));
        var phaseMode = DirectChargerJson.Double(DirectChargerJson.AnyProperty(root, "phase_charging"))
            is { } phaseCharging
                ? (int)phaseCharging switch
                {
                    0 => HomeChargerPhaseMode.Adaptive,
                    1 => HomeChargerPhaseMode.SinglePhase,
                    2 => HomeChargerPhaseMode.ThreePhase,
                    _ => (HomeChargerPhaseMode?)null
                }
                : null;
        var network = DirectChargerJson.Double(DirectChargerJson.AnyProperty(root, "network_status"))
            is { } networkStatus
                ? (int)networkStatus switch
                {
                    0 => (HomeChargerNetwork?)null,
                    1 => HomeChargerNetwork.Wifi,
                    2 => HomeChargerNetwork.Mobile,
                    3 => HomeChargerNetwork.Ethernet,
                    _ => null
                }
                : null;
        return new HomeChargerTelemetry
        {
            Status = new HomeChargerReading<HomeChargerStatus>(status, now),
            PowerKw = Reading("power"),
            SessionEnergyKwh = Reading("energy"),
            LifetimeEnergyKwh = Reading("lifetime_energy"),
            CurrentLimitAmps = Reading("current_limit"),
            ChargingEnabled = new HomeChargerReading<bool>(status.IsChargingEnabled() && disabled != true, now),
            IsDisabled = disabled is { } isDisabled
                ? new HomeChargerReading<bool>(isDisabled, now)
                : null,
            CableLocked = DirectChargerJson.Bool(DirectChargerJson.AnyProperty(root, "is_lock")) is { } locked
                ? new HomeChargerReading<bool>(locked, now)
                : null,
            Phases = phases.Count > 0
                ? new HomeChargerReading<IReadOnlyList<HomeChargerPhase>>(phases, now)
                : null,
            CableLimitAmps = Reading("cable_current_limit", floor: 1),
            CircuitFuseAmps = Reading("circuit_fuse", floor: 1),
            PhaseMode = phaseMode is { } resolvedPhaseMode
                ? new HomeChargerReading<HomeChargerPhaseMode>(resolvedPhaseMode, now)
                : null,
            Network = network is { } resolvedNetwork
                ? new HomeChargerReading<HomeChargerNetwork>(resolvedNetwork, now)
                : null
        };
    }

    public static HomeChargerStatus MapStatus(int chargingState) => chargingState switch
    {
        0 => HomeChargerStatus.Unplugged,
        1 => HomeChargerStatus.PluggedIn,
        2 => HomeChargerStatus.Charging,
        3 => HomeChargerStatus.Finished,
        4 => HomeChargerStatus.Error,
        5 => HomeChargerStatus.WaitingForPower,
        6 => HomeChargerStatus.DelayedStart,
        7 => HomeChargerStatus.WaitingForVehicle,
        _ => HomeChargerStatus.Unrecognised
    };

    /// <summary>
    /// The charger's own timer list. The detail read supplies the account's role and the site's
    /// time zone; the schedule read is the same command endpoint the vendor's app uses. A charger
    /// that is offline, restricted or not in normal scheduling mode reports no list.
    /// </summary>
    public async Task<PlanChargerSchedule> ScheduleAsync(
        string chargerId, CancellationToken cancellationToken = default)
    {
        var detailJson = await session.DataAsync(
            "GET", ChargerPath(chargerId), null, null, cancellationToken).ConfigureAwait(false);
        var scheduleJson = await session.DataAsync(
            "GET", CommandPath(chargerId, "schedule"), null, null, cancellationToken).ConfigureAwait(false);
        return ParseSchedule(detailJson, scheduleJson, chargerId);
    }

    public static PlanChargerSchedule ParseSchedule(
        string detailJson, string scheduleJson, string chargerId)
    {
        using var detailDocument = EaseeProvider.Parse(detailJson);
        var detail = Unwrapped(detailDocument.RootElement);
        if (DirectChargerJson.Bool(DirectChargerJson.AnyProperty(detail, "online")) == false)
        {
            throw new DirectChargerException(DirectChargerFailure.ChargerOffline);
        }

        if (DirectChargerJson.Double(DirectChargerJson.AnyProperty(detail, "role")) is { } role
            && (int)role != 0)
        {
            throw new DirectChargerException(DirectChargerFailure.Forbidden);
        }

        if (DirectChargerJson.Double(
                DirectChargerJson.AnyProperty(detail, "device_operator_type")) is { } operatorType
            && (int)operatorType == 3)
        {
            throw new DirectChargerException(
                DirectChargerFailure.Rejected, "This charger uses a schedule type Hisingen cannot read.");
        }

        var place = DirectChargerJson.AnyProperty(detail, "place_data");
        var timeZoneId = DirectChargerJson.String(DirectChargerJson.AnyProperty(place, "tz_id"));
        if (string.IsNullOrWhiteSpace(timeZoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out _))
        {
            throw new DirectChargerException(
                DirectChargerFailure.Rejected, "This charger's time zone is not available.");
        }

        using var scheduleDocument = EaseeProvider.Parse(scheduleJson);
        var schedule = Unwrapped(scheduleDocument.RootElement);
        if (DirectChargerJson.Double(DirectChargerJson.AnyProperty(schedule, "schedule_mode")) is not 2)
        {
            throw new DirectChargerException(
                DirectChargerFailure.Rejected, "This charger is not in normal scheduling mode.");
        }

        var rows = DirectChargerJson.AnyProperty(schedule, "charge_schedules");
        var items = new List<PlanChargerScheduleItem>();
        if (rows.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in rows.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var startHour = (int?)DirectChargerJson.Double(
                    DirectChargerJson.AnyProperty(item, "start_hour"));
                var startMinute = (int?)DirectChargerJson.Double(
                    DirectChargerJson.AnyProperty(item, "start_minute"));
                var stopHour = (int?)DirectChargerJson.Double(
                    DirectChargerJson.AnyProperty(item, "stop_hour"));
                var stopMinute = (int?)DirectChargerJson.Double(
                    DirectChargerJson.AnyProperty(item, "stop_minute"));
                if (startHour is not (>= 0 and <= 23) || stopHour is not (>= 0 and <= 23)
                    || startMinute is not (>= 0 and <= 59) || stopMinute is not (>= 0 and <= 59))
                {
                    continue;
                }

                var limit = DirectChargerJson.Double(
                    DirectChargerJson.AnyProperty(item, "schedule_current_limit"));
                items.Add(new PlanChargerScheduleItem(
                    startHour!.Value,
                    startMinute!.Value,
                    stopHour!.Value,
                    stopMinute!.Value,
                    DirectChargerJson.Bool(DirectChargerJson.AnyProperty(item, "enabled")) == true,
                    limit is > 0 ? (int)limit.Value : null));
            }
        }

        return new PlanChargerSchedule("nexblue", items, timeZoneId);
    }

    private static JsonElement Unwrapped(JsonElement root)
    {
        var data = DirectChargerJson.AnyProperty(root, "data");
        return data.ValueKind == JsonValueKind.Object ? data : root;
    }

    public async Task SendAsync(
        HomeChargerCommandKind command, string chargerId, HomeChargerTelemetry telemetry,
        CancellationToken cancellationToken = default)
    {
        var action = command == HomeChargerCommandKind.Start ? "start_charging" : "stop_charging";
        var json = await session.DataAsync(
            "POST", CommandPath(chargerId, action), null, "{}", cancellationToken).ConfigureAwait(false);
        using var document = EaseeProvider.Parse(json);
        var code = CommandResult(document.RootElement);
        switch (code)
        {
            case 0:
                return;
            case 2:
                throw new DirectChargerException(DirectChargerFailure.Forbidden);
            case 3:
                throw new DirectChargerException(
                    DirectChargerFailure.Rejected, "The charger's safety self-test failed.", 200);
            case 4:
                throw new DirectChargerException(
                    DirectChargerFailure.Rejected, "Charging is disabled on this charger.", 200);
            case 5:
                throw new DirectChargerException(
                    DirectChargerFailure.Rejected, "Another user is using this charger.", 200);
            default:
                throw new DirectChargerException(DirectChargerFailure.Rejected, string.Empty, 200);
        }
    }

    /// <summary>
    /// NexBlue answers a command with <c>result</c>. It is either the vendor's integer code or the
    /// literal <c>"success"</c>; the older <c>code</c> field is not this endpoint's answer.
    /// </summary>
    private static int CommandResult(JsonElement root)
    {
        var result = DirectChargerJson.AnyProperty(root, "result");
        if (result.ValueKind == JsonValueKind.Number && result.TryGetInt32(out var code))
        {
            return code;
        }

        if (result.ValueKind == JsonValueKind.String
            && string.Equals(result.GetString(), "success", StringComparison.Ordinal))
        {
            return 0;
        }

        throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
    }

    public async Task<IReadOnlyList<HomeChargingSessionCandidate>> SessionsAsync(
        string chargerId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        if (to <= from)
        {
            return Array.Empty<HomeChargingSessionCandidate>();
        }

        var candidates = new List<HomeChargingSessionCandidate>();
        var start = from;
        // The window is bounded per request; the lookback is the vendor's limit, not a request size.
        while (start < to)
        {
            var end = start.AddDays(29) < to ? start.AddDays(29) : to;
            var json = await session.DataAsync(
                "GET", Root + "/sessions/charger/" + EaseeProvider.PathComponent(chargerId),
                new[]
                {
                    ("from_date", DirectChargerSession.FormatDate(start.AddDays(-1))),
                    ("to_date", DirectChargerSession.FormatDate(end))
                }, null, cancellationToken).ConfigureAwait(false);
            candidates.AddRange(ParseSessions(json, chargerId).Where(candidate =>
                candidate.EndedAt >= start && (end == to || candidate.EndedAt < end)));
            start = end;
        }

        return candidates;
    }

    public static IReadOnlyList<HomeChargingSessionCandidate> ParseSessions(string json, string chargerId)
    {
        using var document = EaseeProvider.Parse(json);
        var rows = DirectChargerJson.Property(document.RootElement, "data");
        if (rows.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<HomeChargingSessionCandidate>();
        }

        var result = new List<HomeChargingSessionCandidate>();
        foreach (var item in rows.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var start = Epoch(DirectChargerJson.AnyProperty(item, "start_timestamp"));
            var end = Epoch(DirectChargerJson.AnyProperty(item, "end_timestamp"));
            var energy = DirectChargerJson.Double(DirectChargerJson.AnyProperty(item, "consumption"));
            if (start is not { } began || end is not { } ended || ended <= began
                || energy is not { } kwh || kwh < HomeSessionReconstructor.MinimumSessionKwh)
            {
                continue;
            }

            var key = "nexblue:" + chargerId + ":" + DirectChargerSession.FormatDate(began) + ":"
                + DirectChargerSession.FormatDate(ended);
            result.Add(new HomeChargingSessionCandidate
            {
                Key = key,
                KeyKind = HomeChargingSessionKeyKind.VendorWindow,
                ChargerId = chargerId,
                StartedAt = began,
                EndedAt = ended,
                EnergyKwh = kwh,
                EnergySource = "nexblue_session_api",
                MeasuredAt = ended,
                StartReason = DirectChargerJson.String(
                    DirectChargerJson.AnyProperty(item, "start_reason")),
                StopReason = DirectChargerJson.String(
                    DirectChargerJson.AnyProperty(item, "stop_reason"))
            });
        }

        return result;
    }

    private static DateTimeOffset? Epoch(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number))
        {
            return DirectChargerJson.Date(value);
        }

        return DirectChargerJson.Epoch(number);
    }

    private static string ChargerPath(string chargerId) => Root + "/chargers/"
        + EaseeProvider.PathComponent(chargerId);

    private static string CommandPath(string chargerId, string action) =>
        ChargerPath(chargerId) + "/cmd/" + action;

    private sealed record TokenResponse(string AccessToken, string? RefreshToken, double ExpiresIn)
    {
        public DirectChargerToken Bearer => new(AccessToken, TimeSpan.FromSeconds(ExpiresIn));
    }

    private static async Task<TokenResponse> GrantAsync(
        IPriceTransport transport, Uri root, string action, Dictionary<string, string> fields,
        int invalidGrantCode, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(fields.ToDictionary(
            pair => pair.Key,
            pair => pair.Key == "account_type"
                && int.TryParse(pair.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kind)
                    ? (object)kind
                    : pair.Value));
        var request = new PriceRequest("POST",
            DirectChargerSession.BuildUri(root, Root + "/account/" + action),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Accept"] = "application/json",
                ["Content-Type"] = "application/json"
            }, body);
        PriceResponse response;
        try
        {
            response = await transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new DirectChargerException(DirectChargerFailure.Unreachable);
        }

        if (response.StatusCode == 403
            || (response.StatusCode == 400 && ErrorCode(response.Body) == invalidGrantCode))
        {
            throw new DirectChargerException(DirectChargerFailure.Unauthorized);
        }

        if (response.StatusCode is < 200 or > 299)
        {
            throw new DirectChargerException(
                response.StatusCode switch
                {
                    401 => DirectChargerFailure.Unauthorized,
                    403 => DirectChargerFailure.Forbidden,
                    404 => DirectChargerFailure.NotFound,
                    429 => DirectChargerFailure.RateLimited,
                    _ => DirectChargerFailure.Rejected
                },
                statusCode: response.StatusCode);
        }

        using var document = EaseeProvider.Parse(response.Body);
        var payload = document.RootElement;
        var token = DirectChargerJson.String(DirectChargerJson.AnyProperty(payload, "access_token"));
        var expires = DirectChargerJson.Double(DirectChargerJson.AnyProperty(payload, "expires_in"));
        if (string.IsNullOrEmpty(token) || expires is not > 0
            || !double.IsFinite(expires.Value) || expires > TimeSpan.FromDays(30).TotalSeconds)
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        return new TokenResponse(
            token!,
            DirectChargerJson.String(DirectChargerJson.AnyProperty(payload, "refresh_token")),
            expires!.Value);
    }

    private static int? ErrorCode(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            return DirectChargerJson.Double(
                DirectChargerJson.Property(document.RootElement, "code")) is { } code
                    ? (int)code
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
