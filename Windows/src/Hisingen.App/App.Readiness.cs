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
        var tyresEnabled = features.Contains(NowFeatureFlag.TyreAndWarnings);
        var reportedWarnings = NowTelemetry.Warnings.Where(key => NowTelemetry.Flag(reading, key) is not null).ToArray();
        var warnings = NowWarningsOf(reading, features, health: null);
        var checks = VehicleReadiness.Checks(new VehicleReadinessInputs(
            HasElectricRange: hasElectricRange,
            HasFuelRange: fuel is not null,
            BatteryPercentage: battery,
            FuelLevelPercent: fuel,
            IsLocked: exterior ? NowTelemetry.Flag(reading, NowTelemetry.Locked) : null,
            Openings: exterior ? NowTelemetry.Openings.Select(key => NowTelemetry.Opening(reading, key)).ToArray() : null,
            // Same Health||Tyres gate as the warnings producer and the software check below,
            // so a service row is trusted whichever card carries it.
            ReportedWarnings: (features.Contains(NowFeatureFlag.VehicleHealth)
                || features.Contains(NowFeatureFlag.TyreAndWarnings)) ? reportedWarnings : null,
            Warnings: warnings,
            LowBatteryThreshold: LowBatteryLimit(),
            IsCached: isCached,
            BatteryReportedAt: reportedAt,
            FuelReportedAt: ReadingTime(reading, "fuelReportedAtUnixSeconds"),
            LocksReportedAt: ReadingTime(reading, "locksReportedAtUnixSeconds"),
            OpeningsReportedAt: ReadingTime(reading, "openingsReportedAtUnixSeconds"),
            HealthReportedAt: ReadingTime(reading, "healthReportedAtUnixSeconds"),
            Now: at)).ToList();

        // These three are attention facts rather than departure checks: they only enter the list
        // when they need the reader, and the readiness line leaves them to the attention notice.
        if (tyresEnabled && NowTelemetry.Wheels.Any(wheel => TyreNeedsAttention(reading, wheel)))
        {
            checks.Add(new ReadinessCheck("tyres", ReadinessStatus.Attention));
        }

        if ((features.Contains(NowFeatureFlag.VehicleHealth) || tyresEnabled)
            && NowTelemetry.Flag(reading, "softwareWarning") == true)
        {
            checks.Add(new ReadinessCheck("software", ReadinessStatus.Attention));
        }

        if (FreshnessIsStale(reading, isCached, at))
        {
            checks.Add(new ReadinessCheck("freshness", ReadinessStatus.Attention));
        }

        return checks;
    }

    private static bool TyreNeedsAttention(ReadingSnapshot? reading, string wheel) =>
        NowTelemetry.Number(reading, NowTelemetry.TyreWarning(wheel)) is
            (int)NowTyreWarning.Low or (int)NowTyreWarning.VeryLow
            or (int)NowTyreWarning.High or (int)NowTyreWarning.SensorFault;

    /// <summary>
    /// A cached copy is an attention fact, and so is a reading the shared projection helper
    /// (<see cref="ReportStale"/>) judges stale: the newest of the battery and charging
    /// report times inside the freshness window, with no report time at all counting as
    /// stale even when the copy was just fetched. This is the same verdict the snapshot's
    /// IsStale carries, so the attention line and the status line cannot disagree; the
    /// per-check ages in <see cref="VehicleReadiness.Checks"/> stay separate. An absent,
    /// uncached snapshot says nothing here; the page already has its own empty state.
    /// </summary>
    internal static bool FreshnessIsStale(ReadingSnapshot? reading, bool isCached, DateTimeOffset at) =>
        isCached || (reading is not null && ReportStale(reading, at));

    /// <summary>The readiness line names each reported verdict; an unreported row says so.</summary>
    private string? ReadinessTextOf(IReadOnlyList<ReadinessCheck> checks)
    {
        // The figures and cards already show what was reported; this line is only for what needs
        // the reader, so it is absent when nothing does. The tyre, software and freshness checks
        // belong to the attention notice, not to the departure line.
        var available = checks
            .Where(check => check.Status != ReadinessStatus.Unknown && !AttentionOnly(check.Id))
            .ToArray();
        return available.Length == 0
            ? null
            : string.Join(" · ", available.Select(check =>
                Localized("NowReadiness." + check.Id, ReadinessLabel(check.Id)) + ": "
                + (check.Status switch
                {
                    ReadinessStatus.Attention =>
                        Localized("NowReadinessStatus.Attention", "needs attention"),
                    // A partly reported set (openings today) is not a pass: it names what is missing.
                    ReadinessStatus.Partial =>
                        Localized("NowReadinessStatus.Partial", "partly reported"),
                    _ => Localized("NowReadinessStatus.Reported", "ready")
                })));
    }

    private static bool AttentionOnly(string id) => id is "tyres" or "software" or "freshness";

    private static string ReadinessLabel(string id) => id switch
    {
        "battery" => "Battery",
        "fuel" => "Fuel",
        "locks" => "Locks",
        "openings" => "Openings",
        "health" => "Vehicle health",
        _ => id
    };

    /// <summary>
    /// Every proved attention fact earns a row: a triggered alarm, a low battery, a tyre warning,
    /// a software warning or an old reading. A row opens the Car card that explains it.
    /// </summary>
    private string? AttentionTextOf(TraySignals signals, IReadOnlyList<ReadinessCheck> checks)
    {
        bool Attention(string id) =>
            checks.Any(check => check.Id == id && check.Status == ReadinessStatus.Attention);

        var findings = NowAttentionDecision.Findings(
            signals.AlarmTriggered,
            lowBattery: Attention("battery"),
            tyresNeedAttention: Attention("tyres"),
            softwareNeedsAttention: Attention("software"),
            readingIsStale: Attention("freshness"));
        return findings.Count == 0
            ? null
            : NowAttentionPresentation.Compose(findings.Select(finding => finding.Kind));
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
    /// The instant the freshness line reports as "Reported": the newest vehicle report time
    /// (<see cref="NewestReportTime"/>), the same instant <see cref="ReportStale"/> judges.
    /// A fresh charging report behind an old battery report therefore reads fresh here too,
    /// in agreement with the snapshot's IsStale, instead of naming only the battery age.
    /// </summary>
    internal static DateTimeOffset? FreshnessReportedAt(ReadingSnapshot? reading) =>
        NewestReportTime(reading);

    /// <summary>
    /// The checked age comes from the fetch, and the reported age from the newest vehicle
    /// report time above; a reading with no report time shows only the checked age, while
    /// <see cref="ReportStale"/> still judges it stale.
    /// </summary>
    private string FreshnessOf(ReadingSnapshot? reading, DateTimeOffset at)
    {
        if (reading is not { } current)
        {
            return Localized("NowFreshnessUnavailable", "No readings checked");
        }

        var checkedAge = AgePhrase(current.FetchedAt, at);
        return FreshnessReportedAt(current) is { } reported
            ? Localized("NowFreshnessPattern", "Checked {0} · Reported {1}",
                checkedAge, AgePhrase(reported, at))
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
                Localized("NowChargeLimitDetail", "{0}% target", percent), CanEditLimit: true,
                NumericValue: percent);
        }

        if (currentLimit is { } amps && capabilities.Contains(NowCapability.ChargingCurrentLimit))
        {
            details[NowQuickControl.CurrentLimit] = new NowControlDetail(
                FormattableString.Invariant($"{amps:0.#} A"), CanEditLimit: true,
                NumericValue: amps);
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
