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

        return VehicleReadiness.AssessDeparture(new DepartureAssessmentInputs(
            now, when, battery, target, isCached, reading?.FetchedAt, reading?.FetchedAt,
            VehicleReadouts.ChargingStateOf(reading),
            ConnectionOf(reading),
            power is { } watts ? (int)Math.Round(watts) : null,
            minutes is { } remaining ? (int)Math.Round(remaining) : null,
            null, null));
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
    /// One pending receipt at most; a record only says it was issued. Delivery, confirmation and
    /// undo are left to the host's command authority, never inferred here.
    /// </summary>
    private CommandReceiptViewModel? ReceiptViewModelOf(
        IReadOnlyList<CommandReceiptRecord> pending, DateTimeOffset at)
    {
        if (pending.Count == 0)
        {
            return null;
        }

        var receipt = pending[0];
        return new CommandReceiptViewModel
        {
            ReceiptId = receipt.ReceiptId,
            Status = receipt.State == CommandReceiptStatus.Confirmed
                ? CommandReceiptState.Confirmed
                : receipt.OutcomeUncertain ? CommandReceiptState.Uncertain : CommandReceiptState.Delivered,
            CommandTitleText = receipt.Command.ToString(),
            DetailText = Localized("NowReceiptIssued", "Issued {0}", AgePhrase(receipt.IssuedAt, at)),
            CanVerify = receipt.State == CommandReceiptStatus.Pending,
            CanRetry = false,
            ShowUndo = false
        };
    }
}
