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
    private void SelectPeriod(HistoryPeriod selected)
    {
        period = selected;
        Recompute();
        Refresh();
    }

    private void SelectGroup(HistoryGroup selected)
    {
        group = selected;
        Recompute();
        Refresh();
    }

    private void OnPeriodChoiceClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LogChoice { Value: HistoryPeriod selected } } anchor)
        {
            return;
        }

        if (selected == HistoryPeriod.Custom)
        {
            // The range is only chosen once it is applied; the flyout's close puts the row back.
            CustomRangeFlyout.ShowAt(anchor);
            return;
        }

        SelectPeriod(selected);
    }

    private void OnGroupChoiceClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LogChoice { Value: HistoryGroup selected } })
        {
            SelectGroup(selected);
        }
    }

    private void OnCustomRangeOpening(object? sender, object e)
    {
        var now = DateTimeOffset.Now;
        CustomFromPicker.SelectedDate = customStart ?? now.AddDays(-30);
        CustomToPicker.SelectedDate = customEnd ?? now;
        ApplyCustomBounds();
        ValidateCustomRange();
    }

    private void OnCustomDatesChanged(DatePicker sender, DatePickerSelectedValueChangedEventArgs args) =>
        ValidateCustomRange();

    /// <summary>
    /// Bounds come from the stored history rather than a guessed calendar limit. A date outside
    /// the recorded span is refused with a reason; an empty history keeps every date selectable.
    /// </summary>
    private void ApplyCustomBounds()
    {
        var stamps = samples.Select(sample => sample.Timestamp)
            .Concat(trips.Select(trip => trip.EndedAt))
            .Concat(sessions.Select(session => session.StartedAt))
            .ToArray();
        if (stamps.Length == 0)
        {
            return;
        }

        try
        {
            CustomFromPicker.MinYear = TimeZoneInfo.ConvertTime(stamps.Min(), format.HomeZone).DateTime;
            CustomFromPicker.MaxYear = TimeZoneInfo.ConvertTime(stamps.Max(), format.HomeZone).DateTime;
            CustomToPicker.MinYear = CustomFromPicker.MinYear;
            CustomToPicker.MaxYear = CustomFromPicker.MaxYear;
        }
        catch (Exception)
        {
            // Some WinUI builds reject a year outside their supported range; validation still holds.
        }
    }

    /// <summary>A range that ends before it starts shows a muted line and keeps Apply off.</summary>
    private bool ValidateCustomRange()
    {
        var from = CustomFromPicker.SelectedDate;
        var to = CustomToPicker.SelectedDate;
        var ordered = from is null || to is null || from.Value.Date <= to.Value.Date;
        CustomRangeError.Visibility = ordered ? Visibility.Collapsed : Visibility.Visible;
        CustomApplyButton.IsEnabled = ordered && from is not null && to is not null;
        return CustomApplyButton.IsEnabled;
    }

    private void CustomApplyClick(object sender, RoutedEventArgs e)
    {
        if (!ValidateCustomRange())
        {
            return;
        }

        customStart = CustomFromPicker.SelectedDate;
        customEnd = CustomToPicker.SelectedDate;
        SelectPeriod(HistoryPeriod.Custom);
        CustomRangeFlyout.Hide();
    }

    private void RefreshHistoryClick(object sender, RoutedEventArgs e)
    {
        HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
        Refresh();
    }

    // An empty period offers the month; from the month it widens to all history.
    private void ShowAllHistoryClick(object sender, RoutedEventArgs e) =>
        SelectPeriod(period == HistoryPeriod.ThirtyDays ? HistoryPeriod.All : HistoryPeriod.ThirtyDays);

    private void TripMoreClick(object sender, RoutedEventArgs e)
    {
        tripsShown += PageSize;
        BuildRows();
        Refresh();
    }

    private void SessionMoreClick(object sender, RoutedEventArgs e)
    {
        sessionsShown += PageSize;
        BuildRows();
        Refresh();
    }

    private void OpenNowClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Now);

    private void OpenPlanClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Plan);

    private void Request(ViewSurface surface)
    {
        Navigation = Navigation.SelectTab(surface);
        NavigateRequested?.Invoke(this, surface);
    }

    // ---------------------------------------------------------------- navigation and filters

    private void BuildNavigationMenus()
    {
        SectionJumpBox.ItemsSource = new[]
        {
            new LogChoice(Text("LogJumpOverview", "Overview"), "SummaryPanel"),
            new LogChoice(Text("LogJumpCharts", "Charts"), "ChartsSection"),
            new LogChoice(Text("LogJumpSessions", "Charging sessions"), "SessionsSection"),
            new LogChoice(Text("LogJumpTrips", "Trips"), "TripsSection"),
            new LogChoice(Text("LogJumpObservations", "Observations"), "ObservedSections"),
            new LogChoice(Text("LogJumpExport", "Export"), "ExportSection")
        };
        SectionJumpBox.SelectedIndex = 0;

        TripSortBox.ItemsSource = new[]
        {
            Text("LogSortNewest", "Newest"),
            Text("LogSortDistance", "Distance"),
            Text("LogSortDuration", "Duration")
        };
        TripSortBox.SelectedIndex = 0;

        DistanceGranularityBox.ItemsSource = new[]
        {
            Text("LogGranularityDaily", "Daily"),
            Text("LogGranularityWeekly", "Weekly")
        };
        DistanceGranularityBox.SelectedIndex = 0;

        ActivityFilterBox.ItemsSource = new[]
        {
            Text("LogActivityAll", "All activity"),
            Text("LogGroupCharging.Text", "Charging"),
            Text("LogActivityTrips", "Trips"),
            Text("LogActivityFuel", "Fuel"),
            Text("LogActivityWarnings", "Warnings"),
            Text("LogActivityHealth", "Health"),
            Text("LogActivityCabin", "Cabin"),
            Text("LogActivityOther", "Other")
        };
        ActivityFilterBox.SelectedIndex = 0;

        ExportScopeBox.ItemsSource = new[]
        {
            Text("LogExportSelectedPeriod", "Selected period"),
            Text("LogExportFullHistory", "Full history")
        };
        ExportScopeBox.SelectedIndex = 1;

        ExportFormatBox.ItemsSource = new[] { "CSV", "JSON", "GPX", "Text" };
        ExportFormatBox.SelectedIndex = 0;
    }

    private void BuildObservedSections()
    {
        void Add(string id, ContentControl host, string title)
        {
            var section = new LogObservationSection();
            section.SetContent(title, Array.Empty<LogValueRow>(), NotReported + ".");
            observedSections[id] = section;
            host.Content = section;
        }

        Add("fuel", FuelSection, Text("LogFuelHeading", "Fuel fill-ups"));
        Add("warning", WarningsSection, Text("LogWarningsHeading", "Warnings"));
        Add("air-cleaning", AirCleaningSection, Text("LogAirCleaningHeading", "Air cleaning"));
        Add("activity", ActivitySection, Text("LogActivityHeading", "Activity"));
        Add("battery", BatteryLevelSection, Text("LogBatteryLevelHeading", "Battery level and plugged"));
        Add("tyre", TyrePressureSection, Text("LogTyreHeading", "Tyre pressure"));
        Add("air-quality", AirQualitySection, Text("LogAirQualityHeading", "Air quality"));
        Add("cabin", CabinTemperatureSection, Text("LogCabinTemperatureHeading", "Cabin temperature"));
        Add("other", OtherSection, Text("LogOtherHeading", "Other observations"));
        Add("odometer", OdometerSection, Text("LogOdometerHeading", "Odometer"));
        Add("health", BatteryHealthSection, Text("LogBatteryHealthHeading", "Battery health"));
        Add("audit", AuditSection, Text("LogAuditHeading", "Automation and commands"));
        Add("coverage", CoverageSection, Text("LogCoverageHeading", "Recording coverage"));
        Add("confidence", ConfidenceSection, Text("LogConfidenceHeading", "Data confidence"));
    }

    private void BuildChipSets()
    {
        var places = new List<LogFilterChip> { new("all", Text("LogFilterAll", "All")) };
        foreach (var place in rangeSessions.Select(PlaceName).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal))
        {
            places.Add(new LogFilterChip(place, place));
        }

        var months = new List<LogFilterChip> { new("all", Text("LogFilterAll", "All")) };
        foreach (var key in rangeSessions.Select(MonthKey).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal))
        {
            months.Add(new LogFilterChip(key, MonthTitle(key)));
        }

        var times = new List<LogFilterChip>
        {
            new("all", Text("LogFilterAll", "All")),
            new("day", Text("LogTimeDay", "Daytime")),
            new("night", Text("LogTimeNight", "Night"))
        };
        var prices = new List<LogFilterChip>
        {
            new("all", Text("LogFilterAll", "All")),
            new("low", Text("LogPriceBelowAverage", "At or below average")),
            new("high", Text("LogPriceAboveAverage", "Above average"))
        };
        SessionPlaceChips.ItemsSource = places;
        SessionMonthChips.ItemsSource = months;
        SessionTimeChips.ItemsSource = times;
        SessionPeakChips.ItemsSource = prices;

        if (places.All(chip => chip.Key != placeFilter))
        {
            placeFilter = "all";
        }

        if (months.All(chip => chip.Key != monthFilter))
        {
            monthFilter = "all";
        }

        SyncChips(SessionPlaceChips, placeFilter);
        SyncChips(SessionMonthChips, monthFilter);
        SyncChips(SessionTimeChips, timeFilter);
        SyncChips(SessionPeakChips, peakFilter);
    }

    private static void SyncChips(ItemsControl control, string selected)
    {
        var chips = control.ItemsSource as IEnumerable<LogFilterChip> ?? Array.Empty<LogFilterChip>();
        foreach (var chip in chips)
        {
            chip.SetSelected(chip.Key == selected);
        }
    }

    private IReadOnlyList<HistoryChargingSession> FilterSessions(IReadOnlyList<HistoryChargingSession> source)
    {
        var average = AverageSessionPrice();
        return source.Where(session =>
        {
            if (sessionSearch.Length > 0)
            {
                var haystack = When(session.StartedAt) + " " + (session.LocationName ?? string.Empty)
                    + " " + (session.HasKnownEnergy
                        ? format.FormatEnergy(HistoryInsights.SessionEnergy(session).Kwh)
                        : string.Empty);
                if (!haystack.Contains(sessionSearch, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (placeFilter != "all" && PlaceName(session) != placeFilter)
            {
                return false;
            }

            if (monthFilter != "all" && MonthKey(session) != monthFilter)
            {
                return false;
            }

            if (timeFilter != "all" && TimeOfDay(session) != timeFilter)
            {
                return false;
            }

            if (peakFilter is "low" or "high")
            {
                if (SessionPricePerKwh(session) is not { } price)
                {
                    return false;
                }

                if (peakFilter == "high" && !(price > average))
                {
                    return false;
                }

                if (peakFilter == "low" && price > average)
                {
                    return false;
                }
            }

            return true;
        }).ToArray();
    }

    private double AverageSessionPrice()
    {
        var prices = rangeSessions.Select(SessionPricePerKwh).Where(value => value is not null)
            .Select(value => value!.Value).ToArray();
        return prices.Length == 0 ? 0 : prices.Average();
    }

    private static double? SessionPricePerKwh(HistoryChargingSession session)
    {
        if (ResolvedCost(session, "kr") is not { } cost)
        {
            return null;
        }

        var energy = HistoryInsights.SessionEnergy(session).Kwh;
        return energy > 0 ? cost.Amount / energy : null;
    }

    private static string PlaceName(HistoryChargingSession session) =>
        string.IsNullOrWhiteSpace(session.LocationName)
            ? Text("LogUnknownLocation", "Unknown location")
            : session.LocationName!.Trim();

    private string MonthKey(HistoryChargingSession session)
    {
        var local = TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone);
        return local.Year.ToString("0000", CultureInfo.InvariantCulture) + "-"
            + local.Month.ToString("00", CultureInfo.InvariantCulture);
    }

    private static string MonthTitle(string key)
    {
        if (DateTimeOffset.TryParseExact(key, "yyyy-MM", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var stamp))
        {
            return stamp.ToString("MMM yyyy", CultureInfo.CurrentCulture);
        }

        return key;
    }

    private string TimeOfDay(HistoryChargingSession session)
    {
        var hour = TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone).Hour;
        return hour >= 6 && hour < 22 ? "day" : "night";
    }

    private IReadOnlyList<DetectedTrip> FilterTrips(IReadOnlyList<DetectedTrip> source)
    {
        if (tripSearch.Length == 0)
        {
            return source;
        }

        return source.Where(trip =>
        {
            var haystack = When(trip.EndedAt) + " " + format.FormatDistance(trip.DistanceKm) + " "
                + (tripPurposes.TryGetValue(trip.Id, out var purpose) ? purpose : string.Empty);
            return haystack.Contains(tripSearch, StringComparison.OrdinalIgnoreCase);
        }).ToArray();
    }

    private IReadOnlyList<DetectedTrip> SortTrips(IReadOnlyList<DetectedTrip> source) => tripSort switch
    {
        1 => source.OrderByDescending(trip => trip.DistanceKm).ThenByDescending(trip => trip.EndedAt).ToArray(),
        2 => source.OrderByDescending(trip => trip.EndedAt - trip.StartedAt)
            .ThenByDescending(trip => trip.EndedAt).ToArray(),
        _ => source.OrderByDescending(trip => trip.EndedAt).ToArray()
    };
}
