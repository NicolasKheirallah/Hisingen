using System.Runtime.InteropServices;
using Hisingen.Persistence.Release;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace Hisingen.App.Platform;

internal sealed class WindowsPackageUpdater(Package package, Uri source)
{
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
            return binding is null
                ? null
                : new WindowsPackageUpdater(package, binding.Source);
        }
        catch (Exception exception)
        {
            StartupLog.Write("update-channel", exception);
            return null;
        }
    }

    public async Task<PackageUpdateAvailability> CheckAsync(CancellationToken cancellationToken)
    {
        var result = await package.CheckUpdateAvailabilityAsync().AsTask(cancellationToken);
        return result.Availability;
    }

    public async Task<bool> InstallAsync()
    {
        var manager = new PackageManager();
        var result = await manager.RequestAddPackageByAppInstallerFileAsync(source,
            AddPackageByAppInstallerOptions.ForceTargetAppShutdown, manager.GetDefaultPackageVolume());
        return result.ExtendedErrorCode is null;
    }
}
