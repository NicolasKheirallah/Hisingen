using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

public sealed partial class LogPage
{
    /// <summary>
    /// The report window the reader is stepping through. It is independent of the chart period:
    /// one week or month at a time, with 0 the window containing now.
    /// </summary>
    private ReportPeriod CurrentReportPeriod
    {
        get
        {
            var period = reportCadence.PeriodContaining(
                DateTimeOffset.Now, DayOfWeek.Monday, format.HomeZone);
            for (var step = 0; step < reportPeriodsBack; step++)
            {
                period = reportCadence.PeriodContaining(
                    period.Start.AddSeconds(-1), DayOfWeek.Monday, format.HomeZone);
            }

            return period;
        }
    }

    private void RefreshReport()
    {
        var visible = Composed(TabItemId.HistoryReports)
            && !isLoading && terminalState is LogPeriodStatus.HasData or LogPeriodStatus.NothingInRange;
        ReportSection.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            return;
        }

        var period = CurrentReportPeriod;
        ReportPeriodTitle.Text = period.TitleTextFor(CultureInfo.CurrentCulture);
        ReportLaterButton.IsEnabled = reportPeriodsBack > 0;
        LoadReportOwnership();
        var input = BuildReportInput(period);
        ReportPreview.Text = VehiclePeriodReport.Text(input, ReportLabels());
        AutomationProperties.SetName(ReportPreview, Text("LogReportHeading", "Period report") + ": " + period.TitleTextFor(CultureInfo.CurrentCulture));
    }

    private void OnReportCadenceChanged(object sender, SelectionChangedEventArgs e)
    {
        reportCadence = ReportCadenceBox.SelectedIndex == 0
            ? ReportCadence.Weekly
            : ReportCadence.Monthly;
        reportPeriodsBack = 0;
        RefreshReport();
    }

    private void OnReportEarlierClick(object sender, RoutedEventArgs e)
    {
        reportPeriodsBack++;
        RefreshReport();
    }

    private void OnReportLaterClick(object sender, RoutedEventArgs e)
    {
        reportPeriodsBack = Math.Max(0, reportPeriodsBack - 1);
        RefreshReport();
    }

    private async void OnReportCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OnReportCopyClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-report-copy-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnReportCopyClickCoreAsync(object sender, RoutedEventArgs e)
    {
        var input = BuildReportInput(CurrentReportPeriod);
        var (done, error) = await HistoryExportService.CopyAsync(
            VehiclePeriodReport.Text(input, ReportLabels()));
        Notice(error ?? (done
            ? Text("LogReportCopied", "Report copied.")
            : Text("LogSummaryCopyFailed", "The summary could not be copied.")));
    }

    /// <summary>The report's prose labels, localized through the same lookup as the rest of the page.</summary>
    private static PeriodReportLabels ReportLabels() => new()
    {
        PeriodReport = Text("LogReportPeriod", "Period Report"),
        Vehicle = Text("LogReportVehicle", "Vehicle"),
        Vin = Text("LogReportVin", "VIN"),
        Period = Text("LogReportPeriodLabel", "Period"),
        Generated = Text("LogReportGenerated", "Generated"),
        Totals = Text("LogReportTotals", "Totals"),
        Distance = Text("LogReportDistance", "Distance"),
        OdometerCovered = Text("LogReportOdometerCovered", "Odometer Covered"),
        EnergyUsed = Text("LogReportEnergyUsed", "Energy Used"),
        Trips = Text("LogReportTrips", "Trips"),
        Charges = Text("LogReportCharges", "Charges"),
        EstimatedTripCost = Text("LogReportEstimatedTripCost", "Estimated Trip Cost"),
        ChargingCost = Text("LogReportChargingCost", "Charging Cost"),
        Maintenance = Text("LogReportMaintenance", "Maintenance"),
        Depreciation = Text("LogReportDepreciation", "Depreciation"),
        ValueAtStart = Text("LogReportValueAtStart", "Value at Start"),
        ValueAtEnd = Text("LogReportValueAtEnd", "Value at End"),
        LossInPeriod = Text("LogReportLossInPeriod", "Loss in Period"),
        NoTrips = Text("LogReportNoTrips", "No trips in this period."),
        Charging = Text("LogReportCharging", "Charging"),
        NoCharges = Text("LogReportNoCharges", "No charging sessions in this period."),
        MaintenanceLog = Text("LogReportMaintenanceLog", "Maintenance Log"),
        NoMaintenance = Text("LogReportNoMaintenance", "No maintenance entries in this period."),
        CostsNote = Text("LogReportCostsNote",
            "Costs are estimates from your electricity rate; depreciation is arithmetic on the figures you entered.")
    };

    /// <summary>
    /// The copied summary reads like the panel it came from: period, distance, sessions, energy,
    /// resolved cost, driving consumption, latest SoH and average daily distance. Missing figures
    /// are omitted rather than printed as zero.
    /// </summary>
    private string BuildHistorySummaryText()
    {
        var totals = Totals(rangeSessions, rangeTrips);
        var lines = new List<string>
        {
            Text("LogSummaryTitle", "Hisingen · History summary"),
            Text("LogSummaryVehicle", "Vehicle") + ": "
                + (string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim())
                + " (…" + (context.Vin is { Length: >= 4 } vin
                    ? vin[^4..]
                    : Text("LogUnknownVehicle", "unknown")) + ")",
            Text("LogSummaryRange", "Range") + ": " + PeriodText,
            "        " + (period == HistoryPeriod.All
                ? Text("LogAllRecordedHistory", "All recorded history")
                : DateRangeLabel(currentRange.Start, currentRange.End)),
            Text("LogSummaryGenerated", "Generated") + ": " + When(DateTimeOffset.Now),
            string.Empty,
            Text("LogSummaryTripsLabel", "Trips") + ": " + rangeTrips.Count + "  ·  "
                + Text("LogSummaryDistance", "Distance") + ": " + format.FormatDistance(totals.DistanceKm),
            Text("LogSummarySessions", "Charge sessions") + ": " + rangeSessions.Count + "  ·  "
                + Text("LogEnergyLabel.Text", "Energy charged") + ": "
                + (totals.HasKnownEnergy ? format.FormatEnergy(totals.EnergyKwh) : Text("LogUnavailable", "Unavailable"))
        };
        if (totals.Cost is { } cost)
        {
            lines.Add(Text("LogSummaryEstimatedCost", "Estimated cost") + ": " + Money(cost, totals.Currency));
        }

        if (HistoryInsights.DrivingKwhPer100Km(rangeTrips) is { } consumption)
        {
            lines.Add(Text("LogSummaryAverageConsumption", "Average consumption") + ": "
                + format.FormatConsumption(consumption));
        }

        var latestHealth = context.BatteryHealthReadings
            .Where(reading => currentRange.Contains(reading.Timestamp)
                && string.Equals(reading.Unit, "%", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(reading => reading.Timestamp)
            .FirstOrDefault();
        if (latestHealth is not null)
        {
            lines.Add(Text("LogSummarySoh", "Calculated state of health") + ": "
                + latestHealth.Value.ToString("0.0", CultureInfo.CurrentCulture) + " %");
        }

        var odometer = HistoryInsights.OdometerTrend(context.OdometerSamples
            .Where(sample => currentRange.Contains(sample.Timestamp)));
        if (HistoryInsights.AverageKmPerDay(odometer) is { } perDay)
        {
            lines.Add(Text("LogSummaryAverageDailyDistance", "Average daily distance") + ": "
                + format.FormatDistance(perDay));
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Builds one report from stored records. The report period is half-open, so a trip at
    /// midnight belongs to one report only. Missing readings stay missing in the text.
    /// </summary>
    private PeriodReportInput BuildReportInput(ReportPeriod period)
    {
        var marketPrice = ratePolicy.IsAutomatic ? AverageSpot(period) : null;
        var reportTrips = trips
            .Where(trip => !hiddenTripIds.Contains(trip.Id) && period.Contains(trip.EndedAt))
            .OrderByDescending(trip => trip.EndedAt)
            .Select(trip =>
            {
                var energy = TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption);
                var price = HistoryInsights.ReportTripPrice(
                    marketPrice, priceSlotsAreAllIn, ratePolicy, fallbackPricePerKwh);
                var cost = TripCost.Cost(energy, price);
                return new PeriodReportTrip(trip.EndedAt, trip.DistanceKm, energy, cost,
                    PriceUsedFallback: cost is not null && marketPrice is null,
                    Currency: costCurrency);
            })
            .ToArray();
        var charges = new List<PeriodReportCharge>();
        foreach (var session in sessions.Where(session => period.Contains(session.StartedAt)))
        {
            // The scheduled report leaves sessions without a reported energy out; an unknown
            // energy listed as "0 kWh" would read as a measured zero.
            if (!session.HasKnownEnergy)
            {
                continue;
            }

            var energy = HistoryInsights.SessionEnergy(session).Kwh;
            var sessionCurrency = CurrencyCode.Normalize(session.CurrencySymbol, costCurrency);
            if (!CurrencyCode.Same(sessionCurrency, costCurrency))
            {
                continue;
            }

            var cost = ResolvedCost(session, costCurrency);
            if (cost is { } priced && !CurrencyCode.Same(priced.Currency, costCurrency))
            {
                continue;
            }

            charges.Add(new PeriodReportCharge(session.StartedAt, energy, cost?.Amount,
                cost?.Currency ?? costCurrency));
        }
        charges = charges.OrderBy(charge => charge.StartedAt).ToList();
        var maintenance = context.Maintenance
            .Where(entry => period.Contains(entry.Date))
            .OrderBy(entry => entry.Date)
            .ToArray();
        var odometer = HistoryInsights.OdometerTrend(context.OdometerSamples
            .Where(sample => period.Contains(sample.Timestamp))
            .OrderBy(sample => sample.Timestamp));
        int? startKm = odometer.Count > 0 ? (int)Math.Round(odometer[0].OdometerKm) : null;
        int? endKm = odometer.Count > 1 ? (int)Math.Round(odometer[^1].OdometerKm) : null;
        var input = new PeriodReportInput(
            VehicleName: string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim(),
            Vin: context.Vin ?? string.Empty,
            Period: period,
            Trips: reportTrips,
            Charges: charges,
            Maintenance: maintenance,
            OdometerStartKm: startKm,
            OdometerEndKm: endKm,
            Depreciation: null,
            DepreciationBasis: null,
            CurrencySymbol: costCurrency,
            DistanceUnit: format.DistanceUnit,
            GeneratedAt: DateTimeOffset.Now,
            Redacted: (Application.Current as App)?.PrivacyRedactionEnabled ?? true,
            Culture: CultureInfo.CurrentCulture,
            EnergyUnit: format.EnergyUnit);
        return VehicleOwnership.Apply(input, CurrentReportAssumption());
    }

    /// <summary>Time-weighted spot average over the report period, or null when the cached series
    /// does not cover it. Missing slots are not filled with a zero or an adjacent price.</summary>
    private double? AverageSpot(ReportPeriod period) =>
        HistoryInsights.AverageSpotPrice(priceSlots, period.Start, period.End);
}
