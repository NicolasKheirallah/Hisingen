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

    private void OnSessionSearchChanged(object sender, TextChangedEventArgs e)
    {
        sessionSearch = SessionSearchBox.Text.Trim();
        Recompute();
        Refresh();
    }

    private void OnTripSearchChanged(object sender, TextChangedEventArgs e)
    {
        tripSearch = TripSearchBox.Text.Trim();
        Recompute();
        Refresh();
    }

    private void OnSessionSearchClear(object sender, RoutedEventArgs e) => SessionSearchBox.Text = string.Empty;

    private void OnTripSearchClear(object sender, RoutedEventArgs e) => TripSearchBox.Text = string.Empty;

    private void OnSessionPlaceChipClick(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref placeFilter);

    private void OnSessionMonthChipClick(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref monthFilter);

    private void OnSessionTimeChipClick(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref timeFilter);

    private void OnSessionPeakChipClick(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref peakFilter);

    private void SelectChip(object sender, ref string selected)
    {
        if (sender is not FrameworkElement { DataContext: LogFilterChip chip })
        {
            return;
        }

        selected = chip.Key == selected || chip.Key == "all" ? "all" : chip.Key;
        Recompute();
        Refresh();
    }

    private void OnTripSortChanged(object sender, SelectionChangedEventArgs e)
    {
        tripSort = TripSortBox.SelectedIndex;
        Recompute();
        Refresh();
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
        if (sender is FrameworkElement { DataContext: LogSessionRow row } && row.Key.Length > 0)
        {
            selectedSessionId = row.Key;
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
        if (sender is FrameworkElement { DataContext: LogValueRow row } && row.Key.Length > 0)
        {
            selectedTripId = row.Key;
            RefreshLists();
        }
    }

    private void OnTripPurposeClick(object sender, RoutedEventArgs e)
    {
        if (selectedTripId.Length == 0
            || sender is not FrameworkElement { DataContext: LogFilterChip chip })
        {
            return;
        }

        if (chip.Key == "clear")
        {
            tripPurposes.Remove(selectedTripId);
            PersistTripPurpose(selectedTripId, null);
        }
        else
        {
            tripPurposes[selectedTripId] = chip.Key;
            PersistTripPurpose(selectedTripId, chip.Key);
        }

        RefreshLists();
    }

    private async void OnTripMapClick(object sender, RoutedEventArgs e)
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
