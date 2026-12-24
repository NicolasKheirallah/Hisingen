using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.UI.Xaml;

namespace Hisingen.App.Views.Settings;

/// <summary>The outcome a host reports back for an action it owns. A failed or missing result
/// never becomes a success in the panel: the status stays explicit about what was verified.</summary>
public readonly record struct SettingsActionResult(
    bool Succeeded, string Message, IReadOnlyList<EnergySourceChoice>? Sources = null, string? SelectedSource = null)
{
    public static SettingsActionResult Ok(string message) => new(true, message);

    public static SettingsActionResult Fail(string message) => new(false, message);
}

/// <summary>What the host can prove about one account, without reading a secret into the panel.</summary>
public enum SettingsAccountHealthState
{
    Connected,
    ReadOnly,
    SignInRequired,
    Unavailable
}

/// <summary>A short, already-localized health line for one account row.</summary>
public readonly record struct AccountHealthSummary(
    SettingsAccountHealthState State, string Title, string Detail);

public enum SettingsAccountAction
{
    SignIn,
    ReSignIn,
    EditCredentials,
    TestConnection,
    SetActive,
    SignOut,
    Reauthorize,
    ForceLogin
}

public enum SettingsSignOutScope
{
    Account,
    Vehicle
}

/// <summary>
/// One account request carried to the host. Client fields are transient user input: the panel
/// never writes them to a preference, a diagnostic or a view field, and clears the password box
/// as soon as the event returns. The host is responsible for protected storage and for calling
/// SignInCoordinator; no token or success is implied by raising the event.
/// </summary>
public sealed class AccountActionArgs : EventArgs
{
    public required SettingsAccountAction Action { get; init; }
    public required string Provider { get; init; }
    public string AccountId { get; init; } = AccountSessions.DefaultAccountId;
    public string Vin { get; init; } = string.Empty;
    public string ClientId { get; init; } = string.Empty;
    public string ClientSecret { get; init; } = string.Empty;
    public string ApiKey { get; init; } = string.Empty;
    public SettingsSignOutScope Scope { get; init; } = SettingsSignOutScope.Account;
    public bool EraseLocalHistory { get; init; }
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }

    public override string ToString() =>
        $"AccountActionArgs({Action}, {Provider}, account=redacted, secret=redacted, apiKey=redacted)";
}

/// <summary>One provider scope as the host knows it. Granted is never inferred from a UI choice.</summary>
public readonly record struct AuthorizationScopeSummary(
    string Provider, string Scope, bool Granted, bool Restricted);

public enum SettingsHomeAssistantAction
{
    Connect,
    RefreshDiscovery,
    Erase
}

public sealed class HomeAssistantRequestArgs : EventArgs
{
    public required SettingsHomeAssistantAction Action { get; init; }
    public Uri? Address { get; init; }
    /// <summary>Transient token text from a masked box. Never persisted or logged by the panel.</summary>
    public string Token { get; init; } = string.Empty;
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }

    public override string ToString() => $"HomeAssistantRequestArgs({Action}, address=redacted, token=redacted)";
}

/// <summary>A charger and the entity mapping the reader chose. The mapping carries entity ids,
/// never a token; the host owns the pairing call into HomeAssistantClient.</summary>
public sealed class HomeAssistantPairArgs : EventArgs
{
    public required string ChargerId { get; init; }
    public required HomeChargerEntityMap Entities { get; init; }
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }
}

/// <summary>A token for the live grid-carbon line. Transient and masked; the host puts it in
/// protected storage and only reports whether one is now saved.</summary>
public sealed class GridCarbonKeyArgs : EventArgs
{
    public string Key { get; init; } = string.Empty;
    public bool Erase { get; init; }
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }

    public override string ToString() => "GridCarbonKeyArgs(key=redacted)";
}

public enum SettingsDataWipeScope
{
    Vehicle,
    Account,
    LocationEverywhere,
    DerivedOnly,
    Everything
}

public enum SettingsBackupAction
{
    ExportLocalBackup,
    RestoreLocalBackup,
    ImportMacHistory,
    Vacuum,
    Checkpoint
}

/// <summary>One backup or restore request. The file path is chosen by the panel; the host owns
/// the stores and reports the verified outcome.</summary>
public sealed class BackupActionArgs : EventArgs
{
    public required SettingsBackupAction Action { get; init; }
    public required string Path { get; init; }
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }
}

public sealed class DataWipeArgs : EventArgs
{
    public required SettingsDataWipeScope Scope { get; init; }
    public string Vin { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string AccountId { get; init; } = string.Empty;
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }
}

public enum SettingsHistoryDataset
{
    Trips,
    ChargingSessions,
    Telemetry,
    ChargingSamples,
    BatteryHealth,
    AirQuality,
    TyrePressure,
    Warnings,
    Connectivity,
    CabinClimate,
    Fuel,
    Maintenance,
    Activity
}

public sealed class HistoryExportArgs : EventArgs
{
    public required Hisingen.Persistence.Export.HistoryExportFormat Format { get; init; }
    public SettingsHistoryDataset? Dataset { get; init; }
    public bool IncludePreciseLocation { get; init; }
    public TripHistoryScope? Scope { get; init; }
    /// <summary>The file the host writes. The completion returns this path when it did.</summary>
    public string? DestinationPath { get; init; }
    public CancellationToken CancellationToken { get; init; }
    public TaskCompletionSource<string?>? Completion { get; init; }
}

public enum SettingsProviderAction
{
    Connect,
    Disconnect,
    Refresh,
    Select
}

public sealed record EnergySourceChoice(string Id, string Name);

public sealed class ProviderSetupArgs : EventArgs
{
    public required string Provider { get; init; }
    public required SettingsProviderAction Action { get; init; }
    public string? Login { get; init; }
    public string? Secret { get; init; }
    public string? SourceId { get; init; }
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }
}

public sealed class UpdateCheckArgs : EventArgs
{
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }
}

public sealed class AutomationRunArgs : EventArgs
{
    public required AutomationRule Rule { get; init; }
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }
}

public sealed class NotificationTestArgs : EventArgs
{
    public TaskCompletionSource<SettingsActionResult>? Completion { get; init; }
}

/// <summary>
/// Host-owned state the Settings sections render. The host fills these properties on the page;
/// a section never opens a transport, reads a secret or discovers a car itself. Empty state is
/// rendered honestly as unavailable rather than as an empty successful result.
/// </summary>
public sealed class SettingsServiceContext
{
    public Func<TripHistoryScope?>? SelectedScope { get; set; }
    public Func<Hisingen.Persistence.History.VehicleHistoryStore?>? CurrencyRepairStore { get; set; }
    public Action? ApplyGarageVisibility { get; set; }
    public Action? ApplyGaragePreferences { get; set; }
    public Action? RefreshEnergyPrices { get; set; }
    internal Func<VehicleCapabilityMatrix?>? ReadVehicleCapabilities { get; set; }
    public IReadOnlyList<ConnectedAccount> Accounts { get; set; } = [];

    public IReadOnlyList<FleetVehicle> Vehicles { get; set; } = [];

    /// <summary>The host's proof of an account's current health. Absent means the panel says so.</summary>
    public Func<string, string, AccountHealthSummary>? ReadAccountHealth { get; set; }

    public Func<(string Status, IReadOnlyList<AuthorizationScopeSummary> Grants)>? ReadRemoteStatus { get; set; }
    public event Action? RemoteStatusChanged;
    public void RefreshRemoteStatus() => RemoteStatusChanged?.Invoke();

    public HomeAssistantSessionHost? HomeAssistant { get; set; }

    /// <summary>Optional host-owned rule store. A default local store is used when absent.</summary>
    public AutomationRuleStore? AutomationRules { get; set; }

    /// <summary>
    /// Host-owned live readiness for a saved rule. Supplying it lets the editor name a missing
    /// capability, write grant or live authorization instead of only checking saved switches.
    /// </summary>
    public Func<AutomationRule, AutomationRuleReadiness>? AutomationReadiness { get; set; }

    /// <summary>Short, pre-formatted database statistics supplied by the host.</summary>
    public IReadOnlyList<string> DatabaseStatistics { get; set; } = [];

    /// <summary>Reads live file/page/row statistics when the panel opens or is refreshed.</summary>
    public Func<IReadOnlyList<string>>? DatabaseStatisticsSource { get; set; }

    /// <summary>Redacted API log lines supplied by the host for the inspector.</summary>
    public IReadOnlyList<string> ApiLogEntries { get; set; } = [];

    /// <summary>Clears the host's redacted API log. Absent means the clear action stays disabled.</summary>
    public Action? ClearApiLog { get; set; }

    /// <summary>False until a host supplies a real updater; Check now stays disabled with a reason.</summary>
    public bool UpdateCheckAvailable { get; set; }

    public event Action? Changed;

    public void Refresh() => Changed?.Invoke();
}
