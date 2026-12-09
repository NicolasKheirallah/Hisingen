using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hisingen.Domain;

/// <summary>What a charging overstay rule is filed against.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChargingOverstayScope>))]
public enum ChargingOverstayScope
{
    /// <summary>The charger's own identifier; more specific than a location rule.</summary>
    [JsonStringEnumMemberName("charger")]
    Charger,

    [JsonStringEnumMemberName("location")]
    Location
}

[JsonConverter(typeof(JsonStringEnumConverter<ChargingOverstayUnit>))]
public enum ChargingOverstayUnit
{
    [JsonStringEnumMemberName("per_hour")]
    PerHour,

    [JsonStringEnumMemberName("per_minute")]
    PerMinute
}

/// <summary>
/// A fee the reader's charger or charging location charges for leaving a car plugged in after the
/// charge has finished. The rule is user data, so it is applied at read time to the stored session:
/// changing the rule re-prices past sessions the same way the rate policy does.
/// </summary>
public sealed record ChargingOverstayRule
{
    public string Id { get; init; } = string.Empty;

    public ChargingOverstayScope Scope { get; init; }

    /// <summary>Charger identifier for <see cref="ChargingOverstayScope.Charger"/>; the session
    /// location name for <see cref="ChargingOverstayScope.Location"/>.</summary>
    public string Target { get; init; } = string.Empty;

    public int GraceMinutes { get; init; }

    public double Amount { get; init; }

    public ChargingOverstayUnit Unit { get; init; } = ChargingOverstayUnit.PerHour;

    public string CurrencySymbol { get; init; } = string.Empty;

    /// <summary>
    /// Reads the rule array the Settings page and the macOS app store under
    /// <c>electricity_overstay_rules_v1</c>. A malformed array is no rules, never an exception at
    /// read time.
    /// </summary>
    public static IReadOnlyList<ChargingOverstayRule> ParseMany(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<ChargingOverstayRule>>(
                json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The rule's rate in the compact form a price list uses, e.g. "5.00 kr/h".</summary>
    public string RateText
    {
        get
        {
            var money = string.Format(CultureInfo.InvariantCulture, "{0:0.00}", Amount)
                + (string.IsNullOrWhiteSpace(CurrencySymbol) ? string.Empty : " " + CurrencySymbol.Trim());
            return Unit == ChargingOverstayUnit.PerHour ? money + "/h" : money + "/min";
        }
    }
}

/// <summary>
/// A resolved overstay fee for one stored session. <see cref="Amount"/> is never added to the
/// session's energy cost: the rate policy owns that figure, and a parking-style charge belongs on
/// its own line. Nothing here converts currency either.
/// </summary>
public sealed record ChargingOverstayFee(
    ChargingOverstayRule Rule,
    DateTimeOffset ChargeFinishedAt,
    DateTimeOffset PluggedUntil,
    TimeSpan Overstay,
    int BillableMinutes,
    double Amount)
{
    /// <summary>
    /// Timestamp noise must not turn a session that ended level with the cable coming out into a
    /// billable minute. Anything shorter than this is treated as no overstay at all.
    /// </summary>
    public static readonly TimeSpan MinimumBillableOverstay = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A fee only exists where the stored row proves the cable stayed in past the finish. The
    /// charger's session end is that evidence; a session with no charger record keeps no plug-out
    /// time, so it earns no fee rather than an assumed one.
    /// </summary>
    public static ChargingOverstayFee? Resolve(
        HistoryChargingSession session,
        IReadOnlyList<ChargingOverstayRule>? rules)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (rules is not { Count: > 0 }
            || session.LifecycleState is not (ChargingSessionLifecycleState.Completed
                or ChargingSessionLifecycleState.Interrupted)
            || session.EndedAt is not { } finished
            || session.WallboxEndedAt is not { } pluggedUntil
            || pluggedUntil <= finished
            || RuleFor(session, rules) is not { } rule
            || !double.IsFinite(rule.Amount)
            || !(rule.Amount > 0))
        {
            return null;
        }

        var overstay = pluggedUntil - finished;
        var minutes = BillableMinutesFor(overstay, rule.GraceMinutes);
        if (minutes <= 0)
        {
            return null;
        }

        var fee = AmountFor(rule, minutes);
        return double.IsFinite(fee) && fee > 0
            ? new ChargingOverstayFee(rule, finished, pluggedUntil, overstay, minutes, fee)
            : null;
    }

    /// <summary>
    /// Grace time is free; every started minute after it is billed. Partial minutes round up, as
    /// a charger's own billing does, with <see cref="MinimumBillableOverstay"/> absorbing
    /// timestamp noise.
    /// </summary>
    public static int BillableMinutesFor(TimeSpan overstay, int graceMinutes)
    {
        var billable = overstay - TimeSpan.FromMinutes(Math.Max(0, graceMinutes));
        if (billable < MinimumBillableOverstay)
        {
            return 0;
        }

        return (int)Math.Ceiling(billable.TotalMinutes);
    }

    public static double AmountFor(ChargingOverstayRule rule, int billableMinutes)
    {
        if (billableMinutes <= 0)
        {
            return 0;
        }

        return rule.Unit == ChargingOverstayUnit.PerMinute
            ? rule.Amount * billableMinutes
            : rule.Amount * billableMinutes / 60;
    }

    /// <summary>A charger rule beats a location rule when both match: the charger is the more
    /// specific fact. Matching the location folds case and diacritics.</summary>
    public static ChargingOverstayRule? RuleFor(
        HistoryChargingSession session,
        IReadOnlyList<ChargingOverstayRule> rules)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(rules);
        if (!string.IsNullOrWhiteSpace(session.ChargerId))
        {
            var chargerId = session.ChargerId.Trim();
            if (rules.FirstOrDefault(rule => rule.Scope == ChargingOverstayScope.Charger
                && string.Equals(rule.Target.Trim(), chargerId, StringComparison.Ordinal)) is { } chargerRule)
            {
                return chargerRule;
            }
        }

        var location = Normalize(session.LocationName);
        return location.Length == 0
            ? null
            : rules.FirstOrDefault(rule => rule.Scope == ChargingOverstayScope.Location
                && Normalize(rule.Target) == location);
    }

    private static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var folded = name.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(folded.Length);
        foreach (var character in folded)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).ToUpperInvariant();
    }
}

public static class ChargingSessionPlaceExtensions
{
    /// <summary>Reads the stored place token; an unknown or absent value stays home, matching the
    /// source app's default for recorded sessions.</summary>
    public static ChargingSessionPlace ParseChargingPlace(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "public" or "publiccharging" or "public_charging" => ChargingSessionPlace.PublicCharging,
            _ => ChargingSessionPlace.Home
        };

    /// <summary>The token stored in a session payload, matching the macOS backup shape.</summary>
    public static string ToStorageValue(this ChargingSessionPlace place) =>
        place == ChargingSessionPlace.PublicCharging ? "public" : "home";

    public static string Title(this ChargingSessionPlace place) =>
        place == ChargingSessionPlace.PublicCharging ? "Public" : "Home";
}

public static class ChargingSessionLifecycleExtensions
{
    /// <summary>The token stored in a session payload, matching the macOS backup shape.</summary>
    public static string ToStorageValue(this ChargingSessionLifecycleState state) => state switch
    {
        ChargingSessionLifecycleState.Active => "active",
        ChargingSessionLifecycleState.Paused => "paused",
        ChargingSessionLifecycleState.PendingCompletion => "pending_completion",
        ChargingSessionLifecycleState.Completed => "completed",
        ChargingSessionLifecycleState.Interrupted => "interrupted",
        ChargingSessionLifecycleState.Abandoned => "abandoned",
        _ => "completed"
    };

    /// <summary>Reads a stored lifecycle token; an unknown or absent value is a completed session,
    /// which is the only state a filed history row can represent.</summary>
    public static ChargingSessionLifecycleState ParseLifecycle(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "active" => ChargingSessionLifecycleState.Active,
            "paused" => ChargingSessionLifecycleState.Paused,
            "pending_completion" or "pendingcompletion" => ChargingSessionLifecycleState.PendingCompletion,
            "interrupted" => ChargingSessionLifecycleState.Interrupted,
            "abandoned" => ChargingSessionLifecycleState.Abandoned,
            _ => ChargingSessionLifecycleState.Completed
        };
}
