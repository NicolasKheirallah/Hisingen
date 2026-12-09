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

/// <summary>What the Log page may read from the real stores for one car.</summary>
internal sealed record ShellHistoryData(
    IReadOnlyList<TelemetrySample> Samples,
    IReadOnlyList<DetectedTrip> Trips,
    IReadOnlyList<HistoryChargingSession> Sessions,
    string? ReadError,
    IReadOnlyList<LogSessionDetail>? SessionDetails = null,
    IReadOnlyList<OdometerSample>? OdometerSamples = null,
    IReadOnlyList<LogMeterReading>? BatteryHealthReadings = null,
    IReadOnlyList<LogAuditRow>? CommandAudit = null);

/// <summary>The stored shell sizing preferences the host applies to its window and panel.</summary>
public sealed record ShellLayoutPreset(string PanelSize, string ContentDensity);

/// <summary>The account context passed to the one-time setup pass; no credential is included.</summary>
public sealed record SetupPassLaunch(string Provider, string AccountLabel);

/// <summary>
/// The host's single per-refresh projection. Read surfaces only apply it; they never fetch,
/// interpret a missing key or fall back to a zero. Every nullable member means not reported.
/// </summary>
internal sealed record ShellSnapshot(
    SessionRefreshResult Result,
    NowVehicleSnapshot Now,
    TrayStatusInputs Tray,
    TrayMenuInputs TrayMenu,
    CompactReadouts Compact,
    FactoryBuild? Build,
    VehicleSpecifications? Specifications,
    IReadOnlySet<SpecificationCategory> Supported,
    PlanFigures? Figures,
    IReadOnlyList<PlanSchedule>? Schedules,
    ShellHistoryData History,
    bool SignedIn,
    IReadOnlySet<string> EnabledFeatures,
    string? Notice,
    DepartureAssessment? Readiness = null,
    ChargingPlannerViewModel? Planner = null,
    HomeChargerViewModel? HomeCharger = null,
    CommandReceiptViewModel? Receipt = null,
    Uri? VehicleImage = null,
    Views.Car.CarInfoDetails? CarDetails = null)
{
    public bool Selected => Result.Selected;
}
