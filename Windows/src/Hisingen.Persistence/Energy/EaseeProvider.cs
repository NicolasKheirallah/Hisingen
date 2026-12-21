using System.Text.Json;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// Easee's public cloud API (developer.easee.com), used with the owner's own Easee account.
/// Authentication is a username and password exchanged for a one-hour bearer token. State comes
/// from the observations endpoint, commands from the charger's command paths, and finished
/// sessions from the charger's session list.
/// </summary>
public sealed class EaseeProvider : IDirectChargerProvider
{
    public static readonly Uri DefaultBaseUrl = new("https://api.easee.com");
    public const string ApiRoot = "/api";

    /// <summary>Observation IDs read on every poll (developer.easee.com, Charger Observation IDs).</summary>
    public static class Observation
    {
        public const int OpMode = 109;
        public const int CableLocked = 103;
        public const int TotalPowerKw = 120;
        public const int SessionEnergyKwh = 121;
        public const int LifetimeEnergyKwh = 124;
        public const int DynamicChargerCurrent = 48;
        public const int ReasonForNoCurrent = 96;
        public const int ConnectedToCloud = 250;
        public const int CableRating = 104;
        public const int PhaseMode = 38;
        public const int CurrentConnection = 141;

        public static IReadOnlyList<int> All { get; } = new[]
        {
            OpMode, CableLocked, TotalPowerKw, SessionEnergyKwh, LifetimeEnergyKwh,
            DynamicChargerCurrent, ReasonForNoCurrent, ConnectedToCloud, CableRating, PhaseMode,
            CurrentConnection
        };
    }

    private readonly DirectChargerSession session;

    public EaseeProvider(
        DirectChargerCredentials credentials, IPriceTransport transport, Uri? baseUrl = null,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var root = baseUrl ?? DefaultBaseUrl;
        if (!string.Equals(root.IdnHost, DefaultBaseUrl.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Easee requests must go to the Easee cloud.", nameof(baseUrl));
        }

        session = new DirectChargerSession(root, transport, now ?? (() => DateTimeOffset.UtcNow),
            token => SignInAsync(credentials, root, transport, token));
    }

    public ChargerKind Kind => ChargerKind.Easee;

    public TimeSpan SessionLookback => TimeSpan.FromDays(30);

    public static async Task<DirectChargerToken> SignInAsync(
        DirectChargerCredentials credentials, Uri baseUrl, IPriceTransport transport,
        CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            userName = credentials.Username.Trim(),
            password = credentials.Password
        });
        var request = new PriceRequest("POST",
            DirectChargerSession.BuildUri(baseUrl, "/api/accounts/login"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Accept"] = "application/json",
                ["Content-Type"] = "application/json"
            }, body);
        var response = await SendAsync(transport, request, cancellationToken).ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case >= 200 and <= 299:
                break;
            case 400 or 401 or 403 or 404:
                throw new DirectChargerException(DirectChargerFailure.Unauthorized);
            default:
                DirectChargerSession.Check(response.StatusCode, response.Body, response.RetryAfter);
                break;
        }

        using var document = Parse(response.Body);
        var root = document.RootElement;
        var token = DirectChargerJson.String(DirectChargerJson.Property(root, "accessToken"));
        if (string.IsNullOrEmpty(token))
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        var lifetime = DirectChargerJson.Double(DirectChargerJson.Property(root, "expiresIn"))
            ?? 3_600;
        return new DirectChargerToken(token!, TimeSpan.FromSeconds(lifetime));
    }

    public async Task<IReadOnlyList<DirectChargerSummary>> ChargersAsync(
        CancellationToken cancellationToken = default)
    {
        var json = await session.DataAsync("GET", ApiRoot + "/chargers", null, null, cancellationToken)
            .ConfigureAwait(false);
        return ParseChargers(json);
    }

    /// <summary>Reads the charger list. An Equalizer (product code 1000) is a meter, not a charger.</summary>
    public static IReadOnlyList<DirectChargerSummary> ParseChargers(string json)
    {
        using var document = Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        var result = new List<DirectChargerSummary>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = DirectChargerJson.String(DirectChargerJson.Property(item, "id"));
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            if (DirectChargerJson.Double(DirectChargerJson.Property(item, "productCode")) is { } code
                && (int)code == 1_000)
            {
                continue;
            }

            var name = DirectChargerJson.String(DirectChargerJson.Property(item, "name"));
            result.Add(new DirectChargerSummary(id!, string.IsNullOrEmpty(name) ? id! : name));
        }

        return result;
    }

    public async Task<HomeChargerTelemetry> TelemetryAsync(
        string chargerId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var ids = string.Join(',', Observation.All);
        var json = await session.DataAsync(
            "GET", "/state/" + PathComponent(chargerId) + "/observations",
            new[] { ("ids", ids) }, null, cancellationToken).ConfigureAwait(false);
        return ParseTelemetry(json, now);
    }

    /// <summary>
    /// Builds telemetry from an observations answer. An observation carries the time the charger
    /// last changed it, which for a status that stays "disconnected" for a week is a week ago.
    /// That is not staleness, so a reading is stamped with the poll time while the charger is
    /// online; a charger the cloud reports offline is <c>unavailable</c>.
    /// </summary>
    public static HomeChargerTelemetry ParseTelemetry(string json, DateTimeOffset now)
    {
        using var document = Parse(json);
        var root = document.RootElement;
        var rows = root.ValueKind == JsonValueKind.Object
            && DirectChargerJson.Property(root, "observations") is { ValueKind: JsonValueKind.Array }
            ? DirectChargerJson.Property(root, "observations")
            : root;
        if (rows.ValueKind != JsonValueKind.Array)
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        var values = new Dictionary<int, JsonElement>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (DirectChargerJson.Double(DirectChargerJson.Property(row, "id")) is { } id
                && DirectChargerJson.Property(row, "value") is { } value)
            {
                values[(int)id] = value;
            }
        }

        var telemetry = new HomeChargerTelemetry();
        var opMode = DirectChargerJson.Double(values.GetValueOrDefault(Observation.OpMode)) is { } mode
            ? (int)mode
            : (int?)null;
        var cloud = DirectChargerJson.Bool(values.GetValueOrDefault(Observation.ConnectedToCloud));
        if (opMode is null && cloud is null)
        {
            // Nothing the card can trust arrived; an empty telemetry says so without inventing state.
            return telemetry;
        }

        if (opMode is 0 || cloud == false)
        {
            return telemetry with
            {
                Status = new HomeChargerReading<HomeChargerStatus>(HomeChargerStatus.Unavailable, now)
            };
        }

        if (opMode is not { } confirmed)
        {
            return telemetry;
        }

        var reason = DirectChargerJson.Double(values.GetValueOrDefault(Observation.ReasonForNoCurrent))
            is { } code ? (int)code : (int?)null;
        var dynamicCurrent = DirectChargerJson.Double(values.GetValueOrDefault(
            Observation.DynamicChargerCurrent));
        var status = MapStatus(confirmed, reason, dynamicCurrent);
        return telemetry with
        {
            Status = new HomeChargerReading<HomeChargerStatus>(status, now),
            PowerKw = Reading(values, Observation.TotalPowerKw, now, minimum: 0),
            SessionEnergyKwh = Reading(values, Observation.SessionEnergyKwh, now, minimum: 0),
            LifetimeEnergyKwh = Reading(values, Observation.LifetimeEnergyKwh, now, minimum: 0),
            CurrentLimitAmps = Reading(values, Observation.DynamicChargerCurrent, now),
            CableLimitAmps = Reading(values, Observation.CableRating, now, minimum: 0, exclusiveMinimum: true),
            CableLocked = DirectChargerJson.Bool(values.GetValueOrDefault(Observation.CableLocked)) is { } locked
                ? new HomeChargerReading<bool>(locked, now)
                : null,
            PhaseMode = ParsePhaseMode(values.GetValueOrDefault(Observation.PhaseMode)) is { } phaseMode
                ? new HomeChargerReading<HomeChargerPhaseMode>(phaseMode, now)
                : null,
            Network = ParseNetwork(values.GetValueOrDefault(Observation.CurrentConnection)) is { } network
                ? new HomeChargerReading<HomeChargerNetwork>(network, now)
                : null,
            ChargingEnabled = new HomeChargerReading<bool>(status.IsChargingEnabled(), now)
        };
    }

    private static HomeChargerReading<double>? Reading(
        IReadOnlyDictionary<int, JsonElement> values, int id, DateTimeOffset now,
        double? minimum = null, bool exclusiveMinimum = false)
    {
        if (DirectChargerJson.Double(values.GetValueOrDefault(id)) is not { } value
            || !double.IsFinite(value)
            || (minimum is { } floor ? (exclusiveMinimum ? value <= floor : value < floor) : value < 0))
        {
            return null;
        }

        return new HomeChargerReading<double>(value, now);
    }

    /// <summary>Observation 109 with the reason a connected car gets no current (96) and the
    /// dynamic limit (48), folded into Hisingen's charger states.</summary>
    public static HomeChargerStatus MapStatus(int opMode, int? reasonForNoCurrent, double? dynamicCurrentAmps)
    {
        switch (opMode)
        {
            case 0:
                return HomeChargerStatus.Unavailable;
            case 1:
                return HomeChargerStatus.Unplugged;
            case 2:
                if (reasonForNoCurrent is { } reason)
                {
                    if (LoadBalancingReasons.Contains(reason))
                    {
                        return HomeChargerStatus.WaitingForPower;
                    }

                    if (reason == 54)
                    {
                        return HomeChargerStatus.DelayedStart;
                    }
                }

                // A pause sets the dynamic limit to zero: the car is plugged in and held, not waiting.
                if (dynamicCurrentAmps is { } current && current <= 0)
                {
                    return HomeChargerStatus.PluggedIn;
                }

                return HomeChargerStatus.WaitingForVehicle;
            case 3:
                return HomeChargerStatus.Charging;
            case 4:
                return HomeChargerStatus.Finished;
            case 5:
                return HomeChargerStatus.Error;
            case 6:
                return HomeChargerStatus.WaitingForVehicle;
            case 7 or 8:
                return HomeChargerStatus.PluggedIn;
            default:
                return HomeChargerStatus.Unrecognised;
        }
    }

    /// <summary>ReasonForNoCurrent values that mean a load balancer is holding the charger back.</summary>
    public static IReadOnlySet<int> LoadBalancingReasons { get; } = new HashSet<int>
    {
        1, 2, 3, 4, 5, 6, 50, 51, 52
    };

    /// <summary>Observation 38, PHASE MODE: 1 is one phase, 3 is three. Any other code is not guessed.</summary>
    public static HomeChargerPhaseMode? ParsePhaseMode(JsonElement value) =>
        DirectChargerJson.Double(value) is { } code
            ? (int)code switch
            {
                1 => HomeChargerPhaseMode.SinglePhase,
                3 => HomeChargerPhaseMode.ThreePhase,
                _ => null
            }
            : null;

    /// <summary>Observation 141, CURRENT CONNECTION: 0 cellular, 1 wifi.</summary>
    public static HomeChargerNetwork? ParseNetwork(JsonElement value) =>
        DirectChargerJson.Double(value) is { } code
            ? (int)code switch
            {
                0 => HomeChargerNetwork.Mobile,
                1 => HomeChargerNetwork.Wifi,
                _ => null
            }
            : null;

    public async Task SendAsync(
        HomeChargerCommandKind command, string chargerId, HomeChargerTelemetry telemetry,
        CancellationToken cancellationToken = default)
    {
        var root = ApiRoot + "/chargers/" + PathComponent(chargerId) + "/commands";
        switch (command)
        {
            case HomeChargerCommandKind.Pause:
                await session.DataAsync("POST", root + "/pause_charging", null, null, cancellationToken)
                    .ConfigureAwait(false);
                return;
            case HomeChargerCommandKind.Start:
                if (telemetry.State == HomeChargerStatus.DelayedStart)
                {
                    await session.DataAsync("POST", root + "/override_schedule", null, null, cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                try
                {
                    await session.DataAsync("POST", root + "/resume_charging", null, null, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (DirectChargerException error) when (error.Failure == DirectChargerFailure.Rejected)
                {
                    // A charger that wants authorisation refuses a resume; start it instead.
                    await session.DataAsync("POST", root + "/start_charging", null, null, cancellationToken)
                        .ConfigureAwait(false);
                }

                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    public async Task<IReadOnlyList<HomeChargingSessionCandidate>> SessionsAsync(
        string chargerId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        if (to <= from)
        {
            return Array.Empty<HomeChargingSessionCandidate>();
        }

        var path = "/api/sessions/charger/" + PathComponent(chargerId) + "/sessions/"
            + DirectChargerSession.FormatDate(from) + "/" + DirectChargerSession.FormatDate(to);
        var json = await session.DataAsync("GET", path, null, null, cancellationToken)
            .ConfigureAwait(false);
        return ParseSessions(json, chargerId);
    }

    /// <summary>A session that has not ended yet is left out; a later import picks it up.</summary>
    public static IReadOnlyList<HomeChargingSessionCandidate> ParseSessions(string json, string chargerId)
    {
        using var document = Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        var result = new List<HomeChargingSessionCandidate>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || DirectChargerJson.Bool(DirectChargerJson.Property(item, "isComplete")) != true
                || DirectChargerJson.Double(DirectChargerJson.Property(item, "id")) is not { } id
                || DirectChargerJson.Double(DirectChargerJson.Property(item, "kiloWattHours")) is not { } kwh
                || kwh < HomeSessionReconstructor.MinimumSessionKwh)
            {
                continue;
            }

            // The energy window is the better span for matching and pricing; the plug window is
            // the fallback.
            var start = DirectChargerJson.Date(DirectChargerJson.Property(
                    item, "firstEnergyTransferPeriodStarted"))
                ?? DirectChargerJson.Date(DirectChargerJson.Property(item, "carConnected"));
            var end = DirectChargerJson.Date(DirectChargerJson.Property(item, "lastEnergyTransferPeriodEnd"))
                ?? DirectChargerJson.Date(DirectChargerJson.Property(item, "carDisconnected"));
            if (start is not { } began || end is not { } ended || ended <= began)
            {
                continue;
            }

            var sessionId = ((int)id).ToString(System.Globalization.CultureInfo.InvariantCulture);
            result.Add(new HomeChargingSessionCandidate
            {
                Key = HomeChargingSessionCandidate.VendorKey(chargerId, sessionId),
                KeyKind = HomeChargingSessionKeyKind.VendorSessionId,
                ChargerId = chargerId,
                StartedAt = began,
                EndedAt = ended,
                EnergyKwh = kwh,
                EnergySource = "easee_session_api",
                MeasuredAt = ended
            });
        }

        return result;
    }

    public static string PathComponent(string text) => Uri.EscapeDataString(text);

    private static async Task<PriceResponse> SendAsync(
        IPriceTransport transport, PriceRequest request, CancellationToken cancellationToken)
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

    internal static JsonDocument Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }

        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new DirectChargerException(DirectChargerFailure.MalformedResponse);
        }
    }
}
