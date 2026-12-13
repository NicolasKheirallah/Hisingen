namespace Hisingen.Domain;

/// <summary>Drivetrain classes the battery-health calculation distinguishes.</summary>
public enum VehiclePowertrain
{
    Unknown,
    BatteryElectric,
    PlugInHybrid,
    Combustion,
    MildHybrid
}

/// <summary>Model families with a reference pack or WLTP figure in the tables below.</summary>
public enum VehicleHealthModel
{
    Unknown,
    Polestar1,
    Polestar2,
    Polestar3,
    Polestar4,
    Polestar5,
    Polestar6,
    VolvoXC40,
    VolvoEX40,
    VolvoC40,
    VolvoEC40,
    VolvoXC60,
    VolvoXC90,
    VolvoS60,
    VolvoS90,
    VolvoV60,
    VolvoV90,
    VolvoEX30,
    VolvoEX90,
    VolvoES90
}

/// <summary>Figures the reader entered for a vehicle, taking precedence over every table.</summary>
public readonly record struct VehicleSpecificationOverride(
    double? UsableBatteryCapacityKwh = null,
    double? WltpRangeKm = null)
{
    public bool IsEmpty => UsableBatteryCapacityKwh is null && WltpRangeKm is null;
}

/// <summary>Where a reference pack figure came from, so a display can label it from one source.</summary>
public enum CapacityReferenceSource
{
    UserEntered,
    ProviderReported,
    ModelReference
}

public readonly record struct CapacityReference(double Kwh, CapacityReferenceSource Source);

/// <summary>
/// The vehicle fields battery-health estimation reads, with the derived figures the estimator
/// needs. A plug-in hybrid never inherits the battery-electric range that shares its model name.
/// </summary>
public sealed record VehicleHealthState(
    VehiclePowertrain Powertrain,
    VehicleHealthModel Model,
    double? BatteryPercentage,
    double? RangeKm,
    double? ReportedBatteryCapacityKwh,
    DateTimeOffset FetchedAt,
    string? ModelYear = null)
{
    private const double Shared2024PackUsableKwh = 79.0;
    private const double Shared2024PackNominalKwh = 82.0;

    private readonly record struct PhevPackReference(
        double NominalKwh,
        double UsableKwh,
        double? ElectricWltpKm);

    /// <summary>User WLTP wins; otherwise only the car's own electric figure is a denominator.</summary>
    public double? ReferenceElectricWltpRangeKm
    {
        get
        {
            if (Powertrain == VehiclePowertrain.PlugInHybrid)
            {
                return PhevPack?.ElectricWltpKm is { } electric && electric > 0 ? electric : null;
            }

            var range = ModelWltpRangeKm(Model);
            return range > 0 ? range : null;
        }
    }

    public double FactoryNominalBatteryCapacityKwh
    {
        get
        {
            if (Powertrain == VehiclePowertrain.PlugInHybrid)
            {
                return PhevPack is { } phev ? phev.NominalKwh : 0;
            }

            return HasShared2024Pack ? Shared2024PackNominalKwh : ModelNominalCapacityKwh(Model);
        }
    }

    public double FactoryUsableBatteryCapacityKwh
    {
        get
        {
            if (Powertrain == VehiclePowertrain.PlugInHybrid)
            {
                return PhevPack is { } phev ? phev.UsableKwh : 0;
            }

            return HasShared2024Pack ? Shared2024PackUsableKwh : ModelUsableCapacityKwh(Model);
        }
    }

    private PhevPackReference? PhevPack
    {
        get
        {
            if (Powertrain != VehiclePowertrain.PlugInHybrid)
            {
                return null;
            }

            switch (Model)
            {
                case VehicleHealthModel.VolvoXC40:
                    // CMA Twin Engine: 10.7 kWh gross, 8.5 kWh usable, 45 km headline WLTP.
                    return new PhevPackReference(10.7, 8.5, 45);

                case VehicleHealthModel.VolvoXC60:
                case VehicleHealthModel.VolvoXC90:
                case VehicleHealthModel.VolvoS60:
                case VehicleHealthModel.VolvoS90:
                case VehicleHealthModel.VolvoV60:
                case VehicleHealthModel.VolvoV90:
                    // SPA packs have no electric WLTP of their own, so range health stays
                    // unavailable until the reader supplies one. A missing year is unknown,
                    // not a claim that this is the older pack, so no pack reference is given.
                    if (ModelYear is not { } yearText || !int.TryParse(yearText, out var year))
                    {
                        return null;
                    }

                    return year >= 2022
                        ? new PhevPackReference(18.8, 14.9, null)
                        : new PhevPackReference(11.6, 9.1, null);

                default:
                    return null;
            }
        }
    }

    private bool HasShared2024Pack
    {
        get
        {
            if (ModelYear is not { } yearText || !int.TryParse(yearText, out var year) || year < 2024)
            {
                return false;
            }

            return Model is VehicleHealthModel.Polestar2 or VehicleHealthModel.VolvoXC40
                or VehicleHealthModel.VolvoEX40 or VehicleHealthModel.VolvoC40 or VehicleHealthModel.VolvoEC40;
        }
    }

    /// <summary>
    /// Capacity for cost and loss figures: the reader's figure, otherwise the stable model table.
    /// A provider report is deliberately excluded so a round-number report cannot move money.
    /// </summary>
    public CapacityReference ConfiguredCapacityReference(VehicleSpecificationOverride? specification) =>
        specification?.UsableBatteryCapacityKwh is { } entered
            ? new CapacityReference(entered, CapacityReferenceSource.UserEntered)
            : new CapacityReference(FactoryUsableBatteryCapacityKwh, CapacityReferenceSource.ModelReference);

    /// <summary>
    /// Capacity for health figures: the reader's figure, then the provider's own positive report,
    /// then the model table. Null only when nothing usable is known.
    /// </summary>
    public CapacityReference? MeasuredCapacityReference(VehicleSpecificationOverride? specification)
    {
        if (specification?.UsableBatteryCapacityKwh is { } entered)
        {
            return new CapacityReference(entered, CapacityReferenceSource.UserEntered);
        }

        if (ReportedBatteryCapacityKwh is { } reported && reported > 0)
        {
            return new CapacityReference(reported, CapacityReferenceSource.ProviderReported);
        }

        var factory = FactoryUsableBatteryCapacityKwh;
        return factory > 0 ? new CapacityReference(factory, CapacityReferenceSource.ModelReference) : null;
    }

    private static double ModelNominalCapacityKwh(VehicleHealthModel model) => model switch
    {
        VehicleHealthModel.Polestar1 => 34.0,
        VehicleHealthModel.Polestar2 => 78.0,
        VehicleHealthModel.Polestar3 => 111.0,
        VehicleHealthModel.Polestar4 => 102.0,
        VehicleHealthModel.Polestar5 => 103.0,
        VehicleHealthModel.Polestar6 => 103.0,
        VehicleHealthModel.VolvoXC40 or VehicleHealthModel.VolvoEX40
            or VehicleHealthModel.VolvoC40 or VehicleHealthModel.VolvoEC40 => 78.0,
        VehicleHealthModel.VolvoEX30 => 69.0,
        VehicleHealthModel.VolvoEX90 or VehicleHealthModel.VolvoES90 => 111.0,
        _ => 75.0
    };

    private static double ModelUsableCapacityKwh(VehicleHealthModel model) => model switch
    {
        VehicleHealthModel.Polestar1 => 30.0,
        VehicleHealthModel.Polestar2 => 75.0,
        VehicleHealthModel.Polestar3 => 107.0,
        VehicleHealthModel.Polestar4 => 94.0,
        VehicleHealthModel.Polestar5 => 96.0,
        VehicleHealthModel.Polestar6 => 96.0,
        VehicleHealthModel.VolvoXC40 or VehicleHealthModel.VolvoEX40
            or VehicleHealthModel.VolvoC40 or VehicleHealthModel.VolvoEC40 => 75.0,
        VehicleHealthModel.VolvoEX30 => 64.0,
        VehicleHealthModel.VolvoEX90 or VehicleHealthModel.VolvoES90 => 107.0,
        _ => 75.0
    };

    private static double ModelWltpRangeKm(VehicleHealthModel model) => model switch
    {
        VehicleHealthModel.Polestar1 => 150.0,
        VehicleHealthModel.Polestar2 => 480.0,
        VehicleHealthModel.Polestar3 => 610.0,
        VehicleHealthModel.Polestar4 => 610.0,
        VehicleHealthModel.Polestar5 => 670.0,
        VehicleHealthModel.Polestar6 => 670.0,
        VehicleHealthModel.VolvoXC40 or VehicleHealthModel.VolvoEX40 => 570.0,
        VehicleHealthModel.VolvoC40 or VehicleHealthModel.VolvoEC40 => 580.0,
        VehicleHealthModel.VolvoEX30 => 476.0,
        VehicleHealthModel.VolvoEX90 or VehicleHealthModel.VolvoES90 => 600.0,
        _ => 480.0
    };
}

/// <summary>An estimate of pack health, with the raw figure kept beside its capped display value.</summary>
public sealed record BatteryHealthEstimate(
    double StateOfHealthPercent,
    double RawStateOfHealthPercent,
    double DegradationPercent,
    double EstimatedUsableCapacityKwh,
    double ReferenceUsableCapacityKwh,
    double? FullChargeRangeKm,
    double? WltpReferenceRangeKm,
    DateTimeOffset RecordedAt,
    bool IsRemembered,
    string Method)
{
    /// <summary>
    /// The estimate is a range and energy calculation, not a battery-management-system measurement.
    /// A caller localises this text.
    /// </summary>
    public const string MethodologySummary =
        "Hisingen estimates this value at 100% charge from vehicle-reported range divided by the configured WLTP range, and from high-confidence charging sessions when available. It is a range and energy estimate, not a battery-management-system measurement.";
}

public enum ChargingSessionLifecycleState
{
    Active,
    Paused,
    PendingCompletion,
    Completed,
    Interrupted,
    Abandoned
}

public enum ChargingSessionEnergySource
{
    ObservedPowerIntegration,
    SocCapacityEstimate,
    LegacyEstimate,
    WallboxOnly,
    ManualEntry
}

public enum ChargingSessionConfidence
{
    High,
    Medium,
    Low
}

/// <summary>Where a charging session happened. Recorded sessions start as home until reclassified.</summary>
public enum ChargingSessionPlace
{
    Home,
    PublicCharging
}

/// <summary>The session fields a battery-health estimate reads.</summary>
public sealed record BatteryHealthSession(
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    double StartSoc,
    double? EndSoc,
    double EnergyDeliveredKwh,
    double PeakPowerKw,
    ChargingSessionLifecycleState LifecycleState = ChargingSessionLifecycleState.Completed,
    ChargingSessionEnergySource EnergySource = ChargingSessionEnergySource.ObservedPowerIntegration,
    ChargingSessionConfidence Confidence = ChargingSessionConfidence.High);

/// <summary>A stored SoH milestone used by the stable median.</summary>
public sealed record BatteryHealthRecord(
    long Id,
    DateTimeOffset Timestamp,
    double StateOfHealthPct,
    string Vin = "",
    double OdometerKm = 0,
    double? DegradationPct = null,
    double? EffectiveUsableKwh = null,
    string? MeasurementSource = null);

/// <summary>
/// Range and charging-session estimates of state of health. Both methods stay estimates: the
/// session method never overwrites the range method, and a conflict is reported as no value.
/// </summary>
public static class BatteryHealthEstimator
{
    /// <summary>Every lower reported charge leaves the remembered result unchanged.</summary>
    public const double FullChargeThreshold = 100.0;

    /// <summary>Below a 30-point SoC span the divider amplifies state-of-charge rounding noise.</summary>
    public const double MinimumSessionDeltaSoc = 30.0;

    public const double AcChargingEfficiency = 0.89;
    public const double DcChargingEfficiency = 0.95;
    public const double DcPowerThresholdKw = 22.0;
    public const double MinAcceptedSessionRawSoH = 50.0;
    public const double MaxAcceptedSessionRawSoH = 110.0;
    public const double DefaultFusedTolerance = 5.0;
    public const int DefaultMedianLimit = 3;

    public const string FullChargeRangeMethod = "full-charge-range";
    public const string SessionEnergyMethod = "session-energy";
    public const string FusedMethod = "fused";

    public static double? WltpReference(
        VehicleHealthState state,
        VehicleSpecificationOverride? specification = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (specification?.WltpRangeKm is { } overrideRange && overrideRange > 0)
        {
            return overrideRange;
        }

        return state.ReferenceElectricWltpRangeKm is { } reference && reference > 0 ? reference : null;
    }

    /// <summary>
    /// SoH at 100 % charge from reported range over the car's electric WLTP. A favorable reading
    /// is capped at 100 %, while the raw figure keeps the excess for diagnostics.
    /// </summary>
    public static BatteryHealthEstimate? Estimate(
        VehicleHealthState state,
        VehicleSpecificationOverride? specification = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Powertrain is not (VehiclePowertrain.BatteryElectric or VehiclePowertrain.PlugInHybrid) ||
            state.BatteryPercentage is not { } charge || !(charge >= FullChargeThreshold) ||
            state.RangeKm is not { } fullChargeRange || !(fullChargeRange > 0))
        {
            return null;
        }

        if (WltpReference(state, specification) is not { } wltpRange || !(wltpRange > 0) ||
            state.MeasuredCapacityReference(specification)?.Kwh is not { } referenceCapacity ||
            !(referenceCapacity >= 5))
        {
            return null;
        }

        var raw = fullChargeRange / wltpRange * 100;
        var capped = RoundToTenths(Math.Min(100, raw));
        return new BatteryHealthEstimate(
            capped,
            RoundToTenths(raw),
            RoundToTenths(100 - capped),
            RoundToTenths(referenceCapacity * capped / 100),
            referenceCapacity,
            fullChargeRange,
            wltpRange,
            state.FetchedAt,
            false,
            FullChargeRangeMethod);
    }

    /// <summary>
    /// Independent pack estimate from one completed, power-integrated session with a wide SoC
    /// window. Wall energy is converted to pack energy with an assumed AC or DC efficiency, so
    /// the result stays an estimate even when the inputs are trustworthy.
    /// </summary>
    public static BatteryHealthEstimate? EstimateFromChargingSession(
        BatteryHealthSession session,
        double referenceCapacityKwh,
        DateTimeOffset? recordedAt = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.LifecycleState != ChargingSessionLifecycleState.Completed ||
            session.EnergySource != ChargingSessionEnergySource.ObservedPowerIntegration ||
            session.Confidence is not (ChargingSessionConfidence.High or ChargingSessionConfidence.Medium) ||
            session.EndSoc is not { } endSoc || endSoc <= session.StartSoc ||
            !(session.EnergyDeliveredKwh > 0) || !(referenceCapacityKwh >= 5))
        {
            return null;
        }

        var delta = endSoc - session.StartSoc;
        if (delta < MinimumSessionDeltaSoc)
        {
            return null;
        }

        var efficiency = session.PeakPowerKw > DcPowerThresholdKw
            ? DcChargingEfficiency
            : AcChargingEfficiency;
        var usable = session.EnergyDeliveredKwh * efficiency / (delta / 100);
        if (!double.IsFinite(usable) || usable <= 0)
        {
            return null;
        }

        var raw = usable / referenceCapacityKwh * 100;
        // A tiny tolerance keeps exact boundary vectors stable through round-trip arithmetic.
        if (!double.IsFinite(raw) || raw < MinAcceptedSessionRawSoH - 1e-9
            || raw > MaxAcceptedSessionRawSoH + 1e-9)
        {
            return null;
        }

        var capped = RoundToTenths(Math.Min(100, raw));
        return new BatteryHealthEstimate(
            capped,
            RoundToTenths(raw),
            RoundToTenths(100 - capped),
            RoundToTenths(Math.Min(usable, referenceCapacityKwh)),
            referenceCapacityKwh,
            null,
            null,
            recordedAt ?? session.EndedAt ?? session.StartedAt,
            false,
            SessionEnergyMethod);
    }

    /// <summary>
    /// Median of the newest milestones of one method. One bad range reading cannot move a median
    /// of three the way it would move a mean.
    /// </summary>
    public static double? StableMedianSoH(
        IReadOnlyList<BatteryHealthRecord> records,
        int limit = DefaultMedianLimit)
    {
        ArgumentNullException.ThrowIfNull(records);
        var values = records
            .OrderByDescending(record => record.Timestamp)
            .Take(Math.Max(1, limit))
            .Select(record => record.StateOfHealthPct)
            .ToArray();
        return Statistics.Median(values);
    }

    /// <summary>
    /// Fuses the two methods by median, but returns null when they disagree by more than the
    /// tolerance: a confident-looking number must not hide a conflict the driver should see.
    /// </summary>
    public static double? FusedSoH(
        double? rangeSoH,
        double? sessionSoH,
        double tolerance = DefaultFusedTolerance)
    {
        var values = new[] { rangeSoH, sessionSoH }
            .Where(value => value.HasValue)
            .Select(value => value!.Value)
            .ToArray();
        if (values.Length == 0 || Statistics.Median(values) is not { } median)
        {
            return null;
        }

        if (values.Length == 2 && Math.Abs(values[0] - values[1]) > tolerance)
        {
            return null;
        }

        return RoundToTenths(median);
    }

    /// <summary>Displays a stored result without recalculating it, recovering its reference size.</summary>
    public static BatteryHealthEstimate Remembered(
        double stateOfHealthPercent,
        double degradationPercent,
        double estimatedUsableCapacityKwh,
        DateTimeOffset recordedAt,
        double fallbackReferenceCapacityKwh,
        string method = FullChargeRangeMethod)
    {
        var fraction = stateOfHealthPercent / 100;
        var referenceCapacity = fraction > 0
            ? estimatedUsableCapacityKwh / fraction
            : fallbackReferenceCapacityKwh;
        return new BatteryHealthEstimate(
            stateOfHealthPercent,
            stateOfHealthPercent,
            degradationPercent,
            estimatedUsableCapacityKwh,
            referenceCapacity,
            null,
            null,
            recordedAt,
            true,
            method);
    }

    private static double RoundToTenths(double value) =>
        Math.Round(value * 10, MidpointRounding.AwayFromZero) / 10;
}

/// <summary>A session with everything needed to price it under the reader's rate policy.</summary>
public sealed record PricedChargingSession(
    string Id,
    ChargingSessionPlace Place,
    double EnergyKwh,
    double? WallboxCost = null,
    bool HasWallbox = false,
    double? SpotCost = null,
    double? StoredCost = null,
    double? TariffPricePerKwh = null,
    string? CurrencySymbol = null,
    bool CostManuallyEdited = false,
    double? SpotEstimatedCost = null,
    double? EstimatedCost = null);

/// <summary>
/// The home-versus-public split of stored charging cost. One pure calculation, so the trend total
/// and its two lines cannot disagree: the total is the sum of the buckets by construction.
/// </summary>
public sealed record ChargingCostSplit
{
    /// <summary>One side of the split. Adding kronor to euro would be a made-up number.</summary>
    public sealed class Bucket
    {
        public double Amount { get; set; }
        public double EnergyKwh { get; set; }
        public int SessionCount { get; set; }
    }

    public ChargingCostSplit(string currency)
    {
        Currency = currency ?? string.Empty;
    }

    public Bucket Home { get; } = new();

    public Bucket PublicCharging { get; } = new();

    public string Currency { get; }

    public int FallbackSessions { get; set; }

    public double TotalAmount => Home.Amount + PublicCharging.Amount;

    public double TotalEnergyKwh => Home.EnergyKwh + PublicCharging.EnergyKwh;

    public int TotalSessionCount => Home.SessionCount + PublicCharging.SessionCount;

    /// <summary>
    /// The split for one set of sessions under the reader's rate policy. Returns null when the
    /// sessions span more than one currency; a blank saved currency uses the reader's default.
    /// </summary>
    public static ChargingCostSplit? Resolve(
        IEnumerable<PricedChargingSession> sessions,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string defaultCurrency)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var items = sessions.ToArray();
        var currencies = items
            .Select(session => EffectiveCurrency(session, defaultCurrency))
            .ToHashSet(StringComparer.Ordinal);
        if (currencies.Count > 1)
        {
            return null;
        }

        var split = new ChargingCostSplit(CurrencyCode.Normalize(currencies.FirstOrDefault(), defaultCurrency));
        foreach (var session in items)
        {
            var resolved = EnergyPricing.ResolveCost(
                policy,
                session.WallboxCost,
                session.HasWallbox,
                session.SpotCost,
                session.EnergyKwh,
                session.StoredCost,
                session.TariffPricePerKwh,
                fallbackPricePerKwh,
                session.Place,
                session.CostManuallyEdited,
                session.SpotEstimatedCost,
                estimatedCost: session.EstimatedCost);
            if (resolved.UsedFallback)
            {
                split.FallbackSessions++;
            }

            var bucket = session.Place switch
            {
                ChargingSessionPlace.Home => split.Home,
                ChargingSessionPlace.PublicCharging => split.PublicCharging,
                _ => throw new ArgumentOutOfRangeException(nameof(sessions), "Unknown charging place.")
            };
            bucket.Amount += resolved.Amount;
            bucket.EnergyKwh += session.EnergyKwh;
            bucket.SessionCount++;
        }

        return split;
    }

    /// <summary>The currency a session's resolved amount is actually denominated in. A session
    /// with no price of its own takes the reader's fixed fallback, which is in the default
    /// currency even when the stored label says otherwise.</summary>
    private static string EffectiveCurrency(PricedChargingSession session, string defaultCurrency)
    {
        var hasOwnPrice = session.WallboxCost is not null
            || session.StoredCost is not null
            || session.TariffPricePerKwh is not null
            || session.SpotCost is not null
            || session.SpotEstimatedCost is not null
            || session.CostManuallyEdited;
        return hasOwnPrice
            ? CurrencyCode.Normalize(session.CurrencySymbol, defaultCurrency)
            : CurrencyCode.Normalize(null, defaultCurrency);
    }
}
