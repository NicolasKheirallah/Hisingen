using System.Runtime.InteropServices;
using Hisingen.Persistence.Release;
using Hisingen.Persistence.Updates;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

using Hisingen.App.Platform;
namespace Hisingen.App.Platform;

/// <summary>
/// The packaged updater. Every check and install runs through the shared update state machine so
/// a failed download or install is reported in a retryable Failed state instead of disappearing.
/// The App Installer owns the actual download; this surface reports its phases and keeps the last
/// safe error sentence for the next attempt.
/// </summary>
internal sealed class WindowsPackageUpdater(Package package, Uri source)
{
    private readonly WindowsUpdateStateMachine updates = new();

    public static WindowsPackageUpdater? FromInstalledPackage()
    {
        if (!OAuthProtocolRegistration.HasPackagedIdentity())
        {
            return null;
        }

        try
        {
            var package = Package.Current;
            var registered = package.GetAppInstallerInfo()?.Uri;
            var channelFile = Path.Combine(package.InstalledLocation.Path, WindowsUpdateChannel.PinFileName);
            if (registered is null || !File.Exists(channelFile))
            {
                return null;
            }

            var binding = WindowsUpdateChannel.BindInstalledPackage(
                package.Id.Name,
                package.Id.Publisher,
                package.Id.Architecture.ToString(),
                RuntimeInformation.ProcessArchitecture.ToString(),
                registered,
                File.ReadAllText(channelFile));
            if (binding is null)
            {
                return null;
            }

            WindowsUpdateChannel.RememberInstalledChannel(binding.Source);
            return new WindowsPackageUpdater(package, binding.Source);
        }
        catch (Exception exception)
        {
            StartupLog.Write("update-channel", exception);
            return null;
        }
    }

    public WindowsUpdateState State => updates.State;

    public WindowsUpdateProgress Progress => updates.Progress;

    public string? LastError => updates.LastError;

    public bool CanRetry => updates.CanRetry;

    public string ChannelLabel => WindowsUpdateChannel.LabelFor(source);

    public event Action<WindowsUpdateProgress>? ProgressChanged;

    public async Task<PackageUpdateAvailability> CheckAsync(CancellationToken cancellationToken)
    {
        updates.Apply(WindowsUpdateEvent.CheckStarted);
        Publish();
        try
        {
            var result = await package.CheckUpdateAvailabilityAsync().AsTask(cancellationToken);
            var availability = result.Availability;
            updates.Apply(availability is PackageUpdateAvailability.Available
                or PackageUpdateAvailability.Required
                ? WindowsUpdateEvent.CheckFoundUpdate
                : WindowsUpdateEvent.CheckFoundNoUpdate);
            Publish();
            return availability;
        }
        catch (Exception exception)
        {
            updates.Fail(exception.Message);
            Publish();
            throw;
        }
    }

    public async Task<bool> InstallAsync(IProgress<WindowsUpdateProgress>? progress = null)
    {
        // Failed is a retryable state: the transition table accepts InstallStarted directly from
        // it, so a refused download or install is not stranded behind a manual reset.
        var started = updates.Apply(WindowsUpdateEvent.InstallStarted);
        if (!started.Accepted)
        {
            return false;
        }

        Publish();
        progress?.Report(updates.Progress);
        try
        {
            updates.ReportProgress(10, WindowsUpdatePhase.Downloading,
                AppStrings.Get("Parity.WindowsIsDownloadingTheSignedPackage", "Windows is downloading the signed package."));
            Publish();
            progress?.Report(updates.Progress);

            var manager = new PackageManager();
            var result = await manager.RequestAddPackageByAppInstallerFileAsync(source,
                AddPackageByAppInstallerOptions.ForceTargetAppShutdown,
                manager.GetDefaultPackageVolume());
            if (result.ExtendedErrorCode is null)
            {
                updates.Apply(WindowsUpdateEvent.InstallAccepted);
                Publish();
                progress?.Report(updates.Progress);
                return true;
            }

            updates.Fail(AppStrings.Get("Parity.WindowsRefusedTheUpdatePackage", AppStrings.Get("Parity.WindowsRefusedTheUpdatePackage", "Windows refused the update package.")));
            Publish();
            progress?.Report(updates.Progress);
            return false;
        }
        catch (Exception exception)
        {
            updates.Fail(exception.Message);
            Publish();
            progress?.Report(updates.Progress);
            throw;
        }
    }

    private void Publish()
    {
        try
        {
            ProgressChanged?.Invoke(updates.Progress);
        }
        catch (Exception exception)
        {
            StartupLog.Write("update-progress", exception);
        }
    }
}
