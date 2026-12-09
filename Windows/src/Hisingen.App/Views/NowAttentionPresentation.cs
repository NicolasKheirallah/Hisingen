using Hisingen.Domain;

namespace Hisingen.App.Views;

/// <summary>One attention line and the Car section it opens; a null anchor is the Car page itself.</summary>
internal readonly record struct NowAttentionRow(string Text, string? AnchorId);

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
            rows.Add(new(text, kind is { } found ? new NowAttentionFinding(found).CarAnchorId : null));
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
    bool SoftwareFailed = false);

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

        return rows;
    }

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
