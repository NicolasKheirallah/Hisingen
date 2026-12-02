using System.Globalization;
using System.Text.Json;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly TimeZoneInfo Stockholm = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
    private static readonly HttpClient SpotPriceHttp =
        TypedHttpClientFactory.Default.CreateClient(ClientNames.Spot);
    private sealed record SpotPrices(string Zone, DateTimeOffset CheckedAt, IReadOnlyList<PlannerPriceSlot> Slots);
    private SpotPrices? spotPrices;
    private readonly SemaphoreSlim settingsPriceGate = new(1, 1);

    internal async Task RefreshEnergySettingsAsync()
    {
        await settingsPriceGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (lastSnapshot?.Result is { Scope: { } scope } current && session?.SelectedScope() == scope)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await RefreshPlannerPricesAsync(current, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            Platform.StartupLog.Write("settings-energy-prices", exception);
        }
        finally
        {
            settingsPriceGate.Release();
            Enqueue(PresentSettingsChange);
        }
    }

    private async Task RefreshPlannerPricesAsync(SessionRefreshResult result, CancellationToken token)
    {
        if (result.Powertrain is not (VehiclePowertrain.BatteryElectric or VehiclePowertrain.PlugInHybrid)
            || TryGetPreference(SettingsPreferences.RateMode, "fixed") != "automatic"
            || !EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.ChargingDetails)))
        {
            return;
        }

        if (TryGetPreference(SettingsPreferences.ElectricityProvider, "other") == "tibber")
        {
            await RefreshTibberPricesAsync(token).ConfigureAwait(false);
            return;
        }

        if (TryGetPreference(SettingsPreferences.MarketCountry, "sweden") != "sweden")
        {
            return;
        }

        var zone = TryGetPreference(SettingsPreferences.PriceZone, "SE3");
        var now = DateTimeOffset.UtcNow;
        var recheck = spotPrices;
        if (recheck?.Zone == zone && now - recheck.CheckedAt < TimeSpan.FromMinutes(60))
        {
            return;
        }

        var day = TimeZoneInfo.ConvertTime(now, Stockholm).Date;
        var slots = await Task.WhenAll(ReadSpotDayAsync(zone, day, token), ReadSpotDayAsync(zone, day.AddDays(1), token))
            .ConfigureAwait(false);
        IReadOnlyList<PlannerPriceSlot> RetainDay(int index) => slots[index].Count > 0
            ? slots[index]
            : recheck is { Zone: var cachedZone } && cachedZone == zone
                ? recheck.Slots.Where(slot => TimeZoneInfo.ConvertTime(slot.Start, Stockholm).Date == day.AddDays(index))
                    .ToArray()
                : [];

        var combined = RetainDay(0).Concat(RetainDay(1)).OrderBy(slot => slot.Start).ToArray();
        if (combined.Length > 0 || recheck?.Zone != zone)
        {
            spotPrices = new(zone, now, combined);
        }
        else
        {
            spotPrices = recheck with { CheckedAt = now };
        }
    }

    private static async Task<IReadOnlyList<PlannerPriceSlot>> ReadSpotDayAsync(
        string zone, DateTime day, CancellationToken token)
    {
        var date = day.ToString("yyyy/MM-dd", CultureInfo.InvariantCulture);
        try
        {
            using var response = await SpotPriceHttp.GetAsync(
                $"https://www.elprisetjustnu.se/api/v1/prices/{date}_{zone}.json", token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return [];
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            if (json.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var slots = new List<PlannerPriceSlot>();
            foreach (var row in json.RootElement.EnumerateArray())
            {
                if (row.ValueKind == JsonValueKind.Object
                    && row.TryGetProperty("SEK_per_kWh", out var price) && price.ValueKind == JsonValueKind.Number
                    && price.TryGetDouble(out var value) && double.IsFinite(value)
                    && Instant(row, "time_start") is { } start && Instant(row, "time_end") is { } end
                    && end > start && (end - start) <= TimeSpan.FromHours(1)
                    && TimeZoneInfo.ConvertTime(start, Stockholm).Date == day)
                {
                    slots.Add(new(start, end, value));
                }
            }

            return slots;
        }
        catch (Exception exception) when (!token.IsCancellationRequested
            && exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            return [];
        }
    }

    private PlanFigures ApplyPlannerPrices(PlanFigures figures, ReadingSnapshot? reading,
        double? battery, int? target, DateTimeOffset now, FleetVehicle? vehicle, bool stale)
    {
        if (!EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.ChargingDetails)))
        {
            return figures;
        }

        var automatic = TryGetPreference(SettingsPreferences.RateMode, "fixed") == "automatic";
        var useTibber = automatic && TryGetPreference(SettingsPreferences.ElectricityProvider, "other") == "tibber";
        var selectedHome = TryGetPreference(TibberHomeId, string.Empty);
        var selectedTibberHome = useTibber
            ? tibberHomes.FirstOrDefault(home => home.Id == selectedHome)
            : null;
        var selectedSupplier = useTibber && tibberPrices is { } savedTibber && savedTibber.HomeId == selectedHome
            ? savedTibber : null;
        var selectedZone = TryGetPreference(SettingsPreferences.PriceZone, "SE3");
        var sweden = TryGetPreference(SettingsPreferences.MarketCountry, "sweden") == "sweden";
        var planningZone = selectedTibberHome is { TimeZone: { Length: > 0 } homeZone }
            && GridTariffZones.TryZoneFor(homeZone, out var supplierZone)
            ? supplierZone
            : sweden || useTibber
                ? Stockholm
                : AppDisplayPreferences.CreateFormatPolicy(preferences).HomeZone;
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Automatic,
            TryGetPreference(SettingsPreferences.Markup, 0d), TryGetPreference(SettingsPreferences.OtherCharges, 0d),
            TryGetPreference(PreferenceKeys.ElectricityIncludesVat, false));
        var source = useTibber ? "Tibber" : automatic ? selectedZone : Localized("NowFixedTariff", "Fixed tariff");
        IReadOnlyList<PlannerPriceSlot> slots = automatic
            ? useTibber ? selectedSupplier?.Slots.Select(slot => slot.ToPlannerSlot()).ToArray() ?? []
            : (sweden && spotPrices is { } cached && cached.Zone == selectedZone
                ? cached.Slots.Select(slot => slot with { SekPerKwh = policy.RetailPrice(slot.SekPerKwh) }).ToArray() : [])
            : ChargingPlannerSupport.FixedSeries(TryGetPreference(PreferenceKeys.ElectricityPricePerKwh, 0d), now,
                TryGetPreference(SettingsPreferences.NightTariff, false)
                    ? TryGetPreference(SettingsPreferences.NightPrice, 0d) : null,
                TryGetPreference(SettingsPreferences.NightStart, 22),
                TryGetPreference(SettingsPreferences.NightEnd, 6), zone: planningZone);
        if (automatic && TryGetPreference(SettingsPreferences.PriceContract, "quarterHour") == "hourly")
        {
            slots = ChargingPlannerSupport.HourlySeries(slots);
        }

        slots = slots
            .Where(slot => slot.End > slot.Start && double.IsFinite(slot.SekPerKwh))
            .OrderBy(slot => slot.Start)
            .ToArray();
        var price = ChargingPlanner.CurrentPrice(slots, now);

        var measuredPower = stale ? null : PlannerWallPowerKw(vehicle, reading, now);
        var power = ChargingPlannerSupport.PowerKw(measuredPower, TryGetPreference(SettingsPreferences.ChargerPower, 7.4));
        var savedCapacity = vehicle is { } scoped && preferences is { } store
            ? VehiclePreferenceStore.Specification(store, scoped.Vin).Capacity : null;
        var capacity = savedCapacity is > 0 ? savedCapacity
            : Number(reading, "usableBatteryCapacityKwh") ?? vehicle?.ReportedBatteryCapacityKwh;
        var usesModelCapacity = false;
        if (capacity is null && vehicle is { } known)
        {
            var family = HealthModelOf(known.Label);
            if (family != VehicleHealthModel.Unknown)
            {
                var reference = new VehicleHealthState(known.Powertrain, family, null, null, null, now, known.Build?.ModelYear)
                    .MeasuredCapacityReference(null);
                capacity = reference?.Kwh;
                usesModelCapacity = reference?.Source == CapacityReferenceSource.ModelReference;
            }
        }

        var needed = capacity is > 0 and { } kwh
            ? ChargingPlannerSupport.NeededEnergyKwh(battery, target, kwh) : 0d;
        var window = ChargingPlanner.CheapestWindow(slots, now, needed, power, TimeSpan.FromMinutes(15));
        var day = TimeZoneInfo.ConvertTime(now, planningZone).Date;
        DateTimeOffset Midnight(DateTime date) => GridTariffZones.ResolveWallTime(
            new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Unspecified),
            planningZone);
        var start = Midnight(day);
        var tomorrow = Midnight(day.AddDays(1));
        var chartEnd = slots.Any(slot => slot.Start >= tomorrow) ? Midnight(day.AddDays(2)) : tomorrow;
        var bars = slots.Where(slot => slot.End > start && slot.Start < chartEnd)
            .OrderBy(slot => slot.Start)
            .Select(slot =>
            {
                var barStart = slot.Start > start ? slot.Start : start;
                var barEnd = slot.End < chartEnd ? slot.End : chartEnd;
                return new ChargingPlannerPriceBar((barStart - start).TotalHours,
                    (barEnd - start).TotalHours, slot.SekPerKwh,
                    window is { } selected && barStart < selected.End && barEnd > selected.Start);
            })
            .ToArray();
        var hasPriceBars = bars.Length > 0;
        var notice = price is null
            ? PlanPlannerNotice.PricesUnavailable
            : window is null && needed > 0
                ? PlanPlannerNotice.ChargeLongerThanOutlook
                : PlanPlannerNotice.None;
        return figures with
        {
            PriceNow = new PlanReading(price, source),
            CheapestWindowStart = window is { } plan ? new PlanTimeReading(plan.Start, source) : null,
            CheapestWindowEnd = window is { } end ? new PlanTimeReading(end.End, source) : null,
            PlannedAveragePrice = window is { } average ? new PlanReading(average.AveragePrice, source) : null,
            EstimatedCost = window is { } cost ? cost.AveragePrice * cost.EnergyKwh : null,
            EstimatedSavings = window?.Savings,
            PriceChart = hasPriceBars
                ? new(bars, (now - start).TotalHours, (chartEnd - start).TotalHours, start, planningZone)
                : null,
            UsesModelCapacity = usesModelCapacity,
            ChargerPowerKw = window is null ? null : new PlanReading(power, measuredPower is not null
                ? Localized("NowPlannerMeasuredWallPower", "Measured wall power")
                : Localized("NowPlannerConfiguredPower", "Configured charging power")),
            PriceUnit = selectedSupplier?.Currency
                ?? (automatic ? "SEK" : TryGetPreference(PreferenceKeys.ElectricityCurrencySymbol, "kr")),
            Notice = notice
        };
    }

    private double? PlannerWallPowerKw(FleetVehicle? vehicle, ReadingSnapshot? reading, DateTimeOffset now)
    {
        if (vehicle is not { } selected || !VehicleReadouts.ChargingStateOf(reading).IsActivelyCharging()
            || !VehicleFreshness.IsFresh(ReadingTime(reading, NowTelemetry.ChargingReportedAt), false, now)
            || ReadNowChargerPair(selected.Scope) is not { } pair
            || !Uri.TryCreate(pair.Endpoint, UriKind.Absolute, out var endpoint)
            || homeAssistantSession?.ReadPairedCharger(pair.Id, pair.Entities, endpoint) is not
            { State: ChargerState.Charging, HasReportedTime: true, PowerKw: > 0 and { } power } snapshot
            || !VehicleFreshness.IsFresh(snapshot.ObservedAt, false, now)
            || !VehicleFreshness.IsFresh(snapshot.PowerReportedAt, false, now)
            || !double.IsFinite(power))
        {
            return null;
        }

        return power;
    }
}
