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

public sealed partial class App
{
    // Sticky drawing support (agent 77): once a scope proved it reports openings, a later
    // snapshot that drops those readings must not unmount the card the reader already sees;
    // the card draws its honest Not reported state instead. Weather support latches the same
    // way while location sharing stays allowed. Neither latch is ever derived from card
    // presence, and the feature/share gates are re-read on every projection, so switching a
    // feature (or the weather share consent) off still hides the card/button at once. These
    // latches only affect drawing classification; command executability keeps its strict
    // freshness gates in CommandCapabilitiesFor/NowCommandIntents.
    private readonly HashSet<TripHistoryScope> openingsSupportedScopes = [];
    private TripHistoryScope? weatherSupportedScope;

    internal static bool StickyOpeningsSupport(bool supportedNow, bool featureEnabled, bool rememberedForScope) =>
        featureEnabled && (supportedNow || rememberedForScope);

    internal static bool StickyWeatherSupport(bool hasServiceWeatherNow, bool rememberedForScope, bool shareAllowed) =>
        hasServiceWeatherNow || (rememberedForScope && shareAllowed);

    /// <summary>
    /// IMP-01: one refresh, one host-side projection. Every page, the tray and the compact panel
    /// consume this value. A key the car did not report stays null; no powertrain, schedule, price
    /// or zero reading is invented to fill a gap.
    /// </summary>
    private ShellSnapshot Project(SessionRefreshResult result, ShellHistoryData historyData)
    {
        var reading = result.Reading?.Snapshot;
        var scope = result.Scope;
        var signals = TraySignals.From(reading);
        var at = DateTimeOffset.UtcNow;
        // A fetched-now copy of a three-hour-old vehicle report is still stale: the age that
        // matters is the car's report time, not the fetch that carried it here. The window is
        // the shared ten-minute freshness window; cache and offline remain separate, and a
        // reading with no report time at all is stale (fail-safe) rather than fresh.
        var staleByAge = ReportStale(reading, at);
        var stale = result.IsCached || result.IsOffline || staleByAge;
        var readouts = VehicleReadouts.From(result);
        var battery = readouts.BatteryPercentage;
        var target = readouts.ChargeTargetPercentage is { } chargeTarget ? (int?)Math.Round(chargeTarget) : null;
        var power = readouts.ChargingPowerWatts;
        var fuel = Number(reading, VolvoProvider.FuelLevelKey);
        var minutesToTarget = Number(reading, VolvoProvider.EstimatedChargingTimeKey);
        var weather = WeatherFor(scope, reading, at);
        // The car's ambient sensor and the weather service are different facts. Ambient feeds
        // the range forecast below; only service weather opens the weather UI (see the
        // SupportsWeather/HasWeather gates and WeatherTemperatureText), so a consent-off reader
        // never gets a weather button showing the car sensor with an empty flyout.
        var ambientTemperature = Number(reading, "ambientTemperatureCelsius", "ambientTemperature", "ambientTempC");
        var serviceTemperature = weather?.Temperature;
        var hasServiceWeather = HasServiceWeather(serviceTemperature);
        var outsideTemperature = OutsideTemperature(ambientTemperature, serviceTemperature);
        var weatherObservedAt = weather is null ? ReadingTime(reading, "weatherReportedAtUnixSeconds")
            : weather.ObservedAt;
        var charging = readouts.ChargingState;
        var source = SourceOf(scope?.Provider);
        var specifications = SpecificationsOf(result, source);
        var figures = FiguresOf(reading, source, battery, target, at, scope, stale);
        var schedules = SchedulesOf(CarDataOf(scope), scope);
        var enabledIds = EnabledFeaturesOf();
        var capabilities = CapabilitiesOf(reading, scope);
        var hasElectricRange = result.Powertrain is VehiclePowertrain.BatteryElectric
            or VehiclePowertrain.PlugInHybrid or VehiclePowertrain.MildHybrid;
        var nowFeatures = NowFeaturesOf(enabledIds);
        var exceptions = NowWarningsOf(reading, nowFeatures, CarDataOf(scope)?.Health);
        var checks = ReadinessChecksOf(hasElectricRange, battery, fuel, result.IsCached, reading, at, nowFeatures);
        var readiness = DepartureOf(schedules, at, battery, target, power, minutesToTarget,
            result.IsCached, reading);
        var departureAt = NextDepartureOf(schedules, at);
        var hourly = weather?.Hourly ?? [];
        var rangePoints = historyData.Samples
            .Where(sample => sample.AmbientTemperatureCelsius is { } pointTemperature
                && sample.AverageConsumption is { } consumption)
            .Select(sample => (sample.AmbientTemperatureCelsius!.Value, sample.AverageConsumption!.Value))
            .ToArray();
        var rangeForecast = RangeForecast.Forecast(
            rangePoints,
            readouts.RangeKilometers is { } reportedRange ? (int)Math.Round(reportedRange) : null,
            outsideTemperature, departureAt, hourly);
        var departureAdvice = DepartureWeatherAdvice.Advice(
            schedules ?? [], schedules?.Where(schedule => schedule.Kind == ScheduleKind.Climate).ToArray() ?? [],
            null, hourly, at);
        var currentLimit = Number(reading, VolvoProvider.ChargingCurrentLimitKey);
        var details = ControlDetailsOf(target, currentLimit, minutesToTarget, charging, capabilities);
        var pending = NowReceiptsOf(scope);
        var selected = providers?.Fleet.Selected;
        var modelName = selected is { } car && car.Scope == scope ? VehicleDisplayName(car) : null;
        var modelTitle = selected is { } titled && titled.Scope == scope ? VehicleModelTitle(titled) : null;
        var presentation = selected is { } shown && shown.Scope == scope
            ? NowPresentationOf(shown, PrivacyRedactionEnabled) : null;
        // Attention and the saved layout are known before the detail cards are built: the
        // Exceptions card dedupes against the Attention card only when both are placed, so
        // the kinds are decoded from the very text the page will show and the placed flags
        // come from the same VisibleItems list the snapshot publishes below as Layout.
        var attention = AttentionTextOf(signals, checks);
        var attentionKinds = NowAttentionPresentation.Decode(attention)
            .Select(row => row.Kind).OfType<NowAttentionKind>().ToArray();
        var composition = TabComposition.FromJson(TryGetPreference(TabLayoutSection.CompositionKey, string.Empty));
        var nowItems = composition.VisibleItems(TabRef.Vehicle);
        var cards = NowDetailCards(reading, nowFeatures, charging, target, battery, readouts.Battery.Value,
            power, minutesToTarget, historyData, at, result.Selected, result.Powertrain, exceptions,
            attentionKinds,
            attentionPlaced: nowItems.Contains(TabItemId.VehicleAttention),
            exceptionsPlaced: nowItems.Contains(TabItemId.VehicleExceptions));
        bool HasCardReading(NowCardKind kind) => cards.GetValueOrDefault(kind)?.HasReading == true;
        var states = NowControlStates(reading, charging, power, target, currentLimit, nowFeatures);
        var commandsForCar = scope is null ? NoPolestarCapabilities : CommandCapabilitiesFor(scope);
        // Drawing classification uses the last-known command set for this scope (agent 77);
        // executability above stays on the strict, expiry-gated commandsForCar intents.
        var displayCommandsForCar = scope is null ? NoPolestarCapabilities : DisplayCommandCapabilitiesFor(scope);
        var commandProfile = scope is not null && polestarCommandCapabilities is { } savedProfile
            && savedProfile.CanUseFor(scope, at)
            ? savedProfile.Profile : null;
        var openingsSupportedNow = OpeningsSupported(reading, nowFeatures.Contains(NowFeatureFlag.ExteriorStatus));
        if (openingsSupportedNow && scope is not null)
        {
            openingsSupportedScopes.Add(scope);
        }

        var weatherShareAllowed = !PrivacyRedactionEnabled
            && nowFeatures.Contains(NowFeatureFlag.VehicleWeather)
            && nowFeatures.Contains(NowFeatureFlag.VehicleLocation)
            && TryGetPreference(PreferenceKeys.ShareVehicleLocationForWeather, false);
        if (hasServiceWeather && scope is not null)
        {
            weatherSupportedScope = scope;
        }
        var intents = NowCommandIntents(reading, nowFeatures, details, commandsForCar,
            target, currentLimit, charging, at, stale, commandProfile, scope);
        var planner = PlannerViewModelOf(figures, schedules, showOpenInPlan: false);
        var receiptViewModels = ReceiptViewModelsOf(pending, at, scope);
        var receipt = receiptViewModels.Count > 0 ? receiptViewModels[0] : null;
        var homeCharger = HomeChargerViewModelOf(scope, modelName, at);
        var cars = providers?.Fleet.VisibleVehicles.Select(vehicle => new CompactCar(
            CarId(vehicle), VehicleDisplayName(vehicle))).ToArray();
        var selectedCarId = selected is { } picked && picked.Scope == scope ? CarId(picked) : null;
        var fullNowPlanner = composition.ViewType(TabItemId.ControlsChargingPlanner, TabRef.Vehicle) == CardViewType.Full;
        var nowPlanner = PlannerViewModelOf(figures, schedules,
            summary: !fullNowPlanner, showOpenInPlan: true);

        var displayFormat = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var rangeForecastText = rangeForecast is { } forecast
            ? Localized("NowRangeForecast", "{0} at departure: about {1}",
                displayFormat.FormatTemperature(forecast.TemperatureCelsius),
                displayFormat.FormatDistance(forecast.RangeKm, decimals: 0))
            : null;
        var departureAdviceText = DepartureAdviceTextOf(departureAdvice);
        var now = new NowVehicleSnapshot(
            new NowPlacementContext(
                result.Selected
                    ? new NowVehicleContext(true, result.Powertrain,
                        SupportsWeather: StickyWeatherSupport(hasServiceWeather,
                            scope is not null && weatherSupportedScope == scope, weatherShareAllowed),
                        SupportsOpenings: StickyOpeningsSupport(openingsSupportedNow,
                            nowFeatures.Contains(NowFeatureFlag.ExteriorStatus),
                            scope is not null && openingsSupportedScopes.Contains(scope)),
                        SupportsTyres: nowFeatures.Contains(NowFeatureFlag.TyreAndWarnings),
                        SupportsLocation: cards.ContainsKey(NowCardKind.Location),
                        SupportsHomeCharger: homeCharger is { IsTibberLiveOnly: false })
                    : null,
                new NowCardTelemetry(
                    HasIdentity: result.Selected,
                    HasReceipts: pending.Count > 0,
                    HasAttention: attention is not null,
                    HasExceptions: exceptions.Count > 0,
                    HasWeather: hasServiceWeather,
                    HasCharging: HasCardReading(NowCardKind.Charging),
                    HasHomeChargerData: homeCharger is not null,
                    HasFuelOrEngine: HasCardReading(NowCardKind.FuelEngine),
                    HasReadiness: checks.Count > 0,
                    HasOpenings: HasCardReading(NowCardKind.Openings),
                    HasTyres: HasCardReading(NowCardKind.Tyres),
                    HasLocation: HasCardReading(NowCardKind.Location)),
                HomeChargerSignedIn: homeCharger is { IsTibberLiveOnly: false }),
            EnabledFeatures: nowFeatures,
            ChosenControls: NowQuickControls.ParseStored(
                TryGetPreference(NowControlsKey, NowQuickControls.Serialize(NowQuickControls.Defaults))),
            Capabilities: capabilities,
            SupportsTrunkControl: displayCommandsForCar.Contains(CommandCase.OpenTailgate)
                || displayCommandsForCar.Contains(CommandCase.CloseTailgate) || displayCommandsForCar.Contains(CommandCase.UnlockTrunk),
            ChargingState: charging,
            ChargingStateText: states.GetValueOrDefault(NowQuickControl.Charging),
            BatteryPercentage: battery,
            ChargeTargetPercentage: target,
            BatteryText: readouts.Battery.Value,
            RangeText: readouts.RangeKilometers is { } range ? displayFormat.FormatDistance(range, decimals: 0) : null,
            ReadinessText: DepartureReadinessTextOf(readiness, checks),
            RangeForecastText: rangeForecastText,
            DepartureAdviceText: departureAdviceText,
            DepartureText: DepartureTextOf(NextDepartureOf(schedules, at), at),
            LatestChargingSessionText: LatestSessionTextOf(historyData.Sessions),
            WeatherTemperatureText: serviceTemperature is { } degrees
                ? displayFormat.FormatTemperature(degrees) : null,
            WeatherConditionText: NowWeatherCondition(weather?.Code),
            WeatherObservedText: weatherObservedAt is { } observed
                ? Localized("NowWeatherObserved", "Observed {0}", AgePhrase(observed, at))
                : null,
            AttentionText: attention,
            ModelName: modelName,
            ModelTitle: modelTitle,
            VehicleIdentityText: selected?.Scope == scope ? selected?.Build?.RegistrationNumber ?? scope?.Vin : scope?.Vin,
            FreshnessText: FreshnessOf(reading, at),
            ErrorText: ErrorOf(result),
            IsCached: result.IsCached,
            IsOffline: result.IsOffline,
            IsStale: staleByAge,
            ReducedMotion: shell?.ReducedMotion ?? false,
            ControlDetails: details,
            ControlStates: states,
            Planner: nowPlanner,
            HomeCharger: homeCharger,
            Receipt: receipt,
            Receipts: receiptViewModels,
            DetailCards: cards,
            Cars: cars,
            SelectedCarId: selectedCarId,
            CommandIntents: intents,
            CommandDiscoveryError: CommandDiscoveryBlocker(),
            Layout: nowItems,
            SummaryCards: nowItems.Where(item => composition.ViewType(item, TabRef.Vehicle) == CardViewType.Summary)
                .ToHashSet(),
            Presentation: presentation,
            PrivacyRedaction: PrivacyRedactionEnabled,
            IsSignedIn: IsSignedIn());

        var clock = ReaderClock();
        // The shared charging-time key is Volvo's time-to-target but Polestar's minutes-to-full
        // (renamed by the Polestar adapter), so the compact finish reads each provider's own
        // to-target key instead of mislabelling a full-charge estimate as a target finish.
        var isPolestar = scope?.Provider == PolestarProvider.ProviderName;
        var compact = CompactReadoutProjection.Project(result.Selected
            ? new CompactVehicleReading(
                battery, charging, target, power,
                RangeKm: readouts.RangeKilometers,
                CheckedAt: reading?.FetchedAt,
                IsOffline: result.IsOffline,
                IsCached: result.IsCached,
                ModelName: now.ModelName,
                Cars: cars,
                SelectedCarId: selectedCarId,
                IsLocked: NowTelemetry.Flag(reading, NowTelemetry.Locked),
                ClimateActive: CompactVehicleReading.Flag(reading?.Values, TraySignals.ClimateActiveKey, "isClimateActive"),
                NextDeparture: departureAt,
                MinutesToTarget: CompactMinutesToTarget(reading, isPolestar),
                Clock: clock,
                DistanceUnit: displayFormat.DistanceUnit,
                IsStale: staleByAge,
                ReportedAt: NewestReportTime(reading),
                Now: at)
            : null);
        var tray = result.Selected ? (result.Tray.ToTrayStatusInputs() with
        {
            Offline = result.IsOffline || result.IsCached,
            ChargingFault = charging == DomainChargingState.Fault
                || ConnectionOf(reading) == DomainChargerConnection.Fault,
            RemoteOperationUntil = pending.Where(receipt => receipt.IsPending)
                .Select(receipt => (DateTimeOffset?)receipt.ConfirmationDeadline).Max()
        }).RequireLiveCharging(compact.IsLiveCharging) : default;
        if (result.Selected && charging == DomainChargingState.Unknown && !tray.IsCharging)
        {
            tray = tray with { ChargingUnconfirmed = true };
        }

        return new ShellSnapshot(
            result, now with { VehicleImage = CarImageOf(scope) }, tray,
            TrayMenuInputsOf(
                result, now, reading, minutesToTarget,
                nowFeatures.Contains(NowFeatureFlag.ExteriorStatus)) with
            {
                Clock = clock
            }, compact,
            specifications.Build, specifications.Specifications,
            specifications.Supported, figures, schedules, historyData,
            IsSignedIn(), enabledIds,
            Notice: null,
            Readiness: readiness,
            Planner: planner,
            HomeCharger: homeCharger,
            Receipt: receipt,
            VehicleImage: CarImageOf(scope),
            CarDetails: CarDetailsOf(scope, reading, source));
    }

    /// <summary>Reads a preference without letting a broken store abort a projection.</summary>
    private T TryGetPreference<T>(PreferenceDescriptor<T> key, T fallback)
    {
        try
        {
            // An explicit store check avoids ?? on an unconstrained T (CS8978).
            return preferences is { } store ? store.Get(key) : fallback;
        }
        catch (Exception exception)
        {
            StartupLog.Write("preference-read", exception);
            return fallback;
        }
    }

    /// <summary>
    /// Now's feature flags are the subset of stored AppFeature identifiers its cards consult.
    /// A remote consent never implies a Now reading feature; only the recorded identifiers do.
    /// </summary>
    private static IReadOnlySet<NowFeatureFlag> NowFeaturesOf(IReadOnlySet<string> enabled)
    {
        var pairs = new (AppFeature Feature, NowFeatureFlag Flag)[]
        {
            (AppFeature.VehicleImage, NowFeatureFlag.VehicleImage),
            (AppFeature.ChargingDetails, NowFeatureFlag.ChargingDetails),
            (AppFeature.VehicleHealth, NowFeatureFlag.VehicleHealth),
            (AppFeature.ExteriorStatus, NowFeatureFlag.ExteriorStatus),
            (AppFeature.TyreAndWarnings, NowFeatureFlag.TyreAndWarnings),
            (AppFeature.VehicleWeather, NowFeatureFlag.VehicleWeather),
            (AppFeature.VehicleLocation, NowFeatureFlag.VehicleLocation),
            (AppFeature.ChargingSchedule, NowFeatureFlag.ChargingSchedule),
            (AppFeature.SmartChargingPlanner, NowFeatureFlag.SmartChargingPlanner),
            (AppFeature.RemoteClimate, NowFeatureFlag.RemoteClimate),
            (AppFeature.RemotePreCleaning, NowFeatureFlag.RemotePreCleaning),
            (AppFeature.RemoteCharging, NowFeatureFlag.RemoteCharging),
            (AppFeature.RemoteLocks, NowFeatureFlag.RemoteLocks),
            (AppFeature.RemoteWindows, NowFeatureFlag.RemoteWindows),
            (AppFeature.RemoteHonkFlash, NowFeatureFlag.RemoteHonkFlash)
        };
        var result = new HashSet<NowFeatureFlag>();
        foreach (var (feature, flag) in pairs)
        {
            if (enabled.Contains(AppFeatures.Id(feature)))
            {
                result.Add(flag);
            }
        }

        return result;
    }

    /// <summary>
    /// The last-known command set for this scope, regardless of the 15-minute executability
    /// expiry (agent 77). This feeds only drawing classification (Now capabilities, trunk
    /// support): a profile that aged past its command window — the gap between the first
    /// paint of a refresh and its capability enrich — must not reclassify drawn tiles as
    /// unsupported. Sending still requires the strict set from <c>CommandCapabilitiesFor</c>
    /// (CanUseFor/IsCurrent) plus the command authority; no intent is offered from this set.
    /// </summary>
    private IReadOnlySet<CommandCase> DisplayCommandCapabilitiesFor(TripHistoryScope scope) =>
        scope.Provider == PolestarProvider.ProviderName
            ? (polestarCommandCapabilities is { } polestar && polestar.Scope == scope
                ? polestar.Profile.Supported : NoPolestarCapabilities)
            : (volvoCommandCapabilities is { } volvo && volvo.Scope == scope
                ? volvo.Commands : NoPolestarCapabilities);

    /// <summary>Now drawing capabilities for a Polestar supported-command set (see DisplayCommandCapabilitiesFor).</summary>
    internal static IReadOnlySet<NowCapability> PolestarDisplayCapabilities(IReadOnlySet<CommandCase> supported)
    {
        var capabilities = new HashSet<NowCapability>();
        if (supported.Contains(CommandCase.SetChargeTarget))
        {
            capabilities.Add(NowCapability.ChargeTarget);
        }

        if (supported.Contains(CommandCase.SetAmpLimit))
        {
            capabilities.Add(NowCapability.ChargingCurrentLimit);
        }

        if (supported.Contains(CommandCase.StartPreCleaning))
        {
            capabilities.Add(NowCapability.PreCleaning);
        }

        if (supported.Contains(CommandCase.OpenWindows) || supported.Contains(CommandCase.CloseWindows))
        {
            capabilities.Add(NowCapability.Windows);
        }

        if (supported.Contains(CommandCase.HonkAndFlash) || supported.Contains(CommandCase.FlashLights)
            || supported.Contains(CommandCase.HonkHorn))
        {
            capabilities.Add(NowCapability.HonkAndFlash);
        }

        return capabilities;
    }

    private IReadOnlySet<NowCapability> CapabilitiesOf(ReadingSnapshot? reading, TripHistoryScope? scope)
    {
        if (scope?.Provider == PolestarProvider.ProviderName)
        {
            // Last-known for this scope, not the expiry-gated set: see DisplayCommandCapabilitiesFor.
            var supported = polestarCommandCapabilities is { } cached && cached.Scope == scope
                ? cached.Profile.Supported : NoPolestarCapabilities;
            return PolestarDisplayCapabilities(supported);
        }

        var capabilities = new HashSet<NowCapability>();
        var volvoSupported = scope is null ? NoPolestarCapabilities : DisplayCommandCapabilitiesFor(scope);
        foreach (var capability in VolvoCapabilitiesOf(reading, volvoSupported))
        {
            capabilities.Add(capability);
        }

        return capabilities;
    }

    /// <summary>
    /// The newest vehicle report instant in the snapshot: the battery report time and the
    /// charging report time the providers already publish. Either one proves the car reported
    /// recently; neither is replaced by the fetch that carried the copy.
    /// </summary>
    internal static DateTimeOffset? NewestReportTime(ReadingSnapshot? reading)
    {
        var reported = ReadingTime(reading, "reportedAtUnixSeconds");
        var charging = ReadingTime(reading, NowTelemetry.ChargingReportedAt);
        return reported is { } battery && charging is { } charge
            ? (battery >= charge ? battery : charge)
            : reported ?? charging;
    }

    /// <summary>
    /// Age staleness from the car's own report time, inside the shared ten-minute window
    /// (<see cref="VehicleFreshness"/>). A just-fetched copy of an old report is stale, and a
    /// reading with no report time is stale rather than fresh; cache and offline stay separate.
    /// </summary>
    internal static bool ReportStale(ReadingSnapshot? reading, DateTimeOffset now) =>
        !VehicleFreshness.IsFresh(NewestReportTime(reading), false, now);

    /// <summary>
    /// Readings-presence probe for tyre data (not the support gate): support is the tyre
    /// feature alone, so a placed Tyres card draws its honest not-reported state on cars
    /// whose snapshot carries no tyre keys instead of vanishing. This helper remains for
    /// tests/callers that need raw readings presence.
    /// </summary>
    internal static bool TyresSupported(ReadingSnapshot? reading, bool tyreFeatureEnabled) =>
        tyreFeatureEnabled && NowTelemetry.Wheels.Any(wheel =>
            NowTelemetry.Number(reading, NowTelemetry.TyrePressure(wheel)) is not null
            || NowTelemetry.Number(reading, NowTelemetry.TyreWarning(wheel)) is not null);

    /// <summary>
    /// Openings support follows reported opening readings plus the exterior-status feature,
    /// never card presence: the producer draws an unavailable Openings card even when the car
    /// reported no opening, and support must not follow that circular signal. A reported
    /// panel in any known state (open, closed or ajar) is support; all-unknown is not.
    /// </summary>
    internal static bool OpeningsSupported(ReadingSnapshot? reading, bool exteriorFeatureEnabled) =>
        exteriorFeatureEnabled && NowTelemetry.Openings.Any(key =>
            NowTelemetry.Opening(reading, key) != DomainOpeningState.Unknown);

    /// <summary>Only a service-weather temperature opens the weather UI; ambient never does.</summary>
    internal static bool HasServiceWeather(double? serviceTemperatureCelsius) =>
        serviceTemperatureCelsius is not null;

    /// <summary>
    /// The outside temperature the range forecast may use: the car's ambient sensor when it
    /// reported one, otherwise the service reading. Forecast input only, never a weather gate.
    /// </summary>
    internal static double? OutsideTemperature(double? ambientTemperatureCelsius, double? serviceTemperatureCelsius) =>
        ambientTemperatureCelsius ?? serviceTemperatureCelsius;

    /// <summary>
    /// Minutes to the charge target for the compact finish, from the provider's own key:
    /// Volvo's estimated-charging-time key already is a time-to-target, while the shared key
    /// holds Polestar's minutes-to-full under that name, so Polestar reads its genuine
    /// minutes-to-target key and reports no finish when the car did not publish one. The
    /// estimate was made at the report instant, so the fetch lag is subtracted to keep the
    /// finish anchored to the report time rather than to when the copy was fetched.
    /// </summary>
    internal static double? CompactMinutesToTarget(ReadingSnapshot? reading, bool isPolestar)
    {
        var minutes = isPolestar
            ? Number(reading, "minutesToTarget")
            : Number(reading, VolvoProvider.EstimatedChargingTimeKey);
        if (minutes is not { } remaining || remaining < 0)
        {
            return null;
        }

        if (reading is { } snapshot && NewestReportTime(reading) is { } reported)
        {
            var anchored = remaining - (snapshot.FetchedAt - reported).TotalMinutes;
            return anchored > 0 ? anchored : null;
        }

        return remaining;
    }

    /// <summary>
    /// Volvo's Now capabilities, mirroring the Polestar profile branch above: the discovered
    /// command list decides what can be offered (pre-cleaning and windows included, instead of
    /// being permanently unsupported), and a reported setting reading decides the limit cards,
    /// exactly as the target and current readings already did.
    /// </summary>
    internal static IReadOnlySet<NowCapability> VolvoCapabilitiesOf(
        ReadingSnapshot? reading, IReadOnlySet<CommandCase> supported)
    {
        var capabilities = new HashSet<NowCapability>();
        if (supported.Overlaps(
            new[] { CommandCase.HonkAndFlash, CommandCase.FlashLights, CommandCase.HonkHorn }))
        {
            capabilities.Add(NowCapability.HonkAndFlash);
        }

        if (supported.Contains(CommandCase.StartPreCleaning)
            || supported.Contains(CommandCase.StopPreCleaning)
            || NowTelemetry.Flag(reading, NowTelemetry.Cleaning) is not null)
        {
            capabilities.Add(NowCapability.PreCleaning);
        }

        if (supported.Contains(CommandCase.OpenWindows)
            || supported.Contains(CommandCase.CloseWindows)
            || NowTelemetry.Openings
                .Where(key => key.EndsWith("Window", StringComparison.Ordinal))
                .Any(key => Number(reading, key) is not null))
        {
            capabilities.Add(NowCapability.Windows);
        }

        if (Number(reading, VolvoProvider.TargetChargeLevelKey) is not null)
        {
            capabilities.Add(NowCapability.ChargeTarget);
        }

        if (Number(reading, VolvoProvider.ChargingCurrentLimitKey) is not null)
        {
            capabilities.Add(NowCapability.ChargingCurrentLimit);
        }

        return capabilities;
    }

    /// <summary>
    /// Domain defaults plus the remote-control opt-in the reader granted. A preset saved on a
    /// different machine cannot enable commands here without its own consent preference.
    /// </summary>
    private IReadOnlySet<string> EnabledFeaturesOf()
    {
        var enabled = new HashSet<string>(
            preferences?.Get(PreferenceKeys.EnabledDataFeatures)
                ?? PreferenceKeys.EnabledDataFeatures.Default, StringComparer.Ordinal);
        if (preferences?.Get(PreferenceKeys.RemoteControlsConsent) is true)
        {
            var enabledRemote = new HashSet<string>(
                preferences.Get(PreferenceKeys.EnabledRemoteFeatures), StringComparer.Ordinal);
            foreach (var feature in AppFeatures.Remote)
            {
                var id = AppFeatures.Id(feature);
                if (enabledRemote.Contains(id))
                {
                    enabled.Add(id);
                }
            }
        }

        return enabled;
    }

    private string ErrorOf(SessionRefreshResult result)
    {
        if (!result.Selected)
        {
            return string.Empty;
        }

        // Says what recovers, also while older readings stay on screen.
        if (result.Reading?.RequiresSignIn == true)
        {
            return Localized("AccountSignInRequired", "The sign-in has expired. Sign in again.");
        }

        return result.Status switch
        {
            RefreshStatus.Failed => Localized("NowRefreshFailed",
                "The vehicle could not be reached. No new readings were shown."),
            RefreshStatus.Cancelled => Localized("NowRefreshCancelled",
                "The refresh was cancelled. Readings were not changed."),
            _ => string.Empty
        };
    }

    private static string SourceOf(string? provider) => provider switch
    {
        ProviderRegistry.PolestarProviderName => "Polestar",
        ProviderRegistry.VolvoProviderName => "Volvo",
        _ => "vehicle"
    };

    private PlanFigures? FiguresOf(
        ReadingSnapshot? reading, string source, double? battery, int? targetValue,
        DateTimeOffset now, TripHistoryScope? scope, bool stale)
    {
        if (reading is null)
        {
            return null;
        }

        // Polestar publishes its charge target under "targetSoc" with no alias, so the shared
        // key alone would leave every Polestar Plan target unreported.
        var target = Number(reading, VolvoProvider.TargetChargeLevelKey, "targetSoc");
        var amps = Number(reading, VolvoProvider.ChargingCurrentLimitKey);
        var figures = new PlanFigures(
            ChargeTargetPercent: target is { } percent ? new PlanReading(percent, source) : null,
            ChargeCurrentAmps: amps is { } current ? new PlanReading(current, source) : null,
            ClimateTemperatureCelsius: Number(reading, NowTelemetry.ClimateRequestedTemperature) is { } degrees
                ? new PlanReading(degrees, source) : null,
            DriverSeatHeatingLevel: HeatingLevelOf(reading, NowTelemetry.DriverSeatHeating),
            SteeringWheelHeatingLevel: HeatingLevelOf(reading, NowTelemetry.SteeringWheelHeating),
            ChargeLocations: CarDataOf(scope)?.ChargeLocations?
                .Select(place => new SavedChargeLocation(
                    place.Id, place.Name, place.AmpLimit, place.MinimumCharge,
                    place.OptimisedCharging, place.Latitude, place.Longitude))
                .ToArray());
        return ApplyPlannerPrices(figures, reading, battery, targetValue, now,
            providers?.Fleet.Selected is { } vehicle && vehicle.Scope == scope ? vehicle : null, stale);
    }
}
