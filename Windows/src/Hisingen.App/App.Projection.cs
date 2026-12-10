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
        // A fetched-now copy of a three-hour-old vehicle report is still stale. This is the same
        // ten-minute window the source capability gate uses; cache and offline remain separate.
        var staleByAge = reading?.FetchedAt is { } fetchedReading
            && at - fetchedReading > TimeSpan.FromMinutes(10);
        var stale = result.IsCached || result.IsOffline || staleByAge;
        var readouts = VehicleReadouts.From(result);
        var battery = readouts.BatteryPercentage;
        var target = readouts.ChargeTargetPercentage is { } chargeTarget ? (int?)Math.Round(chargeTarget) : null;
        var power = readouts.ChargingPowerWatts;
        var fuel = Number(reading, VolvoProvider.FuelLevelKey);
        var minutesToTarget = Number(reading, VolvoProvider.EstimatedChargingTimeKey);
        var weather = WeatherFor(scope, reading, at);
        var temperature = Number(reading, "ambientTemperatureCelsius", "ambientTemperature", "ambientTempC")
            ?? weather?.Temperature;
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
            temperature, departureAt, hourly);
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
        var cards = NowDetailCards(reading, nowFeatures, charging, target, battery, readouts.Battery.Value,
            power, minutesToTarget, historyData, at, result.Selected, result.Powertrain, exceptions);
        bool HasCardReading(NowCardKind kind) => cards.GetValueOrDefault(kind)?.HasReading == true;
        var attention = AttentionTextOf(signals, checks);
        var states = NowControlStates(reading, charging, power, target, currentLimit, nowFeatures);
        var commandsForCar = scope is null ? NoPolestarCapabilities : CommandCapabilitiesFor(scope);
        var commandProfile = scope is not null && polestarCommandCapabilities is { } savedProfile
            && savedProfile.CanUseFor(scope, at)
            ? savedProfile.Profile : null;
        var intents = NowCommandIntents(reading, nowFeatures, details, commandsForCar,
            target, currentLimit, charging, at, stale, commandProfile, scope);
        var planner = PlannerViewModelOf(figures, schedules, showOpenInPlan: false);
        var receiptViewModels = ReceiptViewModelsOf(pending, at, scope);
        var receipt = receiptViewModels.Count > 0 ? receiptViewModels[0] : null;
        var homeCharger = HomeChargerViewModelOf(scope, modelName, at);
        var cars = providers?.Fleet.VisibleVehicles.Select(vehicle => new CompactCar(
            CarId(vehicle), VehicleDisplayName(vehicle))).ToArray();
        var selectedCarId = selected is { } picked && picked.Scope == scope ? CarId(picked) : null;
        var composition = TabComposition.FromJson(TryGetPreference(TabLayoutSection.CompositionKey, string.Empty));
        var nowItems = composition.VisibleItems(TabRef.Vehicle);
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
                        SupportsWeather: temperature is not null,
                        SupportsOpenings: cards.ContainsKey(NowCardKind.Openings),
                        SupportsTyres: cards.ContainsKey(NowCardKind.Tyres),
                        SupportsLocation: cards.ContainsKey(NowCardKind.Location),
                        SupportsHomeCharger: homeCharger is not null)
                    : null,
                new NowCardTelemetry(
                    HasIdentity: result.Selected,
                    HasReceipts: pending.Count > 0,
                    HasAttention: attention is not null,
                    HasExceptions: exceptions.Count > 0,
                    HasWeather: temperature is not null,
                    HasCharging: HasCardReading(NowCardKind.Charging),
                    HasHomeChargerData: homeCharger is not null,
                    HasFuelOrEngine: HasCardReading(NowCardKind.FuelEngine),
                    HasReadiness: checks.Count > 0,
                    HasOpenings: HasCardReading(NowCardKind.Openings),
                    HasTyres: HasCardReading(NowCardKind.Tyres),
                    HasLocation: HasCardReading(NowCardKind.Location)),
                HomeChargerSignedIn: homeCharger is not null),
            EnabledFeatures: nowFeatures,
            ChosenControls: NowQuickControls.ParseStored(
                TryGetPreference(NowControlsKey, NowQuickControls.Serialize(NowQuickControls.Defaults))),
            Capabilities: capabilities,
            SupportsTrunkControl: commandsForCar.Contains(CommandCase.OpenTailgate)
                || commandsForCar.Contains(CommandCase.CloseTailgate) || commandsForCar.Contains(CommandCase.UnlockTrunk),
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
            WeatherTemperatureText: temperature is { } degrees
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
                MinutesToTarget: minutesToTarget,
                Clock: clock,
                DistanceUnit: displayFormat.DistanceUnit)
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

    private IReadOnlySet<NowCapability> CapabilitiesOf(ReadingSnapshot? reading, TripHistoryScope? scope)
    {
        var capabilities = new HashSet<NowCapability>();
        if (scope?.Provider == PolestarProvider.ProviderName)
        {
            var supported = PolestarCapabilitiesFor(scope);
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

        if (scope is not null && CommandCapabilitiesFor(scope).Overlaps(
            new[] { CommandCase.HonkAndFlash, CommandCase.FlashLights, CommandCase.HonkHorn }))
        {
            capabilities.Add(NowCapability.HonkAndFlash);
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

        var target = Number(reading, VolvoProvider.TargetChargeLevelKey);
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
