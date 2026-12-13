using Hisingen.App.Platform;
using System.ComponentModel;
using System.Globalization;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Export;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

public sealed partial class LogPage
{
    // ------------------------------------------------------------- observations and audit rows

    private void RefreshObservedSections()
    {
        var observations = context.Observations
            .Where(item => (currentRange.Contains(item.Timestamp) || IsOpenWarningInPeriod(item))
                && ObservationMatchesGroup(item.Kind)
                && ActivityMatches(item.Kind))
            .OrderByDescending(item => item.Timestamp)
            .ToArray();
        var observedBySection = new Dictionary<string, List<LogValueRow>>(StringComparer.Ordinal);
        foreach (var kind in Enum.GetValues<LogObservationKind>())
        {
            var rows = PageRows(
                observations.Where(item => item.Kind == kind)
                    .Select(item => new LogValueRow(
                        item.Kind == LogObservationKind.Warning
                            ? WarningValueText(item.Value)
                            : item.Value ?? NotReported,
                        When(item.Timestamp) + " · " + item.Title,
                        item.Note ?? string.Empty))
                    .ToList(),
                PageSizeFor(kind));
            var id = SectionId(kind);
            observedBySection[id] = rows;
            if (id is "fuel" or "health")
            {
                // Both sections also carry store records; set them once below with both sources
                // concatenated so neither the observation nor the meter row is overwritten.
                continue;
            }

            SetObserved(id, rows.ToArray());
        }

        var fills = context.FuelFills.Where(item => currentRange.Contains(item.Date))
            .OrderByDescending(item => item.Date).ToArray();
        var fuelRows = fills.Select(fill => new LogValueRow(
            format.FormatFuelVolume(fill.Liters),
            When(fill.Date) + " · " + Text("LogFuelFillRow", "Fuel fill"),
            fill.OdometerKm is { } odo ? format.FormatDistance(odo) : string.Empty)).ToList();
        foreach (var economy in HistoryInsights.FuelEconomyBetweenFills(fills))
        {
            fuelRows.Add(new LogValueRow(
                format.FormatFuelEconomy(economy.LitersPer100Km),
                When(economy.Date) + " · " + Text("LogFuelEconomyRow", "Fuel economy"),
                format.FormatFuelPrice(economy.PricePerLiter)));
        }

        var showFuel = GroupIncludes(HistoryGroup.All, HistoryGroup.EnergyAndFuel);
        var fuelAll = observedBySection.GetValueOrDefault("fuel", new List<LogValueRow>())
            .Concat(fuelRows).ToList();
        SetObserved("fuel", showFuel
            ? PageRows(fuelAll, fuelPageSize).ToArray()
            : Array.Empty<LogValueRow>());

        IReadOnlyList<OdometerPoint> odometer = context.OdometerSamples
            .Where(item => currentRange.Contains(item.Timestamp))
            .ToArray() is { Length: > 1 } readings
                ? HistoryInsights.OdometerTrend(readings)
                : Array.Empty<OdometerPoint>();
        var odometerRows = odometer.Select(point =>
            new LogValueRow(format.FormatDistance(point.OdometerKm), When(point.Timestamp))).ToList();
        // One reading per refresh makes this list unbounded; show the newest fifty (with the
        // paging note) and keep the covered-distance summaries below reachable.
        if (odometerRows.Count > 50)
        {
            var shown = odometerRows.Skip(odometerRows.Count - 50).ToList();
            shown.Add(new LogValueRow(
                "50 / " + odometerRows.Count.ToString(CultureInfo.CurrentCulture),
                Text("LogPagedRows", "Rows shown"),
                Text("LogPagedRowsHint", "Older rows are stored; export the full history to read them all.")));
            odometerRows = shown;
        }
        if (HistoryInsights.DistanceCovered(odometer) is { } covered)
        {
            odometerRows.Add(new LogValueRow(format.FormatDistance(covered), Text("LogDistanceCoveredRow", "Distance covered")));
        }

        if (HistoryInsights.AverageKmPerDay(odometer) is { } perDay)
        {
            odometerRows.Add(new LogValueRow(format.FormatDistance(perDay), Text("LogAveragePerDayRow", "Average per day")));
        }

        SetObserved("odometer", GroupIncludes(HistoryGroup.All, HistoryGroup.Driving, HistoryGroup.Status)
            ? odometerRows.ToArray()
            : Array.Empty<LogValueRow>());

        var healthRows = context.BatteryHealthReadings.Where(item => currentRange.Contains(item.Timestamp))
            .OrderByDescending(item => item.Timestamp)
            .Take(200)
            .Select(item => new LogValueRow(
                item.Value.ToString("0.0", CultureInfo.CurrentCulture) + " " + item.Unit,
                When(item.Timestamp),
                item.Note ?? string.Empty))
            .ToList();
        // The health ledger is lifetime data. Name its newest reading even when the selected
        // period predates it, instead of letting the range hide every health value.
        if (context.BatteryHealthReadings.OrderBy(item => item.Timestamp).LastOrDefault() is { } latest
            && !currentRange.Contains(latest.Timestamp))
        {
            healthRows.Insert(0, new LogValueRow(
                latest.Value.ToString("0.0", CultureInfo.CurrentCulture) + " " + latest.Unit,
                Text("LogBatteryHealthLatestShort", "Latest") + " · " + When(latest.Timestamp),
                latest.Note ?? string.Empty));
        }

        var showHealth = GroupIncludes(HistoryGroup.All, HistoryGroup.Status);
        SetObserved("health", showHealth
            ? PageRows(
                observedBySection.GetValueOrDefault("health", new List<LogValueRow>())
                    .Concat(healthRows).ToList(),
                50).ToArray()
            : Array.Empty<LogValueRow>());

        var audit = context.CommandAudit.Where(item => currentRange.Contains(item.Timestamp))
            .OrderByDescending(item => item.Timestamp).ToArray();
        var auditRows = new List<LogValueRow>();
        if (audit.Length > 0)
        {
            var summary = HistoryInsights.SummarizeCommandAudit(
                audit.Select(item => (item.Command, item.Outcome, item.LatencyMs)));
            auditRows.Add(new LogValueRow(
                summary.Succeeded + " / " + summary.Total,
                Text("LogAuditOutcomes", "Completed outcomes")));
            if (summary.SuccessRate is { } rate)
            {
                auditRows.Add(new LogValueRow(
                    (rate * 100).ToString("0.#", CultureInfo.CurrentCulture) + " %",
                    Text("LogAuditSuccessRate", "Success rate")));
            }

            auditRows.Add(new LogValueRow(
                summary.Failed.ToString(CultureInfo.CurrentCulture),
                Text("LogAuditFailures", "Failed commands")));
            var uncertain = audit.Count(item => !string.IsNullOrWhiteSpace(item.Failure));
            if (uncertain > 0)
            {
                auditRows.Add(new LogValueRow(
                    uncertain.ToString(CultureInfo.CurrentCulture),
                    Text("LogAuditUncertain", "Outcome uncertain")));
            }
            if (summary.MostUsed is { Length: > 0 } mostUsed)
            {
                auditRows.Add(new LogValueRow(
                    summary.MostUsedCount.ToString(CultureInfo.CurrentCulture),
                    Text("LogAuditMostUsed", "Most used") + " · " + mostUsed));
            }

            if (summary.AverageLatencyMs is { } latency)
            {
                auditRows.Add(new LogValueRow(
                    latency.ToString("0", CultureInfo.CurrentCulture) + " ms",
                    Text("LogAuditLatency", "Average latency")));
            }

            foreach (var command in summary.Commands.Take(8))
            {
                auditRows.Add(new LogValueRow(
                    command.Total.ToString(CultureInfo.CurrentCulture),
                    Text("LogAuditPerCommand", "Command") + " · " + command.Name,
                    command.Succeeded + " / " + command.Total));
            }

            auditRows.AddRange(audit.Select(item => new LogValueRow(
                item.Outcome,
                When(item.Timestamp) + " · " + item.Command,
                item.Failure ?? string.Empty)));
        }

        SetObserved("audit", GroupIncludes(HistoryGroup.All, HistoryGroup.Status)
            ? PageRows(auditRows, 50).ToArray()
            : Array.Empty<LogValueRow>());

        if (GroupIncludes(HistoryGroup.All, HistoryGroup.Status) && context.Coverage is { } coverage)
        {
            SetObserved("coverage", new[]
            {
                new LogValueRow(When(coverage.From), Text("LogCoverageFrom", "From")),
                new LogValueRow(When(coverage.To), Text("LogCoverageTo", "To")),
                new LogValueRow(coverage.SampledDays + " / " + coverage.ExpectedDays,
                    Text("LogCoverageDays", "Days with readings")),
                new LogValueRow(coverage.ConfidenceNote ?? string.Empty,
                    Text("LogCoverageNote", "Note"))
            });
        }
        else
        {
            SetObserved("coverage", Array.Empty<LogValueRow>());
        }

        SetObserved("confidence", !GroupIncludes(HistoryGroup.All, HistoryGroup.Status)
            || string.IsNullOrWhiteSpace(context.DataConfidenceNote)
            ? Array.Empty<LogValueRow>()
            : new LogValueRow[] { new(context.DataConfidenceNote!, Text("LogConfidenceNote", "Note")) });
    }

    /// <summary>The stored warning state stays raw for comparisons; only the row text is localized.</summary>
    private static string WarningValueText(string? value) => value switch
    {
        "Active" => AppStrings.Get("Parity.Active", "Active"),
        "Clear" => AppStrings.Get("Parity.Clear", "Cleared"),
        _ => value ?? Text("LogNotReported", "Not reported by this vehicle")
    };

    /// <summary>
    /// An open episode belongs on the timeline even when it began before the selected period.
    /// It has no end timestamp to fall inside the range, so its status is the proof.
    /// </summary>
    private static bool IsOpenWarning(LogObservation item) =>
        item.Kind == LogObservationKind.Warning
        && string.Equals(item.Value, "Active", StringComparison.OrdinalIgnoreCase);

    private bool IsOpenWarningInPeriod(LogObservation item) =>
        IsOpenWarning(item) && item.Timestamp < currentRange.End;

    private bool HasOpenWarning() =>
        context.Observations.Any(item => IsOpenWarningInPeriod(item)
            && ObservationMatchesGroup(item.Kind)
            && ActivityMatches(item.Kind));

    private static string SectionId(LogObservationKind kind) => kind switch
    {
        LogObservationKind.Fuel => "fuel",
        LogObservationKind.Warning => "warning",
        LogObservationKind.AirCleaning => "air-cleaning",
        LogObservationKind.Activity => "activity",
        LogObservationKind.Tyre => "tyre",
        LogObservationKind.AirQuality => "air-quality",
        LogObservationKind.CabinTemperature => "cabin",
        LogObservationKind.Health => "health",
        LogObservationKind.Battery => "battery",
        _ => "other"
    };

    private bool ActivityMatches(LogObservationKind kind) => activityFilter switch
    {
        "fuel" => kind == LogObservationKind.Fuel,
        "warnings" => kind == LogObservationKind.Warning,
        "health" => kind == LogObservationKind.Health,
        "cabin" => kind is LogObservationKind.AirCleaning or LogObservationKind.AirQuality
            or LogObservationKind.CabinTemperature,
        "activity" => kind is LogObservationKind.Activity or LogObservationKind.Warning,
        "other" => kind is LogObservationKind.Tyre or LogObservationKind.Battery
            or LogObservationKind.Other,
        "charging" or "trips" => false,
        _ => true
    };

    /// <summary>
    /// Every kind is bounded. Battery-level and connectivity echoes are recorded per refresh,
    /// so an unbounded section renders hundreds of identical rows and stalls the page; the
    /// paging note names the shown/total counts and the stored rows stay intact.
    /// </summary>
    private int PageSizeFor(LogObservationKind kind) => kind switch
    {
        LogObservationKind.Warning => warningPageSize,
        LogObservationKind.Activity => activityPageSize,
        LogObservationKind.AirCleaning => airCleaningPageSize,
        LogObservationKind.Fuel => fuelPageSize,
        LogObservationKind.Battery or LogObservationKind.Other => 10,
        LogObservationKind.Health => 25,
        _ => 25
    };

    /// <summary>
    /// Bounds one observation list to the composed page size and names the remainder. The stored
    /// rows stay intact; only the page presentation is limited.
    /// </summary>
    private static List<LogValueRow> PageRows(List<LogValueRow> rows, int limit)
    {
        if (limit <= 0 || rows.Count <= limit)
        {
            return rows;
        }

        var page = rows.Take(limit).ToList();
        page.Add(new LogValueRow(
            limit.ToString(CultureInfo.CurrentCulture) + " / " + rows.Count.ToString(CultureInfo.CurrentCulture),
            Text("LogPagedRows", "Rows shown"),
            Text("LogPagedRowsHint", "Older rows are stored; export the full history to read them all.")));
        return page;
    }

    /// <summary>Whether the reader left this observation card on the composed Log tab.</summary>
    private bool SectionComposed(string id) => id switch
    {
        "fuel" => Composed(TabItemId.HistoryRecentFills),
        "warning" => Composed(TabItemId.HistoryWarnings),
        "air-cleaning" => Composed(TabItemId.HistoryAirCleaning),
        "activity" => Composed(TabItemId.HistoryActivity),
        "tyre" => Composed(TabItemId.HistoryTyrePressure),
        "air-quality" => Composed(TabItemId.HistoryAirQuality),
        "cabin" => Composed(TabItemId.HistoryCabinClimate),
        "health" => Composed(TabItemId.HistoryBatteryHealth),
        "battery" => Composed(TabItemId.HistoryBatteryHealth),
        "odometer" => Composed(TabItemId.HistoryOdometer),
        "audit" => Composed(TabItemId.HistoryAutomations),
        _ => Composed(TabItemId.HistoryOverview)
    };

    private void SetObserved(string id, IReadOnlyList<LogValueRow> rows)
    {
        if (!observedSections.TryGetValue(id, out var section))
        {
            return;
        }

        if (!SectionComposed(id))
        {
            section.Visibility = Visibility.Collapsed;
            return;
        }

        section.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count > 0)
        {
            section.SetContent(string.IsNullOrEmpty(section.Title) ? id : section.Title, rows, string.Empty);
        }
    }
}
