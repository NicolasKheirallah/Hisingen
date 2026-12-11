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

    // The choice travels in Tag, bound at realization, rather than in the container's
    // DataContext: live, the radios checked visually but the page state never changed,
    // so the DataContext pattern in the Click handler was not delivering the choice.
    // Checked (not Click) is used because SyncChoices re-checks the current choice on
    // every refresh; the equality guard makes that programmatic check a no-op.
    private void OnPeriodChoiceChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HistoryPeriod selected } anchor)
        {
            return;
        }

        if (selected == period)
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

    private void OnGroupChoiceChecked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HistoryGroup selected } && selected != group)
        {
            SelectGroup(selected);
        }
    }

    private void OnCustomRangeOpening(object? sender, object e)
    {
        // Bounds first: a selection made before them can land outside the recorded span, and
        // the pickers would clamp (or keep) it against the previous vehicle's limits.
        var (earliest, latest) = RecordedCustomBounds();
        ApplyCustomBounds(earliest, latest);
        var now = DateTimeOffset.Now;
        CustomFromPicker.SelectedDate = ClampToCustomBounds(
            customStart ?? now.AddDays(-30), earliest, latest, format.HomeZone);
        CustomToPicker.SelectedDate = ClampToCustomBounds(
            customEnd ?? now, earliest, latest, format.HomeZone);
        ValidateCustomRange();
    }

    private void OnCustomDatesChanged(DatePicker sender, DatePickerSelectedValueChangedEventArgs args) =>
        ValidateCustomRange();

    /// <summary>The recorded span in the reader's zone, by calendar date; both ends null when unrecorded.</summary>
    private (DateTime? Earliest, DateTime? Latest) RecordedCustomBounds()
    {
        var stamps = samples.Select(sample => sample.Timestamp)
            .Concat(trips.Select(trip => trip.EndedAt))
            .Concat(sessions.Select(session => session.StartedAt))
            .ToArray();
        return CustomBoundsFor(stamps, format.HomeZone);
    }

    /// <summary>The earliest and latest recorded dates, or nulls when there are no stamps at all.</summary>
    internal static (DateTime? Earliest, DateTime? Latest) CustomBoundsFor(
        IReadOnlyList<DateTimeOffset> stamps, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(zone);
        if (stamps.Count == 0)
        {
            return (null, null);
        }

        return (TimeZoneInfo.ConvertTime(stamps.Min(), zone).Date,
            TimeZoneInfo.ConvertTime(stamps.Max(), zone).Date);
    }

    /// <summary>Clamps a date into the recorded span by calendar date; unbounded ends never clamp.</summary>
    internal static DateTimeOffset ClampToCustomBounds(
        DateTimeOffset value, DateTime? earliest, DateTime? latest, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var date = TimeZoneInfo.ConvertTime(value, zone).Date;
        if (earliest is { } first && date < first.Date)
        {
            date = first.Date;
        }
        else if (latest is { } last && date > last.Date)
        {
            date = last.Date;
        }

        return new DateTimeOffset(date, zone.GetUtcOffset(date));
    }

    /// <summary>Whether a picked date sits inside the recorded span; a missing date is no violation.</summary>
    internal static bool CustomDateWithinBounds(
        DateTimeOffset? date, DateTime? earliest, DateTime? latest, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (date is null)
        {
            return true;
        }

        var picked = TimeZoneInfo.ConvertTime(date.Value, zone).Date;
        return (earliest is not { } first || picked >= first.Date)
            && (latest is not { } last || picked <= last.Date);
    }

    /// <summary>
    /// Bounds come from the stored history rather than a guessed calendar limit. An empty
    /// history resets both pickers to the wide span, so a previous vehicle's bounds cannot
    /// survive into this one's flyout.
    /// </summary>
    private void ApplyCustomBounds(DateTime? earliest, DateTime? latest)
    {
        var wideMin = new DateTime(1900, 1, 1);
        var wideMax = new DateTime(2100, 12, 31);
        try
        {
            // Widen first, so a new span cannot invert against the previous bounds mid-assignment.
            foreach (var picker in new[] { CustomFromPicker, CustomToPicker })
            {
                picker.MinYear = wideMin;
                picker.MaxYear = wideMax;
            }

            foreach (var picker in new[] { CustomFromPicker, CustomToPicker })
            {
                picker.MinYear = earliest ?? wideMin;
                picker.MaxYear = latest ?? wideMax;
            }
        }
        catch (Exception)
        {
            // Some WinUI builds reject a year outside their supported range; validation still holds.
        }
    }

    /// <summary>
    /// A range that ends before it starts, or reaches outside the recorded span, shows its
    /// reason and keeps Apply off.
    /// </summary>
    private bool ValidateCustomRange()
    {
        var from = CustomFromPicker.SelectedDate;
        var to = CustomToPicker.SelectedDate;
        var (earliest, latest) = RecordedCustomBounds();
        var ordered = from is null || to is null || from.Value.Date <= to.Value.Date;
        var within = CustomDateWithinBounds(from, earliest, latest, format.HomeZone)
            && CustomDateWithinBounds(to, earliest, latest, format.HomeZone);
        var valid = ordered && within && from is not null && to is not null;
        if (!ordered)
        {
            CustomRangeError.Text = Text("LogCustomRangeInvalid.Text",
                "The start date must not be after the end date.");
            CustomRangeError.Visibility = Visibility.Visible;
        }
        else if (!within && earliest is { } first && latest is { } last)
        {
            CustomRangeError.Text = string.Format(CultureInfo.CurrentCulture,
                Text("LogCustomRangeOutside.Text",
                    "Choose dates within the recorded history ({0} to {1})."),
                first.ToString("d", CultureInfo.CurrentCulture),
                last.ToString("d", CultureInfo.CurrentCulture));
            CustomRangeError.Visibility = Visibility.Visible;
        }
        else
        {
            CustomRangeError.Visibility = Visibility.Collapsed;
        }

        CustomApplyButton.IsEnabled = valid;
        return valid;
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
        IsLoading = true;
        HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
        Refresh();
    }

    // An empty period offers the month; from the month it widens to all history.
    private void ShowAllHistoryClick(object sender, RoutedEventArgs e) =>
        SelectPeriod(period == HistoryPeriod.ThirtyDays ? HistoryPeriod.All : HistoryPeriod.ThirtyDays);

    private void TripMoreClick(object sender, RoutedEventArgs e)
    {
        tripsShown += tripPageSize;
        BuildRows();
        Refresh();
    }

    private void SessionMoreClick(object sender, RoutedEventArgs e)
    {
        sessionsShown += sessionPageSize;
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

    /// <summary>
    /// Opens a section or one session from a Log link. A session outside the selected range widens
    /// the period to all history instead of silently showing an empty detail pane.
    /// </summary>
    public bool OpenDeepLink(Uri uri) => LogDeepLinkParser.TryParse(uri) is { } link && OpenDeepLink(link);

    /// <summary>Applies the parsed link; the shell calls this after it selects the Log surface.</summary>
    public bool OpenDeepLink(LogDeepLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (link.Period is { } selectedPeriod)
        {
            period = selectedPeriod;
        }

        if (link.Group is { } selectedGroup)
        {
            group = selectedGroup;
        }

        if (!string.IsNullOrWhiteSpace(link.SessionId) || !string.IsNullOrWhiteSpace(link.TripId))
        {
            if (!string.IsNullOrWhiteSpace(link.SessionId))
            {
                if (sessions.All(session => session.Id != link.SessionId))
                {
                    period = HistoryPeriod.All;
                }

                selectedSessionId = link.SessionId!;
                selectedTripId = string.Empty;
            }
            else
            {
                if (trips.All(trip => trip.Id != link.TripId))
                {
                    period = HistoryPeriod.All;
                }

                selectedTripId = link.TripId!;
                selectedSessionId = string.Empty;
            }
        }

        Recompute();
        Refresh();
        if (!string.IsNullOrWhiteSpace(link.SessionId) || !string.IsNullOrWhiteSpace(link.TripId))
        {
            BuildRows();
        }

        var target = TargetOf(link.SectionId);
        if (target is not null)
        {
            ScrollTo(target);
        }

        return true;
    }

    private FrameworkElement? TargetOf(string? sectionId) => sectionId switch
    {
        "overview" => SummaryPanel,
        "charts" => ChartsSection,
        "sessions" or "charging" => SessionsSection,
        "trips" => TripsSection,
        "observations" or "audit" or "coverage" or "confidence" => ObservedSections,
        "export" => ExportSection,
        "report" => ReportSection,
        _ => null
    };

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
            new LogChoice(Text("LogJumpReport", "Period report"), "ReportSection"),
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

        ExportFormatBox.ItemsSource = new[] { "CSV", "JSON", "GPX", "Text", "TSV", "XLSX", "PDF" };
        ExportFormatBox.SelectedIndex = 0;

        ExportDatasetBox.ItemsSource = new[]
        {
            Text("LogExportDatasetTrips", "Trips"),
            Text("LogExportDatasetSessions", "Charging sessions"),
            Text("LogExportDatasetSamples", "Selected session samples"),
            Text("LogExportDatasetHealth", "Battery health"),
            Text("LogExportDatasetTelemetry", "Telemetry"),
            Text("LogExportDatasetFuel", "Fuel fill-ups"),
            Text("LogExportDatasetObservations", "Observations and maintenance"),
            Text("LogExportDatasetReport", "Period report"),
            Text("LogExportDatasetAudit", "Remote commands"),
            Text("LogExportDatasetRecentJson", "Recent charging sessions (JSON)")
        };
        ExportDatasetBox.SelectedIndex = 0;

        ReportCadenceBox.ItemsSource = new[]
        {
            Text("LogReportWeekly", "Weekly"),
            Text("LogReportMonthly", "Monthly")
        };
        ReportCadenceBox.SelectedIndex = 1;
    }

    private void BuildObservedSections()
    {
        void Add(string id, ContentControl host, string title)
        {
            var section = new LogObservationSection();
            section.SetContent(title, Array.Empty<LogValueRow>(), NotReported + ".");
            observedSections[id] = section;
            AttachOnce(host, section);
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
            new("night", Text("LogTimeNight", "Night")),
            new("morning", Text("LogTimeMorning", "Morning")),
            new("afternoon", Text("LogTimeAfternoon", "Afternoon")),
            new("evening", Text("LogTimeEvening", "Evening"))
        };
        var powers = new List<LogFilterChip>
        {
            new("all", Text("LogFilterAll", "All")),
            new("low", Text("LogPowerBelow11", "Below 11 kW")),
            new("mid", Text("LogPower11To50", "11–50 kW")),
            new("high", Text("LogPowerAbove50", "Above 50 kW"))
        };
        SessionPlaceChips.ItemsSource = places;
        SessionMonthChips.ItemsSource = months;
        SessionTimeChips.ItemsSource = times;
        SessionPeakChips.ItemsSource = powers;

        if (places.All(chip => chip.Key != placeFilter))
        {
            placeFilter = "all";
        }

        if (months.All(chip => chip.Key != monthFilter))
        {
            monthFilter = "all";
        }

        if (times.All(chip => chip.Key != timeFilter))
        {
            timeFilter = "all";
        }

        if (powers.All(chip => chip.Key != peakFilter))
        {
            peakFilter = "all";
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

            if (peakFilter != "all")
            {
                var peak = session.PeakPowerKw
                    ?? context.SessionDetails.FirstOrDefault(detail => detail.SessionId == session.Id)?.PeakPowerKw;
                if (!HistoryInsights.MatchesPeakPower(peak, peakFilter))
                {
                    return false;
                }
            }

            return true;
        }).ToArray();
    }

    private string PlaceName(HistoryChargingSession session) =>
        placeNames.GetValueOrDefault(session.Id) is { Length: > 0 } alias
            ? alias
            : string.IsNullOrWhiteSpace(session.LocationName)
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

    private string TimeOfDay(HistoryChargingSession session) =>
        HistoryInsights.TimeOfDayFor(session.StartedAt, format.HomeZone) switch
        {
            TimeOfDayBucket.Night => "night",
            TimeOfDayBucket.Morning => "morning",
            TimeOfDayBucket.Afternoon => "afternoon",
            _ => "evening"
        };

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
