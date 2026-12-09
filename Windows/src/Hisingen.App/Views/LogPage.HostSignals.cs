using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

public sealed partial class LogPage
{
    private int tripPageSize = 5;
    private int sessionPageSize = 8;
    private int fuelPageSize = 8;
    private int warningPageSize = 10;
    private int activityPageSize = 5;
    private int airCleaningPageSize = 10;
    private int tripsShown = 5;
    private int sessionsShown = 8;
    private DispatcherTimer? refreshWatchdog;
    private bool reportOwnershipLoaded;
    private string reportOwnershipVin = string.Empty;

    /// <summary>
    /// Reads the composed per-card row counts from the preference map and the Log composition.
    /// A card that is not on the Log tab keeps its shipped default.
    /// </summary>
    private bool ApplyPageSizePreference(bool reset)
    {
        var pageSizes = (Application.Current as App)?.CurrentHistoryPageSizesJson;
        var trips = HistoryPageSizePolicy.Resolve(
            composition, pageSizes, TabItemId.HistoryTrips, fallback: 5);
        var sessions = HistoryPageSizePolicy.Resolve(
            composition, pageSizes, TabItemId.HistoryChargingSessions, fallback: 8);
        var fuel = HistoryPageSizePolicy.Resolve(
            composition, pageSizes, TabItemId.HistoryRecentFills, fallback: 8);
        var warnings = HistoryPageSizePolicy.Resolve(
            composition, pageSizes, TabItemId.HistoryWarnings, fallback: 10);
        var activity = HistoryPageSizePolicy.Resolve(
            composition, pageSizes, TabItemId.HistoryActivity, fallback: 5);
        var airCleaning = HistoryPageSizePolicy.Resolve(
            composition, pageSizes, TabItemId.HistoryAirCleaning, fallback: 10);
        var changed = reset || trips != tripPageSize || sessions != sessionPageSize
            || fuel != fuelPageSize || warnings != warningPageSize
            || activity != activityPageSize || airCleaning != airCleaningPageSize;
        if (reset || trips != tripPageSize)
        {
            tripsShown = trips;
        }

        if (reset || sessions != sessionPageSize)
        {
            sessionsShown = sessions;
        }

        tripPageSize = trips;
        sessionPageSize = sessions;
        fuelPageSize = fuel;
        warningPageSize = warnings;
        activityPageSize = activity;
        airCleaningPageSize = airCleaning;
        return changed;
    }

    /// <summary>Subscribes to the shell's refresh request so a background read shows the spinner.</summary>
    private void SubscribeToHostRefresh()
    {
        if (Application.Current is App app)
        {
            app.RefreshRequested += OnHostRefreshRequested;
        }
    }

    private void OnHostRefreshRequested() => SetRefreshing(true);

    /// <summary>
    /// A host-driven busy signal. The shell calls this (or a snapshot projection reaches the page)
    /// while a background refresh is running; every Apply* call and a watchdog clear it again.
    /// </summary>
    public void SetRefreshing(bool refreshing)
    {
        if (refreshing)
        {
            StartRefreshWatchdog();
        }
        else
        {
            StopRefreshWatchdog();
        }

        IsLoading = refreshing;
    }

    private void SyncLoadingWithHost()
    {
        var refreshing = (Application.Current as App)?.IsRefreshInProgress == true;
        if (refreshing)
        {
            StartRefreshWatchdog();
        }
        else
        {
            StopRefreshWatchdog();
        }

        isLoading = refreshing;
    }

    /// <summary>A host that never presents a result must not leave the page spinning forever.</summary>
    private void StartRefreshWatchdog()
    {
        refreshWatchdog ??= new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        refreshWatchdog.Stop();
        refreshWatchdog.Tick -= OnRefreshWatchdogTick;
        refreshWatchdog.Tick += OnRefreshWatchdogTick;
        refreshWatchdog.Start();
    }

    private void StopRefreshWatchdog()
    {
        refreshWatchdog?.Stop();
    }

    private void OnRefreshWatchdogTick(object? sender, object e)
    {
        StopRefreshWatchdog();
        IsLoading = false;
    }

    /// <summary>Loads the saved ownership values once per selected car, never on every keystroke.</summary>
    private void LoadReportOwnership()
    {
        var vin = context.Vin ?? string.Empty;
        if (reportOwnershipLoaded && string.Equals(reportOwnershipVin, vin, StringComparison.Ordinal))
        {
            return;
        }

        reportOwnershipLoaded = true;
        reportOwnershipVin = vin;
        var saved = (Application.Current as App)?.ReadLogDepreciation(
            string.IsNullOrWhiteSpace(vin) ? null : vin);
        if (saved is { } assumption)
        {
            ReportPurchasePriceBox.Value = assumption.PurchasePrice;
            ReportPurchaseDatePicker.SelectedDate = assumption.PurchaseDate.ToLocalTime();
            ReportAnnualDeclineBox.Value = assumption.AnnualDeclinePercent;
        }
        else
        {
            ReportPurchasePriceBox.Value = double.NaN;
            ReportPurchaseDatePicker.SelectedDate = null;
            ReportAnnualDeclineBox.Value = double.NaN;
        }
    }

    /// <summary>
    /// The assumption currently entered. Missing or zero inputs stay unknown; the page does not
    /// substitute a zero price or a default decline.
    /// </summary>
    private DepreciationAssumption? CurrentReportAssumption()
    {
        if (!reportOwnershipLoaded)
        {
            return (Application.Current as App)?.ReadLogDepreciation(
                string.IsNullOrWhiteSpace(context.Vin) ? null : context.Vin);
        }

        var price = ReportPurchasePriceBox.Value;
        var decline = ReportAnnualDeclineBox.Value;
        if (!double.IsFinite(price) || price <= 0
            || !double.IsFinite(decline) || decline <= 0 || decline > 50
            || ReportPurchaseDatePicker.SelectedDate is not { } purchaseDate)
        {
            return null;
        }

        return new DepreciationAssumption(
            price,
            new DateTimeOffset(purchaseDate.Date,
                TimeZoneInfo.Local.GetUtcOffset(purchaseDate.Date)),
            decline).Sanitized;
    }

    private void OnReportOwnershipSaveClick(object sender, RoutedEventArgs e)
    {
        var assumption = CurrentReportAssumption();
        var valid = assumption is { } value
            && VehicleOwnership.Validate(value, DateTimeOffset.Now) == VehicleOwnershipValidationCode.Valid;
        var saved = valid
            && assumption is { } owned
            && (Application.Current as App)?.SaveLogDepreciation(context.Vin, owned) == true;
        ReportOwnershipStatus.Text = saved
            ? Text("LogReportOwnershipSaved", "Ownership assumed values saved for this car.")
            : Text("LogReportOwnershipMissing",
                "Enter a purchase price, a purchase date that is not in the future, and an annual value decline between 0 and 50 %.");
        ReportOwnershipStatus.Visibility = Visibility.Visible;
        RefreshReport();
    }

    private void OnReportOwnershipInputChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) =>
        RefreshReport();

    private void OnReportOwnershipDateChanged(
        DatePicker sender,
        DatePickerSelectedValueChangedEventArgs args) => RefreshReport();
}
