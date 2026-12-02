using Hisingen.Persistence.Preferences;

namespace Hisingen.Persistence.Lifecycle;

/// <summary>
/// Per-user startup registration behind an interface, so the registry stays in the App layer and
/// tests use a fake. Values are REG_SZ strings. A missing value is reported as null, not as an error.
/// </summary>
public interface IStartupRegistry
{
    /// <summary>Returns the command stored under <paramref name="name"/>, or null when there is none.</summary>
    string? GetRunValue(string name);

    /// <summary>Creates or replaces the command stored under <paramref name="name"/>.</summary>
    void SetRunValue(string name, string command);

    /// <summary>Removes the value. Removing an absent value succeeds.</summary>
    void DeleteRunValue(string name);
}

/// <summary>Outcome of a launch-at-login change or reconciliation.</summary>
/// <param name="Succeeded">True when the registry reached the requested state.</param>
/// <param name="IsEnabled">The confirmed registry state, or the last stored state when the registry could not be read.</param>
/// <param name="FailureReason">A message for the user when the change failed; otherwise null.</param>
public readonly record struct LaunchAtLoginResult(bool Succeeded, bool IsEnabled, string? FailureReason);

/// <summary>
/// Keeps the Windows startup entry and the launch_at_login preference in agreement. The registry
/// decides whether Windows starts the app. After every change the preference is rewritten to the
/// state the registry confirms. Matches LaunchAtLoginController.swift: an existing entry while the
/// preference is off restores the preference instead of removing the entry, and an entry that points
/// at another executable path is repaired.
/// </summary>
public sealed class LaunchAtLoginController
{
    public const string RunValueName = "Hisingen";

    private readonly IStartupRegistry registry;
    private readonly PreferencesStore preferences;
    private readonly string command;

    public LaunchAtLoginController(IStartupRegistry registry, PreferencesStore preferences, string executablePath)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (executablePath.Contains('"'))
        {
            throw new ArgumentException("The executable path must not contain a double quote.", nameof(executablePath));
        }

        this.registry = registry;
        this.preferences = preferences;
        command = $"\"{executablePath}\"";
    }

    /// <summary>True when the Run entry launches this executable. Unreadable state reads as false.</summary>
    public bool IsEnabled => TryReadEnabled(out _) == true;

    /// <summary>Adds or removes the Run entry, then records the confirmed state in the preference.</summary>
    public LaunchAtLoginResult SetEnabled(bool enabled)
    {
        string? failure = null;
        try
        {
            if (enabled)
            {
                registry.SetRunValue(RunValueName, command);
            }
            else
            {
                registry.DeleteRunValue(RunValueName);
            }
        }
        catch (Exception ex) when (IsRegistryFailure(ex))
        {
            failure = ex.Message;
        }

        return Settle(enabled, failure);
    }

    /// <summary>
    /// Brings the registry in line with the stored intent at startup. Repairs a missing or stale
    /// entry when the intent is on, and adopts an existing entry when the intent is off.
    /// </summary>
    public LaunchAtLoginResult Reconcile()
    {
        string? current;
        try
        {
            current = registry.GetRunValue(RunValueName);
        }
        catch (Exception ex) when (IsRegistryFailure(ex))
        {
            // The state is unknown, so the stored intent stays as it is and the next start can retry.
            return new LaunchAtLoginResult(false, StoredIntent(), ex.Message);
        }

        if (current is not null && PathMatches(current))
        {
            return Settle(true, null);
        }

        if (current is null && !StoredIntent())
        {
            return Settle(false, null);
        }

        return SetEnabled(true);
    }

    private LaunchAtLoginResult Settle(bool requested, string? failure)
    {
        var actual = TryReadEnabled(out var readFailure);
        if (actual is null)
        {
            return new LaunchAtLoginResult(false, StoredIntent(), failure ?? readFailure);
        }

        preferences.Set(PreferenceKeys.LaunchAtLogin, actual.Value);
        var reached = actual.Value == requested;
        var reason = failure ?? (reached ? null : "Windows did not keep the startup entry in the requested state.");
        return new LaunchAtLoginResult(failure is null && reached, actual.Value, reason);
    }

    private bool? TryReadEnabled(out string? failure)
    {
        try
        {
            failure = null;
            var current = registry.GetRunValue(RunValueName);
            return current is not null && PathMatches(current);
        }
        catch (Exception ex) when (IsRegistryFailure(ex))
        {
            failure = ex.Message;
            return null;
        }
    }

    private bool PathMatches(string value) =>
        string.Equals(value, command, StringComparison.OrdinalIgnoreCase);

    private bool StoredIntent() => preferences.Get(PreferenceKeys.LaunchAtLogin);

    private static bool IsRegistryFailure(Exception ex) => ex is IOException or UnauthorizedAccessException;
}
