using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>Read-only host state for the Diagnostics destination; no vehicle data crosses over.</summary>
    private DiagnosticsSnapshot BuildDiagnosticsSnapshot()
    {
        if (providers is null || accounts is null)
        {
            return DiagnosticsSnapshot.Unavailable(DiagnosticsAvailability.NoServices);
        }

        // Connected and SignedIn are distinct signals, but Connected is the Accounts
        // destination's own outcome (ReadSettingsAccountHealth), not fleet discovery: the
        // two surfaces must never disagree about one provider in the same session. SignedIn
        // stays the remembered-account list. Accounts restored from a grant stored before
        // that list existed are not remembered, so their fleet account ids are consulted
        // through the same health outcome too; fleet presence alone never marks Connected.
        var signedInAccounts = accounts.Accounts;
        var discoveredVehicles = providers.Fleet.Vehicles;
        var statuses = providers.Providers.Select(provider =>
        {
            var listed = signedInAccounts
                .Where(account => string.Equals(
                    account.Provider, provider, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var fleetAccountIds = discoveredVehicles
                .Where(vehicle => string.Equals(
                    vehicle.Provider, provider, StringComparison.OrdinalIgnoreCase))
                .Select(vehicle => vehicle.AccountId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(accountId => listed.All(account => !string.Equals(
                    account.AccountId, accountId, StringComparison.OrdinalIgnoreCase)));
            var healths = listed
                .Select(account => ReadSettingsAccountHealth(account.Provider, account.AccountId).State)
                .Concat(fleetAccountIds.Select(
                    accountId => ReadSettingsAccountHealth(provider, accountId).State));
            return DiagnosticsProviderStatus.FromAccountHealth(
                provider, listed.Length > 0, healths);
        })
            .ToList();
        var retryAt = lastSnapshot?.Result.Reading?.RetryAt;
        var remaining = retryAt - DateTimeOffset.UtcNow;
        return new DiagnosticsSnapshot(
            statuses,
            lastSnapshot?.Result.Reading?.Snapshot?.FetchedAt,
            remaining is { TotalSeconds: > 0 } delay
                ? (int)Math.Min(int.MaxValue, Math.Ceiling(delay.TotalSeconds)) : null);
    }

    /// <summary>
    /// The reader's clock cycle for tray times: 24-hour unless Settings → General Time Format
    /// chose 12-hour.
    /// </summary>
    private ClockCycle ReaderClock() =>
        preferences?.Get(PreferenceKeys.TimeFormat) == "12h" ? ClockCycle.TwelveHour : ClockCycle.TwentyFourHour;

    /// <summary>Reads a boolean preference, failing closed and logging a transient store error.</summary>
    private bool PreferenceFlag(PreferenceDescriptor<bool> descriptor)
    {
        try
        {
            return preferences?.Get(descriptor) ?? false;
        }
        catch (Exception exception)
        {
            StartupLog.Write("preference-read-" + descriptor.Key, exception);
            return false;
        }
    }

    /// <summary>The reader's low-battery threshold; an absent or unreadable store uses the default.</summary>
    private int LowBatteryLimit()
    {
        try
        {
            return preferences?.Get(SettingsPreferences.LowBatteryThreshold)
                ?? SettingsPreferences.LowBatteryThreshold.Default;
        }
        catch (Exception exception)
        {
            StartupLog.Write("low-battery-threshold", exception);
            return SettingsPreferences.LowBatteryThreshold.Default;
        }
    }

    /// <summary>Reprojects the last reading so a changed setting shows without a vehicle read.</summary>
    private void PresentSettingsChange()
    {
        // Consent is granted only in Settings, which raises this event; apply it before presenting.
        var previouslyGranted = commands?.IsOptedIn() == true;
        SyncRemoteCommandConsent();
        if (!previouslyGranted && commands?.IsOptedIn() == true && session?.SelectedScope() is not null)
        {
            OnRefreshRequested();
        }

        ApplyInterfaceLanguage();
        ApplyTrayAnimations();
        ShellPresetChanged?.Invoke(CurrentShellPreset);
        if (lastSnapshot is { } previous)
        {
            var snapshot = Project(previous.Result, previous.History);
            Present(snapshot);
            // A newly chosen render angle is fetched now rather than at the next refresh.
            RequestCarImage(previous.Result);
        }

        // Planner consents may have changed even when there is no snapshot to re-project.
        UpdateKeepAwake();
        ReloadChargingPlanner();
        ApplyConfiguredHotkeys();
        panelController?.SetFloatingAutoShow(
            TryGetPreference(PreferenceKeys.FloatingChargingPanel, false));
        window?.UpdateSettingsDiagnostics(BuildDiagnosticsSnapshot());
    }

    /// <summary>
    /// Copies values between preference spellings that changed after a Windows build shipped.
    /// The old erase key stays in step until every reader uses the renamed one; the garage order
    /// and the settings transfer already use the macOS names directly.
    /// </summary>
    private void MigrateSettingsAliases()
    {
        if (preferences is { } store)
        {
            SettingsParityPreferences.MigrateEraseHistoryKey(store);
        }
    }

    /// <summary>The stored panel size and content density the host applies to its shell.</summary>
    public ShellLayoutPreset CurrentShellPreset => new(
        TryGetPreference(PreferenceKeys.PanelSize, "standard"),
        TryGetPreference(PreferenceKeys.ContentDensity, "standard"));

    /// <summary>The home-charger setup host the reader's settings can bind to.</summary>
    public HomeAssistantSessionHost? HomeAssistantSession => homeAssistantSession;

    /// <summary>True when the reader asked to hide VIN, plate and coordinate text.</summary>
    public bool PrivacyRedactionEnabled =>
        TryGetPreference(PreferenceKeys.PrivacyRedactionEnabled, false);
}
