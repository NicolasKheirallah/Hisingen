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
    // ---------------------------------------------------------------------------- interactions

    private void OnSectionJumpChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionJumpBox.SelectedItem is not LogChoice { Value: string name }
            || FindName(name) is not FrameworkElement element)
        {
            return;
        }

        ScrollTo(element);
    }

    private void ScrollTo(FrameworkElement element)
    {
        var position = element.TransformToVisual(RootScrollViewer)
            .TransformPoint(new Windows.Foundation.Point(0, 0));
        RootScrollViewer.ChangeView(
            null,
            Math.Max(0, RootScrollViewer.VerticalOffset + position.Y - 8),
            null,
            NowMotion.ReducedMotionPreferred);
    }

    /// <summary>The footer's Export history link goes to the export section, the same as the jump list.</summary>
    private void OnFooterExportClick(object sender, RoutedEventArgs e) => ScrollTo(ExportSection);

    private void OnActivityFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        activityFilter = ActivityFilterBox.SelectedIndex switch
        {
            1 => "charging",
            2 => "trips",
            3 => "fuel",
            4 => "warnings",
            5 => "health",
            6 => "cabin",
            7 => "other",
            _ => "all"
        };
        Refresh();
    }

    private void OnDistanceGranularityChanged(object sender, SelectionChangedEventArgs e)
    {
        distanceGranularity = DistanceGranularityBox.SelectedIndex;
        RefreshCharts();
    }

    /// <summary>
    /// Search, sort and chip filters narrow the lists only. The period totals and charts read
    /// the range-scoped records, so they must not be rebuilt (or changed) per keystroke.
    /// </summary>
    private void RefreshVisibleLists()
    {
        visibleSessions = FilterSessions(filteredSessions);
        visibleTrips = SortTrips(FilterTrips(filteredTrips));
        BuildRows();
        RefreshLists();
    }

    private void OnSessionSearchChanged(object sender, TextChangedEventArgs e)
    {
        sessionSearch = SessionSearchBox.Text.Trim();
        RefreshVisibleLists();
    }

    private void OnTripSearchChanged(object sender, TextChangedEventArgs e)
    {
        tripSearch = TripSearchBox.Text.Trim();
        RefreshVisibleLists();
    }

    private void OnSessionSearchClear(object sender, RoutedEventArgs e) => SessionSearchBox.Text = string.Empty;

    private void OnTripSearchClear(object sender, RoutedEventArgs e) => TripSearchBox.Text = string.Empty;

    private void OnSessionPlaceChipChecked(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref placeFilter);

    private void OnSessionMonthChipChecked(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref monthFilter);

    private void OnSessionTimeChipChecked(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref timeFilter);

    private void OnSessionPeakChipChecked(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref peakFilter);

    // Checked fires also when SyncChips re-checks the current chip on every rebuild;
    // the equality guard makes that a no-op. Clearing stays available via the All chip.
    private void SelectChip(object sender, ref string selected)
    {
        if (sender is not FrameworkElement { Tag: string key } || key == selected)
        {
            return;
        }

        selected = key;
        RefreshVisibleLists();
    }

    private void OnTripSortChanged(object sender, SelectionChangedEventArgs e)
    {
        tripSort = TripSortBox.SelectedIndex;
        RefreshVisibleLists();
    }

    private void OnExportScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        exportScope = ExportScopeBox.SelectedIndex;
        RefreshExportState();
    }

    private void OnExportFormatChanged(object sender, SelectionChangedEventArgs e) =>
        exportFormat = ExportFormatBox.SelectedIndex;

    private void OnExportDatasetChanged(object sender, SelectionChangedEventArgs e)
    {
        exportDataset = ExportDatasetBox.SelectedIndex;
        RefreshExportState();
    }

    private void OnSessionRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key } && key.Length > 0)
        {
            selectedSessionId = key;
            RefreshLists();
        }
    }

    private void OnSessionDetailClose(object sender, RoutedEventArgs e)
    {
        selectedSessionId = string.Empty;
        RefreshLists();
    }

    private void OnTripRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key } && key.Length > 0)
        {
            selectedTripId = key;
            RefreshLists();
        }
    }

    private void OnTripPurposeChecked(object sender, RoutedEventArgs e)
    {
        if (selectedTripId.Length == 0
            || sender is not FrameworkElement { Tag: string key })
        {
            return;
        }

        // Checked also fires when the detail rebuild re-checks the saved purpose.
        var current = tripPurposes.GetValueOrDefault(selectedTripId);
        if (key == current || (key == "clear" && current is null))
        {
            return;
        }

        if (key == "clear")
        {
            tripPurposes.Remove(selectedTripId);
            PersistTripPurpose(selectedTripId, null);
        }
        else
        {
            tripPurposes[selectedTripId] = key;
            PersistTripPurpose(selectedTripId, key);
        }

        RefreshLists();
    }

    private async void OnTripMapClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OnTripMapClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-trip-map-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnTripMapClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (!context.LocationConsent
            || filteredTrips.FirstOrDefault(trip => trip.Id == selectedTripId) is not
            { StartLatitude: { } latitude, StartLongitude: { } longitude })
        {
            return;
        }

        var url = string.Format(
            CultureInfo.InvariantCulture,
            "https://www.openstreetmap.org/?mlat={0}&mlon={1}#map=14/{0}/{1}",
            latitude,
            longitude);
        try
        {
            var opened = await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
            if (!opened)
            {
                Notice(Text("LogMapOpenFailed", "The map could not be opened."));
            }
        }
        catch (Exception)
        {
            Notice(Text("LogMapOpenFailed", "The map could not be opened."));
        }
    }

    private void OnTripHideClick(object sender, RoutedEventArgs e)
    {
        if (selectedTripId.Length == 0)
        {
            return;
        }

        hiddenTripIds.Add(selectedTripId);
        PersistTripHidden(selectedTripId, true);
        selectedTripId = string.Empty;
        Recompute();
        Refresh();
    }

    private void OnTripRestoreClick(object sender, RoutedEventArgs e)
    {
        foreach (var id in hiddenTripIds.ToArray())
        {
            PersistTripHidden(id, false);
        }

        hiddenTripIds.Clear();
        Recompute();
        Refresh();
    }
}
