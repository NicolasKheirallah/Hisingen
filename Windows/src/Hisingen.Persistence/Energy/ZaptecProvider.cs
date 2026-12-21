using System.Text.Json;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// Zaptec's cloud API (docs.zaptec.com), used with the owner's Zaptec account. Sign-in is the
/// OAuth password grant at <c>/oauth/token</c>: a one-hour bearer token and no refresh token, so
/// Hisingen signs in again when it ends. A poll is one request a minute, well under the vendor's
/// guidance. As with Easee, a state's own timestamp says when it changed, not when Zaptec last
/// vouched for it, so readings are stamped with the poll time while the charger is online.
/// </summary>
public sealed class ZaptecProvider : IDirectChargerProvider
{
    public static readonly Uri DefaultBaseUrl = new("https://api.zaptec.com");

    /// <summary>State IDs from Zaptec's State Observation Reference.</summary>
    public static class State
    {
        public const int OperationMode = 710;
        public const int TotalChargePowerWatts = 513;
        public const int SessionEnergyKwh = 553;
        public const int ChargeCurrentSet = 708;
        public const int FinalStopActive = 718;
        public const int NextScheduleEvent = 763;
        public const int IsOnline = -2;
        public const int CommunicationMode = 150;
        public const int VoltagePhase1 = 501;
        public const int VoltagePhase2 = 502;
        public const int VoltagePhase3 = 503;
        public const int CurrentPhase1 = 507;
        public const int CurrentPhase2 = 508;
        public const int CurrentPhase3 = 509;
        public const int SetPhases = 519;
        public const int CableType = 714;
    }

    /// <summary>Command IDs from Zaptec's <c>sendCommand</c> documentation.</summary>
    public static class Command
    {
        public const int Pause = 506;
        public const int Resume = 507;
    }

    private readonly DirectChargerSession session;

    public ZaptecProvider(
        DirectChargerCredentials credentials, IPriceTransport transport, Uri? baseUrl = null,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var root = baseUrl ?? DefaultBaseUrl;
        if (!string.Equals(root.IdnHost, DefaultBaseUrl.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Zaptec requests must go to the Zaptec cloud.", nameof(baseUrl));
        }

        session = new DirectChargerSession(root, transport, now ?? (() => DateTimeOffset.UtcNow),
            token => SignInAsync(credentials, root, transport, token));
    }

    public ChargerKind Kind => ChargerKind.Zaptec;

    public TimeSpan SessionLookback => TimeSpan.FromDays(30);

    public static async Task<DirectChargerToken> SignInAsync(
        DirectChargerCredentials credentials, Uri baseUrl, IPriceTransport transport,
        CancellationToken cancellationToken)
    {
        var body = DirectChargerSession.FormBody(new[]
        {
            ("grant_type", "password"),
            ("username", credentials.Username.Trim()),
            ("password", credentials.Password),
            ("scope", "openid")
        });
        var request = new PriceRequest("POST",
            DirectChargerSession.BuildUri(baseUrl, "/oauth/token"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Accept"] = "application/json",
                ["Content-Type"] = "application/x-www-form-urlencoded"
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

        switch (response.StatusCode)
        {
            case >= 200 and <= 299:
                break;
            // `invalid_grant` arrives as a 400; either way the account or password was not accepted.
            case 400 or 401 or 403:
                throw new DirectChargerException(DirectChargerFailure.Unauthorized);
            default:
                DirectChargerSession.Check(response.StatusCode, response.Body, response.RetryAfter);
                break;
        }

        using var document = EaseeProvider.Parse(response.Body);
        var root = document.RootElement;
        var token = DirectChargerJson.String(DirectChargerJson.Property(root, "access_token"));
        if (string.IsNullOrEmpty(token))
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        var lifetime = DirectChargerJson.Double(DirectChargerJson.Property(root, "expires_in")) ?? 3_600;
        return new DirectChargerToken(token!, TimeSpan.FromSeconds(lifetime));
    }

    public async Task<IReadOnlyList<DirectChargerSummary>> ChargersAsync(
        CancellationToken cancellationToken = default)
    {
        var json = await session.DataAsync(
            "GET", "/api/chargers", new[] { ("PageSize", "100") }, null, cancellationToken)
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
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = DirectChargerJson.String(DirectChargerJson.AnyProperty(row, "id"));
            if (string.IsNullOrEmpty(id)
                || DirectChargerJson.Bool(DirectChargerJson.AnyProperty(row, "active")) == false)
            {
                continue;
            }

            var name = DirectChargerJson.String(DirectChargerJson.AnyProperty(row, "name"))
                ?? DirectChargerJson.String(DirectChargerJson.AnyProperty(row, "deviceId"))
                ?? id!;
            result.Add(new DirectChargerSummary(
                id!, name,
                DirectChargerJson.String(DirectChargerJson.AnyProperty(row, "installationName")),
                DirectChargerJson.Bool(DirectChargerJson.AnyProperty(row, "isOnline"))));
        }

        return result;
    }

    public async Task<HomeChargerTelemetry> TelemetryAsync(
        string chargerId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var json = await session.DataAsync(
            "GET", "/api/chargers/" + EaseeProvider.PathComponent(chargerId) + "/state",
            null, null, cancellationToken).ConfigureAwait(false);
        return ParseTelemetry(json, now);
    }

    public static HomeChargerTelemetry ParseTelemetry(string json, DateTimeOffset now)
    {
        using var document = EaseeProvider.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        var values = new Dictionary<int, string>(capacity: 32);
        foreach (var row in document.RootElement.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object
                || DirectChargerJson.Double(DirectChargerJson.AnyProperty(row, "stateId")) is not { } id)
            {
                continue;
            }

            values[(int)id] = DirectChargerJson.String(DirectChargerJson.AnyProperty(row, "valueAsString"))
                ?? string.Empty;
        }

        var telemetry = new HomeChargerTelemetry();
        if (DirectChargerSession.Integer(values.GetValueOrDefault(State.OperationMode)) is not { } mode)
        {
            return telemetry;
        }

        if (values.TryGetValue(State.IsOnline, out var online)
            && DirectChargerJson.Bool(JsonSerializer.SerializeToElement(online)) == false)
        {
            return telemetry with
            {
                Status = new HomeChargerReading<HomeChargerStatus>(HomeChargerStatus.Unavailable, now)
            };
        }

        var finalStop = values.TryGetValue(State.FinalStopActive, out var stop)
            ? DirectChargerJson.Bool(JsonSerializer.SerializeToElement(stop))
            : null;
        var scheduled = IsScheduled(values.GetValueOrDefault(State.NextScheduleEvent), now);
        var status = MapStatus(mode, finalStop, scheduled);
        return telemetry with
        {
            Status = new HomeChargerReading<HomeChargerStatus>(status, now),
            PowerKw = Watts(values, State.TotalChargePowerWatts, now),
            SessionEnergyKwh = Kwh(values, State.SessionEnergyKwh, now),
            CurrentLimitAmps = Kwh(values, State.ChargeCurrentSet, now),
            CableLimitAmps = Kwh(values, State.CableType, now),
            Phases = Phases(values, now),
            PhaseMode = ParsePhaseMode(values.GetValueOrDefault(State.SetPhases)) is { } phaseMode
                ? new HomeChargerReading<HomeChargerPhaseMode>(phaseMode, now)
                : null,
            Network = ParseNetwork(values.GetValueOrDefault(State.CommunicationMode)) is { } network
                ? new HomeChargerReading<HomeChargerNetwork>(network, now)
                : null,
            ChargingEnabled = new HomeChargerReading<bool>(status.IsChargingEnabled(), now)
        };
    }

    private static HomeChargerReading<double>? Watts(
        IReadOnlyDictionary<int, string> values, int id, DateTimeOffset now) =>
        DirectChargerSession.Double(values.GetValueOrDefault(id)) is { } watts
            && double.IsFinite(watts)
                ? new HomeChargerReading<double>(Math.Max(0, watts) / 1_000, now)
                : null;

    private static HomeChargerReading<double>? Kwh(
        IReadOnlyDictionary<int, string> values, int id, DateTimeOffset now, bool exclusiveMinimum = false) =>
        DirectChargerSession.Double(values.GetValueOrDefault(id)) is { } value
            && double.IsFinite(value) && (exclusiveMinimum ? value > 0 : value >= 0)
                ? new HomeChargerReading<double>(value, now)
                : null;

    /// <summary>Zaptec reports each phase's voltage and current as two states. A phase missing
    /// either reading is left out; pairing it with a neighbour would invent one.</summary>
    public static HomeChargerReading<IReadOnlyList<HomeChargerPhase>>? Phases(
        IReadOnlyDictionary<int, string> values, DateTimeOffset now)
    {
        var phases = new List<HomeChargerPhase>(3);
        foreach (var (voltsId, ampsId) in new[]
                 {
                     (State.VoltagePhase1, State.CurrentPhase1),
                     (State.VoltagePhase2, State.CurrentPhase2),
                     (State.VoltagePhase3, State.CurrentPhase3)
                 })
        {
            if (DirectChargerSession.Double(values.GetValueOrDefault(voltsId)) is not { } volts
                || DirectChargerSession.Double(values.GetValueOrDefault(ampsId)) is not { } amps
                || !double.IsFinite(volts) || !double.IsFinite(amps) || volts < 0 || amps < 0)
            {
                continue;
            }

            phases.Add(new HomeChargerPhase(volts, amps));
        }

        return phases.Count == 0
            ? null
            : new HomeChargerReading<IReadOnlyList<HomeChargerPhase>>(phases, now);
    }

    /// <summary>State 519, SetPhases. Zaptec's PhaseIdMap: 1, 2, 3, 5, 6 and 8 are one phase on
    /// the TN or IT grid; 4 and 9 are all three. A value outside the table reads as nil.</summary>
    public static HomeChargerPhaseMode? ParsePhaseMode(string? raw) =>
        DirectChargerSession.Integer(raw) is { } value
            ? value switch
            {
                1 or 2 or 3 or 5 or 6 or 8 => HomeChargerPhaseMode.SinglePhase,
                4 or 9 => HomeChargerPhaseMode.ThreePhase,
                _ => null
            }
            : null;

    /// <summary>State 150: Wifi, LTE or none. PLC has no wording of its own and stays out.</summary>
    public static HomeChargerNetwork? ParseNetwork(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "wifi" => HomeChargerNetwork.Wifi,
        "lte" => HomeChargerNetwork.Mobile,
        "none" => HomeChargerNetwork.None,
        _ => null
    };

    /// <summary>Whether Zaptec holds a schedule event. The value is a time when there is one; an
    /// empty value or a time already past means there is none.</summary>
    public static bool IsScheduled(string? raw, DateTimeOffset now)
    {
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text) || text == "0")
        {
            return false;
        }

        return DirectChargerSession.ParseDate(text) is not { } at || at > now;
    }

    /// <summary>Operation mode 710 with the final-stop flag (718) and any schedule event (763).</summary>
    public static HomeChargerStatus MapStatus(int operationMode, bool? finalStopActive, bool hasScheduledEvent) =>
        operationMode switch
        {
            1 => HomeChargerStatus.Unplugged,
            2 => hasScheduledEvent ? HomeChargerStatus.DelayedStart : HomeChargerStatus.PluggedIn,
            3 => HomeChargerStatus.Charging,
            5 => finalStopActive == true
                ? hasScheduledEvent ? HomeChargerStatus.DelayedStart : HomeChargerStatus.PluggedIn
                : HomeChargerStatus.Finished,
            _ => HomeChargerStatus.Unrecognised
        };

    public async Task SendAsync(
        HomeChargerCommandKind command, string chargerId, HomeChargerTelemetry telemetry,
        CancellationToken cancellationToken = default)
    {
        // Zaptec has a pause and a resume and no "start": a charge that is not paused or scheduled
        // has nothing to resume, and Zaptec says so. That answer is shown as it is.
        var id = command == HomeChargerCommandKind.Pause ? Command.Pause : Command.Resume;
        var json = await session.DataAsync(
            "POST", "/api/chargers/" + EaseeProvider.PathComponent(chargerId) + "/sendCommand/" + id,
            null, null, cancellationToken).ConfigureAwait(false);
        CheckCommandAnswer(json);
    }

    /// <summary>A command refused because of the charger's state can arrive inside a 200.</summary>
    public static void CheckCommandAnswer(string json)
    {
        using var document = EaseeProvider.Parse(json);
        if (DirectChargerJson.Double(DirectChargerJson.AnyProperty(document.RootElement, "code")) is not { } code
            || code is 0 or 200)
        {
            return;
        }

        throw new DirectChargerException(
            DirectChargerFailure.Rejected,
            DirectChargerJson.String(DirectChargerJson.AnyProperty(document.RootElement, "message")) ?? string.Empty,
            (int)code);
    }

    public async Task<IReadOnlyList<HomeChargingSessionCandidate>> SessionsAsync(
        string chargerId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        if (to <= from)
        {
            return Array.Empty<HomeChargingSessionCandidate>();
        }

        var candidates = new List<HomeChargingSessionCandidate>();
        string? cursor = null;
        // Bounded: a page is 200 sessions, so ten pages is far more than a home charger makes.
        for (var page = 0; page < 10; page++)
        {
            var query = new List<(string, string)>
            {
                ("From", DirectChargerSession.FormatDate(from)),
                ("To", DirectChargerSession.FormatDate(to)),
                ("ChargerId", chargerId),
                ("PageSize", "200"),
                ("Order", "0")
            };
            if (cursor is not null)
            {
                query.Add(("Cursor", cursor));
            }

            var json = await session.DataAsync("GET", "/api/sessions/archived", query, null, cancellationToken)
                .ConfigureAwait(false);
            var batch = ParseSessions(json, chargerId);
            candidates.AddRange(batch);
            var next = NextCursor(json);
            if (next is null)
            {
                break;
            }

            cursor = next;
        }

        return candidates;
    }

    public static IReadOnlyList<HomeChargingSessionCandidate> ParseSessions(string json, string chargerId)
    {
        using var document = EaseeProvider.Parse(json);
        var rows = DirectChargerJson.Property(document.RootElement, "sessions");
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

            var id = DirectChargerJson.String(DirectChargerJson.AnyProperty(item, "id"));
            if (string.IsNullOrEmpty(id)
                || DirectChargerJson.Bool(DirectChargerJson.AnyProperty(item, "voided")) == true
                || DirectChargerJson.String(DirectChargerJson.AnyProperty(item, "replacedBySessionId"))
                    is { Length: > 0 })
            {
                continue;
            }

            var start = DirectChargerJson.Date(DirectChargerJson.AnyProperty(item, "startDateTime"));
            var end = DirectChargerJson.Date(DirectChargerJson.AnyProperty(item, "endDateTime"));
            var energy = DirectChargerJson.Double(DirectChargerJson.AnyProperty(item, "energy"));
            if (start is not { } began || end is not { } ended || ended <= began
                || energy is not { } kwh || kwh < HomeSessionReconstructor.MinimumSessionKwh)
            {
                continue;
            }

            var details = DirectChargerJson.AnyProperty(item, "energyDetails");
            result.Add(new HomeChargingSessionCandidate
            {
                Key = HomeChargingSessionCandidate.VendorKey(chargerId, id!),
                KeyKind = HomeChargingSessionKeyKind.VendorSessionId,
                ChargerId = chargerId,
                StartedAt = began,
                EndedAt = ended,
                EnergyKwh = kwh,
                EnergySource = "zaptec_session_api",
                MeasuredAt = ended,
                Intervals = Intervals(details, began, ended)
            });
        }

        return result;
    }

    /// <summary>Cumulative readings become the energy of each stretch between them. The stretch
    /// before the first reading is not invented: its energy is whatever the first reading holds.</summary>
    public static IReadOnlyList<HomeEnergyInterval> Intervals(
        JsonElement details, DateTimeOffset start, DateTimeOffset end)
    {
        if (details.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<HomeEnergyInterval>();
        }

        var readings = details.EnumerateArray()
            .Where(row => row.ValueKind == JsonValueKind.Object)
            .Select(row => (
                At: DirectChargerJson.Date(DirectChargerJson.AnyProperty(row, "timestamp")),
                Kwh: DirectChargerJson.Double(DirectChargerJson.AnyProperty(row, "energy"))))
            .Where(row => row.At is not null && row.Kwh is not null)
            .OrderBy(row => row.At)
            .ToArray();
        if (readings.Length == 0)
        {
            return Array.Empty<HomeEnergyInterval>();
        }

        var result = new List<HomeEnergyInterval>();
        var previousAt = start;
        var previousKwh = 0d;
        foreach (var reading in readings)
        {
            var at = reading.At!.Value;
            var kwh = reading.Kwh!.Value;
            var delta = kwh - previousKwh;
            if (delta > 0 && at > previousAt && at <= end.AddMinutes(1))
            {
                result.Add(new HomeEnergyInterval(previousAt, at, delta));
            }

            previousAt = at;
            previousKwh = kwh;
        }

        return result;
    }

    private static string? NextCursor(string json)
    {
        using var document = EaseeProvider.Parse(json);
        var root = document.RootElement;
        return DirectChargerJson.Bool(DirectChargerJson.AnyProperty(root, "hasMore")) == true
            && DirectChargerJson.String(DirectChargerJson.AnyProperty(root, "cursor")) is { Length: > 0 } next
                ? next
                : null;
    }
}
