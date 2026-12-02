using Windows.ApplicationModel;

namespace Hisingen.App.Platform;

/// <summary>What this process can own for the <c>hisingen</c> protocol scheme.</summary>
internal enum OAuthProtocolRegistrationStatus
{
    /// <summary>No packaged identity: the unpackaged build registers nothing.</summary>
    Unsupported,

    /// <summary>A packaged identity owns the manifest extension. Callback dispatch is a separate host concern.</summary>
    Registered,

    /// <summary>A packaged identity exists but its activation registration could not be verified.</summary>
    Unavailable
}

/// <summary>
/// The packaged manifest owns the <c>hisingen</c> association. This lifecycle object only records
/// whether the package identity that enables that association is present; it never writes or
/// removes a per-user registry key. This keeps unpackaged builds fail-closed and lets packaged
/// activation use the OS-owned registration through upgrade, uninstall and repair.
/// </summary>
internal sealed class OAuthProtocolRegistration : IDisposable
{
    public OAuthProtocolRegistrationStatus Status { get; private set; } =
        OAuthProtocolRegistrationStatus.Unsupported;

    /// <summary>True only while a packaged identity owns the manifest registration.</summary>
    public bool IsRegistered => Status == OAuthProtocolRegistrationStatus.Registered;

    public OAuthProtocolRegistrationStatus Register()
    {
        try
        {
            Status = HasPackagedIdentity()
                ? OAuthProtocolRegistrationStatus.Registered
                : OAuthProtocolRegistrationStatus.Unsupported;
        }
        catch
        {
            Status = OAuthProtocolRegistrationStatus.Unavailable;
        }

        return Status;
    }

    public void Dispose()
    {
        Status = OAuthProtocolRegistrationStatus.Unsupported;
    }

    internal static bool HasPackagedIdentity()
    {
        try
        {
            return !string.IsNullOrEmpty(Package.Current.Id.FamilyName);
        }
        catch (Exception)
        {
            // Unpackaged launch: Package.Current has no identity to read.
            return false;
        }
    }
}
