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
        ReportPeriodTitle.Text = period.TitleText;
        ReportLaterButton.IsEnabled = reportPeriodsBack > 0;
        LoadReportOwnership();
        var input = BuildReportInput(period);
        ReportPreview.Text = VehiclePeriodReport.Text(input);
        AutomationProperties.SetName(ReportPreview, Text("LogReportHeading", "Period report") + ": " + period.TitleText);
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
        var input = BuildReportInput(CurrentReportPeriod);
        var (done, error) = await HistoryExportService.CopyAsync(VehiclePeriodReport.Text(input));
        Notice(error ?? (done
            ? Text("LogReportCopied", "Report copied.")
            : Text("LogSummaryCopyFailed", "The summary could not be copied.")));
    }

    /// <summary>
    /// Builds one report from stored records. The report period is half-open, so a trip at
    /// midnight belongs to one report only. Missing readings stay missing in the text.
    /// </summary>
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
            "Hisingen · History summary",
            "Vehicle: …" + (context.Vin is { Length: >= 4 } vin ? vin[^4..] : Text("LogUnknownVehicle", "unknown")),
            "Vehicle name: " + (string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim()),
            "Range: " + PeriodText,
            "        " + DateRangeLabel(currentRange.Start, currentRange.End),
            "Generated: " + When(DateTimeOffset.Now),
            string.Empty,
            "Trips: " + rangeTrips.Count + "  ·  Distance: " + format.FormatDistance(totals.DistanceKm),
            "Charge sessions: " + rangeSessions.Count + "  ·  Energy: "
                + (totals.HasKnownEnergy ? format.FormatEnergy(totals.EnergyKwh) : Text("LogUnavailable", "Unavailable"))
        };
        if (totals.Cost is { } cost)
        {
            lines.Add("Estimated cost: " + Money(cost, totals.Currency));
        }

        if (HistoryInsights.DrivingKwhPer100Km(rangeTrips) is { } consumption)
        {
            lines.Add("Average consumption: " + format.FormatConsumption(consumption));
        }

        var latestHealth = context.BatteryHealthReadings
            .Where(reading => currentRange.Contains(reading.Timestamp)
                && string.Equals(reading.Unit, "%", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(reading => reading.Timestamp)
            .FirstOrDefault();
        if (latestHealth is not null)
        {
            lines.Add("Calculated state of health: "
                + latestHealth.Value.ToString("0.0", CultureInfo.CurrentCulture) + " %");
        }

        var odometer = HistoryInsights.OdometerTrend(context.OdometerSamples
            .Where(sample => currentRange.Contains(sample.Timestamp)));
        if (HistoryInsights.AverageKmPerDay(odometer) is { } perDay)
        {
            lines.Add("Average daily distance: " + format.FormatDistance(perDay));
        }

        return string.Join('\n', lines);
    }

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
                    PriceUsedFallback: cost is not null && marketPrice is null);
            })
            .ToArray();
        var charges = new List<PeriodReportCharge>();
        foreach (var session in sessions.Where(session => period.Contains(session.StartedAt)))
        {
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

            charges.Add(new PeriodReportCharge(session.StartedAt, energy, cost?.Amount));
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
            Redacted: (Application.Current as App)?.PrivacyRedactionEnabled ?? true);
        return VehicleOwnership.Apply(input, CurrentReportAssumption());
    }

    /// <summary>Time-weighted spot average over the report period, or null when the cached series
    /// does not cover it. Missing slots are not filled with a zero or an adjacent price.</summary>
    private double? AverageSpot(ReportPeriod period) =>
        HistoryInsights.AverageSpotPrice(priceSlots, period.Start, period.End);
}
