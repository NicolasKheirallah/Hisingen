namespace Hisingen.Domain;

/// <summary>An identity or location row the tray may offer beside the command rows.</summary>
public enum TrayIdentityAction
{
    CopyVin,
    OpenParkingInMaps,
    OpenHistory
}

/// <summary>
/// Everything the identity rows need. A null VIN or coordinate means the provider did not report
/// it, never an empty value that would still be offered.
/// </summary>
public readonly record struct TrayIdentityActionInputs(
    string? Vin,
    bool PrivacyRedaction,
    bool LocationEnabled,
    double? Latitude,
    double? Longitude);

/// <summary>
/// P2-03: the tray's optional identity rows. Privacy redaction withholds both the VIN and the
/// precise location, and a coordinate that is missing, out of range or the (0,0) placeholder
/// never becomes a maps handoff. History carries no identity in its label, so it stays available.
/// </summary>
public static class TrayIdentityActions
{
    public static IReadOnlyList<TrayIdentityAction> Offered(in TrayIdentityActionInputs inputs)
    {
        var actions = new List<TrayIdentityAction>(3);
        if (CanCopyVin(inputs))
        {
            actions.Add(TrayIdentityAction.CopyVin);
        }

        if (CanOpenParkingInMaps(inputs))
        {
            actions.Add(TrayIdentityAction.OpenParkingInMaps);
        }

        actions.Add(TrayIdentityAction.OpenHistory);
        return actions;
    }

    public static bool CanCopyVin(in TrayIdentityActionInputs inputs) =>
        !inputs.PrivacyRedaction && !string.IsNullOrWhiteSpace(inputs.Vin);

    public static bool CanOpenParkingInMaps(in TrayIdentityActionInputs inputs) =>
        !inputs.PrivacyRedaction
        && inputs.LocationEnabled
        && HasCoordinates(inputs.Latitude, inputs.Longitude);

    public static bool HasCoordinates(double? latitude, double? longitude) =>
        latitude is >= -90d and <= 90d
        && longitude is >= -180d and <= 180d
        && !(Math.Abs(latitude.Value) < 0.0001 && Math.Abs(longitude.Value) < 0.0001);
}

/// <summary>
/// P2-02: the tray update row stays visible until the update is installed (a later check finds
/// none) or the reader dismisses the notice. Dismissal hides only the notice, not the next
/// explicit check.
/// </summary>
public static class TrayUpdateNoticePolicy
{
    public static bool Shows(bool updateAvailable, bool dismissed) => updateAvailable && !dismissed;
}

/// <summary>
/// P2-14/P3-01: a packaged launch already owns the package AUMID, so the jump list must use it
/// rather than the unpackaged id. A packaged process that cannot read its AUMID reports null so
/// the caller can skip SetAppID instead of splitting the shell identity.
/// </summary>
public static class JumpListIdentity
{
    public const string UnpackagedAppId = "Hisingen.Windows";

    public static string? AppUserModelId(bool packaged, string? packagedAppUserModelId) =>
        packaged
            ? string.IsNullOrWhiteSpace(packagedAppUserModelId) ? null : packagedAppUserModelId.Trim()
            : UnpackagedAppId;
}
