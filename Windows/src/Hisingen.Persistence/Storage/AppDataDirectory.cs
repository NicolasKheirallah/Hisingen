namespace Hisingen.Persistence.Storage;

/// <summary>
/// The one resolution of the app's per-user data directory, shared by the App composition root
/// and every default-path site in this assembly, so an override cannot split state between the
/// stores that pass a path explicitly and the ones that fall back to a default.
/// </summary>
public static class AppDataDirectory
{
    /// <summary>The developer override variable. When set to a non-empty value its trimmed
    /// value is the data directory itself (the folder that holds <c>history.sqlite3</c> and
    /// friends), not a parent to append <c>Hisingen</c> to.</summary>
    public const string OverrideVariable = "HISINGEN_DATA_DIR";

    /// <summary>The data directory for this process: the trimmed override when one is set,
    /// otherwise the historical <c>%LOCALAPPDATA%\Hisingen</c> location, byte-identical to
    /// before the override existed. Whoever controls the process environment therefore
    /// controls where data is read and written; that trust boundary is the same one as the
    /// existing environment-variable credential fallback, and the variable is a developer
    /// and offline-analysis facility, never a per-user setting.</summary>
    public static string Current => Resolve(
        Environment.GetEnvironmentVariable(OverrideVariable),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The pure resolution seam: a trimmed non-empty override wins outright, and any
    /// other value (null, empty, or whitespace only) keeps the default location.</summary>
    public static string Resolve(string? overrideValue, string localApplicationData)
    {
        ArgumentNullException.ThrowIfNull(localApplicationData);
        return !string.IsNullOrWhiteSpace(overrideValue)
            ? overrideValue.Trim()
            : Path.Combine(localApplicationData, "Hisingen");
    }

    /// <summary>Resolves a file or subfolder inside the current data directory.</summary>
    public static string Combine(params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return parts.Length == 0 ? Current : Path.Combine([Current, .. parts]);
    }
}
