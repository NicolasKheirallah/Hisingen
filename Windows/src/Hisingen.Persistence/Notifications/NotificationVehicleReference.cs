using System.Security.Cryptography;
using System.Text;

namespace Hisingen.Persistence.Notifications;

/// <summary>
/// The opaque car reference used in notification arguments, persisted claims and warning state.
/// It is a stable domain-separated SHA-256 prefix of the normalized VIN, so a process restart can
/// resolve the same car without putting the VIN in shell storage or a toast payload. The output is
/// not reversible and is not a credential: it names no account, provider or secret.
/// </summary>
public static class NotificationVehicleReference
{
    private const string Domain = "hisingen.notification.vehicle|";
    private const int PrefixBytes = 12;

    public static string ForVin(string? vin)
    {
        if (string.IsNullOrWhiteSpace(vin))
        {
            return string.Empty;
        }

        var normalized = vin.Trim().ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Domain + normalized));
        return "car-" + Convert.ToHexString(hash.AsSpan(0, PrefixBytes)).ToLowerInvariant();
    }

    /// <summary>True when the opaque reference was derived from this exact normalized VIN.</summary>
    public static bool Matches(string? reference, string? vin)
    {
        if (string.IsNullOrWhiteSpace(reference) || string.IsNullOrWhiteSpace(vin))
        {
            return false;
        }

        return string.Equals(reference.Trim(), ForVin(vin), StringComparison.Ordinal);
    }
}
