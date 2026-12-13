using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Windows.ApplicationModel;
using Windows.ApplicationModel.DataTransfer;

namespace Hisingen.App;

public sealed partial class App
{
    private bool updateAvailable;
    private bool updateDismissed;
    private bool updateStateCheckRunning;

    /// <summary>P2-02: a background check leaves this standing until the update installs or the reader dismisses it.</summary>
    private bool UpdateNoticeShown => TrayUpdateNoticePolicy.Shows(updateAvailable, updateDismissed);

    /// <summary>The persistent update group, drawn above the vehicle rows and kept when no car is selected.</summary>
    private TrayCommandGroup? TrayUpdateGroup()
    {
        if (!UpdateNoticeShown)
        {
            return null;
        }

        var rows = new[]
        {
            TrayActionRow(
                Localized("TrayMenuUpdateAvailable", "Update available"),
                () => Enqueue(OpenUpdateSettingsFromTray),
                Localized("TrayMenuUpdateAvailableHelp", "Open Settings, then Updates to install it.")),
            TrayActionRow(
                Localized("TrayMenuDismissUpdate", "Dismiss update notice"),
                () => Enqueue(DismissUpdateNotice),
                Localized("TrayMenuDismissUpdateHelp", "Hide this notice until the next update check."))
        };
        return new TrayCommandGroup(
            Localized("TrayMenuHisingenUpdates", "Hisingen Updates"), rows);
    }

    /// <summary>P2-03: Copy VIN, Maps and History, with both privacy gates already applied.</summary>
    private TrayCommandGroup? TrayIdentityGroup(TripHistoryScope scope, ReadingSnapshot? reading)
    {
        var location = ParkingLocation(reading);
        var inputs = new TrayIdentityActionInputs(
            scope.Vin,
            PrivacyRedactionEnabled,
            EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.VehicleLocation)),
            location?.Latitude,
            location?.Longitude);
        var rows = new List<TrayCommandRequest>(3);
        foreach (var action in TrayIdentityActions.Offered(inputs))
        {
            switch (action)
            {
                case TrayIdentityAction.CopyVin:
                    rows.Add(TrayActionRow(
                        Localized("TrayMenuCopyVin", "Copy VIN"),
                        () => Enqueue(() => CopyVinToClipboard(scope.Vin)),
                        Localized("TrayMenuCopyVinHelp", "Copies the full VIN to the clipboard.")));
                    break;
                case TrayIdentityAction.OpenParkingInMaps:
                    var point = location!.Value;
                    rows.Add(TrayActionRow(
                        Localized("TrayMenuOpenParking", "Open parking location in Maps"),
                        () => Enqueue(() => AsyncFaults.FireAndForget("open-parking-in-maps", () => OpenParkingInMapsAsync(point.Latitude, point.Longitude))),
                        Localized("TrayMenuOpenParkingHelp", "Opens the last reported parking position.")));
                    break;
                case TrayIdentityAction.OpenHistory:
                    rows.Add(TrayActionRow(
                        Localized("TrayMenuOpenHistory", "Open History Window"),
                        () => Enqueue(OpenHistoryWindow),
                        Localized("TrayMenuOpenHistoryHelp", "Opens the Log surface in Hisingen.")));
                    break;
            }
        }

        return rows.Count == 0
            ? null
            : new TrayCommandGroup(Localized("TrayMenuVehicle", "Vehicle"), rows);
    }

    /// <summary>
    /// A host action row: the invoke wins in OnTrayCommandRequested, so the command case is only a
    /// stable carrier for the menu and accessibility id, never dispatched.
    /// </summary>
    private static TrayCommandRequest TrayActionRow(
        string label, Action invoke, string? helpText = null) =>
        new(CommandCase.FlashLights, string.Empty, label,
            helpText: helpText, invoke: invoke);

    private void CopyVinToClipboard(string vin)
    {
        if (PrivacyRedactionEnabled || string.IsNullOrWhiteSpace(vin))
        {
            return;
        }

        try
        {
            var package = new DataPackage();
            package.SetText(vin);
            Clipboard.SetContent(package);
            AnnounceTrayAction(Localized("TrayVinCopied", "VIN copied to clipboard."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-copy-vin", exception);
            AnnounceTrayAction(Localized("TrayVinCopyFailed", "The VIN could not be copied."));
        }
    }

    private async Task OpenParkingInMapsAsync(double latitude, double longitude)
    {
        if (PrivacyRedactionEnabled)
        {
            return;
        }

        try
        {
            var opened = await new SystemUriLauncher().Open(VehicleMapUri(latitude, longitude));
            if (!opened)
            {
                Enqueue(() => AnnounceTrayAction(
                    Localized("TrayMapsFailed", "The maps link could not be opened.")));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-maps", exception);
        }
    }

    private void OpenHistoryWindow()
    {
        ShowExpanded();
        window?.OpenSurface(ViewSurface.Log);
    }

    /// <summary>A visible window keeps its shell notice; a hidden one gets the native banner too.</summary>
    private void AnnounceTrayAction(string text)
    {
        if (window is { } main)
        {
            main.ShowTrayActionNotice(text);
            if (main.AppWindow.IsVisible)
            {
                return;
            }
        }

        NotifyTrayCommandOutcome(text);
    }

    private void OpenUpdateSettingsFromTray()
    {
        ShowExpanded();
        window?.OpenUpdateSettings();
    }

    private void DismissUpdateNotice()
    {
        if (!updateAvailable)
        {
            return;
        }

        updateDismissed = true;
        compactPanel?.SetUpdateAvailable(false);
    }

    /// <summary>
    /// P2-06: the compact footer's update button uses the same packaged check and dialog as the
    /// main window, then refreshes the persistent notice from the reported availability.
    /// </summary>
    private async Task CheckForUpdateFromTrayAsync(
        MainWindow main, WindowsPackageUpdater updater, bool showExpanded)
    {
        try
        {
            if (showExpanded)
            {
                ShowExpanded();
            }

            var result = await main.CheckForPackageUpdateAsync(updater);
            main.ShowUpdateStatus(result.Message);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-update-check", exception);
        }
        finally
        {
            await CheckForTrayUpdateStateAsync(updater, explicitCheck: true);
        }
    }

    /// <summary>
    /// P2-02: keeps the tray and compact footer in step with Windows' reported availability. The
    /// background check only posts a transient notice, so this state is what makes it persist.
    /// </summary>
    private async Task CheckForTrayUpdateStateAsync(
        WindowsPackageUpdater updater, bool explicitCheck)
    {
        if (updateStateCheckRunning)
        {
            return;
        }

        updateStateCheckRunning = true;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var availability = await updater.CheckAsync(timeout.Token).ConfigureAwait(false);
            var available = availability is PackageUpdateAvailability.Available
                or PackageUpdateAvailability.Required;
            Enqueue(() => ApplyTrayUpdateAvailability(available, explicitCheck));
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-update-state", exception);
        }
        finally
        {
            updateStateCheckRunning = false;
        }
    }

    private void ApplyTrayUpdateAvailability(bool available, bool explicitCheck)
    {
        if (available)
        {
            updateAvailable = true;
            if (explicitCheck)
            {
                // A manual check is a fresh request, so it brings a dismissed notice back.
                updateDismissed = false;
            }
        }
        else
        {
            updateAvailable = false;
            updateDismissed = false;
        }

        compactPanel?.SetUpdateAvailable(UpdateNoticeShown);
    }
}
