namespace Hisingen.Persistence.Diagnostics;

/// <summary>
/// One invented vehicle state for demo mode. It is in memory only: nothing here is a real
/// reading, and <c>IsDemo</c> is always true so a view can label it.
/// </summary>
public sealed record DemoVehicleSnapshot(
    string Vin,
    string Title,
    bool IsDemo,
    int BatteryPercentage,
    int RangeKm,
    string ChargingState,
    int OdometerKm,
    string ModelYear,
    DateTimeOffset FetchedAt);

/// <summary>
/// The sample vehicle served when demo mode is on. Every value is invented. The VIN is
/// synthetic and marked as demo, and the title says so. Demo data must never be persisted:
/// any store that writes vehicle history checks <see cref="MayPersist"/> first.
/// </summary>
public static class DemoVehicle
{
    /// <summary>
    /// A synthetic 17-character VIN in the ISO 3779 alphabet, so
    /// <c>DiagnosticRedactor</c> masks it like a real one.
    /// </summary>
    public const string Vin = "YSDEMX00000000001";

    public const string Title = "Demo Polestar 2 (demo data)";

    public static DemoVehicleSnapshot Create(DateTimeOffset now) =>
        new(
            Vin: Vin,
            Title: Title,
            IsDemo: true,
            BatteryPercentage: 72,
            RangeKm: 318,
            ChargingState: "charging",
            OdometerKm: 18_420,
            ModelYear: "2024",
            FetchedAt: now);

    /// <summary>True when <paramref name="vin"/> is the demo vehicle's VIN.</summary>
    public static bool IsDemoVin(string? vin) => string.Equals(vin, Vin, StringComparison.OrdinalIgnoreCase);

    /// <summary>False for the demo vehicle. Stores call this before any write.</summary>
    public static bool MayPersist(string? vin) => !IsDemoVin(vin);
}
