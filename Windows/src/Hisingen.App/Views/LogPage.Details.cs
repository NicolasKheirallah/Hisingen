using Hisingen.App.Platform;
using System.ComponentModel;
using System.Globalization;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Export;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

public sealed class ChargingSessionEditArgs : EventArgs
{
    public required string SessionId { get; init; }
    public string? LocationName { get; init; }
    public double? WallboxEnergyKwh { get; init; }
    public double? WallboxCost { get; init; }
    public double? StoredCost { get; init; }
    public string? CurrencySymbol { get; init; }
    public string? Note { get; init; }
    public double? OverstayFee { get; init; }
    public ChargingSessionPlace? Place { get; init; }
    public DateTimeOffset? WallboxEndedAt { get; init; }
    public string? ChargerId { get; init; }
    public TaskCompletionSource<bool>? Completion { get; init; }
}

/// <summary>
/// Memoizes <see cref="HistoryInsights.SessionPeakAnomalies"/> for the Log detail panel. The
/// computation walks every session and groups locations (including coordinate matching), so
/// redoing it on each detail refresh is wasted work. The host replaces the session list when
/// it applies new history, so reference identity plus count is the invalidation key: a new
/// list, or a list that grew in place, recomputes exactly once; unchanged lists reuse the set.
/// </summary>
internal sealed class SessionPeakAnomalyCache
{
    private readonly Func<
        IReadOnlyList<HistoryChargingSession>,
        IReadOnlyList<HistoryInsights.SavedChargingLocation>?,
        IReadOnlySet<string>> computeAnomalies;
    private IReadOnlyList<HistoryChargingSession>? cachedSessions;
    private IReadOnlyList<HistoryInsights.SavedChargingLocation>? cachedSavedLocations;
    private int cachedSessionCount = -1;
    private int cachedSavedLocationCount = -1;
    private IReadOnlySet<string> flagged = new HashSet<string>(StringComparer.Ordinal);

    public SessionPeakAnomalyCache()
        : this(HistoryInsights.SessionPeakAnomalies)
    {
    }

    internal SessionPeakAnomalyCache(
        Func<
            IReadOnlyList<HistoryChargingSession>,
            IReadOnlyList<HistoryInsights.SavedChargingLocation>?,
            IReadOnlySet<string>> computeAnomalies)
    {
        ArgumentNullException.ThrowIfNull(computeAnomalies);
        this.computeAnomalies = computeAnomalies;
    }

    public bool Contains(
        string sessionId,
        IReadOnlyList<HistoryChargingSession>? sessions,
        IReadOnlyList<HistoryInsights.SavedChargingLocation>? savedLocations)
    {
        var currentSessions = sessions ?? Array.Empty<HistoryChargingSession>();
        var savedLocationCount = savedLocations?.Count ?? 0;
        if (!ReferenceEquals(cachedSessions, currentSessions)
            || cachedSessionCount != currentSessions.Count
            || !ReferenceEquals(cachedSavedLocations, savedLocations)
            || cachedSavedLocationCount != savedLocationCount)
        {
            cachedSessions = currentSessions;
            cachedSessionCount = currentSessions.Count;
            cachedSavedLocations = savedLocations;
            cachedSavedLocationCount = savedLocationCount;
            flagged = computeAnomalies(currentSessions, savedLocations);
        }

        return flagged.Contains(sessionId);
    }
}

public sealed partial class LogPage
{
    // The diverted-peak set for the current session list; recomputed only when the host
    // applies a new list (see SessionPeakAnomalyCache), not on every detail refresh.
    private readonly SessionPeakAnomalyCache peakAnomalyCache = new();

    // --------------------------------------------------------------------- selected row details

    private static Microsoft.UI.Xaml.Media.Brush PageBrush(string key)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out var resource)
                && resource is Microsoft.UI.Xaml.Media.Brush brush)
            {
                return brush;
            }
        }
        catch (Exception)
        {
            // A page can be built before the theme service applies its brushes.
        }

        return ThemeFallbackColors.Brush(key);
    }

    private static UIElement DetailBlock(LogValueRow row)
    {
        var grid = new Grid { ColumnSpacing = 16, Padding = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160, GridUnitType.Pixel) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock
        {
            Text = row.Label,
            FontSize = 13,
            Foreground = PageBrush("HisingenMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        var value = new TextBlock
        {
            Text = row.Figure.Length > 0 ? row.Figure : NotReported,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap
        };
        var trailing = new TextBlock
        {
            Text = row.Trailing,
            FontSize = 12,
            TextAlignment = TextAlignment.Right,
            TextWrapping = TextWrapping.Wrap
        };
        grid.Children.Add(label);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        Grid.SetColumn(trailing, 2);
        grid.Children.Add(trailing);
        AutomationProperties.SetName(grid, row.Label + ": " + value.Text);
        return grid;
    }

    /// <summary>The total price leads the selected session; its caption says where the rate came from.</summary>
    private void RefreshSessionPrice(DateTimeOffset started, double kwh, AttributedCost? cost)
    {
        var day = DayText(started);
        if (cost is not { } priced)
        {
            SessionPriceFigure.Style = StyleFor("LogSessionPriceMutedStyle");
            SessionPriceFigure.Text = Text("LogUnavailable", "Unavailable");
            SessionPriceLabel.Text = Text("LogNotPriced", "Not priced") + " · " + day;
            return;
        }

        var currency = format with { CurrencySymbol = priced.Currency };
        SessionPriceFigure.Style = StyleFor("HisDisplayFigureTextStyle");
        SessionPriceFigure.Text = currency.FormatCurrency(priced.Amount);
        var measured = priced.Source == Attribution.Measured;
        if (kwh > 0)
        {
            // Measured by the charger, or labelled as an estimate: the average names its source either way.
            SessionPriceLabel.Text = string.Format(CultureInfo.CurrentCulture,
                Text(measured ? "LogSessionPriceMeasured.Text" : "LogSessionPriceEstimated.Text",
                    measured
                        ? "{0} per kWh average · measured by the charger · {1}"
                        : "{0} per kWh average · Estimated Cost · {1}"),
                currency.FormatCurrency(priced.Amount / kwh),
                day);
        }
        else
        {
            SessionPriceLabel.Text = (measured
                ? Text("LogSessionMeasuredOnly.Text", "Measured by the charger")
                : Text("LogEstimatedCost", "Estimated Cost")) + " · " + day;
        }
    }

    private void RefreshSessionDetail()
    {
        var session = filteredSessions.FirstOrDefault(item => item.Id == selectedSessionId);
        SessionDetailPanel.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        if (session is null)
        {
            return;
        }

        var energy = HistoryInsights.SessionEnergy(session);
        var detail = context.FindSessionDetail(session.Id);
        var cost = ResolvedCost(session, costCurrency);
        RefreshSessionPrice(session.StartedAt, energy.Kwh, cost);
        RefreshSessionChart(session, detail, energy.Kwh, cost);
        var overstayFee = detail?.OverstayFee ?? session.OverstayFee;
        var overstayInfo = string.Empty;
        if (detail is
            {
                OverstayBillableMinutes: { } billed,
                OverstayGraceMinutes: { } grace,
                OverstayCableOutAt: { } cableOut
            }
            && session.EndedAt is { } chargeFinished)
        {
            var overstay = cableOut - chargeFinished;
            var overstayText = overstay.TotalHours >= 1
                ? overstay.TotalHours.ToString("0.#", CultureInfo.CurrentCulture) + " h"
                : Math.Max(0, (int)Math.Round(overstay.TotalMinutes)).ToString(CultureInfo.CurrentCulture) + " min";
            overstayInfo = string.Format(CultureInfo.CurrentCulture,
                Text("LogOverstayDetail",
                    "Charger session ended {0}, {1} after the charge finished. {2} minutes billed after {3} minutes of grace."),
                When(cableOut), overstayText, billed, grace);
            if (detail.OverstayRateText is { Length: > 0 } rate)
            {
                overstayInfo += " " + string.Format(CultureInfo.CurrentCulture,
                    Text("LogOverstayRule", "Rule: {0} after {1} minutes of grace."), rate, grace);
            }
        }

        var rows = new List<LogValueRow>
        {
            new(session.HasKnownEnergy && energy.Kwh > 0 ? format.FormatEnergy(energy.Kwh) : string.Empty, energy.Label),
            new(detail?.PeakPowerKw is { } peak
                    ? peak.ToString("0.0", CultureInfo.CurrentCulture) + " kW"
                    : string.Empty,
                Text("LogPeakPower", "Peak power")),
            new(detail?.PercentAdded is { } added
                    ? added.ToString("0.0", CultureInfo.CurrentCulture) + " %"
                    : string.Empty,
                Text("LogChargeAdded", "Charge added")),
            new(session.IsActive ? Text("LogSessionActive", "Active") : string.Empty,
                Text("LogSessionStatus", "Status")),
            new(!string.IsNullOrWhiteSpace(session.Note)
                    ? session.Note!
                    : detail?.Note ?? string.Empty,
                Text("LogNoteLabel", "Note")),
            new(detail?.Anomalies is { Count: > 0 } anomalies ? string.Join(" · ", anomalies) : string.Empty,
                Text("LogAnomalies", "Anomalies"))
        };
        var samples = detail?.Samples ?? Array.Empty<LogChargeSample>();
        var samplePoints = samples.Select(sample => new SessionSamplePoint(
            sample.Timestamp, sample.StateOfChargePercent, sample.PowerKw,
            sample.ChargingType, sample.VoltageVolts, sample.CurrentAmps)).ToArray();
        var summary = HistorySessionDetails.Summarize(session, samplePoints);
        var curve = HistoryInsights.ChargingCurve(samplePoints);
        var chargingType = HistoryInsights.ChargingTypeOf(
            samplePoints, detail?.PeakPowerKw ?? session.PeakPowerKw);
        if (chargingType != ChargingType.Unknown)
        {
            rows.Add(new LogValueRow(
                chargingType == ChargingType.DirectCurrent
                    ? Text("LogChargingTypeDc", "DC fast charging")
                    : Text("LogChargingTypeAc", "AC charging"),
                Text("LogChargingType", "Charging type")));
        }

        if (HistoryInsights.TenToEightyDuration(curve) is { } tenToEighty)
        {
            rows.Add(new LogValueRow(Duration(tenToEighty), Text("LogTenToEighty", "10–80 % time")));
        }

        if (HistoryInsights.IdleTailDuration(curve) is { } idleTail)
        {
            rows.Add(new LogValueRow(Duration(idleTail), Text("LogIdleTail", "Idle tail")));
        }

        if (HistoryInsights.AcLossPercent(
                session.WallboxEnergyKwh, session.HasKnownEnergy ? energy.Kwh : null) is { } lossPercent)
        {
            var lossKwh = HistoryInsights.AcLossKwh(session.WallboxEnergyKwh, energy.Kwh) ?? 0;
            rows.Add(new LogValueRow(
                lossPercent.ToString("0.#", CultureInfo.CurrentCulture) + " % · "
                    + format.FormatEnergy(lossKwh),
                Text("LogAcLoss", "Charger-to-battery loss")));
        }

        if (peakAnomalyCache.Contains(session.Id, sessions, context.SavedLocations))
        {
            rows.Add(new LogValueRow(
                Text("LogPeakAnomalyValue", "Below the usual peak at this location"),
                Text("LogPeakAnomaly", "Anomaly")));
        }

        if (HistoryInsights.TariffSplit(
                session,
                session.TariffPricePerKwh ?? fallbackPricePerKwh,
                session.NightTariffPricePerKwh
                    ?? ((Application.Current as App)?.ComposedPreferences?
                        .Get(SettingsPreferences.NightPrice) is > 0
                            ? (Application.Current as App)!.ComposedPreferences!.Get(SettingsPreferences.NightPrice)
                            : null),
                session.NightTariffStartHour
                    ?? (Application.Current as App)?.ComposedPreferences?.Get(SettingsPreferences.NightStart),
                session.NightTariffEndHour
                    ?? (Application.Current as App)?.ComposedPreferences?.Get(SettingsPreferences.NightEnd),
                costCurrency,
                format.HomeZone) is { } split)
        {
            rows.Add(new LogValueRow(
                format.FormatEnergy(split.DayKwh) + " · " + format.FormatEnergy(split.NightKwh),
                Text("LogTariffSplit", "Day · night energy"),
                format.FormatCurrency(split.DayCost + split.NightCost)));
        }

        if (HistoryInsights.CheapestSlotSaving(session, priceSlots, priceSlotsAreAllIn) is { } savings)
        {
            rows.Add(new LogValueRow(
                Money(savings, costCurrency),
                Text("LogCheapestSlotSaving", "Saving vs the priciest covered hour")));
        }
        if (summary.StartSocPercent is { } startSoc)
        {
            rows.Add(new LogValueRow(
                startSoc.ToString("0.#", CultureInfo.CurrentCulture) + " %",
                Text("LogStartSoc", "Start charge")));
        }

        if (summary.EndSocPercent is { } endSoc)
        {
            rows.Add(new LogValueRow(
                endSoc.ToString("0.#", CultureInfo.CurrentCulture) + " %",
                Text("LogEndSoc", "End charge")));
        }

        if (session.WallboxEnergyKwh is { } wallboxEnergy && wallboxEnergy > 0)
        {
            rows.Add(new LogValueRow(
                format.FormatEnergy(wallboxEnergy),
                Text("LogWallboxEnergy", "Charger energy")));
        }

        if (session.WallboxCost is { } wallboxCost)
        {
            var wallboxFormat = string.IsNullOrWhiteSpace(session.CurrencySymbol)
                ? format
                : format with
                {
                    CurrencySymbol = CurrencyCode.Normalize(session.CurrencySymbol, costCurrency)
                };
            rows.Add(new LogValueRow(
                wallboxFormat.FormatCurrency(wallboxCost),
                Text("LogWallboxCost", "Charger total")));
        }

        if (session.HasKnownEnergy)
        {
            var provenance = string.Join(" · ", new[]
                {
                    energy.Label,
                    cost?.Label,
                    session.HasWallbox ? Text("LogWallboxSource", "Charger meter") : null
                }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            if (provenance.Length > 0)
            {
                rows.Add(new LogValueRow(provenance, Text("LogProvenance", "Source")));
            }
        }

        if (summary.Confidence is { } confidence)
        {
            rows.Add(new LogValueRow(
                confidence switch
                {
                    ChargingSessionConfidence.High => Text("LogConfidenceHigh", "High"),
                    ChargingSessionConfidence.Medium => Text("LogConfidenceMedium", "Medium"),
                    _ => Text("LogConfidenceLow", "Low")
                },
                Text("LogConfidence", "Data confidence")));
        }
        if (overstayFee is { } fee)
        {
            var feeFormat = string.IsNullOrWhiteSpace(detail?.OverstayCurrency)
                ? format
                : format with { CurrencySymbol = detail!.OverstayCurrency! };
            rows.Add(new LogValueRow(feeFormat.FormatCurrency(fee), Text("LogOverstayFee", "Overstay fee")));
        }

        if (overstayInfo.Length > 0)
        {
            rows.Add(new LogValueRow(overstayInfo, Text("LogOverstayDetailLabel", "Overstay")));
        }

        SessionDetailRows.ItemsSource = rows.Select(DetailBlock).ToArray();
        RefreshSessionCurve(session, detail);
        RefreshSessionElectricalCurves(session, detail);
    }

    /// <summary>
    /// Power as one line and the price per kWh as a stepped line, both from the session's own samples.
    /// The dashed line is the session's average by energy; the shaded band is the cheapest hours.
    /// A series the charger did not report is left out and its legend hidden.
    /// </summary>
    private void RefreshSessionChart(HistoryChargingSession session, LogSessionDetail? detail, double kwh, AttributedCost? cost)
    {
        var chargeSamples = (detail?.Samples ?? Array.Empty<LogChargeSample>())
            .OrderBy(sample => sample.Timestamp).ToArray();
        var power = chargeSamples
            .Where(sample => sample.PowerKw is { } kw && double.IsFinite(kw)
                && kw >= 0 && kw <= HistoryInsights.MaxPlausiblePowerKw)
            .Select(sample => new SessionChartPoint(
                (sample.Timestamp - session.StartedAt).TotalMinutes, sample.PowerKw!.Value))
            .OrderBy(point => point.Minute)
            .ToArray();
        var price = chargeSamples
            .Where(sample => sample.PricePerKwh is { } value && double.IsFinite(value) && value >= 0)
            .Select(sample => new SessionChartPoint(
                (sample.Timestamp - session.StartedAt).TotalMinutes, sample.PricePerKwh!.Value))
            .OrderBy(point => point.Minute)
            .ToArray();
        var bands = (detail?.CheapestSlots ?? Array.Empty<HistoryChartBand>())
            .Where(band => band.To > band.From)
            .Select(band => ClipBand(session, band.From, band.To))
            .OfType<SessionChartBand>()
            .ToArray();
        var duration = SessionDurationMinutes(session, chargeSamples);

        // The average is the session's own cost over its energy, the figure the price label shows.
        double? average = cost is { } priced && kwh > 0 ? priced.Amount / kwh : null;
        var hasChart = power.Length > 0 || price.Length > 0;
        var chartName = Text("LogSessionChartName.Text", "Charging power and price during the session");
        var chartText = string.Join("\n", chargeSamples
            .Select(sample =>
            {
                var fields = new List<string> { ClockText(sample.Timestamp) };
                if (sample.PowerKw is { } kw && double.IsFinite(kw))
                {
                    fields.Add(kw.ToString("0.#", CultureInfo.CurrentCulture) + " kW");
                }

                if (sample.PricePerKwh is { } perKwh && double.IsFinite(perKwh))
                {
                    fields.Add(format.FormatCurrency(perKwh) + "/kWh");
                }

                return fields.Count > 1 ? string.Join(" · ", fields) : string.Empty;
            })
            .Where(line => line.Length > 0));
        SessionChartSummary.Text = hasChart ? chartName : NotReported + ".";
        SessionChartTextAlternative.Text = hasChart && chartText.Length > 0
            ? chartText
            : Text("LogChartNoText", "No readings to list.");
        SessionChartTextButton.Visibility = hasChart && chartText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        SessionPowerPriceChart.Render(hasChart
            ? new SessionChartData(
                chartName,
                chartName,
                duration,
                power,
                price,
                price.Length > 0 ? average : null,
                bands,
                minutes => ClockText(session.StartedAt.AddMinutes(minutes)),
                chartText,
                value => value.ToString("0.#", CultureInfo.CurrentCulture) + " kW",
                value => format.FormatCurrency(value) + "/kWh",
                session.ChargerMaxPowerKw)
            : null);
        SetSessionChartTextMode(false);

        SessionPowerLegend.Visibility = power.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionPowerLegend.Text = power.Length > 0
            ? string.Format(CultureInfo.CurrentCulture, Text("LogPowerLegend.Text", "Power up to {0}"),
                power.Max(point => point.Value).ToString("0.#", CultureInfo.CurrentCulture) + " kW")
            : string.Empty;
        SessionPriceLegend.Visibility = price.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionPriceLegend.Text = Text("LogPriceLegend.Text", "Price per kWh, dashed line is the average by energy");
        SessionBandLegend.Visibility = bands.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionBandLegend.Text = Text("LogBandLegend.Text", "Shaded: cheapest hours");
    }

    private void OnSessionChartTextClick(object sender, RoutedEventArgs e) =>
        SetSessionChartTextMode(SessionChartTextScroller.Visibility == Visibility.Collapsed);

    private void SetSessionChartTextMode(bool show)
    {
        var hasText = SessionChartTextButton.Visibility == Visibility.Visible;
        var showText = show && hasText;
        SessionChartTextScroller.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;
        SessionChartTextScroller.IsTabStop = showText;
        SessionPowerPriceChart.Visibility = hasText && !showText ? Visibility.Visible : Visibility.Collapsed;
        var label = Text(
            showText ? "LogChartViewChart" : "LogChartViewText",
            showText ? "View as chart" : "View as text");
        SessionChartTextButton.Content = label;
        AutomationProperties.SetName(SessionChartTextButton, label);
        AutomationProperties.SetHelpText(SessionChartTextButton, SessionChartSummary.Text);
        AutomationProperties.SetName(SessionChartTextScroller, SessionChartSummary.Text);
    }

    private void RefreshSessionCurve(HistoryChargingSession session, LogSessionDetail? detail)
    {
        if (!Composed(TabItemId.HistoryChargingCurve))
        {
            SessionCurveCard.Visibility = Visibility.Collapsed;
            sessionCurveCard.Visibility = Visibility.Collapsed;
            return;
        }

        AttachOnce(SessionCurveCard, sessionCurveCard);
        SessionCurveCard.Visibility = Visibility.Visible;
        sessionCurveCard.Visibility = Visibility.Visible;
        var samples = detail?.Samples ?? Array.Empty<LogChargeSample>();
        var ordered = samples
            .OrderBy(sample => sample.Timestamp)
            .ToArray();
        var curve = HistoryInsights.ChargingCurve(
            ordered.Select(sample => new SessionSamplePoint(
                sample.Timestamp, sample.StateOfChargePercent, sample.PowerKw,
                sample.ChargingType, sample.VoltageVolts, sample.CurrentAmps)));
        var soc = curve.Select(point => new HistoryChartPoint(
            (point.Timestamp - session.StartedAt).TotalMinutes,
            point.Soc,
            point.Timestamp)).ToArray();
        var series = new List<HistoryChartSeries>
        {
            new(Text("LogStateOfCharge", "State of charge (%)"), soc)
        };
        // The previous session at the same scale answers "did this one charge more slowly?"
        // without needing the reader to calculate it. It starts at its own zero, like this one.
        var previous = sessions
            .Where(item => !item.IsActive && item.StartedAt < session.StartedAt)
            .OrderByDescending(item => item.StartedAt)
            .FirstOrDefault();
        if (previous is not null
            && context.FindSessionDetail(previous.Id) is { } previousDetail)
        {
            var previousCurve = HistoryInsights.ChargingCurve((previousDetail.Samples
                    ?? Array.Empty<LogChargeSample>())
                .Select(sample => new SessionSamplePoint(
                    sample.Timestamp, sample.StateOfChargePercent, sample.PowerKw,
                    sample.ChargingType, sample.VoltageVolts, sample.CurrentAmps)));
            if (previousCurve.Count >= 2)
            {
                series.Add(new HistoryChartSeries(
                    Text("LogPreviousSession", "Previous session"),
                    previousCurve.Select(point => new HistoryChartPoint(
                        (point.Timestamp - previous.StartedAt).TotalMinutes,
                        point.Soc)).ToArray(),
                    Dashed: true));
            }
        }

        if (session.TargetSocPercent is { } target && soc.Length > 0)
        {
            series.Add(new HistoryChartSeries(
                string.Format(CultureInfo.CurrentCulture, Text("LogTargetSocSeries", "Target {0} %"), target),
                new[]
                {
                    new HistoryChartPoint(soc[0].X, target),
                    new HistoryChartPoint(soc[^1].X, target)
                },
                Dashed: true,
                MarkerShape: HistoryChartMarkerShape.None));
        }

        var bands = new List<HistoryChartBand>();
        if (detail?.CheapestSlots is { Count: > 0 } slots)
        {
            foreach (var slot in slots)
            {
                if (ClipBand(session, slot.From, slot.To) is { } clipped)
                {
                    bands.Add(new HistoryChartBand(
                        clipped.From, clipped.To, slot.Label));
                }
            }
        }

        bands.AddRange(PausedBands(ordered, session.StartedAt, SessionDurationMinutes(session, ordered)));
        var spec = soc.Length == 0
            ? null
            : new HistoryChartSpec(
                string.Format(
                    CultureInfo.CurrentCulture,
                    Text("LogChargeLevelFor", "Charge level for {0}"),
                    When(session.StartedAt)),
                Text("LogChargeLevelCaption",
                    "State of charge is drawn only from samples reported for this session. Paused bands are shaded."),
                HistoryChartKind.Line,
                series,
                bands,
                minutes => minutes.ToString("0", CultureInfo.CurrentCulture) + " min",
                percent => percent.ToString("0", CultureInfo.CurrentCulture) + " %",
                string.Join("\n", curve.Select(point => When(point.Timestamp) + " · "
                    + point.Soc.ToString("0", CultureInfo.CurrentCulture) + " %")),
                MaxGapX: 15,
                XAxisLabel: Text("LogChartAxisElapsed", "Elapsed"),
                YAxisLabel: Text("LogChartAxisCharge", "Charge"));
        sessionCurveCard.SetContent(
            Text("LogSessionCurveHeading", "Charge level"),
            spec is null
                ? NotReported + "."
                : Text("LogSessionCurveNote", "Only reported samples are drawn; gaps stay open."),
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshSessionElectricalCurves(HistoryChargingSession session, LogSessionDetail? detail)
    {
        if (!Composed(TabItemId.HistoryChargingCurve))
        {
            SessionCurrentCard.Visibility = Visibility.Collapsed;
            SessionVoltageCard.Visibility = Visibility.Collapsed;
            return;
        }

        var samples = (detail?.Samples ?? Array.Empty<LogChargeSample>())
            .OrderBy(sample => sample.Timestamp)
            .ToArray();
        SetSessionMetricCard(
            SessionCurrentCard,
            sessionCurrentCard,
            session,
            samples,
            sample => sample.CurrentAmps,
            "A",
            Text("LogSessionCurrentTitle", "Charging current"),
            Text("LogSessionCurrentSeries", "Current"));
        SetSessionMetricCard(
            SessionVoltageCard,
            sessionVoltageCard,
            session,
            samples,
            sample => sample.VoltageVolts,
            "V",
            Text("LogSessionVoltageTitle", "Charging voltage"),
            Text("LogSessionVoltageSeries", "Voltage"));
    }

    private void SetSessionMetricCard(
        ContentControl host,
        LogChartCard card,
        HistoryChargingSession session,
        IReadOnlyList<LogChargeSample> samples,
        Func<LogChargeSample, double?> select,
        string unit,
        string title,
        string seriesTitle)
    {
        AttachOnce(host, card);
        var points = samples
            .Where(sample => select(sample) is { } value && double.IsFinite(value))
            .Select(sample => new HistoryChartPoint(
                (sample.Timestamp - session.StartedAt).TotalMinutes,
                select(sample)!.Value,
                sample.Timestamp))
            .ToArray();
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                title,
                Text("LogSessionElectricalCaption",
                    "Only the values reported during this charging session are drawn."),
                HistoryChartKind.Line,
                new HistoryChartSeries[] { new(seriesTitle, points, MaxGapX: 15) },
                Array.Empty<HistoryChartBand>(),
                minutes => minutes.ToString("0", CultureInfo.CurrentCulture) + " min",
                value => value.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit,
                string.Join("\n", points.Select(point =>
                    When(point.Timestamp!.Value) + " · "
                    + point.Y.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit)),
                MaxGapX: 15,
                XAxisLabel: Text("LogChartAxisElapsed", "Elapsed"),
                YAxisLabel: unit);
        card.SetContent(
            title,
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
        host.Visibility = spec is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Duration(TimeSpan span)
    {
        if (span.TotalHours >= 1)
        {
            return span.TotalHours.ToString("0.#", CultureInfo.CurrentCulture) + " h";
        }

        return Math.Max(0, (int)Math.Round(span.TotalMinutes)).ToString(CultureInfo.CurrentCulture) + " min";
    }

    private static double SessionDurationMinutes(
        HistoryChargingSession session,
        IReadOnlyList<LogChargeSample> samples)
    {
        var end = session.EndedAt ?? (samples.Count > 0 ? samples[^1].Timestamp : session.StartedAt);
        return end > session.StartedAt ? (end - session.StartedAt).TotalMinutes : 0;
    }

    private static SessionChartBand? ClipBand(
        HistoryChargingSession session,
        double from,
        double to)
    {
        var clippedFrom = Math.Max(from, 0);
        var clippedTo = session.EndedAt is { } end
            ? Math.Min(to, (end - session.StartedAt).TotalMinutes)
            : to;
        return clippedTo > clippedFrom
            ? new SessionChartBand(clippedFrom, clippedTo)
            : null;
    }

    private static IReadOnlyList<HistoryChartBand> PausedBands(
        IReadOnlyList<LogChargeSample> samples,
        DateTimeOffset startedAt,
        double durationMinutes)
    {
        var bands = new List<HistoryChartBand>();
        string? label = null;
        var from = 0d;
        foreach (var sample in samples)
        {
            var minute = (sample.Timestamp - startedAt).TotalMinutes;
            if (sample.IsPaused && label is null)
            {
                label = Text("LogPausedBand", "Paused");
                from = minute;
            }
            else if (!sample.IsPaused && label is not null)
            {
                bands.Add(new HistoryChartBand(from, minute, label));
                label = null;
            }
        }

        if (label is not null)
        {
            bands.Add(new HistoryChartBand(from, Math.Max(from + 1, durationMinutes), label));
        }

        return bands;
    }

    private void RefreshTripDetail()
    {
        var trip = filteredTrips.FirstOrDefault(item => item.Id == selectedTripId);
        TripDetailPanel.Visibility = trip is null ? Visibility.Collapsed : Visibility.Visible;
        if (trip is null)
        {
            return;
        }

        var duration = trip.EndedAt - trip.StartedAt;
        var speed = duration.TotalSeconds >= 30
            ? trip.DistanceKm / duration.TotalHours is var candidate && candidate <= 200
                ? candidate
                : (double?)null
            : null;
        var rows = new List<LogValueRow>
        {
            new(format.FormatDistance(trip.DistanceKm), Text("LogDistanceLabel", "Distance")),
            new(When(trip.StartedAt) + " – " + When(trip.EndedAt), Text("LogPeriodLabel", "Period")),
            new(duration.TotalMinutes.ToString("0", CultureInfo.CurrentCulture) + " min",
                Text("LogDurationLabel", "Duration")),
            new(speed is { } kmh ? format.FormatSpeed(kmh) : string.Empty,
                Text("LogAverageSpeed", "Average speed")),
            new(trip.AmbientTemperatureCelsius is { } temp ? format.FormatTemperature(temp) : string.Empty,
                Text("LogAmbientTemperature", "Ambient temperature")),
            new(TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption) is { } kwh
                    ? format.FormatEnergy(kwh)
                    : string.Empty,
                Text("LogEstimatedEnergy", "Estimated energy")),
            new(tripPurposes.TryGetValue(trip.Id, out var purpose) ? purpose : string.Empty,
                Text("LogPurposeLabel", "Purpose"))
        };
        TripDetailRows.ItemsSource = rows.Select(DetailBlock).ToArray();

        var purposes = new[]
        {
            ("Commute", Text("LogPurposeCommute", "Commute")),
            ("Errand", Text("LogPurposeErrand", "Errand")),
            ("Leisure", Text("LogPurposeLeisure", "Leisure")),
            ("Business", Text("LogPurposeBusiness", "Business")),
            ("clear", Text("LogPurposeClear", "Clear"))
        }.Select(item => new LogFilterChip(item.Item1, item.Item2)).ToArray();
        TripPurposeChoices.ItemsSource = purposes;
        foreach (var chip in purposes)
        {
            chip.SetSelected(chip.Key == tripPurposes.GetValueOrDefault(trip.Id));
        }

        var hasCoordinates = trip.StartLatitude is { } lat && trip.StartLongitude is { } lon
            && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
        TripMapButton.Visibility = hasCoordinates && context.LocationConsent
            ? Visibility.Visible
            : Visibility.Collapsed;
        TripPurposeNote.Visibility = tripPurposes.ContainsKey(trip.Id) ? Visibility.Visible : Visibility.Collapsed;
        TripPurposeNote.Text = Text("LogPurposePending", "Saved on this PC for this car.");
    }

    /// <summary>
    /// Edit the reader-owned session facts: place, stored total, charger meter, note and overstay
    /// fee. The host writes only the fields filled in; clearing a box leaves that stored field
    /// unchanged, except the note, where an empty box clears it.
    /// </summary>
    private bool dialogFlowOpen;

    /// <summary>Drops a second click that lands while an editor flow is still open, so a double
    /// click cannot queue a second ContentDialog (WinUI allows one at a time).</summary>
    private async Task RunDialogFlowOnceAsync(Func<Task> flow)
    {
        if (dialogFlowOpen)
        {
            return;
        }

        dialogFlowOpen = true;
        try
        {
            await flow();
        }
        finally
        {
            dialogFlowOpen = false;
        }
    }

    private async void OnSessionEditClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RunDialogFlowOnceAsync(() => OnSessionEditClickCoreAsync(sender, e));
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-session-edit-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnSessionEditClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (filteredSessions.FirstOrDefault(item => item.Id == selectedSessionId) is not { } session)
        {
            return;
        }

        var location = new TextBox
        {
            Header = Text("LogEditLocation", "Location"),
            Text = session.LocationName ?? string.Empty,
            MaxLength = 120
        };
        var place = PlaceBox(session.Place);
        var chargerId = new TextBox
        {
            Header = Text("LogEditCharger", "Charger identifier"),
            Text = session.ChargerId ?? string.Empty,
            MaxLength = 120
        };
        var cableOutDate = new DatePicker
        {
            Header = Text("LogEditCableOutDate", "Cable unplugged date"),
            SelectedDate = session.WallboxEndedAt?.ToLocalTime()
        };
        var cableOutTime = new TimePicker
        {
            Header = Text("LogEditCableOutTime", "Cable unplugged time"),
            SelectedTime = session.WallboxEndedAt?.ToLocalTime().TimeOfDay,
            ClockIdentifier = format.EffectiveClock == ClockCycle.TwelveHour ? "12HourClock" : "24HourClock"
        };
        var wallboxEnergy = NumberBox(
            Text("LogEditWallboxEnergy", "Charger energy (kWh)"),
            session.WallboxEnergyKwh, 0, 10_000);
        var wallboxCost = NumberBox(
            Text("LogEditWallboxCost", "Charger total cost"),
            session.WallboxCost, 0, 1_000_000);
        var storedCost = NumberBox(
            Text("LogEditStoredCost", "Session price"),
            session.StoredCost, 0, 1_000_000);
        var overstay = NumberBox(
            Text("LogEditOverstayFee", "Overstay fee"),
            session.OverstayFee, 0, 1_000_000);
        var note = new TextBox
        {
            Header = Text("LogEditNote", "Note"),
            Text = session.Note ?? string.Empty,
            MaxLength = 280,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        var currency = new TextBox
        {
            Header = Text("LogEditCurrency", "Currency"),
            Text = session.CurrencySymbol ?? costCurrency,
            MaxLength = 8
        };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(place);
        panel.Children.Add(location);
        panel.Children.Add(chargerId);
        panel.Children.Add(cableOutDate);
        panel.Children.Add(cableOutTime);
        panel.Children.Add(wallboxEnergy);
        panel.Children.Add(wallboxCost);
        panel.Children.Add(storedCost);
        panel.Children.Add(overstay);
        panel.Children.Add(note);
        panel.Children.Add(currency);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            Title = Text("LogEditSessionTitle", "Edit session details"),
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = Text("LogEditSave", "Save"),
            CloseButtonText = Text("LogEditCancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var args = new ChargingSessionEditArgs
        {
            SessionId = session.Id,
            LocationName = string.IsNullOrWhiteSpace(location.Text) ? null : location.Text.Trim(),
            WallboxEnergyKwh = Clean(wallboxEnergy),
            WallboxCost = Clean(wallboxCost),
            StoredCost = Clean(storedCost),
            CurrencySymbol = string.IsNullOrWhiteSpace(currency.Text) ? null : currency.Text.Trim(),
            Note = note.Text.Trim(),
            OverstayFee = Clean(overstay),
            Place = SelectedPlace(place),
            ChargerId = string.IsNullOrWhiteSpace(chargerId.Text) ? null : chargerId.Text.Trim(),
            WallboxEndedAt = AtHomeOrNull(cableOutDate.SelectedDate, cableOutTime.SelectedTime, format.HomeZone)
        };
        var saved = (Application.Current as App)?.TryUpdateChargingSession(args) == true;
        Notice(saved
            ? Text("LogEditSaved", "Session details saved.")
            : Text("LogEditFailed", "The session details could not be saved."));
        if (saved)
        {
            HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private static NumberBox NumberBox(string header, double? value, double minimum, double maximum) =>
        new()
        {
            Header = header,
            Value = value ?? double.NaN,
            Minimum = minimum,
            Maximum = maximum,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };

    private static double? Clean(NumberBox box) =>
        double.IsFinite(box.Value) && box.Value >= 0 ? box.Value : null;

    /// <summary>
    /// Files a session the reader attended but the car did not record. Times are entered in the
    /// reader's zone; the stored row is UTC and the same Log then treats it like any other session.
    /// </summary>
    private async void OnAddSessionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RunDialogFlowOnceAsync(() => OnAddSessionClickCoreAsync(sender, e));
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-add-session-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnAddSessionClickCoreAsync(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.Now;
        var startDate = new DatePicker
        {
            Header = Text("LogAddStartDate", "Start date"),
            SelectedDate = now
        };
        var startTime = new TimePicker
        {
            Header = Text("LogAddStartTime", "Start time"),
            SelectedTime = now.TimeOfDay,
            ClockIdentifier = format.EffectiveClock == ClockCycle.TwelveHour ? "12HourClock" : "24HourClock"
        };
        var endDate = new DatePicker
        {
            Header = Text("LogAddEndDate", "End date"),
            SelectedDate = now
        };
        var endTime = new TimePicker
        {
            Header = Text("LogAddEndTime", "End time"),
            SelectedTime = now.TimeOfDay,
            ClockIdentifier = format.EffectiveClock == ClockCycle.TwelveHour ? "12HourClock" : "24HourClock"
        };
        var energy = NumberBox(Text("LogAddEnergy", "Energy added (kWh)"), null, 0, 10_000);
        var place = PlaceBox(ChargingSessionPlace.Home);
        var location = new TextBox
        {
            Header = Text("LogAddLocation", "Location"),
            MaxLength = 120
        };
        var cost = NumberBox(Text("LogAddCost", "Total cost"), null, 0, 1_000_000);
        var note = new TextBox
        {
            Header = Text("LogAddNote", "Note"),
            MaxLength = 280,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        var problem = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap,
            Foreground = PageBrush("HisingenCriticalBrush")
        };
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(problem);
        panel.Children.Add(startDate);
        panel.Children.Add(startTime);
        panel.Children.Add(endDate);
        panel.Children.Add(endTime);
        panel.Children.Add(energy);
        panel.Children.Add(place);
        panel.Children.Add(location);
        panel.Children.Add(cost);
        panel.Children.Add(note);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            Title = Text("LogAddSessionTitle", "Add charging session"),
            Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
            PrimaryButtonText = Text("LogAddSave", "Add"),
            CloseButtonText = Text("LogEditCancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        var saved = false;
        dialog.Closing += (dlg, closing) =>
        {
            if (closing.Result != ContentDialogResult.Primary)
            {
                return;
            }

            // The dialog stays open on a refusal so the reader keeps every value they typed.
            var started = AtHome(startDate.SelectedDate, startTime.SelectedTime, format.HomeZone);
            var ended = AtHome(endDate.SelectedDate, endTime.SelectedTime, format.HomeZone);
            var issue = ManualSessionValidation.Check(Clean(energy), started, ended);
            if (issue != ManualSessionIssue.None)
            {
                closing.Cancel = true;
                problem.Text = issue == ManualSessionIssue.EnergyMissing
                    ? Text("LogAddSessionEnergyRequired", "Enter the energy added, above 0 kWh.")
                    : Text("LogAddSessionEndBeforeStart", "The end is before the start. Check the times.");
                problem.Visibility = Visibility.Visible;
                (issue == ManualSessionIssue.EnergyMissing ? (Control)energy : endDate).Focus(FocusState.Programmatic);
                return;
            }

            var candidate = new ManualChargingSessionInput(
                started,
                ended > started ? ended : null,
                Clean(energy) ?? 0,
                string.IsNullOrWhiteSpace(location.Text) ? null : location.Text.Trim(),
                Clean(cost),
                string.IsNullOrWhiteSpace(costCurrency) ? null : costCurrency,
                string.IsNullOrWhiteSpace(note.Text) ? null : note.Text.Trim(),
                SelectedPlace(place));
            saved = (Application.Current as App)?.TryAddChargingSession(candidate) == true;
            if (!saved)
            {
                closing.Cancel = true;
                problem.Text = Text("LogAddSessionFailed", "The session could not be added. Check the energy and times.");
                problem.Visibility = Visibility.Visible;
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !saved)
        {
            return;
        }

        Notice(Text("LogAddSessionSaved", "Charging session added."));
        HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Home and public are the two labels the source app uses; recorded sessions default
    /// to home until the reader corrects them.</summary>
    private ComboBox PlaceBox(ChargingSessionPlace place)
    {
        var box = new ComboBox
        {
            Header = Text("LogEditPlace", "Charging place"),
            SelectedIndex = place == ChargingSessionPlace.PublicCharging ? 1 : 0
        };
        box.Items.Add(Text("LogPlaceHome", "Home"));
        box.Items.Add(Text("LogPlacePublic", "Public charging"));
        return box;
    }

    private static ChargingSessionPlace SelectedPlace(ComboBox box) =>
        box.SelectedIndex == 1 ? ChargingSessionPlace.PublicCharging : ChargingSessionPlace.Home;

    private static DateTimeOffset? AtHomeOrNull(DateTimeOffset? date, TimeSpan? time, TimeZoneInfo zone) =>
        date is null && time is null ? null : AtHome(date, time, zone);

    private static DateTimeOffset AtHome(DateTimeOffset? date, TimeSpan? time, TimeZoneInfo zone)
    {
        var day = (date ?? DateTimeOffset.Now).Date;
        var clock = time ?? DateTimeOffset.Now.TimeOfDay;
        var local = DateTime.SpecifyKind(day + clock, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
