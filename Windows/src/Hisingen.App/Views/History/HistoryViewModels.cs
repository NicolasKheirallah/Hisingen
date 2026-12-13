using System.ComponentModel;
using Hisingen.Domain;

namespace Hisingen.App.Views.History;

/// <summary>The record kinds the Log page can show as observed rows.</summary>
public enum LogObservationKind
{
    Fuel,
    Warning,
    AirCleaning,
    Activity,
    Tyre,
    AirQuality,
    CabinTemperature,
    Health,
    Battery,
    Other
}

/// <summary>
/// One observation supplied by the host. Every value is optional: an absent reading is rendered as
/// "Not reported by this vehicle", never as zero.
/// </summary>
public sealed record LogObservation(
    LogObservationKind Kind,
    DateTimeOffset Timestamp,
    string Title,
    string? Value = null,
    string? Note = null,
    double? Latitude = null,
    double? Longitude = null);

/// <summary>One charging sample used for a session's SoC, power and price bands.</summary>
public sealed record LogChargeSample(
    DateTimeOffset Timestamp,
    double? StateOfChargePercent = null,
    double? PowerKw = null,
    double? PricePerKwh = null,
    bool IsPaused = false,
    double? CurrentAmps = null,
    double? VoltageVolts = null,
    string? ChargingType = null);

/// <summary>Details a charging session may have. Nothing here is inferred when it is missing.</summary>
public sealed record LogSessionDetail(
    string SessionId,
    double? PeakPowerKw = null,
    double? PercentAdded = null,
    string? Note = null,
    double? OverstayFee = null,
    string? Currency = null,
    IReadOnlyList<string>? Anomalies = null,
    IReadOnlyList<LogChargeSample>? Samples = null,
    IReadOnlyList<HistoryChartBand>? CheapestSlots = null,
    int? OverstayBillableMinutes = null,
    int? OverstayGraceMinutes = null,
    string? OverstayRateText = null,
    string? OverstayCurrency = null,
    DateTimeOffset? OverstayCableOutAt = null);

/// <summary>A single odometer or battery-health reading with its source label.</summary>
public sealed record LogMeterReading(DateTimeOffset Timestamp, double Value, string Unit, string? Note = null);

/// <summary>One remote-command outcome for the audit card.</summary>
public sealed record LogAuditRow(
    DateTimeOffset Timestamp,
    string Command,
    string Outcome,
    double? LatencyMs = null,
    string? Failure = null);

/// <summary>How much of the period the recorder actually covered.</summary>
public sealed record LogRecordingCoverage(
    DateTimeOffset From,
    DateTimeOffset To,
    int SampledDays,
    int ExpectedDays,
    string? ConfidenceNote = null);

/// <summary>
/// Optional context the shell can apply to the Log page. The page works without it: every member
/// that stays unset renders an explicit "Not reported by this vehicle" state.
/// </summary>
public sealed class LogHistoryContext
{
    public string? Vin { get; set; }

    public string? VehicleName { get; set; }

    public bool LocationConsent { get; set; }

    public bool Offline { get; set; }

    public DateTimeOffset? LastRefreshAt { get; set; }

    public string? StaleReason { get; set; }

    public IReadOnlyList<LogObservation> Observations { get; set; } = Array.Empty<LogObservation>();

    public IReadOnlyList<LogSessionDetail> SessionDetails
    {
        get => sessionDetails;
        set => sessionDetails = value ?? Array.Empty<LogSessionDetail>();
    }

    /// <summary>
    /// The detail row for a session id, or null. The index is built once per assigned list, so a
    /// per-session lookup is constant time instead of a scan of every detail row. The first row
    /// for an id wins, matching the scan it replaces.
    /// </summary>
    public LogSessionDetail? FindSessionDetail(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return null;
        }

        lock (detailIndexGate)
        {
            if (!ReferenceEquals(detailIndexSource, sessionDetails) || detailIndex is null)
            {
                var index = new Dictionary<string, LogSessionDetail>(sessionDetails.Count, StringComparer.Ordinal);
                foreach (var detail in sessionDetails)
                {
                    if (detail is not null)
                    {
                        index.TryAdd(detail.SessionId, detail);
                    }
                }

                detailIndex = index;
                detailIndexSource = sessionDetails;
            }

            return detailIndex.GetValueOrDefault(sessionId);
        }
    }

    private readonly object detailIndexGate = new();
    private IReadOnlyList<LogSessionDetail> sessionDetails = Array.Empty<LogSessionDetail>();
    private IReadOnlyList<LogSessionDetail>? detailIndexSource;
    private Dictionary<string, LogSessionDetail>? detailIndex;

    public IReadOnlyList<OdometerSample> OdometerSamples { get; set; } = Array.Empty<OdometerSample>();

    public IReadOnlyList<FuelFill> FuelFills { get; set; } = Array.Empty<FuelFill>();

    public IReadOnlyList<LogMeterReading> BatteryHealthReadings { get; set; } = Array.Empty<LogMeterReading>();

    public IReadOnlyList<LogAuditRow> CommandAudit { get; set; } = Array.Empty<LogAuditRow>();

    public IReadOnlyList<MaintenanceEntry> Maintenance { get; set; } = Array.Empty<MaintenanceEntry>();

    public IReadOnlyList<AirQualityReading> AirQualityReadings { get; set; } = Array.Empty<AirQualityReading>();

    public IReadOnlyList<TyrePressureReading> TyrePressureReadings { get; set; } = Array.Empty<TyrePressureReading>();

    public IReadOnlyList<BatteryLevelPoint> BatteryLevels { get; set; } = Array.Empty<BatteryLevelPoint>();

    public IReadOnlyList<HistoryInsights.SoftwareChange> SoftwareChanges { get; set; } =
        Array.Empty<HistoryInsights.SoftwareChange>();

    public IReadOnlyList<HistoryInsights.SavedChargingLocation> SavedLocations { get; set; } =
        Array.Empty<HistoryInsights.SavedChargingLocation>();

    public IReadOnlyList<EnergyBreakdownReading> EnergyBreakdowns { get; set; } =
        Array.Empty<EnergyBreakdownReading>();

    public VehiclePowertrain Powertrain { get; set; } = VehiclePowertrain.Unknown;

    /// <summary>Provider-reported warranty limits, when this vehicle exposes them.</summary>
    public Warranty? Warranty { get; set; }

    /// <summary>The vehicle's own service countdown, when it reports one.</summary>
    public Service? Service { get; set; }

    public double? OdometerKm { get; set; }

    public LogRecordingCoverage? Coverage { get; set; }

    public string? DataConfidenceNote { get; set; }
}

/// <summary>A selectable filter value. Selection is notified even when unchanged so a clicked chip
/// can be put back when the page declines the choice.</summary>
public sealed class LogFilterChip : INotifyPropertyChanged
{
    private bool isSelected;

    public LogFilterChip(string key, string title)
    {
        Key = key;
        Title = title;
    }

    public string Key { get; }

    public string Title { get; }

    public bool IsSelected => isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetSelected(bool value)
    {
        isSelected = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
    }
}
