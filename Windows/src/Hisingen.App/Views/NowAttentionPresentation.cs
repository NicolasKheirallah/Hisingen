using Hisingen.Domain;

namespace Hisingen.App.Views;

/// <summary>
/// One attention line and the Car section it opens; a null anchor is the Car page itself.
/// The kind is the stable half of the row identity used to dedupe against Exceptions:
/// identity is (kind, anchor target), never the rendered text alone.
/// </summary>
internal readonly record struct NowAttentionRow(string Text, string? AnchorId, NowAttentionKind? Kind = null)
{
    /// <summary>The (kind, target) identity, or null for a line no known kind claims.</summary>
    public (NowAttentionKind Kind, string? Target)? Identity =>
        Kind is { } kind ? (kind, AnchorId) : null;
}

/// <summary>
/// The localized labels behind the attention notice. The producer in the host and the page that
/// draws the rows share this table, so a label can never drift from the destination it opens.
/// </summary>
internal static class NowAttentionPresentation
{
    public static string Label(NowAttentionKind kind) => kind switch
    {
        NowAttentionKind.Alarm => Text("NowAttentionAlarm", "Alarm triggered"),
        NowAttentionKind.LowBattery => Text("NowAttentionBattery", "Battery is low"),
        NowAttentionKind.Tyres => Text("NowAttentionTyres", "Tyre pressure needs attention"),
        NowAttentionKind.Software => Text("NowAttentionSoftware", "Software update needs attention"),
        _ => Text("NowAttentionFreshness", "Readings may be out of date")
    };

    /// <summary>The notice text: one finding per line, in reading order.</summary>
    public static string Compose(IEnumerable<NowAttentionKind> kinds) =>
        string.Join("\n", kinds.Select(Label));

    /// <summary>
    /// Turns the notice text back into rows. An unrecognised line stays visible as a plain Car
    /// row rather than disappearing, so a future finding still gets the reader somewhere.
    /// </summary>
    public static IReadOnlyList<NowAttentionRow> Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var rows = new List<NowAttentionRow>();
        foreach (var line in value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = line.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var kind = KindFor(text);
            rows.Add(new(text, kind is { } found ? new NowAttentionFinding(found).CarAnchorId : null, kind));
        }

        return rows;
    }

    private static NowAttentionKind? KindFor(string text)
    {
        foreach (var kind in Enum.GetValues<NowAttentionKind>())
        {
            if (string.Equals(Label(kind), text, StringComparison.Ordinal))
            {
                return kind;
            }
        }

        return null;
    }

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);
}

/// <summary>One open panel and its reader-facing name.</summary>
public sealed record NowOpeningAttention(string Label, bool IsOpen);

/// <summary>One health or service warning and the Car section that explains it.</summary>
public sealed record NowHealthWarning(string Text, string AnchorId);

/// <summary>Every fact the exceptions card may draw. All are already known to be true.</summary>
public sealed record NowExceptionInputs(
    bool AlarmTriggered = false,
    bool? VehicleAvailable = null,
    string? ConnectivityReason = null,
    bool ServiceWarning = false,
    IReadOnlyList<string>? FluidWarnings = null,
    IReadOnlyList<NowOpeningAttention>? Openings = null,
    int TyresNeedingAttention = 0,
    IReadOnlyList<NowHealthWarning>? HealthWarnings = null,
    string? ClimateError = null,
    string? ClimateWarning = null,
    string? TimerSync = null,
    bool SoftwareFailed = false,
    bool SoftwareWarning = false);

/// <summary>
/// The macOS Exceptions card's row rules without SwiftUI. Every row names its own destination;
/// the card never invents a warning that the car did not report.
/// </summary>
public static class NowExceptionPresentation
{
    public static IReadOnlyList<NowDetailRow> Rows(NowExceptionInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var rows = new List<NowDetailRow>();
        if (inputs.AlarmTriggered)
        {
            rows.Add(new(Text("NowAttentionAlarm", "Alarm triggered"),
                "openings", IsWarning: true));
        }

        if (inputs.VehicleAvailable == false)
        {
            var reason = string.IsNullOrWhiteSpace(inputs.ConnectivityReason)
                ? Text("NowExceptionUnavailable", "Unavailable")
                : inputs.ConnectivityReason.Trim();
            rows.Add(new(Text("NowExceptionConnectivity", "Cloud connectivity") + " · " + reason,
                "connectivity", IsWarning: true));
        }

        if (inputs.ServiceWarning)
        {
            rows.Add(new(Text("NowExceptionService", "Service inspection") + " · "
                + Text("NowExceptionActionRequired", "Action required"), "service", IsWarning: true));
        }

        foreach (var fluid in inputs.FluidWarnings ?? [])
        {
            rows.Add(new(fluid + " · " + Text("NowExceptionLowLevel", "Low level"),
                "fluids", IsWarning: true));
        }

        foreach (var opening in inputs.Openings ?? [])
        {
            if (opening.IsOpen)
            {
                rows.Add(new(opening.Label + " · " + Text("NowExceptionOpen", "Open"),
                    "openings", IsWarning: true));
            }
        }

        if (inputs.TyresNeedingAttention > 0)
        {
            rows.Add(new(Text("NowExceptionTyres", "Tyre pressure") + " · "
                + string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    Text("NowExceptionTyreCount", "{0} tyre(s) need attention"),
                    inputs.TyresNeedingAttention), "tyres", IsWarning: true));
        }

        foreach (var warning in inputs.HealthWarnings ?? [])
        {
            rows.Add(new(warning.Text + " · " + Text("NowExceptionWarning", "Warning"),
                warning.AnchorId, IsWarning: true));
        }

        if (!string.IsNullOrWhiteSpace(inputs.ClimateError))
        {
            rows.Add(new(Text("NowExceptionClimate", "Climate system") + " · " + inputs.ClimateError.Trim(),
                "climate", IsWarning: true));
        }

        if (!string.IsNullOrWhiteSpace(inputs.ClimateWarning))
        {
            rows.Add(new(Text("NowExceptionClimateWarning", "Climate warning") + " · "
                + inputs.ClimateWarning.Trim(), "climate", IsWarning: true));
        }

        if (!string.IsNullOrWhiteSpace(inputs.TimerSync))
        {
            rows.Add(new(Text("NowExceptionTimerSync", "Timer sync") + " · " + inputs.TimerSync.Trim(),
                "controls-ota", IsWarning: true, ViewSurface.Plan));
        }

        if (inputs.SoftwareFailed)
        {
            rows.Add(new(Text("NowExceptionSoftware", "Vehicle software") + " · "
                + Text("NowExceptionUpdateFailed", "Update failed"), "ota", IsWarning: true));
        }
        else if (inputs.SoftwareWarning)
        {
            // Same (Software, "ota") identity as a failed update: one software row, not two.
            rows.Add(new(Text("NowWarning.softwareWarning", "Software warning") + " · "
                + Text("NowExceptionWarning", "Warning"), "ota", IsWarning: true));
        }

        return rows;
    }

    /// <summary>
    /// Rows with duplicates of the Attention card removed. Only when both cards are placed:
    /// with a single card placed nothing is suppressed. Stable identity is (kind, target) —
    /// Tyres→"tyres", Software→"ota", Alarm→"openings"; an exception row carries an identity
    /// only through that mapping, so an open-door row (also "openings") or a low-voltage
    /// health warning (also "battery-health") is never suppressed by anchor alone.
    /// </summary>
    public static IReadOnlyList<NowDetailRow> Rows(
        NowExceptionInputs inputs,
        IEnumerable<NowAttentionKind> attentionKinds,
        bool attentionPlaced,
        bool exceptionsPlaced) =>
        DedupeAgainstAttention(Rows(inputs), attentionKinds, attentionPlaced, exceptionsPlaced);

    /// <summary>Suppresses exception rows already represented in Attention; same placement rule as the Rows overload.</summary>
    public static IReadOnlyList<NowDetailRow> DedupeAgainstAttention(
        IReadOnlyList<NowDetailRow> exceptionRows,
        IEnumerable<NowAttentionKind> attentionKinds,
        bool attentionPlaced,
        bool exceptionsPlaced)
    {
        ArgumentNullException.ThrowIfNull(exceptionRows);
        ArgumentNullException.ThrowIfNull(attentionKinds);
        if (!attentionPlaced || !exceptionsPlaced)
        {
            return exceptionRows;
        }

        var represented = attentionKinds
            .Select(kind => (kind, (string?)new NowAttentionFinding(kind).CarAnchorId))
            .ToHashSet();
        return exceptionRows
            .Where(row => AttentionKindOf(row) is not { } kind
                || !represented.Contains((kind, (string?)row.AnchorId)))
            .ToArray();
    }

    /// <summary>
    /// Routes plain warning lines to the Car or Plan section that explains them, for producers
    /// that only hold text lines. Known lines match the labels the warnings producer writes;
    /// an unrecognised line keeps a null anchor (the Car page), never disappears.
    /// </summary>
    public static IReadOnlyList<NowDetailRow> FallbackRows(IReadOnlyList<string> plainLines)
    {
        ArgumentNullException.ThrowIfNull(plainLines);
        var rows = new List<NowDetailRow>();
        foreach (var raw in plainLines)
        {
            var line = raw?.Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            rows.Add(FallbackRow(line));
        }

        return rows;
    }

    private static NowAttentionKind? AttentionKindOf(NowDetailRow row)
    {
        if (row.Destination != ViewSurface.Car)
        {
            return null;
        }

        return row.AnchorId switch
        {
            "tyres" => NowAttentionKind.Tyres,
            "ota" => NowAttentionKind.Software,
            "openings" when row.Text.Contains(
                NowAttentionPresentation.Label(NowAttentionKind.Alarm), StringComparison.OrdinalIgnoreCase)
                => NowAttentionKind.Alarm,
            _ => null
        };
    }

    private static NowDetailRow FallbackRow(string line)
    {
        // Suffix-bearing lines first: the bare labels they start with differ from their anchors.
        if (line.StartsWith(Text("NowExceptionTyres", "Tyre pressure"), StringComparison.Ordinal))
        {
            return new(line, "tyres", IsWarning: true);
        }

        if (line.StartsWith(Text("NowExceptionConnectivity", "Cloud connectivity"), StringComparison.Ordinal))
        {
            return new(line, "connectivity", IsWarning: true);
        }

        if (line.StartsWith(Text("NowExceptionSoftware", "Vehicle software"), StringComparison.Ordinal))
        {
            return new(line, "ota", IsWarning: true);
        }

        var failedLightsPrefix = Text("NowWarning.FailedLights", "Lamp failure: {0}").Split('{')[0].Trim();
        if (failedLightsPrefix.Length > 0
            && line.StartsWith(failedLightsPrefix, StringComparison.Ordinal))
        {
            return new(line, "lighting", IsWarning: true);
        }

        // Exact lines keyed by their producers (the App.Now warnings and the exception rows
        // above): matching through those same keys lets a localized producer line still route.
        if (string.Equals(
            line, Text("NowOpeningsWarning", "A door, window or lid is open"), StringComparison.Ordinal))
        {
            return new(line, "openings", IsWarning: true);
        }

        if (string.Equals(
            line, Text("NowExceptionClimate", "Climate system"), StringComparison.Ordinal))
        {
            return new(line, "climate", IsWarning: true);
        }

        if (string.Equals(
            line, Text("NowExceptionClimateWarning", "Climate warning"), StringComparison.Ordinal))
        {
            return new(line, "climate", IsWarning: true);
        }

        if (string.Equals(
            line, Text("NowExceptionTimerSync", "Timer sync"), StringComparison.Ordinal))
        {
            return new(line, "controls-ota", IsWarning: true, ViewSurface.Plan);
        }

        foreach (var (key, fallback, anchor, destination) in ExactFallbacks)
        {
            if (string.Equals(line, Text(key, fallback), StringComparison.Ordinal))
            {
                return new(line, anchor, IsWarning: true, destination);
            }
        }

        return new(line, IsWarning: true);
    }

    private static readonly (string Key, string Fallback, string Anchor, ViewSurface Destination)[] ExactFallbacks =
    [
        ("NowWarning.serviceWarning", "Service due", "service", ViewSurface.Car),
        ("NowWarning.brakeFluidWarning", "Brake fluid warning", "fluids", ViewSurface.Car),
        ("NowWarning.coolantWarning", "Coolant warning", "fluids", ViewSurface.Car),
        ("NowWarning.oilWarning", "Oil warning", "fluids", ViewSurface.Car),
        ("NowWarning.washerFluidWarning", "Washer fluid warning", "fluids", ViewSurface.Car),
        ("NowWarning.lowVoltageBatteryWarning", "Low-voltage battery warning", "battery-health", ViewSurface.Car),
        ("NowWarning.softwareWarning", "Software warning", "ota", ViewSurface.Car)
    ];

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);
}

/// <summary>
/// The macOS <c>VolvoCommandAccessibilityDTO.reason</c> sentences for the four codes Volvo
/// names for an unavailable car. An unrecognised code maps to null, so the caller keeps its
/// existing generic unavailable wording instead of showing an invented or raw token.
/// </summary>
public static class VolvoAvailabilityReasonText
{
    public static string? ForCode(string? code) => code?.Trim().ToUpperInvariant() switch
    {
        "NO_INTERNET" => Text("VolvoAvailabilityReason.NoInternet", "Vehicle has no internet connection"),
        "POWER_SAVING_MODE" => Text("VolvoAvailabilityReason.PowerSavingMode", "Vehicle is in power-saving mode"),
        "CAR_IN_USE" => Text("VolvoAvailabilityReason.CarInUse", "Vehicle is currently in use"),
        "OTA_INSTALLATION_IN_PROGRESS" => Text("VolvoAvailabilityReason.OtaInProgress", "Software update in progress"),
        _ => null
    };

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);
}

/// <summary>
/// Tyre pressure temperature scaling, ported from the source domain helper. A gauge reading is
/// adjusted through standard atmosphere; the card only writes the note when the air is 10 °C or
/// more from the 20 °C reference and at least one tyre supplied a pressure.
/// </summary>
public static class NowTyreTemperature
{
    public const double ReferenceCelsius = 20d;
    public const double NoteThresholdCelsius = 10d;
    public const double AtmosphereKilopascals = 101.325d;

    public static double? EquivalentKilopascals(
        double gaugeKilopascals, double celsius, double referenceCelsius = ReferenceCelsius)
    {
        if (!double.IsFinite(gaugeKilopascals) || gaugeKilopascals <= 0
            || !double.IsFinite(celsius) || !double.IsFinite(referenceCelsius)
            || celsius <= -273.15 || referenceCelsius <= -273.15)
        {
            return null;
        }

        var absolute = gaugeKilopascals + AtmosphereKilopascals;
        var scaled = absolute * (referenceCelsius + 273.15) / (celsius + 273.15);
        return scaled - AtmosphereKilopascals;
    }

    public static double? Shift(double gaugeKilopascals, double celsius) =>
        EquivalentKilopascals(gaugeKilopascals, celsius) is { } equivalent
            ? gaugeKilopascals - equivalent
            : null;

    public static double? Note(IReadOnlyList<double> tyreKilopascals, double? ambientCelsius)
    {
        if (ambientCelsius is not { } ambient || !double.IsFinite(ambient)
            || Math.Abs(ambient - ReferenceCelsius) < NoteThresholdCelsius)
        {
            return null;
        }

        var shifts = tyreKilopascals
            .Select(kpa => Shift(kpa, ambient))
            .Where(shift => shift.HasValue)
            .Select(shift => shift!.Value)
            .ToArray();
        return shifts.Length == 0 ? null : shifts.Average();
    }
}

/// <summary>Charging tokens and durations shared by the host projection and the card.</summary>
public static class NowChargingText
{
    public static string? Type(double? code) => code switch
    {
        1 => Text("NowChargingTypeNone", "None"),
        2 => "AC",
        3 => "DC",
        4 => Text("NowChargingTypeWireless", "Wireless"),
        _ => null
    };

    public static string? PowerState(double? code) => code switch
    {
        1 => Text("NowChargingPowerNoPower", "No power"),
        2 => Text("NowChargingPowerInitializing", "Initializing"),
        3 => Text("NowChargingPowerAvailable", "Available"),
        4 => Text("NowChargingPowerProviding", "Providing power"),
        5 => Text("NowChargingPowerFault", "Fault"),
        _ => null
    };

    public static string? TargetMode(double? code) => code switch
    {
        1 => Text("NowChargingTargetDaily", "Daily"),
        2 => Text("NowChargingTargetLongTrip", "Long trip"),
        3 => Text("NowChargingTargetCustom", "Custom"),
        _ => null
    };

    public static string? Duration(double? minutes)
    {
        if (minutes is not { } raw || !double.IsFinite(raw) || raw <= 0)
        {
            return null;
        }

        var whole = (int)Math.Ceiling(raw);
        return whole >= 60
            ? $"{whole / 60} h {whole % 60:00} min"
            : $"{whole} min";
    }

    public static string? Energy(double? wattHours) =>
        wattHours is { } wh && double.IsFinite(wh) && wh >= 0
            ? $"{wh / 1000d:0.#} kWh"
            : null;

    public static string? Bottleneck(
        double? powerWatts, double? drawAmps, double? currentLimitAmps,
        double? powerState, bool charging, bool paused)
    {
        if (powerState == 5)
        {
            return Text("NowChargingBottleneckFault", "The charging power module reported a fault.");
        }

        if (paused)
        {
            return Text("NowChargingBottleneckPaused", "Charging is paused.");
        }

        if (charging && powerWatts is null)
        {
            return Text("NowChargingBottleneckNoPower", "The car did not report charging power.");
        }

        if (charging && drawAmps is { } draw && currentLimitAmps is { } limit
            && limit > 0 && draw >= limit - 0.5)
        {
            return Text("NowChargingBottleneckLimit", "Charging is at the car's current limit.");
        }

        return null;
    }

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);
}
