using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel;

using Microsoft.UI.Xaml;
namespace Hisingen.App;

public sealed partial class MainWindow
{
    private bool checkingUpdates;

    internal void ShowUpdateStatus(string message) => ShowCommandNotice(new CommandMessage(message));

    internal async Task<SettingsActionResult> CheckForPackageUpdateAsync(WindowsPackageUpdater updater)
    {
        if (checkingUpdates || RootPanel.XamlRoot is not { } root)
        {
            return SettingsActionResult.Fail(Localized("Settings.Updates.Busy", "An update check is already running or the window is unavailable."));
        }

        checkingUpdates = true;
        var failed = SettingsActionResult.Fail(Localized("Settings.Updates.Failed", "Windows could not complete the update. Try again later."));
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var availability = await updater.CheckAsync(timeout.Token);
            if (availability == PackageUpdateAvailability.NoUpdates)
            {
                return SettingsActionResult.Ok(Localized("Settings.Updates.Current", "Hisingen is up to date."));
            }

            if (availability is not (PackageUpdateAvailability.Available or PackageUpdateAvailability.Required))
            {
                return failed;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = Localized("Settings.Updates.Available", "A Hisingen update is available"),
                Content = Localized("Settings.Updates.InstallNote", "Windows will verify the signed update and may close Hisingen to install it."),
                PrimaryButtonText = Localized("Settings.Updates.Install", "Install update"),
                CloseButtonText = Localized("Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return SettingsActionResult.Ok(Localized("Settings.Updates.Deferred", "The update is available when you’re ready to install it."));
            }

            return await updater.InstallAsync()
                ? SettingsActionResult.Ok(Localized("Settings.Updates.Submitted", "Windows accepted the update request.")) : failed;
        }
        catch (Exception exception)
        {
            StartupLog.Write("windows-update", exception);
            return failed;
        }
        finally
        {
            checkingUpdates = false;
        }
    }
}
