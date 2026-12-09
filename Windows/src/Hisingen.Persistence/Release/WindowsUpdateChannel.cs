namespace Hisingen.Persistence.Release;

public enum WindowsPackageArchitecture
{
    X64,
    Arm64
}

public sealed record WindowsPackageIdentity(
    string Name,
    string Publisher,
    WindowsPackageArchitecture Architecture)
{
    public bool IsValid =>
        string.Equals(Name, WindowsUpdateChannel.PackageName, StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(Publisher)
        && Publisher.TrimStart().StartsWith("CN=", StringComparison.OrdinalIgnoreCase)
        && Publisher.IndexOfAny(['\r', '\n']) < 0
        && Enum.IsDefined(Architecture);

    public bool Matches(WindowsPackageIdentity expected) =>
        IsValid && expected.IsValid
        && string.Equals(Name, expected.Name, StringComparison.Ordinal)
        && string.Equals(Publisher, expected.Publisher, StringComparison.Ordinal)
        && Architecture == expected.Architecture;
}

public sealed record WindowsUpdateChannelBinding(
    Uri Source,
    WindowsPackageIdentity Identity);

public enum WindowsUpdateState
{
    Unavailable,
    Ready,
    Checking,
    Current,
    UpdateAvailable,
    Deferred,
    Installing,
    Submitted,
    Failed
}

public enum WindowsUpdateEvent
{
    CheckStarted,
    CheckFoundNoUpdate,
    CheckFoundUpdate,
    CheckFailed,
    InstallDeferred,
    InstallStarted,
    InstallAccepted,
    InstallFailed,
    Reset
}

public readonly record struct WindowsUpdateTransition(
    bool Accepted,
    WindowsUpdateState State,
    WindowsUpdateEvent Event,
    string Reason)
{
    public bool IsTransition => Accepted;
}

public static class WindowsUpdateChannel
{
    public const string PinFileName = "app-installer-uri.txt";
    public const string PackageName = "Hisingen.Windows";
    public const string NoChannelLabel = "No update channel";

    /// <summary>The channel the running package was bound to, for the Settings footer.</summary>
    public static string InstalledChannelLabel { get; private set; } = NoChannelLabel;

    public static void RememberInstalledChannel(Uri? source)
    {
        InstalledChannelLabel = LabelFor(source);
    }

    /// <summary>A short label naming the architecture and installer the pinned URI selects.</summary>
    public static string LabelFor(Uri? source)
    {
        if (source is null || !IsSafeChannel(source))
        {
            return NoChannelLabel;
        }

        if (HasArchitecture(source, WindowsPackageArchitecture.Arm64))
        {
            return "arm64 App Installer";
        }

        return HasArchitecture(source, WindowsPackageArchitecture.X64)
            ? "x64 App Installer"
            : NoChannelLabel;
    }

    public static bool Matches(Uri? registered, string? pin) =>
        registered?.IsAbsoluteUri == true
        && IsSafeChannel(registered)
        && Uri.TryCreate(pin?.Trim(), UriKind.Absolute, out var pinned)
        && IsSafeChannel(pinned)
        && string.Equals(pinned.AbsoluteUri, registered.AbsoluteUri, StringComparison.Ordinal);

    public static bool Matches(Uri? registered, string? pin, WindowsPackageArchitecture architecture) =>
        Matches(registered, pin) && HasArchitecture(registered!, architecture);

    /// <summary>
    /// Validates the complete production updater seam. The returned binding is the only channel
    /// an updater may use; null means packaged identity, host architecture or pinned channel did
    /// not match. Publisher content remains signature-bound by Windows, while this layer checks
    /// its distinguished-name shape and rejects line/control smuggling.
    /// </summary>
    public static WindowsUpdateChannelBinding? BindInstalledPackage(
        string? packageName,
        string? packagePublisher,
        string? packageArchitecture,
        string? runtimeArchitecture,
        Uri? registeredChannel,
        string? pinnedChannel)
    {
        if (!TryParseArchitecture(packageArchitecture, out var packageArch)
            || !TryParseArchitecture(runtimeArchitecture, out var runtimeArch)
            || packageArch != runtimeArch
            || !Matches(registeredChannel, pinnedChannel, packageArch))
        {
            return null;
        }

        var identity = new WindowsPackageIdentity(packageName ?? string.Empty,
            packagePublisher ?? string.Empty, packageArch);
        return identity.IsValid
            ? new WindowsUpdateChannelBinding(registeredChannel!, identity)
            : null;
    }

    public static bool IsSafeChannel(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment)
        && uri.AbsolutePath.EndsWith(".appinstaller", StringComparison.OrdinalIgnoreCase);

    public static bool HasArchitecture(Uri uri, WindowsPackageArchitecture architecture)
    {
        if (!Enum.IsDefined(architecture))
        {
            return false;
        }

        var token = architecture == WindowsPackageArchitecture.Arm64 ? "arm64" : "x64";
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(segment => string.Equals(segment, token, StringComparison.OrdinalIgnoreCase))
            && !segments.Any(segment => string.Equals(
                segment, token == "x64" ? "arm64" : "x64", StringComparison.OrdinalIgnoreCase));
    }

    public static WindowsUpdateTransition Transition(WindowsUpdateState state, WindowsUpdateEvent @event)
    {
        var next = @event switch
        {
            WindowsUpdateEvent.Reset when state != WindowsUpdateState.Unavailable => WindowsUpdateState.Ready,
            WindowsUpdateEvent.CheckStarted when state is WindowsUpdateState.Ready
                or WindowsUpdateState.Current or WindowsUpdateState.Deferred or WindowsUpdateState.Failed =>
                WindowsUpdateState.Checking,
            WindowsUpdateEvent.CheckFoundNoUpdate when state == WindowsUpdateState.Checking =>
                WindowsUpdateState.Current,
            WindowsUpdateEvent.CheckFoundUpdate when state == WindowsUpdateState.Checking =>
                WindowsUpdateState.UpdateAvailable,
            WindowsUpdateEvent.CheckFailed when state == WindowsUpdateState.Checking =>
                WindowsUpdateState.Failed,
            WindowsUpdateEvent.InstallDeferred when state == WindowsUpdateState.UpdateAvailable =>
                WindowsUpdateState.Deferred,
            // Failed is retryable on purpose: a refused download or install must not strand the
            // updater, so the same install event restarts from UpdateAvailable, Deferred or Failed.
            WindowsUpdateEvent.InstallStarted when state is WindowsUpdateState.UpdateAvailable
                or WindowsUpdateState.Deferred or WindowsUpdateState.Failed =>
                WindowsUpdateState.Installing,
            WindowsUpdateEvent.InstallAccepted when state == WindowsUpdateState.Installing =>
                WindowsUpdateState.Submitted,
            WindowsUpdateEvent.InstallFailed when state == WindowsUpdateState.Installing =>
                WindowsUpdateState.Failed,
            _ => (WindowsUpdateState?)null
        };

        return next is { } valid
            ? new WindowsUpdateTransition(true, valid, @event, string.Empty)
            : new WindowsUpdateTransition(
                false, state, @event, $"The update state cannot handle {@event} while {state}.");
    }

    private static bool TryParseArchitecture(
        string? raw, out WindowsPackageArchitecture architecture)
    {
        switch (raw?.Trim())
        {
            case { } text when text.Equals("x64", StringComparison.OrdinalIgnoreCase)
                || text.Equals("amd64", StringComparison.OrdinalIgnoreCase):
                architecture = WindowsPackageArchitecture.X64;
                return true;
            case { } text when text.Equals("arm64", StringComparison.OrdinalIgnoreCase)
                || text.Equals("aarch64", StringComparison.OrdinalIgnoreCase):
                architecture = WindowsPackageArchitecture.Arm64;
                return true;
            default:
                architecture = default;
                return false;
        }
    }
}
