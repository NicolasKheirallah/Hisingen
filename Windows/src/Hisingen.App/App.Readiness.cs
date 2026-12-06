using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>Domain readiness checks built only from readings the car reported.</summary>
    private IReadOnlyList<ReadinessCheck> ReadinessChecksOf(
        bool hasElectricRange, double? battery, double? fuel, bool isCached,
        ReadingSnapshot? reading, DateTimeOffset at, IReadOnlySet<NowFeatureFlag> features)
    {
        var reportedAt = ReadingTime(reading, "reportedAtUnixSeconds");
        var exterior = features.Contains(NowFeatureFlag.ExteriorStatus);
        var reportedWarnings = NowTelemetry.Warnings.Where(key => NowTelemetry.Flag(reading, key) is not null).ToArray();
        var warnings = NowWarningsOf(reading, features, health: null);
        return VehicleReadiness.Checks(new VehicleReadinessInputs(
            HasElectricRange: hasElectricRange,
            HasFuelRange: fuel is not null,
            BatteryPercentage: battery,
            FuelLevelPercent: fuel,
            IsLocked: exterior ? NowTelemetry.Flag(reading, NowTelemetry.Locked) : null,
            Openings: exterior ? NowTelemetry.Openings.Select(key => NowTelemetry.Opening(reading, key)).ToArray() : null,
            ReportedWarnings: features.Contains(NowFeatureFlag.VehicleHealth) ? reportedWarnings : null,
            Warnings: warnings,
            LowBatteryThreshold: LowBatteryLimit(),
            IsCached: isCached,
            BatteryReportedAt: reportedAt,
            FuelReportedAt: ReadingTime(reading, "fuelReportedAtUnixSeconds"),
            LocksReportedAt: ReadingTime(reading, "locksReportedAtUnixSeconds"),
            OpeningsReportedAt: ReadingTime(reading, "openingsReportedAtUnixSeconds"),
            HealthReportedAt: ReadingTime(reading, "healthReportedAtUnixSeconds"),
            Now: at));
    }

    /// <summary>The readiness line names each reported verdict; an unreported row says so.</summary>
    private string? ReadinessTextOf(IReadOnlyList<ReadinessCheck> checks)
    {
        // The figures and cards already show what was reported; this line is only for what needs
        // the reader, so it is absent when nothing does.
        var available = checks.Where(check => check.Status != ReadinessStatus.Unknown).ToArray();
        return available.Length == 0
            ? null
            : string.Join(" · ", available.Select(check =>
                Localized("NowReadiness." + check.Id, ReadinessLabel(check.Id)) + ": "
                + (check.Status == ReadinessStatus.Attention
                    ? Localized("NowReadinessStatus.Attention", "needs attention")
                    : Localized("NowReadinessStatus.Reported", "ready"))));
    }

    private static string ReadinessLabel(string id) => id switch
    {
        "battery" => "Battery",
        "fuel" => "Fuel",
        "locks" => "Locks",
        "openings" => "Openings",
        "health" => "Vehicle health",
        _ => id
    };

    /// <summary>Only a proved alarm or a low battery is an attention fact; the rest stay unknown.</summary>
    private string? AttentionTextOf(TraySignals signals, IReadOnlyList<ReadinessCheck> checks)
    {
        var parts = new List<string>();
        if (signals.AlarmTriggered)
        {
            parts.Add(Localized("NowAttentionAlarm", "Alarm triggered"));
        }

        if (checks.Any(check => check.Id == "battery" && check.Status == ReadinessStatus.Attention))
        {
            parts.Add(Localized("NowAttentionBattery", "Battery is low"));
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>Age in words from a fetched or issued instant; an absent instant is not reported.</summary>
    private string AgePhrase(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not { } instant)
        {
            return Localized("NowAgeNotReported", "Not reported");
        }

        var age = now - instant;
        if (age < TimeSpan.FromSeconds(45))
        {
            return Localized("NowAgeJustNow", "just now");
        }

        if (age < TimeSpan.FromHours(1))
        {
            return Localized("NowAgeMinutes", "{0} min ago", Math.Max(1, (int)age.TotalMinutes));
        }

        if (age < TimeSpan.FromDays(1))
        {
            return Localized("NowAgeHours", "{0} h ago", (int)age.TotalHours);
        }

        return Localized("NowAgeDays", "{0} d ago", (int)age.TotalDays);
    }

    /// <summary>
    /// The checked age comes from the fetch; no separate vehicle report instant is carried by the
    /// Windows reading, so the reported age is explicitly not reported rather than guessed.
    /// </summary>
    private string FreshnessOf(ReadingSnapshot? reading, DateTimeOffset at)
    {
        if (reading is not { } current)
        {
            return Localized("NowFreshnessUnavailable", "No readings checked");
        }

        var checkedAge = AgePhrase(current.FetchedAt, at);
        return Number(current, "reportedAtUnixSeconds") is { } seconds
            ? Localized("NowFreshnessPattern", "Checked {0} · Reported {1}",
                checkedAge, AgePhrase(DateTimeOffset.FromUnixTimeSeconds((long)seconds), at))
            : Localized("NowFreshnessChecked", "Checked {0}", checkedAge);
    }

    /// <summary>Per-control detail lines come only from reported readings and capabilities.</summary>
    private Dictionary<NowQuickControl, NowControlDetail> ControlDetailsOf(
        int? target, double? currentLimit, double? minutes,
        DomainChargingState charging, IReadOnlySet<NowCapability> capabilities)
    {
        var details = new Dictionary<NowQuickControl, NowControlDetail>();
        if (charging.IsActivelyCharging())
        {
            details[NowQuickControl.Charging] = new NowControlDetail(
                minutes is { } remaining && remaining >= 0
                    ? Localized("NowMinutesRemaining", "{0} min remaining", (int)Math.Ceiling(remaining))
                    : null,
                IsActive: true);
        }

        if (target is { } percent && capabilities.Contains(NowCapability.ChargeTarget))
        {
            details[NowQuickControl.ChargeLimit] = new NowControlDetail(
                Localized("NowChargeLimitDetail", "{0}% target", percent), CanEditLimit: true);
        }

        if (currentLimit is { } amps && capabilities.Contains(NowCapability.ChargingCurrentLimit))
        {
            details[NowQuickControl.CurrentLimit] = new NowControlDetail(
                FormattableString.Invariant($"{amps:0.#} A"), CanEditLimit: true);
        }

        return details;
    }

    private static DomainChargerConnection ConnectionOf(ReadingSnapshot? reading)
    {
        // ReadingSnapshot is a struct: the pattern also unwraps Nullable<T> for flow analysis.
        if (reading is not { } snapshot)
        {
            return DomainChargerConnection.Unknown;
        }

        if (Number(snapshot, NowTelemetry.ChargerConnection) is { } reported
            && reported is >= 0 and <= 3 && reported == Math.Truncate(reported))
        {
            return (DomainChargerConnection)(int)reported;
        }

        foreach (var key in new[] { TraySignals.PluggedInKey, "isPluggedIn" })
        {
            if (NowTelemetry.Flag(snapshot, key) is { } connected)
            {
                return connected ? DomainChargerConnection.Connected : DomainChargerConnection.Disconnected;
            }
        }

        return DomainChargerConnection.Unknown;
    }
}
