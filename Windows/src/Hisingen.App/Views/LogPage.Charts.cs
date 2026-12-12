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
    private readonly LogChartCard batteryLevelCard = new();
    private readonly StackPanel batteryCharts = new() { Spacing = 12 };
    private bool batteryLevelDrawPending;
    private bool batteryLevelSizeHandlerAttached;
    private readonly LogChartCard airQualityParticulateCard = new();
    private readonly StackPanel airQualityCharts = new() { Spacing = 12 };

    // ------------------------------------------------------------------------ daily energy chart

    /// <summary>
    /// One bar per day of the period, quiet days left empty. A period longer than about three months
    /// is grouped into seven-day bars so the bars stay legible.
    /// </summary>
    private void RefreshDailyChart()
    {
        var chartVisible = Composed(TabItemId.HistoryChargingHistory)
            && FunctionalUxPresentation.IsHistoryChartVisible(
                group, FunctionalUxSectionIds.ChargingHistory,
                rangeSessions.Any(session => session.HasKnownEnergy));
        DailyEnergyChart.Visibility = chartVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!chartVisible)
        {
            DailyEnergyChart.Render(null);
            return;
        }

        HistoryChartSpec? spec = null;
        DateTime startDay;
        DateTime endDay;
        if (period == HistoryPeriod.All)
        {
            if (rangeSessions.Count > 0)
            {
                startDay = rangeSessions.Min(session => TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone).Date);
                endDay = rangeSessions.Max(session => TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone).Date);
            }
            else
            {
                DailyEnergyChart.Render(null);
                return;
            }
        }
        else
        {
            startDay = TimeZoneInfo.ConvertTime(currentRange.Start, format.HomeZone).Date;
            endDay = TimeZoneInfo.ConvertTime(currentRange.End.AddTicks(-1), format.HomeZone).Date;
        }

        var days = (endDay - startDay).Days + 1;
        if (days > 0)
        {
            var weekly = days > 92;
            var step = weekly ? 7 : 1;
            var buckets = new double[(days + step - 1) / step];
            foreach (var session in rangeSessions)
            {
                if (!session.HasKnownEnergy)
                {
                    continue;
                }

                var offset = (TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone).Date - startDay).Days;
                if (offset < 0 || offset >= days)
                {
                    continue;
                }

                buckets[offset / step] += HistoryInsights.SessionEnergy(session).Kwh;
            }

            var points = buckets.Select((value, index) =>
                new HistoryChartPoint(index, value)).ToArray();
            spec = new HistoryChartSpec(
                Text(weekly ? "LogWeeklyEnergyName.Text" : "LogDailyEnergyName.Text",
                    weekly ? "Energy charged per week" : "Energy charged per day"),
                Text(weekly ? "LogWeeklyEnergyCaption.Text" : "LogDailyEnergyCaption.Text",
                    weekly
                        ? "Each bar is the energy charged in seven days from the start of the period."
                        : "Each bar is the energy charged that day. Days without a session are empty."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[] { new(Text("LogEnergyLabel.Text", "Energy charged"), points) },
                Array.Empty<HistoryChartBand>(),
                index => startDay.AddDays(Math.Round(index) * step).ToString("d MMM", CultureInfo.CurrentCulture),
                value => format.FormatEnergy(value),
                string.Join("\n", points.Select(point => startDay.AddDays(Math.Round(point.X) * step)
                    .ToString("d", CultureInfo.CurrentCulture) + " · " + format.FormatEnergy(point.Y))));
        }

        DailyEnergyChart.Render(spec);
    }

    // --------------------------------------------------------------------------------- charts

    private void RefreshCharts()
    {
        var hasData = !isLoading && terminalState == LogPeriodStatus.HasData;
        var chargingGroup = group is HistoryGroup.All or HistoryGroup.Charging;
        var drivingGroup = group is HistoryGroup.All or HistoryGroup.Driving;
        var energyGroup = group is HistoryGroup.All or HistoryGroup.EnergyAndFuel;
        var statusGroup = group is HistoryGroup.All or HistoryGroup.Status;
        var sampledPeaks = SampledPeaksBySession();
        var peakData = filteredSessions.Any(session =>
            session.PeakPowerKw is > 0 || sampledPeaks.ContainsKey(session.Id));
        var knownEnergy = filteredSessions.Where(session => session.HasKnownEnergy).ToArray();
        var odometer = HistoryInsights.OdometerTrend(
            FunctionalUxPresentation.FilterHistoryRange(
                context.OdometerSamples, currentRange, sample => sample.Timestamp));
        var temperatureConsumption = filteredSamples.Any(sample =>
            sample.AverageConsumption is not null
            && !string.Equals(sample.AverageConsumptionUnit, "l", StringComparison.Ordinal)
            && sample.AmbientTemperatureCelsius is not null);
        var tyreObservations = ObservationChartRows(LogObservationKind.Tyre);
        var tyrePoints = HistoryObservationCharts.LeadingNumberSeries(tyreObservations);
        var airQuality = HistoryObservationCharts.AirQualitySeries(
            ObservationChartRows(LogObservationKind.AirQuality));
        var cabinPoints = HistoryObservationCharts.LeadingNumberSeries(
            ObservationChartRows(LogObservationKind.CabinTemperature));
        var fuelFills = context.FuelFills
            .Where(fill => currentRange.Contains(fill.Date))
            .OrderBy(fill => fill.Date)
            .ToArray();
        var fuelEconomy = HistoryInsights.FuelEconomyBetweenFills(fuelFills);
        var peakVisible = hasData && chargingGroup && peakData
            && Composed(TabItemId.HistoryChargingHistory);
        var chargingTimeVisible = hasData && chargingGroup && knownEnergy.Length > 0
            && Composed(TabItemId.HistoryChargingHistory);
        var consumptionTemperatureVisible = hasData && energyGroup && temperatureConsumption
            && (Composed(TabItemId.HistoryConsumption) || Composed(TabItemId.HistoryEfficiency));
        var tyreGroup = group.Contains("tyre-pressure");
        var cabinClimateGroup = group.Contains("cabin-climate");
        var airQualityGroup = group.Contains("air-quality");
        var fuelGroup = group.Contains("fuel-economy") || group.Contains("recent-fills");
        var tyreVisible = hasData && tyreGroup && Composed(TabItemId.HistoryTyrePressure)
            && (tyrePoints.Count > 0
                || context.TyrePressureReadings.Any(reading => currentRange.Contains(reading.Timestamp))
                || group == HistoryGroup.Status);
        var airQualityRecorded = context.AirQualityReadings.Count > 0 || airQuality is not null;
        var airQualityVisible = hasData && airQualityGroup && Composed(TabItemId.HistoryAirQuality)
            && (airQualityRecorded || group == HistoryGroup.Cabin);
        var cabinTemperatureVisible = hasData && cabinClimateGroup && Composed(TabItemId.HistoryCabinClimate)
            && (cabinPoints.Count > 0 || group == HistoryGroup.Cabin);
        var fuelVisible = hasData && fuelGroup
            && (Composed(TabItemId.HistoryFuelEconomy) || Composed(TabItemId.HistoryRecentFills))
            && (fuelFills.Length > 0 || group == HistoryGroup.EnergyAndFuel);
        var hasConsumptionTrend = trend.Count > 0
            || HistoryInsights.CombustionConsumptionTrend(filteredSamples).Count > 0;
        var efficiencyVisible = Composed(TabItemId.HistoryEfficiency)
            && FunctionalUxPresentation.IsHistoryChartVisible(
                group, FunctionalUxSectionIds.Efficiency, hasData && hasConsumptionTrend);
        var monthlyVisible = Composed(TabItemId.HistoryMonthlyCharging)
            && FunctionalUxPresentation.IsHistoryChartVisible(
                group, FunctionalUxSectionIds.MonthlyCharging, hasData && knownEnergy.Length > 0);
        var monthlyCostVisible = Composed(TabItemId.HistoryMonthlyCharging) && hasData && chargingGroup
            && filteredSessions.Any(session => ResolvedCost(session, costCurrency) is not null);
        var locationEnergyVisible = Composed(TabItemId.HistoryChargeLocations) && hasData && chargingGroup
            && filteredSessions.Any(session => session.HasKnownEnergy);
        var distanceVisible = Composed(TabItemId.HistoryDistance)
            && FunctionalUxPresentation.IsHistoryChartVisible(
                group, FunctionalUxSectionIds.Distance, hasData && rangeTrips.Count > 0);
        var odometerVisible = hasData && drivingGroup && Composed(TabItemId.HistoryOdometer)
            && odometer.Count > 1;
        var monthlyMileageVisible = hasData && drivingGroup
            && Composed(TabItemId.HistoryMonthlyMileage)
            && HistoryInsights.MonthlyMileage(odometer, format.HomeZone).Count > 0;
        var drivingVisible = Composed(TabItemId.HistoryDrivingPatterns)
            && FunctionalUxPresentation.IsHistoryChartVisible(
                group, FunctionalUxSectionIds.DrivingPatterns, hasData && rangeTrips.Count >= 4);
        // Battery health is a lifetime ledger; the selected period must not hide it. The level
        // chart follows the selected range because plugged bands and parked drain are about that
        // stretch of time.
        var batteryLevels = BatteryLevelPoints();
        var batteryHealthVisible = !isLoading
            && terminalState is LogPeriodStatus.HasData or LogPeriodStatus.NothingInRange
            && statusGroup
            && Composed(TabItemId.HistoryBatteryHealth)
            && context.BatteryHealthReadings.Count > 0;
        var batteryLevelVisible = hasData && statusGroup
            && Composed(TabItemId.HistoryBatteryHealth)
            && batteryLevels.Count >= 3;
        var chartsComposed = Composed(TabItemId.HistoryChargingCurve)
            || Composed(TabItemId.HistoryChargingHistory)
            || Composed(TabItemId.HistoryMonthlyCharging)
            || Composed(TabItemId.HistoryChargeLocations)
            || Composed(TabItemId.HistoryEfficiency)
            || Composed(TabItemId.HistoryConsumption)
            || Composed(TabItemId.HistoryDistance)
            || Composed(TabItemId.HistoryDrivingPatterns)
            || Composed(TabItemId.HistoryOdometer)
            || Composed(TabItemId.HistoryMonthlyMileage)
            || Composed(TabItemId.HistoryTyrePressure)
            || Composed(TabItemId.HistoryAirQuality)
            || Composed(TabItemId.HistoryCabinClimate)
            || Composed(TabItemId.HistoryFuelEconomy)
            || Composed(TabItemId.HistoryRecentFills)
            || Composed(TabItemId.HistoryBatteryHealth);
        ChartsSection.Visibility = chartsComposed
            && (efficiencyVisible || monthlyVisible || peakVisible || chargingTimeVisible
                || consumptionTemperatureVisible || distanceVisible || odometerVisible
                || monthlyCostVisible || locationEnergyVisible || monthlyMileageVisible
                || drivingVisible || batteryHealthVisible || batteryLevelVisible || tyreVisible
                || airQualityVisible || cabinTemperatureVisible || fuelVisible)
                ? Visibility.Visible
                : Visibility.Collapsed;
        MonthlyEnergyChartCard.Visibility = monthlyVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        MonthlyCostChartCard.Visibility = monthlyCostVisible ? Visibility.Visible : Visibility.Collapsed;
        LocationEnergyChartCard.Visibility = locationEnergyVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        EfficiencyChartCard.Visibility = efficiencyVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeakPowerChartCard.Visibility = peakVisible ? Visibility.Visible : Visibility.Collapsed;
        ChargingTimeChartCard.Visibility = chargingTimeVisible ? Visibility.Visible : Visibility.Collapsed;
        ConsumptionTemperatureChartCard.Visibility = consumptionTemperatureVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        TyrePressureChartCard.Visibility = tyreVisible ? Visibility.Visible : Visibility.Collapsed;
        AirQualityChartCard.Visibility = airQualityVisible ? Visibility.Visible : Visibility.Collapsed;
        CabinTemperatureChartCard.Visibility = cabinTemperatureVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        FuelHistoryChartCard.Visibility = fuelVisible ? Visibility.Visible : Visibility.Collapsed;
        DistanceChartControls.Visibility = distanceVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        DistanceChartCard.Visibility = distanceVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        OdometerChartCard.Visibility = odometerVisible ? Visibility.Visible : Visibility.Collapsed;
        MonthlyMileageChartCard.Visibility = monthlyMileageVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        DrivingPatternChartCard.Visibility = drivingVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        BatteryHealthChartCard.Visibility = batteryHealthVisible || batteryLevelVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        batteryLevelCard.Visibility = batteryLevelVisible ? Visibility.Visible : Visibility.Collapsed;
        batteryHealthCard.Visibility = batteryHealthVisible ? Visibility.Visible : Visibility.Collapsed;
        if (ChartsSection.Visibility != Visibility.Visible)
        {
            return;
        }

        AttachOnce(EfficiencyChartCard, efficiencyCard);
        AttachOnce(MonthlyEnergyChartCard, monthlyEnergyCard);
        AttachOnce(MonthlyCostChartCard, monthlyCostCard);
        AttachOnce(LocationEnergyChartCard, locationEnergyCard);
        AttachOnce(DistanceChartCard, distanceCard);
        AttachOnce(PeakPowerChartCard, peakPowerCard);
        AttachOnce(ChargingTimeChartCard, chargingTimeCard);
        AttachOnce(ConsumptionTemperatureChartCard, consumptionTemperatureCard);
        AttachOnce(TyrePressureChartCard, tyrePressureCard);
        AttachAirQualityCharts();
        AttachOnce(CabinTemperatureChartCard, cabinTemperatureCard);
        AttachOnce(FuelHistoryChartCard, fuelHistoryCard);
        AttachOnce(OdometerChartCard, odometerCard);
        AttachOnce(MonthlyMileageChartCard, monthlyMileageCard);
        AttachOnce(DrivingPatternChartCard, drivingPatternCard);
        AttachBatteryCharts();

        if (efficiencyVisible)
        {
            RefreshEfficiencyChart();
        }

        if (monthlyVisible)
        {
            RefreshMonthlyEnergyChart();
        }

        if (monthlyCostVisible)
        {
            RefreshMonthlyCostChart();
        }

        if (peakVisible)
        {
            RefreshPeakPowerChart();
        }

        if (chargingTimeVisible)
        {
            RefreshChargingTimeChart();
        }

        if (locationEnergyVisible)
        {
            RefreshLocationEnergyChart();
        }

        if (consumptionTemperatureVisible)
        {
            RefreshConsumptionTemperatureChart();
        }

        if (tyreVisible)
        {
            RefreshTyrePressureChart();
        }

        if (airQualityVisible)
        {
            RefreshAirQualityChart();
        }

        if (cabinTemperatureVisible)
        {
            RefreshCabinTemperatureChart();
        }

        if (fuelVisible)
        {
            RefreshFuelHistoryChart();
        }

        if (distanceVisible)
        {
            RefreshDistanceChart();
        }

        if (odometerVisible)
        {
            RefreshOdometerChart();
        }

        if (monthlyMileageVisible)
        {
            RefreshMonthlyMileageChart();
        }

        if (drivingVisible)
        {
            RefreshDrivingPatternChart();
        }

        if (batteryLevelVisible)
        {
            RefreshBatteryLevelChart();
        }

        if (batteryHealthVisible)
        {
            RefreshBatteryHealthChart();
        }
    }

    private void AttachBatteryCharts()
    {
        if (batteryCharts.Children.Count == 0)
        {
            batteryCharts.Children.Add(batteryLevelCard);
            batteryCharts.Children.Add(batteryHealthCard);
        }

        AttachOnce(BatteryHealthChartCard, batteryCharts);
    }

    private void AttachAirQualityCharts()
    {
        if (airQualityCharts.Children.Count == 0)
        {
            airQualityCharts.Children.Add(airQualityCard);
            airQualityCharts.Children.Add(airQualityParticulateCard);
        }

        AttachOnce(AirQualityChartCard, airQualityCharts);
    }

    private void RefreshEfficiencyChart()
    {
        // Combustion rows carry L/100 km, so they get their own unit and label. Mixing them
        // with electric kWh readings would make both axes meaningless.
        var combustion = HistoryInsights.CombustionConsumptionTrend(filteredSamples);
        var source = combustion.Count > 0
            ? combustion
            : trend.OrderBy(point => point.Timestamp).ToArray();
        var isCombustion = combustion.Count > 0;
        HistoryChartSpec? spec = null;
        var caption = Text("LogEfficiencyChartCaption",
            "The heavy line is an eight-point average; the light line is each reported reading.");
        if (source.Count > 0)
        {
            var first = source[0].Timestamp;
            double ConvertValue(double value) => isCombustion
                ? format.FuelEconomy.Convert(value).Value
                : format.Consumption.Convert(value);
            var reported = source.Select(point => new HistoryChartPoint(
                (point.Timestamp - first).TotalDays, ConvertValue(point.KwhPer100Km),
                point.Timestamp)).ToArray();
            var smoothedValues = Statistics.MovingAverage(reported.Select(point => point.Y).ToArray(), 8);
            var smoothed = smoothedValues.Select((value, index) => new HistoryChartPoint(
                reported[index].X, value, reported[index].Timestamp)).ToArray();
            if (!isCombustion && HistoryInsights.EfficiencyTrendSlopePerDay(trend) is { } slope)
            {
                caption += " " + string.Format(CultureInfo.CurrentCulture,
                    Text("LogEfficiencySlope", "Trend: {0:+0.00;-0.00;0.00} per day."),
                    format.FormatConsumptionValue(slope));
            }

            string FormatValue(double value) => isCombustion
                ? value.ToString("0.0", CultureInfo.CurrentCulture) + " " + format.FuelEconomy.Suffix()
                : format.FormatConsumptionValue(value);
            spec = new HistoryChartSpec(
                Text(isCombustion ? "LogFuelEconomyTrend" : "LogEfficiencyTrend",
                    isCombustion ? "Fuel economy trend" : "Efficiency trend"),
                caption,
                HistoryChartKind.Line,
                new HistoryChartSeries[]
                {
                    new(Text("LogSeriesReported", "Reported"), reported, Dashed: true, SquareMarker: true),
                    new(Text("LogSeriesAverage", "8-point average"), smoothed)
                },
                Array.Empty<HistoryChartBand>(),
                days => days.ToString("0", CultureInfo.CurrentCulture) + " d",
                FormatValue,
                string.Join("\n", source.Select(point => When(point.Timestamp) + " · "
                    + FormatValue(ConvertValue(point.KwhPer100Km)))),
                MaxGapX: 3,
                XAxisLabel: Text("LogChartAxisDate", "Days"),
                YAxisLabel: isCombustion
                    ? format.FuelEconomy.Suffix()
                    : format.Consumption.Suffix());
        }
        else
        {
            caption = NotReported + ".";
        }

        efficiencyCard.SetContent(
            Text("LogEfficiencyHeading", "Efficiency"), caption, spec, spec?.DataTableText ?? string.Empty);
    }

    private void RefreshMonthlyEnergyChart()
    {
        var months = filteredSessions
            .Where(session => session.HasKnownEnergy)
            .GroupBy(MonthKey)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (Key: group.Key,
                Energy: group.Sum(session => HistoryInsights.SessionEnergy(session).Kwh)))
            .Where(entry => entry.Energy > 0)
            .ToArray();
        HistoryChartSpec? spec = null;
        if (months.Length > 0)
        {
            var points = months.Select((entry, index) =>
                new HistoryChartPoint(index, entry.Energy)).ToArray();
            var labels = months.ToDictionary(entry => (double)Array.IndexOf(months, entry), entry => MonthTitle(entry.Key));
            spec = new HistoryChartSpec(
                Text("LogChargingEnergyByMonth", "Charging energy by month"),
                Text("LogMonthlyEnergyCaption", "Metered energy outranks the car's estimate; both carry their source label."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(Text("LogSeriesEnergy", "Energy charged"), points)
                },
                Array.Empty<HistoryChartBand>(),
                index => labels.TryGetValue(Math.Round(index), out var label) ? label : string.Empty,
                value => format.FormatEnergy(value),
                string.Join("\n", months.Select(entry => MonthTitle(entry.Key) + " · " + format.FormatEnergy(entry.Energy))),
                XAxisLabel: Text("LogChartAxisMonth", "Month"),
                YAxisLabel: Text("LogChartAxisEnergy", "Energy"));
        }

        monthlyEnergyCard.SetContent(
            Text("LogMonthlyEnergyHeading", "Charging by month"),
            spec is null
                ? NotReported + "."
                : Text("LogMonthlyEnergySummary",
                    "Energy is summed from sessions in the selected period."),
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshMonthlyCostChart()
    {
        var priced = filteredSessions
            .Select(session => (Session: session, Cost: ResolvedCost(session, costCurrency)))
            .Where(entry => entry.Cost is not null)
            .Select(entry => (entry.Session, Cost: entry.Cost!.Value))
            .ToArray();
        var currencyGroup = priced
            .GroupBy(entry => entry.Cost.Currency, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => CurrencyCode.Same(
                group.Key, costCurrency))
            .ThenByDescending(group => group.Count())
            .FirstOrDefault();
        HistoryChartSpec? spec = null;
        var currencyFormat = format;
        if (currencyGroup is not null)
        {
            currencyFormat = format with { CurrencySymbol = currencyGroup.Key };
            var months = currencyGroup
                .GroupBy(entry => MonthKey(entry.Session))
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => (Key: group.Key, Cost: group.Sum(entry => entry.Cost.Amount)))
                .ToArray();
            if (months.Length > 0)
            {
                var points = months.Select((entry, index) =>
                    new HistoryChartPoint(index, entry.Cost)).ToArray();
                var omittedCurrencies = priced
                    .Select(entry => entry.Cost.Currency)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(currency => !string.Equals(currency, currencyGroup.Key, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var caption = Text("LogMonthlyCostCaption",
                    "Only resolved session costs are included; unmapped or fallback-priced sessions are excluded.");
                if (omittedCurrencies.Length > 0)
                {
                    caption += " " + string.Format(
                        CultureInfo.CurrentCulture,
                        Text("LogMonthlyCostOtherCurrencies",
                            "This chart shows {0}; other currencies are listed separately in the data table below."),
                        currencyGroup.Key);
                }

                var dataRows = months.Select(entry =>
                    MonthTitle(entry.Key) + " · " + currencyFormat.FormatCurrency(entry.Cost)).ToList();
                if (omittedCurrencies.Length > 0)
                {
                    dataRows.Add(string.Empty);
                    dataRows.Add(Text("LogMonthlyCostOtherCurrencyHeading", "Other currencies"));
                    dataRows.AddRange(priced
                        .Where(entry => omittedCurrencies.Contains(
                            entry.Cost.Currency, StringComparer.OrdinalIgnoreCase))
                        .GroupBy(entry => (MonthKey(entry.Session), entry.Cost.Currency))
                        .OrderBy(group => group.Key.Item1, StringComparer.Ordinal)
                        .ThenBy(group => group.Key.Currency, StringComparer.Ordinal)
                        .Select(group => MonthTitle(group.Key.Item1) + " · "
                            + (format with { CurrencySymbol = group.Key.Currency })
                                .FormatCurrency(group.Sum(entry => entry.Cost.Amount))));
                }

                spec = new HistoryChartSpec(
                    Text("LogMonthlyCostChartName", "Charging cost by month"),
                    caption,
                    HistoryChartKind.Bars,
                    new HistoryChartSeries[]
                    {
                        new(currencyGroup.Key, points)
                    },
                    Array.Empty<HistoryChartBand>(),
                    index =>
                    {
                        var position = (int)Math.Round(index);
                        return position >= 0 && position < months.Length
                            ? MonthTitle(months[position].Key)
                            : string.Empty;
                    },
                    value => currencyFormat.FormatCurrency(value),
                    string.Join("\n", dataRows),
                    XAxisLabel: Text("LogChartAxisMonth", "Month"),
                    YAxisLabel: Text("LogChartAxisCost", "Cost"));
            }
        }

        monthlyCostCard.SetContent(
            Text("LogMonthlyCostChartTitle", "Cost by month"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    /// <summary>
    /// Highest sampled peak power per session in one pass. Looking each session up with a scan of
    /// every detail row was quadratic on a long history and ran on the UI thread.
    /// </summary>
    private Dictionary<string, double> SampledPeaksBySession()
    {
        var peaks = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var detail in context.SessionDetails)
        {
            if (detail.PeakPowerKw is { } kw && kw > 0 && double.IsFinite(kw))
            {
                peaks[detail.SessionId] = peaks.TryGetValue(detail.SessionId, out var current)
                    ? Math.Max(current, kw)
                    : kw;
            }
        }

        return peaks;
    }

    private void RefreshPeakPowerChart()
    {
        var details = SampledPeaksBySession();
        // A session summary can carry its own peak even when no samples were stored to derive one.
        static double? PeakOf(HistoryChargingSession session, Dictionary<string, double> peaks) =>
            peaks.GetValueOrDefault(session.Id) is { } sampled ? sampled
            : session.PeakPowerKw is { } reported && reported > 0 ? reported : null;
        var sessions = filteredSessions
            .Where(session => PeakOf(session, details) is not null)
            .OrderBy(session => session.StartedAt)
            .ToArray();
        var points = sessions.Select((session, index) =>
            new HistoryChartPoint(index, PeakOf(session, details)!.Value, session.StartedAt)).ToArray();
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                Text("LogPeakPowerChartName", "Peak charging power"),
                Text("LogPeakPowerChartCaption", "Highest reported vehicle charging power for each session."),
                HistoryChartKind.Points,
                new HistoryChartSeries[]
                {
                    new(Text("LogPeakPower", "Peak power"), points,
                        MarkerShape: HistoryChartMarkerShape.Diamond)
                },
                Array.Empty<HistoryChartBand>(),
                index =>
                {
                    var position = (int)Math.Round(index);
                    return position >= 0 && position < sessions.Length
                        ? DayText(sessions[position].StartedAt)
                        : string.Empty;
                },
                value => value.ToString("0.#", CultureInfo.CurrentCulture) + " kW",
                string.Join("\n", sessions.Select(session =>
                    When(session.StartedAt) + " · " + PeakOf(session, details)!.Value.ToString(
                        "0.#", CultureInfo.CurrentCulture) + " kW")),
                XAxisLabel: Text("LogChartAxisSession", "Session"),
                YAxisLabel: "kW");
        peakPowerCard.SetContent(
            Text("LogPeakPowerChartTitle", "Peak power by session"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshChargingTimeChart()
    {
        const int bucketHours = 3;
        const int bucketCount = 24 / bucketHours;
        var energy = new double[bucketCount];
        foreach (var session in filteredSessions.Where(session => session.HasKnownEnergy))
        {
            var local = TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone);
            energy[local.Hour / bucketHours] += HistoryInsights.SessionEnergy(session).Kwh;
        }

        var points = energy.Select((value, index) =>
            new HistoryChartPoint(index, value)).ToArray();
        var hasData = points.Any(point => point.Y > 0);
        var labels = Enumerable.Range(0, bucketCount)
            .Select(index => $"{index * bucketHours:00}–{(index + 1) * bucketHours:00}")
            .ToArray();
        HistoryChartSpec? spec = hasData
            ? new HistoryChartSpec(
                Text("LogChargingTimeChartName", "Energy by time of day"),
                Text("LogChargingTimeChartCaption", "Charging energy grouped into three-hour local-time windows."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[] { new(Text("LogEnergyLabel.Text", "Energy charged"), points) },
                Array.Empty<HistoryChartBand>(),
                index =>
                {
                    var position = (int)Math.Round(index);
                    return position >= 0 && position < labels.Length ? labels[position] : string.Empty;
                },
                value => format.FormatEnergy(value),
                string.Join("\n", labels.Select((label, index) =>
                    label + " · " + format.FormatEnergy(energy[index]))),
                XAxisLabel: Text("LogChartAxisLocalTime", "Local time"),
                YAxisLabel: Text("LogChartAxisEnergy", "Energy"))
            : null;
        chargingTimeCard.SetContent(
            Text("LogChargingTimeChartTitle", "When the car charges"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshLocationEnergyChart()
    {
        var locations = HistoryInsights.LocationStats(
                filteredSessions,
                ratePolicy,
                fallbackPricePerKwh,
                costCurrency,
                Text("LogUnknownLocation", "Unknown location"),
                context.SavedLocations)
            .Where(location => !string.Equals(
                location.Name, Text("LogUnknownLocation", "Unknown location"), StringComparison.Ordinal)
                || group == HistoryGroup.Charging)
            .ToArray();
        HistoryChartSpec? spec = null;
        if (locations.Length > 0)
        {
            var points = locations.Select((location, index) =>
                new HistoryChartPoint(index, location.EnergyKwh)).ToArray();
            spec = new HistoryChartSpec(
                Text("LogLocationEnergyChartName", "Charging energy by location"),
                Text("LogLocationEnergyCaption",
                    "Energy from sessions with a reported location, ranked from the highest total."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(Text("LogSeriesEnergy", "Energy charged"), points)
                },
                Array.Empty<HistoryChartBand>(),
                index =>
                {
                    var position = (int)Math.Round(index);
                    if (position < 0 || position >= locations.Length)
                    {
                        return string.Empty;
                    }

                    var name = locations[position].Name;
                    return name.Length <= 14 ? name : name[..13] + "…";
                },
                value => format.FormatEnergy(value),
                string.Join("\n", locations.Select(location =>
                    string.Format(
                        CultureInfo.CurrentCulture,
                        Text("LogLocationEnergyRow", "{0} · {1} · {2} sessions"),
                        location.Name,
                        format.FormatEnergy(location.EnergyKwh),
                        location.SessionCount))),
                XAxisLabel: Text("LogChartAxisLocation", "Location"),
                YAxisLabel: Text("LogChartAxisEnergy", "Energy"));
        }

        locationEnergyCard.SetContent(
            Text("LogLocationEnergyChartTitle", "Energy by location"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshConsumptionTemperatureChart()
    {
        var points = filteredSamples
            .Where(sample => sample.AverageConsumption is { } consumption
                && consumption >= HistoryInsights.MinEfficiencyKwhPer100Km
                && consumption <= HistoryInsights.MaxEfficiencyKwhPer100Km
                && !string.Equals(sample.AverageConsumptionUnit, "l", StringComparison.Ordinal)
                && sample.AmbientTemperatureCelsius is { } temperature
                && double.IsFinite(temperature))
            .Select(sample => new HistoryChartPoint(
                format.TemperatureUnit.ToDisplay(sample.AmbientTemperatureCelsius!.Value),
                format.Consumption.Convert(sample.AverageConsumption!.Value),
                sample.Timestamp))
            .OrderBy(point => point.X)
            .ToArray();
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                Text("LogConsumptionTemperatureChartName", "Consumption and temperature"),
                Text("LogConsumptionTemperatureChartCaption",
                    "One point per reported electric-consumption reading. The vertical and horizontal positions use the reported values."),
                HistoryChartKind.Points,
                new HistoryChartSeries[]
                {
                    new(Text("LogConsumptionSeries", "Reported consumption"), points,
                        MarkerShape: HistoryChartMarkerShape.Circle)
                },
                Array.Empty<HistoryChartBand>(),
                value => format.FormatTemperatureFromDisplay(value),
                value => format.FormatConsumptionValue(value),
                string.Join("\n", points.Select(point =>
                    When(point.Timestamp!.Value) + " · "
                    + format.FormatTemperatureFromDisplay(point.X) + " · "
                    + format.FormatConsumptionValue(point.Y))),
                XAxisLabel: Text("LogChartAxisTemperature", "Temperature"),
                YAxisLabel: format.Consumption.Suffix());
        consumptionTemperatureCard.SetContent(
            Text("LogConsumptionTemperatureChartTitle", "Consumption by temperature"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshDistanceChart()
    {
        var weekly = distanceGranularity == 1;
        var buckets = new Dictionary<DateTimeOffset, double>();
        // Driving distance always comes from inferred trips. An odometer delta can include a
        // drive that was never segmented, so it must not become a second, disagreeing total.
        foreach (var trip in rangeTrips)
        {
            var bucket = BucketStart(trip.EndedAt, weekly);
            buckets[bucket] = buckets.GetValueOrDefault(bucket) + trip.DistanceKm;
        }

        var source = Text("LogDistanceFromTrips",
            "Distance is the sum of inferred trips; it is not a provider odometer log.");

        var ordered = buckets.OrderBy(entry => entry.Key).ToArray();
        HistoryChartSpec? spec = null;
        if (ordered.Length > 0)
        {
            var first = ordered[0].Key;
            var points = ordered.Select(entry =>
                new HistoryChartPoint((entry.Key - first).TotalDays, entry.Value)).ToArray();
            spec = new HistoryChartSpec(
                Text("LogDistanceOverTime", "Distance over time"),
                source,
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(weekly
                        ? Text("LogWeeklyDistance", "Weekly distance")
                        : Text("LogDailyDistance", "Daily distance"), points)
                },
                Array.Empty<HistoryChartBand>(),
                days => first.AddDays(days).ToString(weekly ? "MMM d" : "d MMM", CultureInfo.CurrentCulture),
                value => format.FormatDistance(value),
                string.Join("\n", ordered.Select(entry => entry.Key.ToString("d", CultureInfo.CurrentCulture)
                    + " · " + format.FormatDistance(entry.Value))),
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: Text("LogChartAxisDistance", "Distance"));
        }

        distanceCard.SetContent(
            Text("LogDistanceHeading", "Distance over time"),
            spec is null ? NotReported + "." : source,
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshOdometerChart()
    {
        var points = HistoryInsights.OdometerTrend(
                FunctionalUxPresentation.FilterHistoryRange(
                    context.OdometerSamples, currentRange, sample => sample.Timestamp))
            .OrderBy(point => point.Timestamp)
            .ToArray();
        var first = points.Length > 0 ? points[0].Timestamp : DateTimeOffset.MinValue;
        var spanDays = points.Length > 0 ? (points[^1].Timestamp - first).TotalDays : 0d;
        var chartPoints = points.Select(point =>
            new HistoryChartPoint((point.Timestamp - first).TotalDays, point.OdometerKm, point.Timestamp)).ToArray();
        HistoryChartSpec? spec = points.Length < 2
            ? null
            : new HistoryChartSpec(
                Text("LogOdometerChartName", "Odometer progression"),
                Text("LogOdometerChartCaption",
                    "Reported odometer readings. Gaps and resets stay open instead of being connected."),
                HistoryChartKind.Line,
                new HistoryChartSeries[]
                {
                    new(Text("LogOdometerSeries", "Odometer"), chartPoints, MaxGapX: 14)
                },
                Array.Empty<HistoryChartBand>(),
                days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
                value => format.FormatDistance(value),
                string.Join("\n", points.Select(point =>
                    When(point.Timestamp) + " · " + format.FormatDistance(point.OdometerKm))),
                MaxGapX: 14,
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: Text("LogChartAxisDistance", "Distance"));
        odometerCard.SetContent(
            Text("LogOdometerChartTitle", "Odometer"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshMonthlyMileageChart()
    {
        var odometer = HistoryInsights.OdometerTrend(
            FunctionalUxPresentation.FilterHistoryRange(
                context.OdometerSamples, currentRange, sample => sample.Timestamp));
        var months = HistoryInsights.MonthlyMileage(odometer, format.HomeZone);
        var points = months.Select((month, index) =>
            new HistoryChartPoint(index, month.DistanceKm, month.Month)).ToArray();
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                Text("LogMonthlyMileageChartName", "Monthly mileage"),
                Text("LogMonthlyMileageChartCaption",
                    "Positive changes between reported odometer readings, attributed to the later reading's local month."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[] { new(Text("LogMonthlyMileageSeries", "Distance"), points) },
                Array.Empty<HistoryChartBand>(),
                index =>
                {
                    var position = (int)Math.Round(index);
                    return position >= 0 && position < months.Count
                        ? months[position].Month.ToString("MMM yyyy", CultureInfo.CurrentCulture)
                        : string.Empty;
                },
                value => format.FormatDistance(value),
                string.Join("\n", months.Select(month =>
                    month.Month.ToString("MMMM yyyy", CultureInfo.CurrentCulture)
                    + " · " + format.FormatDistance(month.DistanceKm))),
                XAxisLabel: Text("LogChartAxisMonth", "Month"),
                YAxisLabel: Text("LogChartAxisDistance", "Distance"));
        monthlyMileageCard.SetContent(
            Text("LogMonthlyMileageChartTitle", "Mileage by month"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private DateTimeOffset BucketStart(DateTimeOffset stamp, bool weekly) =>
        HistoryBucketing.BucketStart(stamp, weekly, format.HomeZone);

    private void RefreshDrivingPatternChart()
    {
        var counts = new int[24];
        foreach (var trip in rangeTrips.Where(trip =>
                     !hiddenTripIds.Contains(trip.Id) && currentRange.Contains(trip.EndedAt)))
        {
            var local = TimeZoneInfo.ConvertTime(trip.StartedAt, format.HomeZone);
            counts[local.Hour]++;
        }

        var points = counts.Select((count, index) => new HistoryChartPoint(index, count)).ToArray();
        // Every trip may be hidden or outside the period: an all-zero chart says nothing.
        var spec = counts.All(count => count == 0)
            ? null
            : new HistoryChartSpec(
                Text("LogDrivingPattern", "Driving pattern"),
                Text("LogDrivingPatternCaption",
                    "Departure counts are grouped by the hour they begin in the reader's local time."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(Text("LogTripsSeries", "Trips"), points)
                },
                Array.Empty<HistoryChartBand>(),
                index => index is >= 0 and < 24 ? ((int)Math.Round(index)).ToString("00", CultureInfo.InvariantCulture) : string.Empty,
                value => value.ToString("0", CultureInfo.CurrentCulture),
                string.Join("\n", counts.Select((count, index) =>
                    index.ToString("00", CultureInfo.InvariantCulture) + ":00 · "
                    + count + " " + Text("LogTripsUnit", "trips"))),
                XAxisLabel: Text("LogChartAxisHour", "Departure hour"),
                YAxisLabel: Text("LogTripsUnit", "Trips"),
                IntegerYAxis: true);
        drivingPatternCard.SetContent(
            Text("LogDrivingPatternHeading", "Driving pattern"),
            spec is null
                ? NotReported + "."
                : Text("LogDrivingPatternSummary", "When trips begin, grouped by local hour."),
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshBatteryLevelChart()
    {
        var levels = BatteryLevelPoints();
        if (!BatteryLevelSeriesIsDrawable(levels))
        {
            batteryLevelCard.SetContent(
                Text("LogBatteryLevelChartTitle", "Battery level"), NotReported + ".", null, string.Empty);
            return;
        }

        var first = levels[0].Timestamp;
        var plotted = Thin(levels, 900);
        var points = plotted.Select(level => new HistoryChartPoint(
            (level.Timestamp - first).TotalDays, level.Percent, level.Timestamp)).ToArray();
        var bands = new List<HistoryChartBand>();
        for (var index = 1; index < levels.Count; index++)
        {
            // A band needs two known plugged states; an unknown report must not extend one.
            if (levels[index - 1].Plugged is not true
                || levels[index].Plugged is not true
                || levels[index].Timestamp - levels[index - 1].Timestamp > TimeSpan.FromHours(12))
            {
                continue;
            }

            bands.Add(new HistoryChartBand(
                (levels[index - 1].Timestamp - first).TotalDays,
                (levels[index].Timestamp - first).TotalDays,
                Text("LogBatteryPluggedBand", "Plugged in")));
        }

        // The pad saturates at the representable bounds: the All range starts at MinValue,
        // where Start - 12h threw ArgumentOutOfRangeException (live crash).
        var (windowStart, windowEnd) = PaddedRange(currentRange, TimeSpan.FromHours(12));
        var nearbyTrips = trips
            .Where(trip => trip.EndedAt >= windowStart && trip.StartedAt <= windowEnd)
            .ToArray();
        var drain = HistoryInsights.ParkedDrain(levels, nearbyTrips, zone: format.HomeZone);
        var caption = Text("LogBatteryLevelChartCaption",
            "Reported charge level. Shaded stretches are readings taken while the cable was connected.");
        if (drain.PercentPerDay is { } perDay)
        {
            caption += " " + string.Format(CultureInfo.CurrentCulture,
                Text("LogBatteryParkedDrain", "Lost while parked {0} %/day over {1:0.#} observed hours."),
                perDay.ToString("0.0", CultureInfo.CurrentCulture),
                drain.ObservedHours);
        }

        if (drain.ObservedHours > 0)
        {
            caption += " " + Text("LogBatteryParkedFloor",
                "Parked drain counts only unplugged stretches with no trip in between, so it is a floor, not a total.");
        }

        // A range inside one day labels its ticks by time of day: date-only labels would all
        // read as the same day. Multi-day ranges keep the date labels.
        var spanDays = (levels[levels.Count - 1].Timestamp - first).TotalDays;
        var spec = new HistoryChartSpec(
            Text("LogBatteryLevelChartName", "Battery level"),
            caption,
            HistoryChartKind.Line,
            new HistoryChartSeries[]
            {
                new(Text("LogBatteryLevelSeries", "Charge level"), points, MaxGapX: 0.5)
            },
            HistoryChartRendering.MergeBands(bands),
            days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
            value => value.ToString("0", CultureInfo.CurrentCulture) + " %",
            string.Join("\n", plotted.Select(level =>
                When(level.Timestamp) + " · "
                + level.Percent.ToString("0", CultureInfo.CurrentCulture) + " % · "
                + (level.Plugged switch
                {
                    true => Text("LogBatteryPluggedRow", "Plugged in"),
                    false => Text("LogBatteryParkedRow", "Parked"),
                    null => Text("LogBatteryCableUnknown", "Cable state unknown")
                }))),
            MaxGapX: 0.5,
            XAxisLabel: Text("LogChartAxisDate", "Date"),
            YAxisLabel: "%",
            YFloor: 0,
            YCeiling: 100);
        if (!CanDrawAtWidth(batteryLevelCard.ActualWidth))
        {
            // Skipping this pass must not lose the spec: nothing else re-runs the refresh
            // when the window widens, so remember the draw and retry it on the next layout
            // that reaches a drawable width.
            batteryLevelDrawPending = true;
            if (!batteryLevelSizeHandlerAttached)
            {
                batteryLevelSizeHandlerAttached = true;
                batteryLevelCard.SizeChanged += OnBatteryLevelCardSizeChanged;
            }

            return;
        }

        batteryLevelDrawPending = false;
        batteryLevelCard.SetContent(
            Text("LogBatteryLevelChartTitle", "Battery level"), caption, spec,
            spec.DataTableText);
    }

    private void OnBatteryLevelCardSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!BatteryLevelDrawShouldRetry(batteryLevelDrawPending, batteryLevelCard.ActualWidth))
        {
            return;
        }

        batteryLevelDrawPending = false;
        RefreshBatteryLevelChart();
    }

    /// <summary>Whether a width-skipped battery draw is owed a retry at this width.</summary>
    internal static bool BatteryLevelDrawShouldRetry(bool pending, double actualWidth) =>
        pending && CanDrawAtWidth(actualWidth);

    /// <summary>The history chart's minimum width; below it the plot insets leave nothing to draw.</summary>
    internal const double MinimumDrawableChartWidth = 220;

    /// <summary>
    /// Whether a battery series can be drawn at all: at least three finite readings spanning
    /// more than one instant. Degenerate series (empty, a single instant, non-finite percents)
    /// render as not reported instead of reaching the chart maths.
    /// </summary>
    internal static bool BatteryLevelSeriesIsDrawable(IReadOnlyList<BatteryLevelPoint>? levels)
    {
        if (levels is null || levels.Count < 3)
        {
            return false;
        }

        if (levels[^1].Timestamp <= levels[0].Timestamp)
        {
            return false;
        }

        return levels.All(level => double.IsFinite(level.Percent));
    }

    /// <summary>
    /// Range widened by <paramref name="pad"/> on both sides, saturating at the representable
    /// bounds instead of overflowing. The All range is [MinValue, MaxValue), so plain
    /// subtraction underflows there; saturating keeps every trip in bounds.
    /// </summary>
    internal static (DateTimeOffset Start, DateTimeOffset End) PaddedRange(HistoryRange range, TimeSpan pad)
    {
        if (pad <= TimeSpan.Zero)
        {
            return (range.Start, range.End);
        }

        var start = pad >= range.Start - DateTimeOffset.MinValue
            ? DateTimeOffset.MinValue
            : range.Start - pad;
        var end = pad >= DateTimeOffset.MaxValue - range.End
            ? DateTimeOffset.MaxValue
            : range.End + pad;
        return (start, end);
    }

    /// <summary>
    /// Whether this pass may hand a data spec to the chart. Zero means not yet realized (or
    /// hidden): the chart stores the spec without drawing, and draws on the next layout.
    /// A small positive width is the unsafe middle: drawing there reaches axis-label maths
    /// whose fixed insets exceed the plot, so skip this pass and draw on a later refresh.
    /// </summary>
    internal static bool CanDrawAtWidth(double actualWidth) =>
        actualWidth == 0 || actualWidth >= MinimumDrawableChartWidth;

    private void RefreshBatteryHealthChart()
    {
        var readings = context.BatteryHealthReadings
            .OrderBy(reading => reading.Timestamp)
            .ToArray();
        // A history can hold both a stored SoH milestone and a raw capacity sample. One chart
        // cannot plot kWh and % on the same axis, so the health series wins and the capacity
        // stays available in the observations section.
        var groups = readings
            .GroupBy(reading => string.IsNullOrWhiteSpace(reading.Unit) ? "%" : reading.Unit.Trim(),
                StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var chosen = groups.FirstOrDefault(group => string.Equals(group.Key, "%", StringComparison.OrdinalIgnoreCase))
            ?? groups.OrderByDescending(group => group.Count()).FirstOrDefault();
        var lifetime = chosen?.ToArray() ?? Array.Empty<LogMeterReading>();
        var plotted = Thin(lifetime, 900);
        if (plotted.Length == 0)
        {
            batteryHealthCard.SetContent(
                Text("LogBatteryHealthChartTitle", "Battery health"), NotReported + ".", null, string.Empty);
            return;
        }

        var first = lifetime[0].Timestamp;
        var points = plotted.Select(reading =>
            new HistoryChartPoint(
                (reading.Timestamp - first).TotalDays,
                reading.Value,
                reading.Timestamp)).ToArray();
        var unit = chosen?.Key ?? "%";
        var soh = string.Equals(unit, "%", StringComparison.OrdinalIgnoreCase);
        var caption = soh
            ? Text("LogBatteryHealthSoHCaption",
                "State of health calculated from the reported usable capacity against the reference pack size.")
            : Text("LogBatteryHealthCapacityCaption",
                "Reported usable battery capacity. No reference capacity is configured, so state of health is unavailable.");
        if (soh)
        {
            var latest = lifetime[^1];
            caption += " " + string.Format(CultureInfo.CurrentCulture,
                Text("LogBatteryHealthLatest", "Latest {0}."),
                latest.Value.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit);
            if (HistoryInsights.DegradationPercent(latest.Value) is { } degradation)
            {
                caption += " " + string.Format(CultureInfo.CurrentCulture,
                    Text("LogBatteryHealthDegradation", "Degradation {0}."),
                    degradation.ToString("0.#", CultureInfo.CurrentCulture) + " %");
            }

            var withOdometer = BatteryHealthOdometerPoints(lifetime);
            // A dense imported ledger can hold a reading per refresh. Theil-Sen is quadratic,
            // so fit an evenly spaced sample and keep the true latest odometer for the target.
            var trendPoints = Thin(withOdometer, 400);
            if (trendPoints.Length >= 3
                && HistoryInsights.BatteryHealthTrendSlope(trendPoints) is { } slope)
            {
                caption += " " + string.Format(CultureInfo.CurrentCulture,
                    Text("LogBatteryHealthTrend", "Trend {0} % / 10,000 {1}."),
                    (slope * PerDistanceFactor).ToString("+0.00;-0.00;0.00", CultureInfo.CurrentCulture),
                    format.DistanceUnit.Suffix());
                if (HistoryInsights.ProjectedStateOfHealth(
                        trendPoints, withOdometer[^1].OdometerKm + 10_000 * PerDistanceFactor) is { } projected)
                {
                    caption += " " + string.Format(CultureInfo.CurrentCulture,
                        Text("LogBatteryHealthProjection",
                            "Projected in +10,000 {0}: {1}."),
                        format.DistanceUnit.Suffix(),
                        projected.ToString("0.#", CultureInfo.CurrentCulture) + " %");
                }
            }

            caption += " " + string.Format(CultureInfo.CurrentCulture,
                Text("LogBatteryHealthEstimateCount", "{0} estimates recorded."), lifetime.Length);
        }

        var softwareBands = context.SoftwareChanges
            .Where(change => change.Date >= first && change.Date <= lifetime[^1].Timestamp)
            .Select(change => new HistoryChartBand(
                (change.Date - first).TotalDays,
                (change.Date - first).TotalDays + 0.05,
                Text("LogSoftwareMarker", "Software") + " " + change.Version))
            .ToArray();
        var spanDays = (lifetime[^1].Timestamp - first).TotalDays;
        var spec = new HistoryChartSpec(
            Text("LogBatteryHealthChartName", "Battery health trend"),
            caption,
            HistoryChartKind.Line,
            new HistoryChartSeries[]
            {
                new(Text(soh ? "LogBatteryHealthSeries" : "LogBatteryCapacitySeries",
                    soh ? "State of health" : "Usable capacity"), points, MaxGapX: 90)
            },
            softwareBands,
            days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
            value => value.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit,
            string.Join("\n", plotted.Select(reading =>
                When(reading.Timestamp) + " · "
                + reading.Value.ToString("0.#", CultureInfo.CurrentCulture)
                + " " + reading.Unit)),
            MaxGapX: 90,
            XAxisLabel: Text("LogChartAxisDate", "Date"),
            YAxisLabel: unit,
            YFloor: soh ? 0 : null,
            YCeiling: soh ? 100 : null);
        batteryHealthCard.SetContent(
            Text("LogBatteryHealthChartTitle", "Battery health"),
            caption,
            spec,
            spec.DataTableText);
    }

    private IReadOnlyList<BatteryLevelPoint> BatteryLevelPoints()
    {
        if (context.BatteryLevels.Count > 0)
        {
            return context.BatteryLevels
                .Where(point => currentRange.Contains(point.Timestamp))
                .OrderBy(point => point.Timestamp)
                .ToArray();
        }

        var points = new List<BatteryLevelPoint>();
        foreach (var item in context.Observations
            .Where(item => item.Kind == LogObservationKind.Battery
                && currentRange.Contains(item.Timestamp))
            .OrderBy(item => item.Timestamp))
        {
            if (HistoryObservationCharts.LeadingNumber(item.Value) is { } percent
                && percent is >= 0 and <= 100)
            {
                points.Add(new BatteryLevelPoint(
                    item.Timestamp, percent, BatteryCableState(item.Note)));
            }
        }

        return points;
    }

    /// <summary>
    /// The stored observation note is the cable state. Anything else is unknown, never parked.
    /// </summary>
    private static bool? BatteryCableState(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return null;
        }

        var trimmed = note.Trim();
        if (trimmed.StartsWith("Cable connected", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return trimmed.StartsWith("Cable disconnected", StringComparison.OrdinalIgnoreCase)
            ? false
            : null;
    }

    /// <summary>
    /// Matches health readings to a reported odometer close enough to be the same snapshot. A
    /// reading with no nearby odometer stays out of the trend instead of borrowing a distance.
    /// </summary>
    private IReadOnlyList<(double OdometerKm, double StateOfHealthPct)> BatteryHealthOdometerPoints(
        IReadOnlyList<LogMeterReading> readings)
    {
        var odometers = context.OdometerSamples
            .Where(sample => sample.OdometerKm is { } km && km > 0 && double.IsFinite(km))
            .OrderBy(sample => sample.Timestamp)
            .Select(sample => (sample.Timestamp, Km: sample.OdometerKm!.Value))
            .ToArray();
        if (odometers.Length == 0)
        {
            return [];
        }

        var points = new List<(double OdometerKm, double StateOfHealthPct)>();
        foreach (var reading in readings.Where(reading =>
            string.Equals(reading.Unit.Trim(), "%", StringComparison.OrdinalIgnoreCase)))
        {
            if (NearestOdometer(odometers, reading.Timestamp) is { } odometer)
            {
                points.Add((odometer, reading.Value));
            }
        }

        return points;
    }

    private static double? NearestOdometer(
        (DateTimeOffset Timestamp, double Km)[] samples, DateTimeOffset at)
    {
        var low = 0;
        var high = samples.Length - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (samples[middle].Timestamp < at)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        var best = (double?)null;
        var distance = TimeSpan.MaxValue;
        foreach (var index in new[] { low - 1, low })
        {
            if (index < 0 || index >= samples.Length)
            {
                continue;
            }

            var gap = (samples[index].Timestamp - at).Duration();
            if (gap < distance)
            {
                distance = gap;
                best = samples[index].Km;
            }
        }

        return distance <= TimeSpan.FromMinutes(15) ? best : null;
    }

    /// <summary>At most <paramref name="limit"/> evenly spaced rows, keeping the first and last.</summary>
    private static T[] Thin<T>(IReadOnlyList<T> items, int limit)
    {
        if (items.Count <= limit || limit < 2)
        {
            return items.ToArray();
        }

        var stride = (double)(items.Count - 1) / (limit - 1);
        return Enumerable.Range(0, limit)
            .Select(index => items[(int)Math.Round(index * stride)])
            .ToArray();
    }

    private void RefreshTyrePressureChart()
    {
        // Like the other period charts, only readings inside the selected range are drawn;
        // the leak check in the caption therefore covers this period, not the whole record.
        var readings = context.TyrePressureReadings
            .Where(reading => currentRange.Contains(reading.Timestamp))
            .OrderBy(reading => reading.Timestamp)
            .ToArray();
        var tyreSeries = HistoryInsights.TyreSeries(readings, format.Pressure);
        var points = tyreSeries.SelectMany(series => series.Points).ToArray();
        HistoryChartSpec? spec = null;
        var caption = Text("LogTyreChartCaption",
            "One line per wheel from the reported tyre-pressure readings. Gaps stay open.");
        var leak = HistoryInsights.SlowLeak(readings);
        if (leak is not null)
        {
            caption += " " + string.Format(CultureInfo.CurrentCulture,
                Text("LogTyreLeakWarning",
                    "Possible slow leak: {0}, {1} over {2:0} days. Check the tyre rather than treating this as a diagnosis."),
                HistoryInsights.TyrePositionLabel(leak.Position),
                format.FormatPressure(leak.DropKilopascals),
                leak.Span.TotalDays);
        }

        if (points.Length > 0)
        {
            var first = points.Min(point => point.Timestamp);
            var spanDays = (points.Max(point => point.Timestamp) - first).TotalDays;
            var series = tyreSeries.Select(seriesData => new HistoryChartSeries(
                HistoryInsights.TyrePositionLabel(seriesData.Position),
                seriesData.Points
                    .OrderBy(point => point.Timestamp)
                    .Select(point => new HistoryChartPoint(
                        (point.Timestamp - first).TotalDays,
                        point.Value,
                        point.Timestamp))
                    .ToArray(),
                Dashed: seriesData.Position is TyrePosition.RearLeft or TyrePosition.RearRight))
                .ToArray();
            spec = new HistoryChartSpec(
                Text("LogTyreChartName", "Tyre pressure trend"),
                caption,
                HistoryChartKind.Line,
                series,
                Array.Empty<HistoryChartBand>(),
                days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
                value => format.FormatPressureFromDisplay(value),
                string.Join("\n", points.Select(point =>
                    When(point.Timestamp) + " · " + point.Series + " · "
                    + format.FormatPressureFromDisplay(point.Value))),
                MaxGapX: 14,
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: format.PressureSuffix);
        }

        tyrePressureCard.SetContent(
            Text("LogTyreHeading", "Tyre pressure"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshAirQualityChart()
    {
        var readings = context.AirQualityReadings
            .Where(reading => currentRange.Contains(reading.Timestamp))
            .OrderBy(reading => reading.Timestamp)
            .ToArray();
        var filterNote = HistoryInsights.FilterLifeEstimate(readings) is { } filter
            ? " " + string.Format(CultureInfo.CurrentCulture,
                Text("LogFilterLifeEstimate",
                    "Cabin filter: about {0:0} days left at {1:0.0#} %/day."),
                filter.DaysRemaining, filter.PercentPerDay)
            : string.Empty;

        var aqiPoints = HistoryInsights.AirQualitySeries(
            readings, AirQualityMetric.AirQualityIndex);
        HistoryChartSpec? aqiSpec = null;
        if (aqiPoints.Count > 0)
        {
            var first = aqiPoints[0].Timestamp;
            var last = aqiPoints[^1].Timestamp;
            var spanDays = (last - first).TotalDays;
            var moderate = HistoryInsights.ModerateAqiThreshold;
            var caption = string.Format(CultureInfo.CurrentCulture,
                Text("LogAirQualityThreshold",
                    "The dashed moderate line is {0} AQI."),
                moderate.ToString("0", CultureInfo.CurrentCulture)) + filterNote;
            aqiSpec = new HistoryChartSpec(
                Text("LogAirQualityChartName", "Air quality trend"),
                caption,
                HistoryChartKind.Line,
                new HistoryChartSeries[]
                {
                    new(HistoryInsights.AirQualityMetricLabel(AirQualityMetric.AirQualityIndex),
                        aqiPoints
                            .OrderBy(point => point.Timestamp)
                            .Select(point => new HistoryChartPoint(
                                (point.Timestamp - first).TotalDays, point.Value, point.Timestamp))
                            .ToArray(), MaxGapX: 14),
                    new(Text("LogAirQualityThresholdSeries", "Moderate"),
                        new[]
                        {
                            new HistoryChartPoint(0, moderate),
                            new HistoryChartPoint((last - first).TotalDays, moderate)
                        },
                        Dashed: true, MarkerShape: HistoryChartMarkerShape.None)
                },
                Array.Empty<HistoryChartBand>(),
                days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
                value => value.ToString("0.#", CultureInfo.CurrentCulture),
                string.Join("\n", aqiPoints.Select(point =>
                    When(point.Timestamp) + AppStrings.Get("Parity.Aqi", " · AQI ")
                    + point.Value.ToString("0.#", CultureInfo.CurrentCulture))),
                MaxGapX: 14,
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: Text("LogAirQualityAqi", "Air quality index"));
        }

        var pm25 = HistoryInsights.AirQualitySeries(
            readings, AirQualityMetric.ParticulateMatter25);
        var pm10 = HistoryInsights.AirQualitySeries(
            readings, AirQualityMetric.ParticulateMatter10);
        HistoryChartSpec? particulateSpec = null;
        if (pm25.Count > 0 || pm10.Count > 0)
        {
            var first = pm25.Concat(pm10).Min(point => point.Timestamp);
            var last = pm25.Concat(pm10).Max(point => point.Timestamp);
            var spanDays = (last - first).TotalDays;
            var series = new List<HistoryChartSeries>();
            if (pm25.Count > 0)
            {
                series.Add(new HistoryChartSeries(
                    HistoryInsights.AirQualityMetricLabel(AirQualityMetric.ParticulateMatter25),
                    pm25.Select(point => new HistoryChartPoint(
                        (point.Timestamp - first).TotalDays, point.Value, point.Timestamp))
                        .ToArray(), MaxGapX: 14));
            }

            if (pm10.Count > 0)
            {
                series.Add(new HistoryChartSeries(
                    HistoryInsights.AirQualityMetricLabel(AirQualityMetric.ParticulateMatter10),
                    pm10.Select(point => new HistoryChartPoint(
                        (point.Timestamp - first).TotalDays, point.Value, point.Timestamp))
                        .ToArray(), Dashed: true, MaxGapX: 14));
            }

            particulateSpec = new HistoryChartSpec(
                Text("LogAirQualityParticulateChartName", "Cabin particulates"),
                Text("LogAirQualityParticulateCaption",
                    "PM2.5 and PM10 are plotted together because both use the same scale.")
                    + filterNote,
                HistoryChartKind.Line,
                series,
                Array.Empty<HistoryChartBand>(),
                days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
                value => value.ToString("0.#", CultureInfo.CurrentCulture) + " µg/m³",
                string.Join("\n", series.SelectMany(entry => entry.Points.Select(point =>
                    When(point.Timestamp!.Value) + " · " + entry.Title + " · "
                    + point.Y.ToString("0.#", CultureInfo.CurrentCulture) + " µg/m³"))),
                MaxGapX: 14,
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: Text("LogAirQualityParticulates", "µg/m³"));
        }

        airQualityCard.SetContent(
            Text("LogAirQualityHeading", "Air quality"),
            aqiSpec is null ? NotReported + "." : aqiSpec.Description,
            aqiSpec,
            aqiSpec?.DataTableText ?? string.Empty);
        airQualityCard.Visibility = aqiSpec is null ? Visibility.Collapsed : Visibility.Visible;
        airQualityParticulateCard.SetContent(
            Text("LogAirQualityParticulateHeading", "Particulates"),
            particulateSpec is null ? NotReported + "." : particulateSpec.Description,
            particulateSpec,
            particulateSpec?.DataTableText ?? string.Empty);
        airQualityParticulateCard.Visibility = particulateSpec is null
            ? Visibility.Collapsed
            : Visibility.Visible;
        AirQualityChartCard.Visibility = aqiSpec is null && particulateSpec is null
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void RefreshCabinTemperatureChart()
    {
        var points = HistoryObservationCharts.LeadingNumberSeries(
            ObservationChartRows(LogObservationKind.CabinTemperature));
        HistoryChartSpec? spec = null;
        if (points.Count > 0)
        {
            var first = points.Min(point => point.Timestamp);
            var spanDays = (points.Max(point => point.Timestamp) - first).TotalDays;
            var series = points
                .GroupBy(point => point.Series, StringComparer.Ordinal)
                .OrderBy(seriesGroup => seriesGroup.Key, StringComparer.Ordinal)
                .Select(seriesGroup => new HistoryChartSeries(
                    seriesGroup.Key,
                    seriesGroup
                        .OrderBy(point => point.Timestamp)
                        .Select(point => new HistoryChartPoint(
                            (point.Timestamp - first).TotalDays,
                            format.TemperatureUnit.ToDisplay(point.Value),
                            point.Timestamp))
                        .ToArray()))
                .ToArray();
            spec = new HistoryChartSpec(
                Text("LogCabinTemperatureChartName", "Cabin temperature trend"),
                Text("LogCabinTemperatureChartCaption",
                    "Reported cabin temperature readings. The requested temperature stays in the observation rows."),
                HistoryChartKind.Line,
                series,
                Array.Empty<HistoryChartBand>(),
                days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
                value => format.FormatTemperatureFromDisplay(value),
                string.Join("\n", points.Select(point =>
                    When(point.Timestamp) + " · " + point.Series + " · "
                    + format.FormatTemperature(point.Value))),
                MaxGapX: 14,
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: Text("LogChartAxisTemperature", "Temperature"));
        }

        cabinTemperatureCard.SetContent(
            Text("LogCabinTemperatureHeading", "Cabin temperature"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshFuelHistoryChart()
    {
        var fills = context.FuelFills
            .Where(fill => currentRange.Contains(fill.Date))
            .OrderBy(fill => fill.Date)
            .ToArray();
        var economy = HistoryInsights.FuelEconomyBetweenFills(fills);
        HistoryChartSpec? spec = null;
        if (economy.Count > 0)
        {
            var first = economy[0].Date;
            var spanDays = (economy[^1].Date - first).TotalDays;
            var points = economy
                .Select(point => new HistoryChartPoint(
                    (point.Date - first).TotalDays,
                    format.FuelEconomy.Convert(point.LitersPer100Km).Value,
                    point.Date))
                .ToArray();
            spec = new HistoryChartSpec(
                Text("LogFuelHistoryChartName", "Fuel economy trend"),
                Text("LogFuelChartCaption",
                    "Measured fuel economy between consecutive fill-ups. A fill without a usable predecessor is not plotted."),
                HistoryChartKind.Line,
                new HistoryChartSeries[]
                {
                    new(Text("LogFuelEconomySeries", "Fuel economy"), points, MaxGapX: 45)
                },
                Array.Empty<HistoryChartBand>(),
                days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
                value => value.ToString("0.0", CultureInfo.CurrentCulture) + " " + format.FuelEconomy.Suffix(),
                string.Join("\n", economy.Select(point =>
                    When(point.Date) + " · " + format.FormatFuelEconomy(point.LitersPer100Km)
                    + " · " + format.FormatFuelPrice(point.PricePerLiter))),
                MaxGapX: 45,
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: format.FuelEconomy.Suffix());
        }
        else if (fills.Length > 0)
        {
            var first = fills[0].Date;
            var spanDays = (fills[^1].Date - first).TotalDays;
            var points = fills
                .Select(fill => new HistoryChartPoint(
                    (fill.Date - first).TotalDays,
                    fill.Liters / format.FuelVolume.LitersPerUnit(),
                    fill.Date))
                .ToArray();
            spec = new HistoryChartSpec(
                Text("LogFuelHistoryChartName", "Fuel fill history"),
                Text("LogFuelChartVolumeCaption",
                    "Fuel volume for each logged fill-up. Fuel economy needs two fills to compare."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(Text("LogFuelVolumeSeries", "Fuel added"), points)
                },
                Array.Empty<HistoryChartBand>(),
                days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),
                value => value.ToString("0.0", CultureInfo.CurrentCulture) + " " + format.FuelVolume.Suffix(),
                string.Join("\n", fills.Select(fill =>
                    When(fill.Date) + " · " + format.FormatFuelVolume(fill.Liters)
                    + " · " + format.FormatFuelPrice(fill.PricePerLiter))),
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: Text("LogChartAxisFuel", "Fuel"));
        }

        fuelHistoryCard.SetContent(
            Text("LogFuelHeading", "Fuel fill-ups"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private IReadOnlyList<ObservationChartRow> ObservationChartRows(LogObservationKind kind) =>
        context.Observations
            .Where(item => item.Kind == kind && currentRange.Contains(item.Timestamp))
            .OrderBy(item => item.Timestamp)
            .Select(item => new ObservationChartRow(item.Timestamp, item.Title, item.Value))
            .ToArray();
}
