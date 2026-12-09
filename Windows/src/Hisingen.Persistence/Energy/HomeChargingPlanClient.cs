using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>One call the Home Assistant plan component exposes.</summary>
public enum HomeChargingPlanService
{
    PreviewPlan,
    SubmitPlan,
    CancelPlan,
    PausePlan,
    ResumePlan,
    GetStatus
}

/// <summary>
/// What Hisingen asks Home Assistant to run. The deadline is an absolute instant; the time zone
/// only decides how it is shown. The charger entity map travels separately because it belongs to
/// the persistence layer's discovery result, not to the domain.
/// </summary>
public sealed record HomeChargingPlanRequest
{
    public required string PlanId { get; init; }
    public required string ChargerId { get; init; }
    public required HomePlanTarget Target { get; init; }
    public required DateTimeOffset Deadline { get; init; }
    public required string TimeZoneIdentifier { get; init; }
    public required string VehicleName { get; init; }
    public required double UsableCapacityKwh { get; init; }
    public required double ChargingLossFactor { get; init; }
    public string? TibberHome { get; init; }
    public double NetworkFeeOrePerKwh { get; init; }
    public double RateHintKw { get; init; }
}

/// <summary>A refused plan call. The message never carries a token or a request body.</summary>
public sealed class HomeChargingPlanException(HomeChargingPlanFailure failure, string? message = null)
    : Exception(message ?? DefaultMessage(failure))
{
    public HomeChargingPlanFailure Failure { get; } = failure;

    private static string DefaultMessage(HomeChargingPlanFailure failure) => failure switch
    {
        HomeChargingPlanFailure.NeedsHomeAssistant =>
            "Only a Home Assistant charger can run a Home Assistant plan.",
        HomeChargingPlanFailure.NotPaired =>
            "The plan belongs to a different vehicle or charger than the one paired.",
        HomeChargingPlanFailure.ComponentNotInstalled =>
            "The Hisingen Home Charging component is not installed in Home Assistant.",
        HomeChargingPlanFailure.Unreachable => "Home Assistant could not be reached.",
        HomeChargingPlanFailure.MalformedResponse =>
            "Home Assistant answered, but not with a plan status this app can read.",
        _ => "Home Assistant refused the plan."
    };
}

/// <summary>
/// The <c>hisingen_home_charging</c> component's plan services. A call succeeds only when Home
/// Assistant returns a readable plan status; an accepted HTTP request with no readable status is
/// an error, never a fabricated success.
/// </summary>
public sealed class HomeChargingPlanClient
{
    public const string ComponentDomain = "hisingen_home_charging";

    private readonly HomeAssistantClient client;

    public HomeChargingPlanClient(HomeAssistantClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public bool IsAvailable => client.IsConfigured;

    public Task<HomeChargingPlanStatus?> PreviewPlanAsync(
        HomeChargingPlanRequest request, HomeChargerEntityMap entities, CancellationToken cancellationToken = default) =>
        CallAsync(HomeChargingPlanService.PreviewPlan, request, entities, cancellationToken);

    public Task<HomeChargingPlanStatus?> SubmitPlanAsync(
        HomeChargingPlanRequest request, HomeChargerEntityMap entities, CancellationToken cancellationToken = default) =>
        CallAsync(HomeChargingPlanService.SubmitPlan, request, entities, cancellationToken);

    public Task<HomeChargingPlanStatus?> CancelPlanAsync(
        string chargerId, CancellationToken cancellationToken = default) =>
        CallAsync(HomeChargingPlanService.CancelPlan, SimpleRequest(chargerId), null, cancellationToken);

    public Task<HomeChargingPlanStatus?> PausePlanAsync(
        string chargerId, CancellationToken cancellationToken = default) =>
        CallAsync(HomeChargingPlanService.PausePlan, SimpleRequest(chargerId), null, cancellationToken);

    public Task<HomeChargingPlanStatus?> ResumePlanAsync(
        string chargerId, CancellationToken cancellationToken = default) =>
        CallAsync(HomeChargingPlanService.ResumePlan, SimpleRequest(chargerId), null, cancellationToken);

    public Task<HomeChargingPlanStatus?> GetStatusAsync(
        string chargerId, CancellationToken cancellationToken = default) =>
        CallAsync(HomeChargingPlanService.GetStatus, SimpleRequest(chargerId), null, cancellationToken);

    /// <summary>
    /// Previewing is free of side effects; submitting, cancelling, pausing and resuming each ask
    /// the component to change something and are only reported when the component answers.
    /// </summary>
    private async Task<HomeChargingPlanStatus?> CallAsync(
        HomeChargingPlanService service, HomeChargingPlanRequest request,
        HomeChargerEntityMap? entities, CancellationToken cancellationToken)
    {
        var body = BuildBody(service, request, entities);
        string json;
        try
        {
            json = await client.CallServiceForResponseAsync(
                ComponentDomain, ServiceName(service), body, cancellationToken).ConfigureAwait(false);
        }
        catch (HomeAssistantException error)
        {
            throw Map(error);
        }

        var status = ParseStatus(json);
        if (status is null)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.MalformedResponse);
        }

        return status;
    }

    private static HomeChargingPlanException Map(HomeAssistantException error) => error.Error.Kind switch
    {
        HomeAssistantFailure.NotFound => new HomeChargingPlanException(
            HomeChargingPlanFailure.ComponentNotInstalled),
        HomeAssistantFailure.Rejected when error.Error.StatusCode == 400
            && error.Error.Message.Contains("service", StringComparison.OrdinalIgnoreCase) =>
            new HomeChargingPlanException(HomeChargingPlanFailure.ComponentNotInstalled),
        HomeAssistantFailure.Unauthorized or HomeAssistantFailure.Forbidden =>
            new HomeChargingPlanException(HomeChargingPlanFailure.Rejected, error.Error.Description),
        HomeAssistantFailure.Unreachable or HomeAssistantFailure.ShuttingDown
            or HomeAssistantFailure.RateLimited => new HomeChargingPlanException(
                HomeChargingPlanFailure.Unreachable, error.Error.Description),
        HomeAssistantFailure.Rejected when error.Error.StatusCode >= 500 =>
            new HomeChargingPlanException(HomeChargingPlanFailure.Unreachable, error.Error.Description),
        HomeAssistantFailure.MalformedResponse => new HomeChargingPlanException(
            HomeChargingPlanFailure.MalformedResponse),
        _ => new HomeChargingPlanException(HomeChargingPlanFailure.Rejected, error.Error.Description)
    };

    /// <summary>
    /// Reads the component's durable session capture. It is null when the component is not
    /// installed (Home Assistant does not know the action), so the caller can fall back to its own
    /// history instead of treating a missing service as an empty session list.
    /// </summary>
    public async Task<IReadOnlyList<HomeChargingSessionCandidate>?> GetSessionsAsync(
        string chargerId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chargerId);
        var body = JsonSerializer.Serialize(new
        {
            charger_id = chargerId,
            since = FormatTimestamp(since)
        });
        string json;
        try
        {
            json = await client.CallServiceForResponseAsync(
                ComponentDomain, "get_sessions", body, cancellationToken).ConfigureAwait(false);
        }
        catch (HomeAssistantException error) when (error.Error.Kind == HomeAssistantFailure.NotFound
            || (error.Error.Kind == HomeAssistantFailure.Rejected && error.Error.StatusCode == 400))
        {
            return null;
        }
        catch (HomeAssistantException error)
        {
            throw Map(error);
        }

        return ParseSessions(json, chargerId);
    }

    /// <summary>
    /// Decodes the component's captured sessions, including the <c>service_response</c> wrapper
    /// Home Assistant puts around a service that returns data. A missing reading stays missing:
    /// the candidate is skipped rather than filled with a zero.
    /// </summary>
    public static IReadOnlyList<HomeChargingSessionCandidate> ParseSessions(string? json, string chargerId)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<HomeChargingSessionCandidate>();
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new HomeChargingPlanException(HomeChargingPlanFailure.MalformedResponse);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new HomeChargingPlanException(HomeChargingPlanFailure.MalformedResponse);
            }

            if (root.TryGetProperty("service_response", out var wrapped)
                && wrapped.ValueKind == JsonValueKind.Object)
            {
                root = wrapped;
            }

            if (root.TryGetProperty("response", out var response)
                && response.ValueKind == JsonValueKind.Object)
            {
                root = response;
            }

            if (!root.TryGetProperty("sessions", out var sessions)
                || sessions.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<HomeChargingSessionCandidate>();
            }

            var result = new List<HomeChargingSessionCandidate>();
            foreach (var entry in sessions.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || ParseTimestamp(String(entry, "started_at")) is not { } started
                    || ParseTimestamp(String(entry, "ended_at")) is not { } ended
                    || ended <= started
                    || Number(entry, "energy_kwh") is not { } energy
                    || !double.IsFinite(energy)
                    || energy < HomeSessionReconstructor.MinimumSessionKwh)
                {
                    continue;
                }

                var id = String(entry, "id");
                var intervals = new List<HomeEnergyInterval>();
                if (entry.TryGetProperty("intervals", out var rows) && rows.ValueKind == JsonValueKind.Array)
                {
                    foreach (var row in rows.EnumerateArray())
                    {
                        if (row.ValueKind == JsonValueKind.Object
                            && ParseTimestamp(String(row, "start")) is { } intervalStart
                            && ParseTimestamp(String(row, "end")) is { } intervalEnd
                            && intervalEnd > intervalStart
                            && Number(row, "kwh") is { } kwh && double.IsFinite(kwh) && kwh > 0)
                        {
                            intervals.Add(new HomeEnergyInterval(intervalStart, intervalEnd, kwh));
                        }
                    }
                }

                result.Add(new HomeChargingSessionCandidate
                {
                    Key = string.IsNullOrWhiteSpace(id)
                        ? $"homeassistant:{chargerId}:{started:O}:{ended:O}"
                        : "homeassistant:" + id,
                    KeyKind = string.IsNullOrWhiteSpace(id)
                        ? HomeChargingSessionKeyKind.VendorWindow
                        : HomeChargingSessionKeyKind.VendorSessionId,
                    ChargerId = chargerId,
                    StartedAt = started,
                    EndedAt = ended,
                    EnergyKwh = energy,
                    EnergySource = "home_assistant_capture",
                    MeasuredAt = ended,
                    Intervals = intervals,
                    EnergyProfileNote = intervals.Count > 0 ? HomeEnergyProfile.Note : null
                });
            }

            return result;
        }
    }

    public static string ServiceName(HomeChargingPlanService service) => service switch
    {
        HomeChargingPlanService.PreviewPlan => "preview_plan",
        HomeChargingPlanService.SubmitPlan => "submit_plan",
        HomeChargingPlanService.CancelPlan => "cancel_plan",
        HomeChargingPlanService.PausePlan => "pause_plan",
        HomeChargingPlanService.ResumePlan => "resume_plan",
        HomeChargingPlanService.GetStatus => "get_status",
        _ => throw new ArgumentOutOfRangeException(nameof(service))
    };

    private static HomeChargingPlanRequest SimpleRequest(string chargerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chargerId);
        return new HomeChargingPlanRequest
        {
            PlanId = string.Empty,
            ChargerId = chargerId,
            Target = new HomePlanTarget(HomePlanTargetKind.AddKwh, 1),
            Deadline = DateTimeOffset.UnixEpoch,
            TimeZoneIdentifier = "UTC",
            VehicleName = string.Empty,
            UsableCapacityKwh = 0,
            ChargingLossFactor = 1
        };
    }

    /// <summary>
    /// The service body. Only the two plan-creating services carry a plan; the control services
    /// name the charger alone, so they cannot rewrite a stored plan by accident. The response flag
    /// travels on the request URI, not in this body.
    /// </summary>
    public static string BuildBody(
        HomeChargingPlanService service, HomeChargingPlanRequest request, HomeChargerEntityMap? entities)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            if (service is HomeChargingPlanService.PreviewPlan or HomeChargingPlanService.SubmitPlan)
            {
                if (entities is null)
                {
                    throw new ArgumentNullException(nameof(entities));
                }

                writer.WriteString("plan_id", request.PlanId);
                writer.WriteString("charger_id", request.ChargerId);
                writer.WriteStartObject("charger");
                WriteOptional(writer, "switch", entities.ChargingSwitch);
                WriteOptional(writer, "charging_state", entities.ChargingState);
                WriteOptional(writer, "power", entities.Power);
                WriteOptional(writer, "session_energy", entities.SessionEnergy);
                WriteOptional(writer, "charging_enabled", entities.ChargingEnabled);
                WriteOptional(writer, "vehicle_battery", entities.VehicleBattery);
                writer.WriteEndObject();
                writer.WriteStartObject("target");
                writer.WriteString("type", request.Target.Kind.RawValue());
                writer.WriteNumber("value", request.Target.Value);
                writer.WriteEndObject();
                writer.WriteString("deadline", FormatTimestamp(request.Deadline));
                writer.WriteString("time_zone", request.TimeZoneIdentifier);
                writer.WriteStartObject("vehicle");
                writer.WriteString("name", request.VehicleName);
                writer.WriteNumber("usable_capacity_kwh", request.UsableCapacityKwh);
                writer.WriteNumber("charging_loss_factor", request.ChargingLossFactor);
                writer.WriteEndObject();
                writer.WriteStartObject("price");
                if (string.IsNullOrEmpty(request.TibberHome))
                {
                    writer.WriteNull("tibber_home");
                }
                else
                {
                    writer.WriteString("tibber_home", request.TibberHome);
                }

                writer.WriteNumber("network_fee_ore_per_kwh", request.NetworkFeeOrePerKwh);
                writer.WriteEndObject();
                writer.WriteNumber("rate_hint_kw", request.RateHintKw);
            }
            else
            {
                writer.WriteString("charger_id", request.ChargerId);
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            writer.WriteString(name, value);
        }
    }

    /// <summary>`2026-11-16T17:00:00+00:00`, the shape every Home Assistant endpoint accepts.</summary>
    public static string FormatTimestamp(DateTimeOffset at) =>
        at.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>Home Assistant's own ISO 8601 timestamps, with a fraction of any length.</summary>
    public static DateTimeOffset? ParseTimestamp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalized = TruncateFraction(text.Trim());
        return DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    private static string TruncateFraction(string text)
    {
        var dot = text.IndexOf('.');
        if (dot < 0)
        {
            return text;
        }

        var end = dot + 1;
        while (end < text.Length && char.IsAsciiDigit(text[end]))
        {
            end++;
        }

        var digits = end - dot - 1;
        return digits <= 3 ? text : text[..(dot + 4)] + text[end..];
    }

    /// <summary>
    /// Decodes the plan status from the service response. Both the bare <c>{state, attributes}</c>
    /// shape and the nested <c>service_response</c> wrapper are read. A response without a known
    /// phase is not a plan status, so the caller reports the failure rather than inventing one.
    /// </summary>
    public static HomeChargingPlanStatus? ParseStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("service_response", out var serviceResponse)
                && serviceResponse.ValueKind == JsonValueKind.Object)
            {
                root = serviceResponse;
            }

            if (root.TryGetProperty("response", out var response)
                && response.ValueKind == JsonValueKind.Object)
            {
                root = response;
            }

            if (root.TryGetProperty("state", out var state))
            {
                return ParseStatusObject(root);
            }

            // A status sensor answer can be keyed by entity id: {"sensor.x": {state, attributes}}.
            foreach (var property in root.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Object
                    && ParseStatusObject(property.Value) is { } nested)
                {
                    return nested;
                }
            }

            return null;
        }
    }

    private static HomeChargingPlanStatus? ParseStatusObject(JsonElement root)
    {
        var phase = root.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String
            ? HomePlanPhases.FromRaw(state.GetString())
            : null;
        if (phase is null)
        {
            return null;
        }

        var attributes = root.TryGetProperty("attributes", out var holder)
            && holder.ValueKind == JsonValueKind.Object
            ? holder
            : root;
        return ParseAttributes(phase.Value, attributes);
    }

    /// <summary>Decodes the plan status sensor's attributes. Missing values stay missing.</summary>
    public static HomeChargingPlanStatus ParseAttributes(HomePlanPhase phase, JsonElement attributes)
    {
        var target = default(HomePlanTarget?);
        if (attributes.TryGetProperty("target", out var targetHolder)
            && targetHolder.ValueKind == JsonValueKind.Object
            && targetHolder.TryGetProperty("type", out var kindHolder)
            && kindHolder.ValueKind == JsonValueKind.String
            && HomePlanTargetKinds.FromRaw(kindHolder.GetString()) is { } kind
            && targetHolder.TryGetProperty("value", out var valueHolder)
            && valueHolder.ValueKind == JsonValueKind.Number
            && valueHolder.TryGetDouble(out var value)
            && double.IsFinite(value))
        {
            target = new HomePlanTarget(kind, value);
        }

        var windows = new List<HomePlannedWindow>();
        if (attributes.TryGetProperty("windows", out var windowsHolder)
            && windowsHolder.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in windowsHolder.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object
                    && entry.TryGetProperty("start", out var startHolder)
                    && entry.TryGetProperty("end", out var endHolder)
                    && startHolder.ValueKind == JsonValueKind.String
                    && endHolder.ValueKind == JsonValueKind.String
                    && ParseTimestamp(startHolder.GetString()) is { } start
                    && ParseTimestamp(endHolder.GetString()) is { } end)
                {
                    var average = entry.TryGetProperty("avg_price", out var priceHolder)
                        && priceHolder.ValueKind == JsonValueKind.Number
                        && priceHolder.TryGetDouble(out var price)
                        && double.IsFinite(price)
                            ? price
                            : (double?)null;
                    windows.Add(new HomePlannedWindow(start, end, average));
                }
            }
        }

        var warnings = new List<string>();
        if (attributes.TryGetProperty("warnings", out var warningsHolder)
            && warningsHolder.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in warningsHolder.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } text)
                {
                    warnings.Add(text);
                }
            }
        }

        return new HomeChargingPlanStatus
        {
            PlanId = String(attributes, "plan_id"),
            Phase = phase,
            Target = target,
            Deadline = Timestamp(attributes, "deadline"),
            Windows = windows,
            DeliveredKwh = Number(attributes, "delivered_kwh") ?? 0,
            RemainingKwh = Number(attributes, "remaining_kwh"),
            RateKw = Number(attributes, "rate_kw"),
            ExpectedFinish = Timestamp(attributes, "expected_finish"),
            EstimatedCost = Number(attributes, "estimated_cost"),
            Currency = String(attributes, "currency"),
            PriceSource = String(attributes, "price_source"),
            IsHeld = Boolean(attributes, "hold") ?? phase == HomePlanPhase.Holding,
            HasOverride = Boolean(attributes, "override") ?? phase == HomePlanPhase.Override,
            Warnings = warnings,
            Message = String(attributes, "message"),
            UpdatedAt = Timestamp(attributes, "updated_at")
        };
    }

    private static string? String(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number
            : null;

    private static bool? Boolean(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static DateTimeOffset? Timestamp(JsonElement parent, string name) =>
        String(parent, name) is { } text ? ParseTimestamp(text) : null;
}
