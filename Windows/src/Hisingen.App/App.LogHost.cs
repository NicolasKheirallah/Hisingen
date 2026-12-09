using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;

namespace Hisingen.App;

/// <summary>
/// Host-side signals the Log page reads without owning preferences, receipts or backups. The page
/// still never opens a database: every member here delegates to the store or action the shell
/// already owns.
/// </summary>
public sealed partial class App
{
    /// <summary>The stored per-card History page sizes, read by Log on each projection.</summary>
    internal string? CurrentHistoryPageSizesJson
    {
        get
        {
            try
            {
                return preferences?.Get(SettingsPreferences.HistoryPageSizes);
            }
            catch (Exception exception)
            {
                StartupLog.Write("history-page-sizes", exception);
                return null;
            }
        }
    }

    /// <summary>True while the shell's own projection is in its refresh phase.</summary>
    internal bool IsRefreshInProgress => lastSnapshot?.Now.IsLoading == true;

    /// <summary>Runs the same whole-store backup action Settings uses, with the chosen path.</summary>
    internal Task<SettingsActionResult> ExportLocalBackupForLogAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return HandleBackupAction(new BackupActionArgs
        {
            Action = SettingsBackupAction.ExportLocalBackup,
            Path = path
        });
    }

    /// <summary>The saved ownership assumption for one car, or null when any input is unknown.</summary>
    internal DepreciationAssumption? ReadLogDepreciation(string? vin)
    {
        if (preferences is null)
        {
            return null;
        }

        try
        {
            var scope = LogPreferenceScope(vin);
            var assumption = LogReportPreferences.Parse(
                preferences.Get(LogReportPreferences.Ownership, scope));
            return assumption is { } owned
                && VehicleOwnership.Validate(owned, DateTimeOffset.Now) == VehicleOwnershipValidationCode.Valid
                ? owned
                : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-depreciation-read", exception);
            return null;
        }
    }

    /// <summary>Stores the ownership values only when the Domain validation accepts them.</summary>
    internal bool SaveLogDepreciation(string? vin, DepreciationAssumption assumption)
    {
        if (preferences is null)
        {
            return false;
        }

        try
        {
            var clean = assumption.Sanitized;
            if (VehicleOwnership.Validate(clean, DateTimeOffset.Now) != VehicleOwnershipValidationCode.Valid)
            {
                return false;
            }

            preferences.Set(LogReportPreferences.Ownership,
                LogReportPreferences.Serialize(clean), LogPreferenceScope(vin));
            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-depreciation-save", exception);
            return false;
        }
    }

    private static PreferenceScope LogPreferenceScope(string? vin) =>
        string.IsNullOrWhiteSpace(vin) ? PreferenceScope.Global : PreferenceScope.Vehicle(vin);
}
