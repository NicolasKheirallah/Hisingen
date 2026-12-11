using System.Globalization;
using Hisingen.App.Views;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;

namespace Hisingen.App;

/// <summary>
/// Page text and cards built from readings, saved schedules and stored history. A source that has
/// nothing yields null, so the page keeps its own unavailable state.
/// </summary>
public sealed partial class App
{
    private static DateTimeOffset? NextDepartureOf(IReadOnlyList<PlanSchedule>? schedules, DateTimeOffset now) =>
        schedules?.Where(schedule => schedule.Kind == ScheduleKind.Departure)
            .Select(schedule => PlanTimeline.NextStart(schedule, now))
            .Where(start => start.HasValue)
            .Min();

    private string? DepartureAdviceTextOf(DepartureWeatherAdvice? advice)
    {
        if (advice is null)
        {
            return null;
        }

        var parts = new List<string>();
        if (advice.NeedsClimateTimer)
        {
            parts.Add(Localized("NowAdviceFrost", "Start climate before leaving"));
        }

        if (advice.ColdBattery)
        {
            parts.Add(Localized("NowAdviceColdBattery", "Cold battery: charging may be slow"));
        }

        if (advice.Wet)
        {
            parts.Add(Localized("NowAdviceWet", "Rain at departure"));
        }

        if (advice.Windy)
        {
            parts.Add(Localized("NowAdviceWindy", "Strong wind at departure"));
        }

        if (advice.IcyRoad)
        {
            parts.Add(Localized("NowAdviceIcy", "Icy roads likely"));
        }

        if (advice.SnowfallCm is { } snow)
        {
            parts.Add(Localized("NowAdviceSnow", "Snow {0} cm",
                snow.ToString("0.#", CultureInfo.CurrentCulture)));
        }

        if (advice.Hot)
        {
            parts.Add(Localized("NowAdviceHot", "Hot cabin: cool before leaving"));
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private string? DepartureTextOf(DateTimeOffset? departure, DateTimeOffset now)
    {
        if (departure is not { } when)
        {
            return null;
        }

        var local = when.ToLocalTime();
        var time = local.ToString(
            ReaderClock() == ClockCycle.TwelveHour ? "t" : "HH:mm", CultureInfo.CurrentCulture);
        return (local.Date - now.ToLocalTime().Date).Days switch
        {
            0 => Localized("NowDepartureToday", "Departure {0} today", time),
            1 => Localized("NowDepartureTomorrow", "Departure {0} tomorrow", time),
            _ => Localized("NowDepartureDate", "Departure {0}, {1}",
                local.ToString("ddd d MMM", CultureInfo.CurrentCulture), time)
        };
    }

    /// <summary>
    /// With a departure, its verdict leads and any check that needs the reader follows. Without
    /// one, the line lists the reported checks.
    /// </summary>
    private string? DepartureReadinessTextOf(
        DepartureAssessment? assessment, IReadOnlyList<ReadinessCheck> checks)
    {
        if (assessment is not { } verdict)
        {
            return ReadinessTextOf(checks);
        }

        var sentence = Localized("PlanReadiness." + verdict.Code, PlanPage.FallbackReadiness(verdict.Code));
        // Attention and partly-reported checks both follow the verdict; their labels differ
        // ("needs attention" vs "partly reported"), so including Partial never overstates it.
        var attention = ReadinessTextOf(
            checks.Where(check => check.Status is ReadinessStatus.Attention or ReadinessStatus.Partial).ToArray());
        return attention is null ? sentence : sentence + " · " + attention;
    }

    private string? LatestSessionTextOf(IReadOnlyList<HistoryChargingSession> sessions)
    {
        if (sessions.MaxBy(session => session.StartedAt) is not { } latest)
        {
            return null;
        }

        var parts = new List<string>
        {
            latest.StartedAt.ToLocalTime().ToString("ddd d MMM", CultureInfo.CurrentCulture)
        };
        if (!PrivacyRedactionEnabled && !string.IsNullOrWhiteSpace(latest.LocationName))
        {
            parts.Add(latest.LocationName);
        }

        if (latest.EnergyKwh > 0)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, "{0:0.#} kWh", latest.EnergyKwh));
        }
        if (latest.StoredCost is { } cost && !string.IsNullOrWhiteSpace(latest.CurrencySymbol))
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, "{0:0.00} {1}", cost, latest.CurrencySymbol));
        }

        return string.Join(" · ", parts);
    }

    private CarInfoCard? FluidsCardOf(ReadingSnapshot? reading, string source)
    {
        var reportedAt = ReadingTime(reading, "healthReportedAtUnixSeconds");
        var rows = new List<CarInfoReading>();
        foreach (var (key, id, label) in new[]
        {
            ("brakeFluidWarning", "Car.Info.BrakeFluid", "Brake fluid"),
            ("coolantWarning", "Car.Info.Coolant", "Coolant"),
            ("oilWarning", "Car.Info.EngineOil", "Engine oil"),
            ("washerFluidWarning", "Car.Info.WasherFluid", "Washer fluid")
        })
        {
            if (NowTelemetry.Flag(reading, key) is { } warning)
            {
                rows.Add(new CarInfoReading(Localized(id, label),
                    warning ? Localized("Car.Info.FluidWarning", "Needs attention")
                        : Localized("Car.Info.FluidOk", "No warning"),
                    source, reportedAt));
            }
        }

        return rows.Count == 0
            ? null
            : new CarInfoCard("fluids", Localized("Car.Info.Fluids", "Fluids"), "Specifications", rows,
                new CarInfoProvenance(source, reportedAt));
    }

    /// <summary>Battery-health inputs, only for a car whose usable capacity was reported.</summary>
    private static VehicleHealthState? HealthStateOf(FleetVehicle? vehicle, ReadingSnapshot? reading)
    {
        if (vehicle is not { } car || reading is not { } current
            || (Number(reading, "usableBatteryCapacityKwh") ?? car.ReportedBatteryCapacityKwh) is not { } capacity
            || capacity <= 0)
        {
            return null;
        }

        return new VehicleHealthState(car.Powertrain, HealthModelOf(car.Label),
            Number(reading, Persistence.Providers.VolvoProvider.BatteryChargeLevelKey),
            Number(reading, Persistence.Providers.VolvoProvider.ElectricRangeKey),
            capacity, current.FetchedAt, car.Build?.ModelYear);
    }

    private static VehicleHealthModel HealthModelOf(string? label)
    {
        var model = label?.Replace(" ", string.Empty, StringComparison.Ordinal);
        return Enum.GetValues<VehicleHealthModel>().FirstOrDefault(value => value != VehicleHealthModel.Unknown
            && model?.StartsWith(value.ToString(), StringComparison.OrdinalIgnoreCase) == true);
    }

    private static int? HeatingLevelOf(ReadingSnapshot? reading, string key) =>
        Number(reading, key) is >= 0 and <= 3 and { } level ? (int)level : null;
}
