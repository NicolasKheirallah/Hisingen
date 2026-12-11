using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

public sealed partial class LogPage
{
    private StackPanel? summaryCardsHost;

    /// <summary>Multiplier from a per-kilometre figure to the reader's distance unit.</summary>
    private double PerDistanceFactor =>
        format.DistanceUnit == DistanceUnit.Miles ? VolvoTelemetry.KilometersPerMile : 1d;

    private string CostPer100KmLabel => string.Format(CultureInfo.CurrentCulture,
        Text("LogCostPer100Km", "Cost per 100 {0}"), format.DistanceUnit.Suffix());

    /// <summary>
    /// Builds the compact summary cards the overview owns. Each card is present only when its
    /// composed history section is enabled and the stored data proves at least one row; the card
    /// order follows the reader's saved Log composition.
    /// </summary>
    private void RefreshSummaryCards()
    {
        if (SummaryPanel.Visibility != Visibility.Visible)
        {
            SummaryCards.Visibility = Visibility.Collapsed;
            return;
        }

        var cards = new Dictionary<TabItemId, LogSummaryCard>();
        void Add(TabItemId id, LogSummaryCard? card)
        {
            if (card is not null && card.RowCount > 0 && Composed(id))
            {
                cards[id] = card;
            }
        }

        // The group chooses which cards belong under its lists through the same section
        // mapping the charts use: All contains every section, and each named group contains
        // only its own. (Emissions belongs to Energy & Fuel, not Driving.)
        Add(TabItemId.HistoryOverview, LifetimeCard());
        Add(TabItemId.HistoryChargingHistory,
            LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryChargingHistory) ? ChargingSummaryCard() : null);
        Add(TabItemId.HistoryMonth,
            LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryMonth) ? MonthComparisonCard() : null);
        Add(TabItemId.HistoryDrivingPatterns,
            LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryDrivingPatterns) ? DrivingCard() : null);
        Add(TabItemId.HistoryEmissions,
            LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryEmissions) ? EmissionsCard() : null);
        // Consumption and efficiency are two names for the same card in the shipped composition.
        // Register it once under whichever of the two ids the reader kept enabled.
        if (LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryEfficiency))
        {
            var consumptionId = Composed(TabItemId.HistoryEfficiency)
                ? TabItemId.HistoryEfficiency
                : TabItemId.HistoryConsumption;
            Add(consumptionId, ConsumptionCard());
        }
        Add(TabItemId.HistoryTyrePressure,
            LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryTyrePressure) ? TyreLeakCard() : null);
        Add(TabItemId.HistoryAirQuality,
            LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryAirQuality) ? AirQualityCard() : null);
        Add(TabItemId.HistoryBatteryHealth,
            LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryBatteryHealth) ? BatteryHealthSummaryCard() : null);

        summaryCardsHost ??= new StackPanel { Spacing = 24 };
        summaryCardsHost.Children.Clear();
        // The reader's saved order on the Log tab, not the shipped order.
        foreach (var id in LogCompositionPlan.InCompositionOrder(composition, cards.Keys))
        {
            summaryCardsHost.Children.Add(cards[id]);
        }

        AttachOnce(SummaryCards, summaryCardsHost);
        SummaryCards.Visibility = summaryCardsHost.Children.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private LogSummaryCard? ChargingSummaryCard()
    {
        if (rangeSessions.Count == 0)
        {
            return null;
        }

        var card = new LogSummaryCard(
            Text("LogChargingSummaryHeading", "Charging summary"),
            Text("LogChargingSummaryCaption",
                "Sessions from the selected period. A peak percentile is a distribution figure, not a guaranteed charger rate."));
        if (HistoryInsights.SessionsPerWeek(rangeSessions) is { } perWeek)
        {
            card.AddRow(Text("LogSessionsPerWeek", "Sessions per week"),
                perWeek.ToString("0.0", CultureInfo.CurrentCulture));
        }

        var peaks = rangeSessions
            .Select(session => session.PeakPowerKw
                ?? context.SessionDetails.FirstOrDefault(detail => detail.SessionId == session.Id)?.PeakPowerKw)
            .Where(peak => peak is > 0)
            .Select(peak => peak!.Value)
            .ToArray();
        if (peaks.Length > 0)
        {
            if (HistoryInsights.Percentile(peaks, 90) is { } p90)
            {
                card.AddRow(Text("LogPeakP90", "Peak power, p90"), Power(p90));
            }

            card.AddRow(Text("LogPeakAverage", "Average peak power"), Power(peaks.Average()));
        }

        if (HistoryInsights.DominantChargingTime(rangeSessions, format.HomeZone) is { } dominant)
        {
            card.AddRow(Text("LogDominantChargingTime", "Most common start"),
                TimeOfDayLabel(dominant));
        }

        var homeEnergy = rangeSessions
            .Where(session => session.Place == ChargingSessionPlace.Home)
            .Sum(session => HistoryInsights.SessionEnergy(session).Kwh);
        var allEnergy = rangeSessions.Sum(session => HistoryInsights.SessionEnergy(session).Kwh);
        if (allEnergy > 0)
        {
            card.AddRow(Text("LogHouseLoadShare", "Home charging share"),
                (homeEnergy / allEnergy * 100).ToString("0", CultureInfo.CurrentCulture) + " %",
                format.FormatEnergy(homeEnergy) + " / " + format.FormatEnergy(allEnergy));
        }

        if (HistoryInsights.HomePublicCostSplit(
                rangeSessions, ratePolicy, fallbackPricePerKwh, costCurrency) is { TotalSessionCount: > 0 } split)
        {
            var splitFormat = string.IsNullOrWhiteSpace(split.Currency)
                ? format
                : format with { CurrencySymbol = split.Currency };
            card.AddRow(Text("LogHomePublicEnergy", "Home · Public"),
                format.FormatEnergy(split.Home.EnergyKwh) + " · " + format.FormatEnergy(split.PublicCharging.EnergyKwh),
                splitFormat.FormatCurrency(split.Home.Amount + split.PublicCharging.Amount));
        }

        if (HistoryInsights.SpotSavingsForSessions(rangeSessions, fallbackPricePerKwh) is { } savings)
        {
            card.AddRow(Text("LogSpotSavings", "Spot-price saving"),
                Money(savings.Saved, costCurrency),
                savings.Percent is { } percent
                    ? percent.ToString("0", CultureInfo.CurrentCulture) + " %"
                    : null);
        }

        var monthly = HistoryInsights.MonthlyChargingEnergyByMonth(
            rangeSessions, ratePolicy, fallbackPricePerKwh, costCurrency, format.HomeZone);
        if (monthly.Count > 0)
        {
            var latest = monthly[^1];
            var currentMonth = HistoryInsights.MonthBucket(filterNow, format.HomeZone);
            var partial = latest.Month == currentMonth;
            card.AddRow(Text(partial ? "LogCurrentMonthEnergy" : "LogLatestMonthEnergy",
                    partial ? "This month's energy" : "Latest month's energy"),
                format.FormatEnergy(latest.EnergyKwh),
                latest.Cost is { } cost ? Money(cost, latest.Currency ?? costCurrency) : null);
            if (partial)
            {
                card.SetNote(Text("LogPartialMonthCue",
                    "The current month is still in progress; its total is not comparable with a completed month until the month ends."));
            }
        }

        return card;
    }

    private LogSummaryCard? MonthComparisonCard()
    {
        var month = HistoryInsights.MonthToDateWindows(filterNow, format.HomeZone);
        var monthCurrent = TotalsInWindow(month.Current);
        var monthPrevious = TotalsInWindow(month.Previous);
        var year = HistoryInsights.YearToDateWindows(filterNow, format.HomeZone);
        var yearCurrent = TotalsInWindow(year.Current);
        var yearPrevious = TotalsInWindow(year.Previous);
        if (monthCurrent.EnergyKwh <= 0 && monthCurrent.DistanceKm <= 0
            && yearCurrent.EnergyKwh <= 0 && yearCurrent.DistanceKm <= 0)
        {
            return null;
        }

        var card = new LogSummaryCard(
            Text("LogMonthComparisonHeading", "Month and year comparison"),
            Text("LogMonthComparisonCaption",
                "Each comparison uses the same elapsed slice, not a partial month against a whole one."));
        if (monthCurrent.EnergyKwh > 0)
        {
            card.AddRow(Text("LogThisMonthEnergy", "This month so far"), format.FormatEnergy(monthCurrent.EnergyKwh));
            if (monthPrevious.EnergyKwh > 0 || monthPrevious.DistanceKm > 0)
            {
                card.AddRow(Text("LogPreviousMonthSlice", "Same slice last month"),
                    format.FormatEnergy(monthPrevious.EnergyKwh),
                    Delta(monthCurrent.EnergyKwh, monthPrevious.EnergyKwh));
            }

            if (HistoryInsights.MonthEndProjection(monthCurrent.EnergyKwh, filterNow, format.HomeZone) is { } projected)
            {
                card.AddRow(Text("LogMonthEndProjection", "Projected month end"),
                    format.FormatEnergy(projected));
            }
        }

        if (yearCurrent.EnergyKwh > 0)
        {
            card.AddRow(Text("LogYearToDateEnergy", "Year to date"), format.FormatEnergy(yearCurrent.EnergyKwh));
            if (yearPrevious.EnergyKwh > 0)
            {
                card.AddRow(Text("LogPreviousYearSlice", "Same slice last year"),
                    format.FormatEnergy(yearPrevious.EnergyKwh),
                    Delta(yearCurrent.EnergyKwh, yearPrevious.EnergyKwh));
            }
        }

        if (monthCurrent.Cost is { } monthCost)
        {
            card.AddRow(Text("LogThisMonthCost", "This month's cost"), Money(monthCost, monthCurrent.Currency));
            if (HistoryInsights.MonthEndProjection(monthCost, filterNow, format.HomeZone) is { } projected)
            {
                card.AddRow(Text("LogMonthEndCostProjection", "Projected cost"),
                    Money(projected, monthCurrent.Currency));
            }
        }

        return card;
    }

    private LogSummaryCard? DrivingCard()
    {
        if (rangeTrips.Count == 0)
        {
            return null;
        }

        var card = new LogSummaryCard(
            Text("LogDrivingInsightsHeading", "Driving insights"),
            Text("LogDrivingInsightsCaption",
                "Distance comes from inferred trips, never from an odometer delta. Hidden trips are excluded."));
        card.AddRow(Text("LogTripsDistance", "Distance"), format.FormatDistance(rangeTrips.Sum(trip => trip.DistanceKm)));
        card.AddRow(Text("LogTripsCount", "Trips"), rangeTrips.Count.ToString(CultureInfo.CurrentCulture));
        var split = HistoryInsights.WeekdayWeekendDistance(rangeTrips, format.HomeZone);
        if (split.WeekdayDayCount > 0 || split.WeekendDayCount > 0)
        {
            card.AddRow(Text("LogWeekdayDistance", "Weekday average"),
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryPerDay", "{0} / day"),
                    format.FormatDistance(split.WeekdayKmPerDay)),
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryTrips", "{0} trips"),
                    split.WeekdayTripCount.ToString(CultureInfo.CurrentCulture)));
            card.AddRow(Text("LogWeekendDistance", "Weekend average"),
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryPerDay", "{0} / day"),
                    format.FormatDistance(split.WeekendKmPerDay)),
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryTrips", "{0} trips"),
                    split.WeekendTripCount.ToString(CultureInfo.CurrentCulture)));
        }

        var busiest = HistoryInsights.TripsByHourOfDay(rangeTrips, format.HomeZone)
            .OrderByDescending(bucket => bucket.TripCount)
            .ThenBy(bucket => bucket.Hour)
            .FirstOrDefault();
        if (busiest is { TripCount: > 0 })
        {
            card.AddRow(Text("LogBusiestHour", "Busiest departure hour"),
                busiest.Hour.ToString("00", CultureInfo.InvariantCulture) + ":00",
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryTrips", "{0} trips"),
                    busiest.TripCount.ToString(CultureInfo.CurrentCulture)));
        }

        if (HistoryInsights.LongestTrip(rangeTrips) is { } longest)
        {
            card.AddRow(Text("LogLongestTrip", "Longest trip"),
                format.FormatDistance(longest.DistanceKm),
                HistoryInsights.AverageSpeedKmh(longest) is { } speed ? format.FormatSpeed(speed) : null);
        }

        var bestDay = HistoryInsights.DailyDistance(rangeTrips, format.HomeZone)
            .OrderByDescending(day => day.DistanceKm)
            .FirstOrDefault();
        if (bestDay is not null)
        {
            card.AddRow(Text("LogBestDay", "Best day"),
                format.FormatDistance(bestDay.DistanceKm),
                bestDay.Start.ToString("d MMM", CultureInfo.CurrentCulture));
        }

        if (HistoryInsights.TemperatureConsumptionCorrelation(rangeTrips) is { } correlation)
        {
            card.AddRow(Text("LogTemperatureCorrelation", "Temperature and consumption"),
                correlation.ToString("+0.00;-0.00;0.00", CultureInfo.CurrentCulture),
                Text("LogCorrelationHint", "Negative means colder trips use more"));
        }

        if (HistoryInsights.TemperatureConsumptionSlope(rangeTrips) is { } slope)
        {
            card.AddRow(Text("LogColdPenalty", "Cold-weather effect"),
                string.Format(CultureInfo.CurrentCulture,
                    Text("LogSummaryColdPenalty", "{0} % / {1} colder"),
                    slope.PercentPer10DegreesColder.ToString("0.0", CultureInfo.CurrentCulture),
                    format.FormatTemperatureDelta(10)),
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryTrips", "{0} trips"),
                    slope.ObservationCount.ToString(CultureInfo.CurrentCulture)));
        }

        return card;
    }

    private LogSummaryCard? EmissionsCard()
    {
        if (!HistoryInsights.CanCompareEmissions(context.Powertrain) || rangeTrips.Count == 0)
        {
            return null;
        }

        var consumption = trendMemo.DrivingKwhPer100Km(rangeTrips);
        var grid = (Application.Current as App)?.ComposedPreferences?
            .Get(SettingsPreferences.GridCarbon) ?? 0;
        if (consumption is not { } perHundred
            || HistoryInsights.EmissionsComparison(
                rangeTrips.Sum(trip => trip.DistanceKm), perHundred, grid) is not { } comparison)
        {
            return null;
        }

        var card = new LogSummaryCard(
            Text("LogEmissionsHeading", "Emissions vs Petrol"),
            string.Format(CultureInfo.CurrentCulture,
                Text("LogEmissionsAssumptions",
                    "Indicative only: assumes {0} g CO₂/kWh grid intensity and a {1} g CO₂/km petrol car, well-to-wheel. Set the grid figure in Settings → General → Grid Carbon Intensity."),
                grid.ToString("0", CultureInfo.CurrentCulture),
                HistoryInsights.PetrolCarGramsCO2PerKm.ToString("0", CultureInfo.CurrentCulture)));
        card.AddRow(Text("LogEmissionsElectric", "Electric driving"),
            comparison.ElectricKgCO2.ToString("0.0", CultureInfo.CurrentCulture) + " kg CO₂");
        card.AddRow(Text("LogEmissionsPetrol", "Comparable petrol car"),
            comparison.PetrolKgCO2.ToString("0.0", CultureInfo.CurrentCulture) + " kg CO₂");
        card.AddRow(Text("LogEmissionsAvoided", "Avoided"),
            comparison.AvoidedKgCO2.ToString("0.0", CultureInfo.CurrentCulture) + " kg CO₂");
        return card;
    }

    private LogSummaryCard? LifetimeCard()
    {
        var card = new LogSummaryCard(
            Text("LogLifetimeHeading", "Lifetime and data quality"),
            Text("LogLifetimeCaption",
                "Lifetime figures use all stored history; the period above does not narrow them."));
        if (HistoryInsights.ParkedDrain(
                context.BatteryLevels,
                trips.Where(trip => !hiddenTripIds.Contains(trip.Id)),
                zone: format.HomeZone) is { } drain)
        {
            if (drain.PercentPerDay is { } perDay)
            {
                card.AddRow(Text("LogParkedDrain", "Parked drain"),
                    string.Format(CultureInfo.CurrentCulture,
                        Text("LogSummaryPercentPerDay", "{0} % / day"),
                        perDay.ToString("0.0", CultureInfo.CurrentCulture)),
                    string.Format(CultureInfo.CurrentCulture,
                        Text("LogSummaryHoursObserved", "{0} h observed"),
                        drain.ObservedHours.ToString("0.#", CultureInfo.CurrentCulture)));
            }
        }

        var odometer = trendMemo.OdometerTrend(context.OdometerSamples);
        if (HistoryInsights.LifetimeCostPerKm(
                sessions, ratePolicy, fallbackPricePerKwh, costCurrency, odometer,
                context.FuelFills.Sum(fill => fill.Liters * fill.PricePerLiter)) is { } perKm)
        {
            card.AddRow(string.Format(CultureInfo.CurrentCulture,
                    Text("LogLifetimeCostKm", "Lifetime cost per {0}"), format.DistanceUnit.Suffix()),
                Money(perKm * PerDistanceFactor, costCurrency));
        }

        if (HistoryInsights.CostPer100KmFromSessions(
                sessions, ratePolicy, fallbackPricePerKwh, costCurrency, rangeTrips) is { } perHundred)
        {
            card.AddRow(CostPer100KmLabel, Money(perHundred * PerDistanceFactor, costCurrency));
        }

        var seasonal = trendMemo.SeasonalEfficiency(samples);
        if (seasonal.ColdAverage is not null || seasonal.MildAverage is not null || seasonal.WarmAverage is not null)
        {
            card.AddRow(Text("LogSeasonalEfficiency", "Consumption by season"),
                string.Join(" · ", new[]
                {
                    seasonal.ColdAverage is { } cold
                        ? "<" + format.FormatTemperature(5, 0) + " " + format.FormatConsumption(cold) : null,
                    seasonal.MildAverage is { } mild
                        ? format.FormatTemperatureRange(5, 15) + " " + format.FormatConsumption(mild) : null,
                    seasonal.WarmAverage is { } warm
                        ? ">" + format.FormatTemperature(15, 0) + " " + format.FormatConsumption(warm) : null
                }.Where(part => part is not null)));
        }

        var energySplit = HistoryInsights.MonthlyEnergySplit(
            context.EnergyBreakdowns
                .OrderBy(sample => sample.Timestamp)
                .Select(sample => (sample.Timestamp, sample.Driving, sample.Climate,
                    sample.Battery, sample.Other)),
            format.HomeZone);
        if (energySplit.Count > 0)
        {
            var latestEnergy = energySplit[^1];
            card.AddRow(Text("LogMonthlyEnergySplit", "Energy use by month"),
                latestEnergy.Month.ToString("MMM yyyy", CultureInfo.CurrentCulture),
                string.Format(CultureInfo.CurrentCulture,
                    Text("LogSummaryEnergySplit", "{0} driving · {1} climate · {2} battery · {3} other"),
                    format.FormatEnergy(latestEnergy.Driving),
                    format.FormatEnergy(latestEnergy.Climate),
                    format.FormatEnergy(latestEnergy.Battery),
                    format.FormatEnergy(latestEnergy.Other)));
        }

        var normalised = HistoryInsights.MonthlyNormalisedConsumption(
            trips.Where(trip => !hiddenTripIds.Contains(trip.Id)),
            zone: format.HomeZone);
        if (normalised.Count > 0)
        {
            var latest = normalised[^1];
            card.AddRow(Text("LogNormalisedConsumption", "Normalised consumption"),
                format.FormatConsumption(latest.Normalised),
                latest.Month.ToString("MMM yyyy", CultureInfo.CurrentCulture));
        }

        if (context.Coverage is { ExpectedDays: > 0 } coverage)
        {
            card.AddRow(Text("LogRecordingCoverage", "Recording coverage"),
                string.Format(CultureInfo.CurrentCulture,
                    Text("LogSummaryCoverage", "{0} / {1} days"),
                    coverage.SampledDays, coverage.ExpectedDays),
                coverage.ConfidenceNote);
        }

        var coverageHours = HistoryInsights.RecordingCoverage(
            context.OdometerSamples.Select(sample => sample.Timestamp)
                .Concat(context.BatteryLevels.Select(level => level.Timestamp))
                .Concat(context.Observations
                    .Where(item => item.Kind is LogObservationKind.Health or LogObservationKind.Battery)
                    .Select(item => item.Timestamp)),
            format.HomeZone);
        if (coverageHours.Count > 0)
        {
            card.AddRow(Text("LogRecordingCoverageHours", "Recorded hours"),
                string.Format(CultureInfo.CurrentCulture,
                    Text("LogSummaryHoursPerDay", "{0} h / day"),
                    coverageHours.Average(day => day.Hours).ToString("0.0", CultureInfo.CurrentCulture)),
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryDays", "{0} days"),
                    coverageHours.Count.ToString(CultureInfo.CurrentCulture)));
        }

        if (context.SoftwareChanges.Count > 0)
        {
            card.AddRow(Text("LogSoftwareMarkers", "Software updates"),
                context.SoftwareChanges.Count.ToString(CultureInfo.CurrentCulture),
                When(context.SoftwareChanges[0].Date) + " · " + context.SoftwareChanges[0].Version);
        }

        if (context.Warranty is { } warranty
            && context.OdometerKm is { } warrantyOdometer
            && HistoryInsights.BatteryWarrantyOutlook(
                warrantyOdometer,
                warranty.BatteryLimitKm,
                warranty.BatteryValidUntil,
                HistoryInsights.AverageKmPerDay(odometer),
                filterNow) is { } outlook)
        {
            card.AddRow(Text("LogBatteryWarranty", "Battery warranty distance"),
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryLeft", "{0} left"),
                    format.FormatDistance(outlook.KilometresLeft)),
                outlook.ReachesLimitOn is { } reaches ? When(reaches) : null);
        }

        if (context.Service is { } service
            && HistoryInsights.ProjectService(
                context.OdometerKm,
                service.DistanceToServiceKm,
                service.DaysToService,
                odometer,
                filterNow) is { } projection)
        {
            card.AddRow(Text("LogServiceProjection", "Next service"),
                projection.ProjectedDate is { } due ? When(due) : null,
                projection.ProjectedOdometerKm is { } projectedKm
                    ? format.FormatDistance(projectedKm)
                    : null);
        }

        return card;
    }

    private LogSummaryCard? ConsumptionCard()
    {
        var electric = trendMemo.CombustionTrend(samples);
        var trendPoints = electric.Count > 0 ? electric : trend;
        if (trendPoints.Count == 0)
        {
            return null;
        }

        var isCombustion = electric.Count > 0;
        var card = new LogSummaryCard(
            Text(isCombustion ? "LogFuelEconomySummaryHeading" : "LogConsumptionSummaryHeading",
                isCombustion ? "Fuel economy" : "Consumption trend"),
            Text("LogConsumptionSummaryCaption",
                "Averages and medians use the reported readings; the smoothed line uses eight points."));
        if (HistoryInsights.AverageEfficiency(trendPoints) is { } average)
        {
            card.AddRow(Text("LogConsumptionAverage", "Average"),
                isCombustion ? format.FormatFuelEconomy(average) : format.FormatConsumption(average));
        }

        if (HistoryInsights.MedianEfficiency(trendPoints) is { } median)
        {
            card.AddRow(Text("LogConsumptionMedian", "Median"),
                isCombustion ? format.FormatFuelEconomy(median) : format.FormatConsumption(median));
        }

        if (trendMemo.DrivingKwhPer100Km(rangeTrips) is { } driving)
        {
            card.AddRow(Text("LogDrivingConsumption", "Driving consumption"), format.FormatConsumption(driving));
            if (referenceCapacityKwh is { } usable
                && HistoryInsights.RangeFromConsumption(usable, driving) is { } range)
            {
                card.AddRow(Text("LogRangeFromConsumption", "Range from recorded consumption"),
                    format.FormatDistance(range, 0));
            }
        }

        if (!isCombustion && HistoryInsights.CostPer100KmFromSessions(
                rangeSessions, ratePolicy, fallbackPricePerKwh, costCurrency, rangeTrips) is { } cost)
        {
            card.AddRow(CostPer100KmLabel, Money(cost * PerDistanceFactor, costCurrency));
        }

        return card;
    }

    private LogSummaryCard? TyreLeakCard()
    {
        var leak = HistoryInsights.SlowLeak(context.TyrePressureReadings);
        if (leak is null)
        {
            return null;
        }

        var card = new LogSummaryCard(
            Text("LogTyreLeakHeading", "Tyre pressure check"),
            Text("LogTyreLeakCaption",
                "A pattern to check, not a diagnosis. The other three tyres must stay steady across the same window."));
        card.AddRow(
            Text("LogTyreLeakPosition", "Possible slow leak"),
            HistoryInsights.TyrePositionLabel(leak.Position),
            string.Format(CultureInfo.CurrentCulture,
                Text("LogSummaryPressureOverDays", "{0} over {1} days"),
                format.FormatPressure(leak.DropKilopascals),
                leak.Span.TotalDays.ToString("0", CultureInfo.CurrentCulture)));
        return card;
    }

    private LogSummaryCard? AirQualityCard()
    {
        var readings = context.AirQualityReadings;
        if (readings.Count == 0)
        {
            return null;
        }

        var card = new LogSummaryCard(
            Text("LogAirQualitySummaryHeading", "Cabin air quality"),
            Text("LogAirQualitySummaryCaption",
                "Structured readings only; no display text is parsed back into numbers."));
        var latest = readings.OrderBy(reading => reading.Timestamp).Last();
        if (latest.AirQualityIndex is { } aqi)
        {
            var elevated = aqi > HistoryInsights.ModerateAqiThreshold;
            card.AddRow(Text("LogAirQualityAqi", "Air quality index"),
                aqi.ToString("0", CultureInfo.CurrentCulture),
                elevated ? Text("LogAirQualityElevated", "Above the moderate threshold") : null);
        }

        if (latest.ParticulateMatter25 is { } pm25)
        {
            card.AddRow("PM2.5", pm25.ToString("0.#", CultureInfo.CurrentCulture));
        }

        if (latest.ParticulateMatter10 is { } pm10)
        {
            card.AddRow("PM10", pm10.ToString("0.#", CultureInfo.CurrentCulture));
        }

        if (latest.HepaFilterRemainingPercent is { } hepa)
        {
            card.AddRow(Text("LogHepaFilter", "HEPA filter"), hepa.ToString("0", CultureInfo.CurrentCulture) + " %");
        }

        if (HistoryInsights.FilterLifeEstimate(readings) is { } filter)
        {
            card.AddRow(Text("LogFilterLife", "Cabin filter life"),
                string.Format(CultureInfo.CurrentCulture, Text("LogSummaryDays", "{0} days"),
                    filter.DaysRemaining.ToString("0", CultureInfo.CurrentCulture)),
                string.Format(CultureInfo.CurrentCulture,
                    Text("LogSummaryPercentPerDay", "{0} % / day"),
                    filter.PercentPerDay.ToString("0.0#", CultureInfo.CurrentCulture)));
        }

        return card;
    }

    private LogSummaryCard? BatteryHealthSummaryCard()
    {
        var readings = context.BatteryHealthReadings
            .Where(reading => string.Equals(reading.Unit, "%", StringComparison.OrdinalIgnoreCase))
            .OrderBy(reading => reading.Timestamp)
            .ToArray();
        if (readings.Length == 0)
        {
            return null;
        }

        var card = new LogSummaryCard(
            Text("LogBatteryHealthSummaryHeading", "Battery health"),
            Text("LogBatteryHealthSummaryCaption",
                "State of health is calculated from the reported usable capacity against the reference pack size."));
        var latest = readings[^1];
        card.AddRow(Text("LogBatteryHealthLatestShort", "Latest"),
            latest.Value.ToString("0.#", CultureInfo.CurrentCulture) + " %",
            When(latest.Timestamp));
        var points = BatteryHealthOdometerPoints(readings);
        if (points.Count >= 3 && HistoryInsights.BatteryHealthTrendSlope(points) is { } slope)
        {
            card.AddRow(Text("LogBatteryHealthSlope", "Trend"),
                string.Format(CultureInfo.CurrentCulture,
                    Text("LogSummaryPerTenThousandKm", "{0} % / 10,000 {1}"),
                    (slope * PerDistanceFactor).ToString("+0.00;-0.00;0.00", CultureInfo.CurrentCulture),
                    format.DistanceUnit.Suffix()));
        }

        return card;
    }

    private PeriodTotals TotalsInWindow(HistoryRange window)
    {
        var charge = sessions.Where(session => window.Contains(session.StartedAt)).ToArray();
        var tripRecords = trips
            .Where(trip => !hiddenTripIds.Contains(trip.Id) && window.Contains(trip.EndedAt))
            .ToArray();
        return Totals(charge, tripRecords);
    }

    private static string TimeOfDayLabel(TimeOfDayBucket bucket) => bucket switch
    {
        TimeOfDayBucket.Night => Text("LogTimeNight", "Night"),
        TimeOfDayBucket.Morning => Text("LogTimeMorning", "Morning"),
        TimeOfDayBucket.Afternoon => Text("LogTimeAfternoon", "Afternoon"),
        _ => Text("LogTimeEvening", "Evening")
    };

    private string Power(double value) =>
        value.ToString("0.#", CultureInfo.CurrentCulture) + " kW";

    private static string? Delta(double current, double previous) =>
        previous > 0
            ? ((current - previous) / previous * 100).ToString("+0;-0;0", CultureInfo.CurrentCulture) + " %"
            : null;
}
