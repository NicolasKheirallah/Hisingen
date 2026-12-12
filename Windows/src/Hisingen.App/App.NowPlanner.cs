using System.Globalization;
using System.Text.Json;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    private static readonly TimeZoneInfo Stockholm = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
    private static readonly HttpClient SpotPriceHttp =
        TypedHttpClientFactory.Default.CreateClient(ClientNames.Spot);
    private sealed record SpotPrices(string Zone, DateTimeOffset CheckedAt, IReadOnlyList<PlannerPriceSlot> Slots);
    private SpotPrices? spotPrices;
    private sealed record EuropeanSpotCache(
        string Zone, string Currency, DateTimeOffset CheckedAt, IReadOnlyList<PlannerPriceSlot> Slots);
    private EuropeanSpotCache? europeanSpotPrices;
    private readonly SemaphoreSlim settingsPriceGate = new(1, 1);

    internal async Task RefreshEnergySettingsAsync()
    {
        // The 15s budget starts before the gate wait, so a queued refresh
        // self-cancels within the same bound instead of waiting unboundedly
        // behind the holder (and stacking further fire-and-forget callers).
        // Callers are still fire-and-forget, so tasks can pile up while the
        // gate is held, but each now gives up after at most 15s in the queue.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var acquired = false;
        try
        {
            await settingsPriceGate.WaitAsync(timeout.Token).ConfigureAwait(false);
            acquired = true;
            if (lastSnapshot?.Result is { Scope: { } scope } current && session?.SelectedScope() == scope)
            {
                // Already holding the gate: call the locked body directly (SemaphoreSlim is not
                // re-entrant, so the gated entry would wait on itself until the 15s budget fires).
                await RefreshPlannerPricesLockedAsync(current, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            Platform.StartupLog.Write("settings-energy-prices", exception);
        }
        finally
        {
            if (acquired)
            {
                settingsPriceGate.Release();
            }

            Enqueue(PresentSettingsChange);
        }
    }

    /// <summary>
    /// The gated planner-price refresh for the refresh enrich pass. Acquiring
    /// <see cref="settingsPriceGate"/> here serializes this writer of the cached series with the
    /// settings entry point, which keeps its own 15s budget and calls the locked body directly
    /// while already holding the gate. No locked body calls back into this entry, so the
    /// non-reentrant semaphore cannot self-deadlock.
    /// </summary>
    private async Task RefreshPlannerPricesAsync(SessionRefreshResult result, CancellationToken token)
    {
        await RunPlannerPricesGatedAsync(
            settingsPriceGate,
            () => RefreshPlannerPricesLockedAsync(result, token),
            token).ConfigureAwait(false);
    }

    /// <summary>Runs <paramref name="work"/> under <paramref name="gate"/>, always releasing it.</summary>
    internal static async Task RunPlannerPricesGatedAsync(
        SemaphoreSlim gate, Func<Task> work, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(work);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await work().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The price fetch itself; callers must already hold <see cref="settingsPriceGate"/>.</summary>
    private async Task RefreshPlannerPricesLockedAsync(SessionRefreshResult result, CancellationToken token)
    {
        try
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
                // A Tibber home that cannot answer, or answers in another currency, must not leave
                // the planner blank while the Swedish spot series is usable. The fallback series is
                // fetched beside Tibber so the card can say which one it used.
                await RefreshSwedishSpotPricesAsync(token).ConfigureAwait(false);
                return;
            }

            if (TryGetPreference(SettingsPreferences.MarketCountry, "sweden") != "sweden")
            {
                await RefreshEuropeanSpotPricesAsync(token).ConfigureAwait(false);
                return;
            }

            await RefreshSwedishSpotPricesAsync(token).ConfigureAwait(false);
        }
        finally
        {
            // The card projection reads loading from the gate count, so holding the gate for
            // the whole fetch is also the loading signal; nothing else to clear here.
        }
    }

    /// <summary>The Swedish spot series for the selected zone, cached for an hour.</summary>
    private async Task RefreshSwedishSpotPricesAsync(CancellationToken token)
    {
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
        // Today's series always exists, so an empty one is a failed fetch. Tomorrow's is
        // legitimately empty until the early afternoon.
        var checkedAt = EnergyFreshness.CheckedStamp(now, TimeSpan.FromMinutes(60), slots[0].Count > 0);
        if (combined.Length > 0 || recheck?.Zone != zone)
        {
            spotPrices = new(zone, checkedAt, combined);
            if (combined.Length > 0)
            {
                PersistEnergyPrices(EnergyPriceKinds.SwedishSpot, zone.Trim(), "SEK", now,
                    combined.Select(slot => new PriceSlot(slot.Start, slot.End, slot.SekPerKwh, null, "Spot"))
                        .ToArray());
            }
        }
        else
        {
            spotPrices = recheck with { CheckedAt = checkedAt };
        }
    }

    /// <summary>
    /// The European automatic series. The ENTSO-E client already bounds its own cache; this one
    /// keeps the retail-priced slots between refreshes and never borrows a Swedish series. A
    /// missing token or zone leaves the cache untouched, so Plan can refuse explicitly.
    /// </summary>
    private async Task RefreshEuropeanSpotPricesAsync(CancellationToken token)
    {
        if (EuropeanSpotZoneFromPreference() is not { } zone)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var recheck = europeanSpotPrices;
        if (recheck is { } saved && saved.Zone == zone.RawValue()
            && now - saved.CheckedAt < TimeSpan.FromMinutes(60))
        {
            return;
        }

        var (slots, fetchedCurrency) = await FetchEuropeanSpotSlotsAsync(token).ConfigureAwait(false);
        if (slots.Count > 0)
        {
            var currency = string.IsNullOrWhiteSpace(fetchedCurrency)
                ? zone.CurrencyCode() : fetchedCurrency;
            europeanSpotPrices = new(zone.RawValue(), currency, now, slots);
            if (credentials?.Read(EntsoeGrant) is { Length: > 0 } storedToken)
            {
                PersistEnergyPrices(EnergyPriceKinds.EuropeanSpot,
                    EnergyPriceCache.Identity(zone.RawValue(), storedToken),
                    currency, now,
                    slots.Select(slot => new PriceSlot(slot.Start, slot.End, slot.SekPerKwh, null,
                        "ENTSO-E " + zone.RawValue())).ToArray());
            }
        }
        else if (recheck is { } cached && cached.Zone == zone.RawValue())
        {
            europeanSpotPrices = cached with
            {
                CheckedAt = EnergyFreshness.CheckedStamp(now, TimeSpan.FromMinutes(60), succeeded: false)
            };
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
            Platform.StartupLog.Write("planner-prices", exception);
            return [];
        }
    }

    /// <summary>
    /// Carries the selected car's command capabilities, enabled permissions, engine state and
    /// software reading into Plan. Null means "not known" and leaves the host-supplied gate in
    /// charge; an empty set is a real answer and hides the controls the car cannot run.
    /// </summary>
    private PlanFigures ApplyPlanContext(PlanFigures figures, ReadingSnapshot? reading)
    {
        var scope = session?.SelectedScope();
        var software = scope is null ? null : CarDataOf(scope)?.Software;
        var supported = scope is null
            ? null
            : CommandCapabilitiesFor(scope)
                .Where(command => commandSink?.Supports(command, scope) == true)
                .ToHashSet();
        return figures with
        {
            SupportedCommands = supported,
            // Local routine authoring can use the last profile after it expires (or the
            // provider's implemented set before the first profile arrives). Sending still goes
            // through the fresh capability and grant checks above.
            RoutineCommands = scope is null ? null : KnownCommandCapabilitiesFor(scope),
            EnabledFeatures = EnabledFeaturesOf(),
            EngineRunning = Number(reading, NowTelemetry.EngineRunning) is { } engine && engine != 0,
            Software = software is null ? null : new PlanSoftwareStatus(
                software.Version,
                software.State,
                software.ScheduledAt,
                software.State is "Downloaded" or "Deferred" or "Scheduled",
                software.State is "Downloaded" or "Deferred" or "Scheduled",
                software.State == "Scheduled")
        };
    }

    /// <summary>
    /// The commands a locally stored routine may offer while its editor is open. The fresh set is
    /// preferred; a last-known profile keeps the choices stable after the profile expires, and
    /// before any profile arrives the provider's implemented set is the only honest baseline.
    /// </summary>
    private IReadOnlySet<CommandCase> KnownCommandCapabilitiesFor(TripHistoryScope scope)
    {
        var profile = scope.Provider == PolestarProvider.ProviderName
            && polestarCommandCapabilities is { } cached && cached.Scope == scope
                ? cached.Profile
                : null;
        IReadOnlySet<CommandCase> known = scope.Provider == PolestarProvider.ProviderName
            ? profile?.Supported ?? PolestarCommandClient.Supported
            : CommandCapabilitiesFor(scope);
        return known
            .Where(command => commandSink?.Supports(command, scope) == true)
            .Where(command => profile is null || ProfileAllowsForRoutine(profile, command))
            .ToHashSet();
    }

    /// <summary>The profile flags that still have to be true for a locally authored step.</summary>
    private static bool ProfileAllowsForRoutine(PolestarCommandProfile profile, CommandCase command) =>
        command switch
        {
            CommandCase.SetChargeTarget =>
                ProfileAllows(profile, VehicleCapability.ChargeTarget, command),
            CommandCase.SetAmpLimit =>
                ProfileAllows(profile, VehicleCapability.ChargingCurrentLimit, command),
            CommandCase.SetGlobalChargeTimer =>
                ProfileAllows(profile, VehicleCapability.ChargingSchedule, command),
            CommandCase.SetClimateTimer or CommandCase.DeleteClimateTimer =>
                ProfileAllows(profile, VehicleCapability.ClimateTimers, command),
            CommandCase.CreateChargeLocationAtCar or CommandCase.UpdateChargeLocationAlias
                or CommandCase.UpdateChargeLocationAmpLimit
                or CommandCase.UpdateChargeLocationMinimumSoc
                or CommandCase.SetChargeLocationOptimisedCharging
                or CommandCase.DeleteChargeLocation =>
                ProfileAllows(profile, VehicleCapability.ChargeLocations, command),
            _ => true
        };

    /// <summary>
    /// True when automatic rates have a market series to read. Tibber is a source only while its
    /// home is connected; Sweden always has the spot market; another country needs its ENTSO-E
    /// zone and token. Fixed rates are their own source and need neither.
    /// </summary>
    private bool PlannerPriceSourceConfigured()
    {
        if (preferences is null)
        {
            return false;
        }

        var automatic =
            TryGetPreference(SettingsPreferences.RateMode, "fixed") == "automatic";
        var tibberConnected = TryGetPreference(SettingsPreferences.ElectricityProvider, "other")
                == "tibber"
            && !string.IsNullOrWhiteSpace(TryGetPreference(TibberHomeId, string.Empty));
        var swedish = TryGetPreference(SettingsPreferences.MarketCountry, "sweden") == "sweden";
        var european = EuropeanSpotZoneFromPreference() is not null
            && credentials?.Read(EntsoeGrant) is { Length: > 0 };
        return PlannerPermissions.HasPriceSource(automatic, tibberConnected, swedish, european);
    }

    /// <summary>The planner needs both its feature permission and a price source.</summary>
    private bool PlannerAvailable() =>
        PlannerPermissions.Available(
            EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.SmartChargingPlanner)),
            PlannerPriceSourceConfigured());

    /// <summary>
    /// True when both readings exist and the pack already sits at or above the target, using
    /// the same whole-percent truncation <see cref="ChargingPlannerSupport.NeededEnergyKwh"/>
    /// applies, so "no energy needed" and this predicate can never disagree. A missing battery
    /// or target is unknown, not at target.
    /// </summary>
    internal static bool IsAlreadyAtTarget(double? battery, int? target) =>
        battery is { } level && target is { } goal && double.IsFinite(level) && goal <= (int)level;

    /// <summary>
    /// The one notice the figures carry, decided from the same facts ApplyPlannerPrices
    /// computes. Precedence matters: at-target first (nothing to charge explains a missing
    /// window better than any other cause), then Home Assistant ownership (the local
    /// planner is paused, so a future-only price series must not read as "prices
    /// unavailable"), then a missing price series, then the demand cap, then — only when
    /// a charge is actually needed and no window fits — the outlook, split by whether
    /// tomorrow's automatic series has been published yet. An unpublished tomorrow
    /// explains the missing window; a complete outlook that still cannot hold the charge
    /// is the charge being too long. Pure so the producer decision can be tested without
    /// the host.
    /// </summary>
    internal static PlanPlannerNotice PlannerNoticeOf(
        bool hasPrice, bool spotNotConfigured, bool alreadyAtTarget, bool demandCapConfigured,
        double neededKwh, bool windowFound, bool automaticSeries, bool tomorrowPublished,
        bool homeAssistantOwns = false) =>
        alreadyAtTarget
            ? PlanPlannerNotice.AlreadyAtTarget
            : homeAssistantOwns
                ? PlanPlannerNotice.HomeAssistantOwnsCharging
                : !hasPrice
                    ? spotNotConfigured ? PlanPlannerNotice.SpotNotConfigured : PlanPlannerNotice.PricesUnavailable
                    : demandCapConfigured
                        ? PlanPlannerNotice.DemandCapNoData
                        : !windowFound && neededKwh > 0
                            ? automaticSeries && !tomorrowPublished
                                ? PlanPlannerNotice.PricesArriveLater
                                : PlanPlannerNotice.ChargeLongerThanOutlook
                            : PlanPlannerNotice.None;

    /// <summary>The time a needed charge takes at the planning power, to the minute.</summary>
    internal static TimeSpan PlannerChargeDuration(double neededKwh, double powerKw) =>
        neededKwh > 0 && powerKw > 0 && double.IsFinite(neededKwh) && double.IsFinite(powerKw)
            ? TimeSpan.FromMinutes(Math.Round(neededKwh / powerKw * 60))
            : TimeSpan.Zero;

    /// <summary>Where the displayed window comes from, mirroring the Domain controller.</summary>
    internal enum PlannerWindowSource
    {
        Fresh,
        Committed,
        SuppressedHomeAssistant
    }

    /// <summary>HA ownership suppresses planning entirely; an unexpired committed window is
    /// shown as committed instead of being re-planned; otherwise plan fresh.</summary>
    internal static PlannerWindowSource WindowSourceFor(bool homeAssistantOwns, bool hasUnexpiredCommitted) =>
        homeAssistantOwns
            ? PlannerWindowSource.SuppressedHomeAssistant
            : hasUnexpiredCommitted
                ? PlannerWindowSource.Committed
                : PlannerWindowSource.Fresh;

    /// <summary>
    /// Average price, energy and savings derived from a committed window and the current
    /// series, never from a fresh search. The average is the time-weighted price over the
    /// window and stays absent unless the series covers the whole window; the energy is the
    /// still-needed energy, or the window's duration at charger power when none is needed.
    /// </summary>
    internal static (double? AveragePrice, double EnergyKwh, double? Savings) CommittedWindowFigures(
        IReadOnlyList<PlannerPriceSlot> slots, PlannerWindow committed,
        double neededKwh, double powerKw, double? currentPrice)
    {
        var duration = committed.End - committed.Start;
        var energyKwh = neededKwh > 0 ? neededKwh : duration.TotalHours * powerKw;
        double coveredSeconds = 0;
        double weightedCost = 0;
        foreach (var slot in slots)
        {
            var from = slot.Start > committed.Start ? slot.Start : committed.Start;
            var to = slot.End < committed.End ? slot.End : committed.End;
            var seconds = (to - from).TotalSeconds;
            if (seconds > 0)
            {
                coveredSeconds += seconds;
                weightedCost += seconds * slot.SekPerKwh;
            }
        }

        double? average = duration.TotalSeconds > 0 && coveredSeconds >= duration.TotalSeconds - 1
            ? weightedCost / coveredSeconds
            : null;
        double? savings = average is { } value && currentPrice is { } current
            ? (current - value) * energyKwh
            : null;
        return (average, energyKwh, savings);
    }

    private PlanFigures ApplyPlannerPrices(PlanFigures figures, ReadingSnapshot? reading,
        double? battery, int? target, DateTimeOffset now, FleetVehicle? vehicle, bool stale)
    {
        figures = ApplyPlanContext(figures, reading);
        if (!EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.ChargingDetails)))
        {
            // Name the real gate. Returning the figures untouched left Notice=None and the
            // projection inferred "Prices unavailable" for a feature the reader switched off.
            return figures with { Notice = PlanPlannerNotice.ChargingDetailsOff };
        }

        if (!PlannerAvailable())
        {
            return figures with { Notice = PlanPlannerNotice.PlannerNotConfigured };
        }

        BackfillEnergyPrices();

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
        var europeanZone = automatic && !useTibber && !sweden
            ? EuropeanSpotZoneFromPreference() : null;
        var europeanConfigured = europeanZone is not null
            && credentials?.Read(EntsoeGrant) is { Length: > 0 };
        var europeanCache = europeanConfigured && europeanZone is { } cachedZone
            && europeanSpotPrices is { } savedEuropean && savedEuropean.Zone == cachedZone.RawValue()
            ? savedEuropean : null;
        var planningZone = selectedTibberHome is { TimeZone: { Length: > 0 } homeZone }
            && GridTariffZones.TryZoneFor(homeZone, out var supplierZone)
            ? supplierZone
            : europeanConfigured && europeanZone is { } priceZone
                ? priceZone.Zone()
                : sweden || useTibber
                    ? Stockholm
                    : AppDisplayPreferences.CreateFormatPolicy(preferences).HomeZone;
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Automatic,
            TryGetPreference(SettingsPreferences.Markup, 0d), TryGetPreference(SettingsPreferences.OtherCharges, 0d),
            TryGetPreference(PreferenceKeys.ElectricityIncludesVat, false));
        IReadOnlyList<PlannerPriceSlot> SwedishSpotSlots() =>
            spotPrices is { } cached && cached.Zone == selectedZone
                ? cached.Slots
                    .Select(slot => slot with { SekPerKwh = policy.RetailPrice(slot.SekPerKwh) })
                    .ToArray()
                : [];

        var tibberFallback = false;
        IReadOnlyList<PlannerPriceSlot> slots;
        if (!automatic)
        {
            slots = ChargingPlannerSupport.FixedSeries(TryGetPreference(PreferenceKeys.ElectricityPricePerKwh, 0d), now,
                TryGetPreference(SettingsPreferences.NightTariff, false)
                    ? TryGetPreference(SettingsPreferences.NightPrice, 0d) : null,
                TryGetPreference(SettingsPreferences.NightStart, 22),
                TryGetPreference(SettingsPreferences.NightEnd, 6), zone: planningZone);
        }
        else if (useTibber)
        {
            // Only a SEK series (native or converted with an explicit rate) may enter the SEK
            // planner. A non-SEK or empty Tibber answer falls back to the Swedish spot series
            // beside it, and the card names that fallback rather than pretending it is Tibber.
            var tibberSlots = selectedSupplier is { } tibberSupplier
                && EnergyCurrencyGuard.IsSek(tibberSupplier.Currency)
                    ? tibberSupplier.Slots.Select(slot => slot.ToPlannerSlot()).ToArray()
                    : [];
            var (chosen, fellBack) = PlannerPermissions.TibberOrSpot(tibberSlots, SwedishSpotSlots());
            slots = chosen;
            tibberFallback = fellBack;
        }
        else if (sweden)
        {
            slots = SwedishSpotSlots();
        }
        else
        {
            slots = europeanCache is { } marketCache
                ? marketCache.Slots
                    .Select(slot => slot with { SekPerKwh = policy.RetailPrice(slot.SekPerKwh) })
                    .ToArray()
                : [];
        }
        if (automatic && TryGetPreference(SettingsPreferences.PriceContract, "quarterHour") == "hourly")
        {
            slots = ChargingPlannerSupport.HourlySeries(slots);
        }

        var source = tibberFallback
            ? Localized("NowPlannerFallbackSwedishSpot", "Swedish spot ({0})", selectedZone)
            : useTibber
                ? selectedSupplier is { } supplier && !EnergyCurrencyGuard.IsSek(supplier.Currency)
                    ? "Tibber (" + supplier.Currency + ")"
                    : "Tibber"
                : !automatic ? Localized("NowFixedTariff", "Fixed tariff")
                : sweden ? selectedZone
                : europeanConfigured && europeanZone is { } namedZone ? "ENTSO-E " + namedZone.RawValue()
                : Localized("NowEuropeanSpotNotConfigured", "European spot not configured");

        // The grid company's transfer fee is billed in the meter's own currency and is already
        // VAT-inclusive. It lands after the retail series and its fixed other-charges amount, so
        // that amount is not charged a second time. A supplier priced in another currency keeps
        // its published numbers rather than mixing two markets' money.
        var gridTariff = preferences is { } tariffStore
            ? SettingsPreferences.ReadGridTariff(tariffStore)
            : GridTariff.None;
        var priceCurrency = selectedSupplier?.Currency
            ?? (automatic
                ? sweden ? "SEK" : europeanCache?.Currency ?? europeanZone?.CurrencyCode()
                : null);
        if (gridTariff.HasFee
            && (priceCurrency is null
                || string.Equals(priceCurrency, gridTariff.CurrencyCode, StringComparison.OrdinalIgnoreCase)))
        {
            slots = PlanGridFee.Apply(slots, gridTariff);
        }

        slots = slots
            .Where(slot => slot.End > slot.Start && double.IsFinite(slot.SekPerKwh))
            .OrderBy(slot => slot.Start)
            .ToArray();
        // PriceNow is the slot covering now only. A future-only series must not label its first
        // slot as the current price: it takes the PricesUnavailable branch below, which the
        // projection splits into CurrentPriceUnavailable (bars shown) / NoPrices (none shown).
        var price = ChargingPlanner.CurrentPrice(slots, now);

        // The planner plans with the car's own live charging power when it is drawing, and only
        // then with the paired charger's wall power; a stale reading falls back to the configured
        // output instead of planning from a figure the app cannot stand behind.
        var live = PlanLiveChargingOf();
        var measuredPower = stale || !live.IsCharging ? null : live.PowerKw;
        var meterLabel = measuredPower is null
            ? Localized("NowPlannerConfiguredPower", "Configured charging power")
            : Localized("NowPlannerMeasuredWallPower", "Measured wall power");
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
        var contract = TryGetPreference(SettingsPreferences.PriceContract, "quarterHour");
        var granularity = automatic && contract == "quarterHour"
            ? TimeSpan.FromMinutes(15) : TimeSpan.FromHours(1);
        var demandCap = TryGetPreference(PlanPlannerPreferences.DemandPlanCapKw, 0d);
        var demandCapConfigured = double.IsFinite(demandCap) && demandCap > 0;
        // The supported providers do not report a household meter, so a configured cap has no
        // baseline to add the charger to. The card says that plainly instead of planning past it.
        // Home Assistant ownership and an unexpired committed window come first, mirroring the
        // Domain controller, which skips HA-owned cars and acts on the committed window instead
        // of re-planning: HA-owned suppresses every cheapest-window figure, and a committed
        // window's figures are derived from that window, not from a fresh search.
        var plannerScope = session?.SelectedScope();
        var homeAssistantOwns = plannerScope is not null
            && HomeAssistantOwnsCharging(VehicleIdForCharger(plannerScope));
        PlannerWindow? committedWindow = null;
        if (!homeAssistantOwns)
        {
            var committedVin = vehicle?.Vin ?? plannerScope?.Vin;
            if (committedVin is { Length: > 0 } && preferences is { } committedStore)
            {
                committedWindow = new PlannerPreferenceStore(committedStore).CommittedWindow(committedVin);
            }
        }

        var unexpiredCommitted = committedWindow is { } candidate && candidate.End > now
            ? candidate
            : (PlannerWindow?)null;
        var windowSource = WindowSourceFor(homeAssistantOwns, unexpiredCommitted is not null);
        DateTimeOffset? windowStart = null;
        DateTimeOffset? windowEnd = null;
        double? plannedAverage = null;
        double? plannedEnergyKwh = null;
        double? plannedSavings = null;
        if (windowSource == PlannerWindowSource.Committed && unexpiredCommitted is { } committed)
        {
            windowStart = committed.Start;
            windowEnd = committed.End;
            (plannedAverage, plannedEnergyKwh, plannedSavings) = CommittedWindowFigures(
                slots, committed, needed, power, price);
        }
        else if (windowSource == PlannerWindowSource.Fresh && !demandCapConfigured)
        {
            if (ChargingPlanner.CheapestWindow(slots, now, needed, power, granularity) is { } fresh)
            {
                windowStart = fresh.Start;
                windowEnd = fresh.End;
                plannedAverage = fresh.AveragePrice;
                plannedEnergyKwh = fresh.EnergyKwh;
                plannedSavings = fresh.Savings;
            }
        }

        var hasWindow = windowStart is not null && windowEnd is not null;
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
                    windowStart is { } selectedStart && windowEnd is { } selectedEnd
                        && barStart < selectedEnd && barEnd > selectedStart);
            })
            .ToArray();
        var hasPriceBars = bars.Length > 0;
        var tomorrowPublished = slots.Any(slot => slot.Start >= tomorrow);
        var notice = PlannerNoticeOf(
            hasPrice: price is not null,
            spotNotConfigured: automatic && !useTibber && !sweden && !europeanConfigured,
            alreadyAtTarget: IsAlreadyAtTarget(battery, target),
            demandCapConfigured,
            neededKwh: needed,
            windowFound: hasWindow,
            automaticSeries: automatic,
            tomorrowPublished,
            homeAssistantOwns: homeAssistantOwns);
        string? noticeArgument = notice switch
        {
            PlanPlannerNotice.ChargeLongerThanOutlook => FormatPlannerChargeDuration(needed, power),
            PlanPlannerNotice.PricesArriveLater => FormatPlannerPublicationTime(day, planningZone),
            PlanPlannerNotice.AlreadyAtTarget when target is { } goal =>
                goal.ToString(CultureInfo.InvariantCulture) + "%",
            _ => null
        };
        var fallbackReason = tibberFallback
            ? Localized("NowPlannerTibberFallbackReason",
                "Tibber did not answer with a usable SEK series, so Swedish spot prices are used.")
            : null;
        return figures with
        {
            PriceNow = new PlanReading(price, source, tibberFallback, fallbackReason),
            CheapestWindowStart = windowStart is { } planStart
                ? new PlanTimeReading(planStart, source, tibberFallback, fallbackReason) : null,
            CheapestWindowEnd = windowEnd is { } planEnd
                ? new PlanTimeReading(planEnd, source, tibberFallback, fallbackReason) : null,
            PlannedAveragePrice = plannedAverage is { } average
                ? new PlanReading(average, source, tibberFallback, fallbackReason) : null,
            EstimatedCost = plannedAverage is { } averageCost && plannedEnergyKwh is { } energyCost && energyCost > 0
                ? averageCost * energyCost : null,
            EstimatedSavings = plannedSavings,
            PriceChart = hasPriceBars
                ? new(bars, (now - start).TotalHours, (chartEnd - start).TotalHours, start, planningZone)
                : null,
            UsesModelCapacity = usesModelCapacity,
            ChargerPowerKw = hasWindow ? new PlanReading(power, meterLabel) : null,
            PriceUnit = !tibberFallback && selectedSupplier?.Currency is { } supplierCurrency
                ? supplierCurrency
                : automatic
                    ? sweden || tibberFallback ? "SEK" : europeanCache?.Currency
                        ?? europeanZone?.CurrencyCode()
                        ?? TryGetPreference(PreferenceKeys.ElectricityCurrencySymbol, "kr")
                    : TryGetPreference(PreferenceKeys.ElectricityCurrencySymbol, "kr"),
            Notice = notice,
            NoticeArgument = noticeArgument
        };
    }

    /// <summary>The needed charge formatted as the Plan panel and the card's duration line read it.</summary>
    private string FormatPlannerChargeDuration(double neededKwh, double powerKw)
    {
        var totalMinutes = (int)Math.Round(PlannerChargeDuration(neededKwh, powerKw).TotalMinutes);
        if (totalMinutes < 60)
        {
            return Localized("NowPlannerChargeMinutes", "{0} min", totalMinutes);
        }

        return totalMinutes % 60 == 0
            ? Localized("NowPlannerChargeHours", "{0} h", totalMinutes / 60)
            : Localized("NowPlannerChargeDuration", "{0} h {1} min", totalMinutes / 60, totalMinutes % 60);
    }

    /// <summary>Tomorrow's automatic prices go on sale at 14:15 in the planning zone.</summary>
    private string FormatPlannerPublicationTime(DateTime day, TimeZoneInfo planningZone)
    {
        var publication = GridTariffZones.ResolveWallTime(
            new DateTime(day.Year, day.Month, day.Day, 14, 15, 0, DateTimeKind.Unspecified),
            planningZone);
        return AppDisplayPreferences.CreateFormatPolicy(preferences).FormatTime(publication);
    }

    /// <summary>The automatic market series currently held for the selected home/zone. Empty
    /// means no market price is available; callers must not substitute a zero.</summary>
    internal IReadOnlyList<PlannerPriceSlot> PlannerMarketSlots()
    {
        if (preferences is null
            || !string.Equals(TryGetPreference(SettingsPreferences.RateMode, "fixed"),
                "automatic", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        if (string.Equals(TryGetPreference(SettingsPreferences.ElectricityProvider, "other"),
                "tibber", StringComparison.OrdinalIgnoreCase))
        {
            var home = TryGetPreference(TibberHomeId, string.Empty);
            return tibberPrices is { } prices && prices.HomeId == home
                ? prices.Slots.Select(slot => slot.ToPlannerSlot()).ToArray()
                : [];
        }

        if (string.Equals(TryGetPreference(SettingsPreferences.MarketCountry, "sweden"),
                "sweden", StringComparison.OrdinalIgnoreCase))
        {
            var zone = TryGetPreference(SettingsPreferences.PriceZone, "SE3");
            return spotPrices is { } prices && prices.Zone == zone ? prices.Slots : [];
        }

        return EuropeanSpotZoneFromPreference() is { } selected
            && europeanSpotPrices is { } european && european.Zone == selected.RawValue()
                ? european.Slots
                : [];
    }

    /// <summary>True when the cached series already contains supplier fees and tax, so the report
    /// must not add the Swedish retail policy a second time.</summary>
    internal bool PriceSlotsAreAllIn =>
        string.Equals(TryGetPreference(SettingsPreferences.RateMode, "fixed"),
            "automatic", StringComparison.OrdinalIgnoreCase)
        && string.Equals(TryGetPreference(SettingsPreferences.ElectricityProvider, "other"),
            "tibber", StringComparison.OrdinalIgnoreCase);

    /// <summary>The price the recorder should stamp onto a charging observation. A missing current
    /// slot stays absent rather than inventing a zero; the basis travels with the session.</summary>
    internal ChargingPriceContext? ChargingPriceAt(DateTimeOffset at)
    {
        if (preferences is not { } store)
        {
            return null;
        }

        var automatic = string.Equals(
            TryGetPreference(SettingsPreferences.RateMode, "fixed"),
            "automatic", StringComparison.OrdinalIgnoreCase);
        var currency = CurrencyCode.Normalize(
            TryGetPreference(PreferenceKeys.ElectricityCurrencySymbol, "SEK"), "SEK");
        if (!automatic)
        {
            var day = TryGetPreference(PreferenceKeys.ElectricityPricePerKwh, 0d);
            if (!double.IsFinite(day) || day < 0)
            {
                return null;
            }

            var nightEnabled = TryGetPreference(SettingsPreferences.NightTariff, false);
            var night = TryGetPreference(SettingsPreferences.NightPrice, 0d);
            var localHour = TimeZoneInfo.ConvertTime(at, AppHomeTimeZone().Zone).Hour;
            var start = TryGetPreference(SettingsPreferences.NightStart, 22);
            var end = TryGetPreference(SettingsPreferences.NightEnd, 6);
            var inNight = nightEnabled && night > 0
                && (start <= end ? localHour >= start && localHour < end
                    : localHour >= start || localHour < end);
            var retail = inNight ? night : day;
            return new ChargingPriceContext(retail, retail, currency,
                inNight ? "fixed-night" : "fixed");
        }

        IReadOnlyList<PlannerPriceSlot> slots = PlannerMarketSlots();

        var slot = ChargingPlanner.CurrentPrice(slots, at);
        if (slot is not { } price || !double.IsFinite(price))
        {
            return null;
        }

        var policy = CurrentRatePolicy();
        var allIn = string.Equals(
            TryGetPreference(SettingsPreferences.ElectricityProvider, "other"),
            "tibber", StringComparison.OrdinalIgnoreCase);
        var retailPrice = allIn || !CurrencyCode.Same(currency, "SEK")
            ? price
            : policy.RetailPrice(price);
        return new ChargingPriceContext(price, retailPrice, currency,
            allIn ? "tibber-all-in" : "spot");
    }
}
