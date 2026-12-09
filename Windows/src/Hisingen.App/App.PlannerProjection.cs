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
    /// <summary>
    /// A departure verdict is computed only when a saved schedule supplies a real departure time.
    /// Without one, no assessment is invented from a charge target or a price.
    /// </summary>
    private DepartureAssessment? DepartureOf(
        IReadOnlyList<PlanSchedule>? schedules, DateTimeOffset now, double? battery, int? target,
        double? power, double? minutes, bool isCached, ReadingSnapshot? reading)
    {
        if (NextDepartureOf(schedules, now) is not { } when)
        {
            return null;
        }

        // The Polestar adapter publishes its minutesToFull under the shared charging-time key.
        // Volvo publishes a genuine time-to-target estimate under the same key. Only the source
        // provider can say which one the number is.
        var polestar = string.Equals(
            session?.SelectedScope()?.Provider, PolestarProvider.ProviderName, StringComparison.OrdinalIgnoreCase);
        var estimate = minutes is { } remaining and > 0 ? (int)Math.Round(remaining) : (int?)null;
        return VehicleReadiness.AssessDeparture(new DepartureAssessmentInputs(
            now, when, battery, target, isCached,
            ReadingTime(reading, "reportedAtUnixSeconds") ?? reading?.FetchedAt,
            ReadingTime(reading, NowTelemetry.ChargingReportedAt) ?? reading?.FetchedAt,
            VehicleReadouts.ChargingStateOf(reading),
            ConnectionOf(reading),
            power is { } watts ? (int)Math.Round(watts) : null,
            polestar ? null : estimate,
            null,
            polestar ? estimate : null));
    }

    /// <summary>
    /// Recomputes the departure verdict for a time the reader chose in Plan. The inputs come from
    /// the last published snapshot; without one no verdict is invented.
    /// </summary>
    internal DepartureAssessment? AssessDepartureAt(DateTimeOffset when)
    {
        if (lastSnapshot is not { } snapshot)
        {
            return null;
        }

        var reading = snapshot.Result.Reading?.Snapshot;
        var readouts = VehicleReadouts.From(snapshot.Result);
        var minutes = Number(reading, VolvoProvider.EstimatedChargingTimeKey);
        // The verdict is judged at the instant the reader asks for it; a snapshot may be minutes
        // old, and using its fetch time here would make a stale estimate look current.
        var assessedAt = DateTimeOffset.UtcNow;
        var polestar = string.Equals(
            snapshot.Result.Scope?.Provider, PolestarProvider.ProviderName, StringComparison.OrdinalIgnoreCase);
        var estimate = minutes is { } remaining and > 0 ? (int)Math.Round(remaining) : (int?)null;
        return VehicleReadiness.AssessDeparture(new DepartureAssessmentInputs(
            assessedAt,
            when,
            snapshot.Now.BatteryPercentage,
            snapshot.Now.ChargeTargetPercentage,
            snapshot.Now.IsCached,
            ReadingTime(reading, "reportedAtUnixSeconds") ?? reading?.FetchedAt,
            ReadingTime(reading, NowTelemetry.ChargingReportedAt) ?? reading?.FetchedAt,
            readouts.ChargingState,
            ConnectionOf(reading),
            readouts.ChargingPowerWatts is { } watts ? (int)Math.Round(watts) : null,
            // minutesToFull is a full-charge estimate. The destination follows what the provider
            // actually said, so it must not be passed in the target-estimate slot.
            polestar ? null : estimate,
            null,
            polestar ? estimate : null));
    }

    /// <summary>
    /// The reusable planner card is mounted even without a price provider, but it reports the
    /// missing prices instead of inventing a cheap window or a saving.
    /// </summary>
    private ChargingPlannerViewModel PlannerViewModelOf(
        PlanFigures? figures, IReadOnlyList<PlanSchedule>? schedules, bool summary = false,
        bool showOpenInPlan = true)
    {
        var start = figures?.CheapestWindowStart?.Value;
        var end = figures?.CheapestWindowEnd?.Value;
        var hasPlan = start is not null && end is not null;
        var chart = figures?.PriceChart;
        var hasPriceBars = chart is { Bars.Count: > 0 };
        var displayFormat = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var planningZone = chart?.TimeZone ?? displayFormat.HomeZone;
        var planningSource = figures?.PriceNow?.Source;
        if (planningSource == "Tibber")
        {
            var homeId = TryGetPreference(TibberHomeId, string.Empty);
            planningSource = tibberHomes.FirstOrDefault(home => home.Id == homeId)?.PriceArea
                ?? planningSource;
        }

        var planningNow = chart is { } outlook
            ? outlook.Origin.AddHours(outlook.NowHour)
            : DateTimeOffset.UtcNow;
        var windowText = start is { } from && end is { } to
            ? FormatPlannerTime(from, planningZone, displayFormat.EffectiveClock)
                + "–"
                + FormatPlannerTime(to, planningZone, displayFormat.EffectiveClock)
            : string.Empty;
        var dayLabel = hasPlan
            ? PlannerDayLabel(start!.Value, end!.Value, planningNow, planningZone)
            : string.Empty;
        var priceUnit = figures?.PriceUnit ?? "kr";
        string Price(double value) => string.Format(CultureInfo.CurrentCulture, "{0:0.00} {1}", value, priceUnit);
        var details = new List<string>();
        if (!summary && figures?.ChargerPowerKw is { Value: { } chargingPower } power)
        {
            details.Add($"{power.Source} · {FormatPower(chargingPower * 1000)}");
        }
        if (figures?.UsesModelCapacity == true)
        {
            details.Add(Localized("NowPlannerModelCapacity", "Estimated using the model’s battery capacity"));
        }
        return new ChargingPlannerViewModel
        {
            HasPlan = hasPlan,
            IsEmpty = !hasPlan && !hasPriceBars && figures?.PriceNow?.Value is null,
            PricePerUnit = $"{priceUnit}/kWh",
            ChartClockCycle = displayFormat.EffectiveClock,
            PlanningZoneText = chart is null
                ? string.Empty
                : Localized(
                    "NowPlannerPlanningTime",
                    "Planning times: {0} · {1}",
                    planningSource ?? planningZone.Id,
                    planningZone.Id),
            CurrentOnlyText = !hasPlan && figures?.PriceNow?.Value is { } current
                ? Localized("NowPriceOnly", "Current price {0}", Price(current) + "/kWh") : string.Empty,
            Status = figures?.Notice switch
            {
                PlanPlannerNotice.ChargeLongerThanOutlook => ChargingPlannerStatus.LongerThanOutlook,
                PlanPlannerNotice.PricesArriveLater => ChargingPlannerStatus.TomorrowNotPublished,
                _ => figures?.PriceNow?.Value is null
                    ? hasPriceBars
                        ? ChargingPlannerStatus.CurrentPriceUnavailable
                        : ChargingPlannerStatus.NoPrices
                    : ChargingPlannerStatus.None
            },
            WindowText = windowText,
            WindowAutomationName = hasPlan
                ? Localized("NowPlannerCheapestWindow", "Cheapest window {0}", dayLabel.Length > 0
                    ? $"{dayLabel}, {windowText}" : windowText)
                : string.Empty,
            DayLabelText = dayLabel,
            HasDayLabel = dayLabel.Length > 0,
            PlannedAverageText = figures?.PlannedAveragePrice?.Value is { } average
                ? average.ToString("0.00", CultureInfo.CurrentCulture) : string.Empty,
            PlannedAverageAutomationName = figures?.PlannedAveragePrice?.Value is { } planned
                ? Localized("NowPlannerPlannedAverage", "Planned average {0}", Price(planned) + "/kWh")
                : string.Empty,
            CurrentPriceText = figures?.PriceNow?.Value is { } price
                ? price.ToString("0.00", CultureInfo.CurrentCulture) : string.Empty,
            CurrentPriceAutomationName = figures?.PriceNow?.Value is { } currentForName
                ? Localized("NowPlannerCurrentPrice", "Now {0}", Price(currentForName) + "/kWh")
                : string.Empty,
            ShowSourceRow = !summary && (figures?.PriceNow is not null || hasPriceBars),
            PriceSourceText = figures?.PriceNow?.Source ?? string.Empty,
            PriceSourceAutomationName = figures?.PriceNow is { Source: { Length: > 0 } source }
                ? Localized("NowPlannerPriceSource", "Prices from {0}", source)
                : string.Empty,
            PriceChart = summary ? null : chart,
            EstimatedCostText = figures?.EstimatedCost is { } cost ? Price(cost) : string.Empty,
            EstimatedCostAutomationName = figures?.EstimatedCost is { } estimated
                ? Localized("NowPlannerEstimatedCost", "Estimated cost {0}", Price(estimated))
                : string.Empty,
            HasSavings = !summary && figures?.EstimatedSavings is > 0,
            SavingsLineText = figures?.EstimatedSavings is > 0 and { } savings
                ? Localized("NowPlannerSavings", "Estimated savings {0}", Price(savings)) : string.Empty,
            HasDetailLine = hasPlan && details.Count > 0,
            DetailLineText = string.Join(" · ", details),
            IsWindowLive = start is { } liveStart && end is { } liveEnd
                && planningNow >= liveStart && planningNow < liveEnd,
            HasOwnSchedules = schedules is { Count: > 0 },
            ShowOpenInPlan = showOpenInPlan
        };
    }

    private static string FormatPlannerTime(
        DateTimeOffset value, TimeZoneInfo planningZone, ClockCycle clock) =>
        TimeZoneInfo.ConvertTime(value, planningZone).ToString(
            clock == ClockCycle.TwelveHour ? "hh:mm tt" : "HH:mm",
            CultureInfo.InvariantCulture);

    private string PlannerDayLabel(
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset now, TimeZoneInfo planningZone)
    {
        var startDate = TimeZoneInfo.ConvertTime(start, planningZone).Date;
        var endDate = TimeZoneInfo.ConvertTime(end, planningZone).Date;
        var today = TimeZoneInfo.ConvertTime(now, planningZone).Date;
        string Day(DateTime date)
        {
            if (date == today)
            {
                return Localized("PlanDayToday", "Today");
            }

            if (date == today.AddDays(1))
            {
                return Localized("PlanDayTomorrow", "Tomorrow");
            }

            return date.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        }

        return startDate == endDate ? Day(startDate) : Day(startDate) + "–" + Day(endDate);
    }

    /// <summary>
    /// Every open receipt, newest first. A record only says it was issued; delivery, confirmation
    /// and undo are left to the host's command authority, never inferred here.
    /// </summary>
    private IReadOnlyList<CommandReceiptViewModel> ReceiptViewModelsOf(
        IReadOnlyList<CommandReceiptRecord> pending, DateTimeOffset at, TripHistoryScope? scope)
    {
        if (pending.Count == 0)
        {
            return Array.Empty<CommandReceiptViewModel>();
        }

        return pending.Select(receipt => new CommandReceiptViewModel
        {
            ReceiptId = receipt.ReceiptId,
            Command = receipt.Command,
            RequestedValue = receipt.RequestedValue,
            Status = receipt.State == CommandReceiptStatus.Confirmed
                ? CommandReceiptState.Confirmed
                : receipt.OutcomeUncertain ? CommandReceiptState.Uncertain
                : receipt.ProviderStage switch
                {
                    ProviderCommandStage.Accepted => CommandReceiptState.Sent,
                    ProviderCommandStage.Completed => CommandReceiptState.Completed,
                    _ => CommandReceiptState.Delivered
                },
            CommandTitleText = Localized("RemoteCommand." + receipt.Command, receipt.Command.ToString()),
            DetailText = Localized("NowReceiptIssued", "Issued {0}", AgePhrase(receipt.IssuedAt, at)),
            CanVerify = receipt.State == CommandReceiptStatus.Pending,
            CanRetry = CanRetryReceipt(receipt.Command)
                && (receipt.Command is not (CommandCase.SetChargeTarget or CommandCase.SetAmpLimit)
                    || receipt.RequestedValue is not null),
            ShowUndo = receipt.IsPending
                && commandRouter?.CanUndo(receipt.ReceiptId) == true,
            ShowAuthorize = scope is { } s
                && s.Provider.Equals(PolestarProvider.ProviderName, StringComparison.OrdinalIgnoreCase)
                && polestarProvider?.HasCommandGrant(s.AccountId) != true
        }).ToArray();
    }

    /// <summary>Only commands whose values are known from the receipt can be re-sent directly.</summary>
    private static bool CanRetryReceipt(CommandCase command) => command is
        CommandCase.Lock or CommandCase.Unlock or CommandCase.StartClimate or CommandCase.StopClimate
        or CommandCase.StartPreCleaning or CommandCase.StopPreCleaning
        or CommandCase.OpenWindows or CommandCase.CloseWindows or CommandCase.OpenTailgate
        or CommandCase.CloseTailgate or CommandCase.FlashLights or CommandCase.HonkAndFlash
        or CommandCase.HonkHorn or CommandCase.SetChargeTarget or CommandCase.SetAmpLimit
        or CommandCase.StartChargingOverride or CommandCase.StopChargingOverride;
}
