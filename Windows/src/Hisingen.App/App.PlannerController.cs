using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.UI.Xaml;
using System.Globalization;
using System.Text.Json;

namespace Hisingen.App;

public sealed partial class App
{
    private ChargingPlannerController? plannerController;
    private DispatcherTimer? plannerTickTimer;

    /// <summary>
    /// Builds the opt-in background planner once the shell owns preferences, a command router,
    /// a verifier and the keep-awake assertion. The controller runs every minute; the app itself
    /// supplies every live value, send and side effect.
    /// </summary>
    private void StartChargingPlannerController()
    {
        if (plannerController is not null || preferences is not { } store)
        {
            return;
        }

        TryRun("planner-controller", () =>
        {
            plannerController = new ChargingPlannerController(
                new AppChargingPlannerHost(this),
                new PlannerPreferenceStore(store),
                () => DateTimeOffset.UtcNow);
            plannerTickTimer = new DispatcherTimer
            {
                Interval = ChargingPlannerController.TickInterval
            };
            plannerTickTimer.Tick += (_, _) => TryRun("planner-tick", () => plannerController?.OnTick());
            plannerTickTimer.Start();
            plannerController.Reload();
        });
    }

    /// <summary>Re-arms or disarms the tick after a settings change and refreshes the assertion.</summary>
    private void ReloadChargingPlanner()
    {
        plannerController?.Reload();
    }

    /// <summary>The price series the background planner plans from, with the reader's own basis.</summary>
    private IReadOnlyList<PlannerPriceSlot> ControllerPriceSlots()
    {
        if (preferences is null)
        {
            return [];
        }

        var automatic = string.Equals(
            TryGetPreference(SettingsPreferences.RateMode, "fixed"),
            "automatic", StringComparison.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow;
        if (!automatic)
        {
            return ChargingPlannerSupport.FixedSeries(
                TryGetPreference(PreferenceKeys.ElectricityPricePerKwh, 0d), now,
                TryGetPreference(SettingsPreferences.NightTariff, false)
                    ? TryGetPreference(SettingsPreferences.NightPrice, 0d) : null,
                TryGetPreference(SettingsPreferences.NightStart, 22),
                TryGetPreference(SettingsPreferences.NightEnd, 6),
                zone: AppHomeTimeZone().Zone);
        }

        var slots = PlannerMarketSlots();
        if (slots.Count == 0)
        {
            return slots;
        }

        var tibber = string.Equals(
            TryGetPreference(SettingsPreferences.ElectricityProvider, "other"),
            "tibber", StringComparison.OrdinalIgnoreCase);
        if (!tibber && CurrencyCode.Same(CurrencyUnit(), "SEK"))
        {
            var policy = CurrentRatePolicy();
            slots = slots.Select(slot => slot with { SekPerKwh = policy.RetailPrice(slot.SekPerKwh) })
                .ToArray();
        }

        if (string.Equals(
                TryGetPreference(SettingsPreferences.PriceContract, "quarterHour"),
                "hourly", StringComparison.OrdinalIgnoreCase))
        {
            slots = ChargingPlannerSupport.HourlySeries(slots);
        }

        return slots;
    }

    /// <summary>The currency the active market series is published in.</summary>
    private string CurrencyUnit()
    {
        if (string.Equals(
                TryGetPreference(SettingsPreferences.RateMode, "fixed"),
                "automatic", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(
                    TryGetPreference(SettingsPreferences.ElectricityProvider, "other"),
                    "tibber", StringComparison.OrdinalIgnoreCase)
                && tibberPrices is { } tibber && EnergyCurrencyGuard.IsSek(tibber.Currency))
            {
                return "SEK";
            }

            if (string.Equals(
                    TryGetPreference(SettingsPreferences.MarketCountry, "sweden"),
                    "sweden", StringComparison.OrdinalIgnoreCase))
            {
                return "SEK";
            }

            if (europeanSpotPrices is { Currency.Length: > 0 } european)
            {
                return european.Currency;
            }
        }

        var symbol = TryGetPreference(PreferenceKeys.ElectricityCurrencySymbol, "SEK");
        return CurrencyCode.Normalize(symbol, "SEK");
    }

    /// <summary>The usable pack size the planner converts charge percentage into energy with.</summary>
    private double? ControllerCapacityKwh()
    {
        var scope = session?.SelectedScope();
        var vehicle = providers?.Fleet.VisibleVehicles
            .FirstOrDefault(candidate => scope is not null && candidate.Scope == scope);
        var reading = lastSnapshot?.Result.Reading?.Snapshot;
        var saved = vehicle is { } scoped && preferences is { } store
            ? VehiclePreferenceStore.Specification(store, scoped.Vin).Capacity : null;
        if (saved is > 0)
        {
            return saved;
        }

        if (Number(reading, "usableBatteryCapacityKwh") is { } reported && reported > 0)
        {
            return reported;
        }

        return vehicle?.ReportedBatteryCapacityKwh;
    }

    /// <summary>
    /// Sends one planner command through the same authority and receipt path as a manual send.
    /// A missing host, changed selection or a request the authority defers stays retryable; a
    /// terminal refusal is counted by the controller so it stops after a bounded number of tries.
    /// </summary>
    private async Task<PlannerSendOutcome> SendPlannerCommandAsync(
        CommandCase command, string vin, CancellationToken cancellationToken)
    {
        if (session?.SelectedScope() is not { } scope
            || !string.Equals(scope.Vin, vin, StringComparison.OrdinalIgnoreCase)
            || commandRouter is null || ownerVerifier is null || commandSink is null)
        {
            return PlannerSendOutcome.Deferred;
        }

        if (HomeAssistantOwnsCharging(VehicleIdForCharger(scope)))
        {
            return PlannerSendOutcome.Deferred;
        }

        var request = new CommandRequest(
            command,
            scope,
            CommandParameters.DefaultsFor(command),
            CommandAuthority.RemoteCommandsFeature,
            ProviderCommandCatalog.Binding(command)?.Capability ?? command.ToString(),
            RequiresConfirmation: true);
        try
        {
            var result = await commandRouter.DispatchAsync(
                request, ownerVerifier, commandSink, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            FileNowCommand(scope, result, request);
            return result.Status switch
            {
                CommandStatus.Delivered or CommandStatus.Observed or CommandStatus.UnknownOutcome =>
                    PlannerSendOutcome.Sent,
                CommandStatus.Cancelled or CommandStatus.DeniedCooldown => PlannerSendOutcome.Deferred,
                _ => PlannerSendOutcome.Refused
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return PlannerSendOutcome.Deferred;
        }
        catch (Exception exception)
        {
            StartupLog.Write("planner-command", exception);
            return PlannerSendOutcome.Refused;
        }
    }

    private sealed class PlannerPreferenceStore(PreferencesStore store) : IChargingPlannerStateStore
    {
        public PlannerWindow? CommittedWindow(string vin)
        {
            var text = store.Get(PlanPlannerPreferences.Window, PreferenceScope.Vehicle(vin));
            var parts = text.Split(';');
            return parts.Length == 2
                && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
                && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var end)
                && start > 0 && end > start
                ? new PlannerWindow(
                    new DateTimeOffset(start, TimeSpan.Zero),
                    new DateTimeOffset(end, TimeSpan.Zero))
                : null;
        }

        public void SetCommittedWindow(string vin, PlannerWindow? window) =>
            store.Set(
                PlanPlannerPreferences.Window,
                window is { } value
                    ? value.Start.UtcTicks.ToString(CultureInfo.InvariantCulture) + ";"
                        + value.End.UtcTicks.ToString(CultureInfo.InvariantCulture)
                    : string.Empty,
                PreferenceScope.Vehicle(vin));

        public DateTimeOffset? NotifiedWindowEnd(string vin)
        {
            var text = store.Get(
                PlanPlannerPreferences.NotifiedWindowEnd, PreferenceScope.Vehicle(vin));
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)
                && ticks > 0
                ? new DateTimeOffset(ticks, TimeSpan.Zero)
                : null;
        }

        public void SetNotifiedWindowEnd(string vin, DateTimeOffset? windowEnd) =>
            store.Set(
                PlanPlannerPreferences.NotifiedWindowEnd,
                windowEnd?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                PreferenceScope.Vehicle(vin));

        public int? PricesNotifiedDay(string zone)
        {
            var raw = store.Get(PlanPlannerPreferences.PricesNotifiedDays);
            try
            {
                using var document = JsonDocument.Parse(raw);
                return document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty(zone, out var day)
                    && day.TryGetInt32(out var value)
                        ? value
                        : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public void SetPricesNotifiedDay(string zone, int day)
        {
            Dictionary<string, int> values;
            try
            {
                values = JsonSerializer.Deserialize<Dictionary<string, int>>(
                    store.Get(PlanPlannerPreferences.PricesNotifiedDays)) ?? [];
            }
            catch (JsonException)
            {
                values = [];
            }

            values[zone] = day;
            store.Set(PlanPlannerPreferences.PricesNotifiedDays, JsonSerializer.Serialize(values));
        }
    }

    private sealed class AppChargingPlannerHost(App app) : IChargingPlannerHost
    {
        public bool Available => app.PlannerAvailable();

        public bool NotificationsEnabled =>
            app.notifications is not null
            && app.PreferenceFlag(SettingsPreferences.MasterNotifications);

        public bool WindowNoticeEnabled =>
            app.TryGetPreference(SettingsPreferences.NotifyPlannerWindow, true);

        public bool PricesNoticeEnabled =>
            app.TryGetPreference(NotificationPreferenceDescriptors.PlannerPricesPublished, false);

        public bool AutoStartEnabled =>
            app.TryGetPreference(SettingsPreferences.PlannerAutoStart, false);

        public bool KeepAwakeEnabled =>
            app.TryGetPreference(SettingsPreferences.PlannerKeepAwake, false);

        public int LeadMinutes =>
            app.TryGetPreference(SettingsPreferences.PlannerLeadMinutes, 15);

        public TimeZoneInfo HomeZone => app.AppHomeTimeZone().Zone;

        public string PriceZoneKey
        {
            get
            {
                var provider = app.TryGetPreference(SettingsPreferences.ElectricityProvider, "other");
                return string.Equals(provider, "tibber", StringComparison.OrdinalIgnoreCase)
                    ? app.TryGetPreference(TibberHomeId, "tibber")
                    : app.TryGetPreference(SettingsPreferences.MarketCountry, "sweden") + ":"
                        + app.TryGetPreference(SettingsPreferences.PriceZone, "SE3");
            }
        }

        public string Currency
        {
            get
            {
                var unit = app.CurrencyUnit();
                return string.IsNullOrWhiteSpace(unit) ? "SEK" : unit;
            }
        }

        public string? TargetVin
        {
            get
            {
                var configured = app.TryGetPreference(
                    PlanPlannerPreferences.TargetVin, string.Empty);
                return configured.Length > 0 ? configured : null;
            }
        }

        public IReadOnlyList<string> ActiveVins =>
            app.providers?.Fleet.VisibleVehicles.Select(vehicle => vehicle.Vin).ToArray() ?? [];

        public IReadOnlyList<PlannerPriceSlot> Prices => app.ControllerPriceSlots();

        public DateTimeOffset? PricesFetchedAt =>
            app.tibberPrices?.CheckedAt ?? app.spotPrices?.CheckedAt ?? app.europeanSpotPrices?.CheckedAt;

        public double ChargerPowerKw =>
            app.TryGetPreference(SettingsPreferences.ChargerPower, 7.4);

        public double? UsableBatteryCapacityKwh => app.ControllerCapacityKwh();

        public TimeSpan PriceGranularity =>
            string.Equals(
                app.TryGetPreference(SettingsPreferences.RateMode, "fixed"),
                "automatic", StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                app.TryGetPreference(SettingsPreferences.PriceContract, "quarterHour"),
                "quarterHour", StringComparison.OrdinalIgnoreCase)
                ? TimeSpan.FromMinutes(15)
                : TimeSpan.FromHours(1);

        public PlannerVehicleReading? Vehicle(string? vin)
        {
            if (app.lastSnapshot is not { } snapshot
                || snapshot.Result.Scope is not { } scope
                || (vin is { Length: > 0 } requested
                    && !string.Equals(requested, scope.Vin, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            var reading = snapshot.Result.Reading?.Snapshot;
            var readouts = VehicleReadouts.From(snapshot.Result);
            var connection = ConnectionOf(reading) switch
            {
                DomainChargerConnection.Connected => PlannerChargerConnection.Connected,
                DomainChargerConnection.Disconnected => PlannerChargerConnection.Disconnected,
                DomainChargerConnection.Fault => PlannerChargerConnection.Fault,
                _ => PlannerChargerConnection.Unknown
            };
            return new PlannerVehicleReading(
                scope.Vin,
                snapshot.Now.BatteryPercentage,
                snapshot.Now.ChargeTargetPercentage,
                connection,
                snapshot.Now.ChargingState,
                readouts.ChargingPowerWatts is { } watts ? (int)Math.Round(watts) : null);
        }

        public bool HomeAssistantOwns(string vin)
        {
            if (app.session?.SelectedScope() is not { } scope
                || !string.Equals(scope.Vin, vin, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return app.HomeAssistantOwnsCharging(VehicleIdForCharger(scope));
        }

        public Task<PlannerSendOutcome> StartChargingAsync(
            string vin, CancellationToken cancellationToken) =>
            app.SendPlannerCommandAsync(CommandCase.StartChargingOverride, vin, cancellationToken);

        public Task<PlannerSendOutcome> StopChargingAsync(
            string vin, CancellationToken cancellationToken) =>
            app.SendPlannerCommandAsync(CommandCase.StopChargingOverride, vin, cancellationToken);

        public void Publish(PlannerNotice notice)
        {
            if (app.notifications is null)
            {
                return;
            }

            var format = AppDisplayPreferences.CreateFormatPolicy(app.preferences);
            var start = format.FormatTime(TimeZoneInfo.ConvertTime(notice.WindowStart, HomeZone));
            var end = format.FormatTime(TimeZoneInfo.ConvertTime(notice.WindowEnd, HomeZone));
            var price = notice.CheapestPricePerKwh?.ToString("0.00", CultureInfo.CurrentCulture);
            var (title, body) = notice.Kind switch
            {
                PlannerNoticeKind.PricesPublished => (
                    app.Localized("NotificationTomorrowPricesTitle", "Tomorrow's electricity prices are in"),
                    price is null
                        ? app.Localized("NotificationTomorrowPricesUnavailable",
                            "Tomorrow's spot prices have arrived.")
                        : string.Format(
                            CultureInfo.CurrentCulture,
                            app.Localized("NotificationTomorrowPricesBody",
                                "The cheapest charging hour is {0}–{1} at {2} {3}/kWh."),
                            start, end, price, notice.Currency)),
                _ => (
                    app.Localized("NotificationPlannerWindowTitle", "Charging Planner"),
                    app.Localized("NotificationPlannerWindowBody",
                        "The cheapest charging window runs {0}–{1}.", start, end))
            };
            var draft = new NotificationDraft(
                notice.Kind == PlannerNoticeKind.PricesPublished
                    ? NotificationKind.PlannerPricesPublished
                    : NotificationKind.PlannerWindowStart,
                title,
                body,
                NotificationPolicy.IsUrgent(notice.Kind == PlannerNoticeKind.PricesPublished
                    ? NotificationKind.PlannerPricesPublished
                    : NotificationKind.PlannerWindowStart),
                notice.Vin);
            TryRun("planner-notification", () => app.notifications.Publish(draft));
        }

        public void UpdateKeepAwake(PlannerWindow? window, bool hold) =>
            app.keepAwake?.Update(window, hold, hold);

        public void ReportDiagnostic(Exception exception) =>
            StartupLog.Write("planner-pass", exception);
    }
}
