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
    private readonly Dictionary<string, bool> automationGeofenceState = new(StringComparer.Ordinal);
    private readonly BoundedFiredSet automationCalendarFired = new();
    // BoundedFiredSet (already used for automationCalendarFired above) trims oldest-first at
    // 4096 keys, so a quiet-hours-deferred report key cannot accumulate for the process lifetime.
    // Contains/Add semantics and the occurrence-key format are unchanged.
    private readonly BoundedFiredSet deferredRecurringReportOccurrences = new();
    // Plain-drop single-flight for EvaluateStoredRules: an overlapping call is skipped and the
    // next refresh re-evaluates, rather than two passes mutating the shared automation state.
    private readonly SingleFlightGate automationEvaluationGate = new();
    private DateTimeOffset? lastPriceAlertAt;
    private DateTimeOffset? lastPriceAlertedSlotStart;
    private DateOnly? lastDailySummaryAttemptDay;

    /// <summary>
    /// Binds the automation host to the selected car using the same command path as the UI. With no
    /// command authority, verifier, sink or selection the host stays null and no rule can dispatch.
    /// Evaluation uses the live capability and grant snapshot from AutomationSnapshot; a rule whose
    /// car reports no capability or write grant produces no dispatch.
    /// </summary>
    private void BindAutomation(VehicleSessionHost active)
    {
        var router = commandRouter;
        if (router is null || ownerVerifier is null || commandSink is null
            || automationOccurrences is null || active.SelectedScope() is not { } scope)
        {
            automation = null;
            automationScope = null;
            return;
        }

        if (automation is not null && automationScope == scope)
        {
            return;
        }

        TryRun("automation", () =>
        {
            automation = new AutomationHost(
                async (request, verifier, sink, variantSupported, token) =>
                {
                    var result = await router.DispatchAsync(
                        request, verifier, sink, variantSupported, token).ConfigureAwait(false);
                    FileNowCommand(request.Scope, result, request);
                    return result;
                },
                scope, ownerVerifier, commandSink, automationOccurrences);
            automationScope = scope;
        });
    }

    /// <summary>
    /// The capability/grant snapshot a rule check needs. Capabilities come from the same live
    /// profile the UI uses, and a write grant is required as well; an absent snapshot denies every
    /// rule because no command is invented from stale or unconsented state.
    /// </summary>
    private AutomationCapabilitySnapshot? AutomationSnapshot()
    {
        if (session?.SelectedScope() is not { } scope)
        {
            return null;
        }

        var profile = polestarCommandCapabilities;
        var profileUsable = profile is { } current
            && current.Scope == scope
            && current.CanUseFor(scope, DateTimeOffset.Now);
        IReadOnlySet<CommandCase> supported = profileUsable
            ? (profile!.Profile.Supported.Where(command =>
                commandSink?.Supports(command, scope) == true)).ToHashSet()
            : NoPolestarCapabilities;
        var selectedGrants = GrantedCommandsFor(scope);
        var capabilitiesByVin = new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase);
        var grantsByVin = new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase);
        var visible = providers?.Fleet.VisibleVehicles ?? [];
        // A VIN alone cannot identify a car when two providers or accounts list the same one. Do
        // not attach one car's proven capability to the other: those VINs stay absent and are
        // refused with the explicit per-vehicle reason in the host.
        var ambiguousVins = visible
            .GroupBy(vehicle => vehicle.Vin, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var vehicle in visible)
        {
            var vehicleScope = vehicle.Scope;
            if (ambiguousVins.Contains(vehicle.Vin))
            {
                continue;
            }

            capabilitiesByVin[vehicle.Vin] = vehicleScope == scope
                ? supported
                : ProvenCapabilitiesFor(vehicleScope);
            grantsByVin[vehicle.Vin] = vehicleScope == scope
                ? selectedGrants
                : GrantedCommandsFor(vehicleScope);
        }

        if (!ambiguousVins.Contains(scope.Vin))
        {
            capabilitiesByVin[scope.Vin] = supported;
            grantsByVin[scope.Vin] = selectedGrants;
        }

        // Reading the selected scope and the protected grant store is itself a live observation.
        // A missing command profile then reports "capability missing" instead of hiding the
        // reason behind "not authorized"; no capability is added when the provider did not
        // discover it. The command gates still check each proven grant below.
        var observedAt = profileUsable ? profile!.ReadAt : DateTimeOffset.Now;
        return SelectedAutomationSession.Create(scope, scope,
            supported, observedAt,
            DateTimeOffset.Now, PreferenceFlag(PreferenceKeys.AutomationEnabled),
            PreferenceFlag(PreferenceKeys.RemoteControlsConsent),
            selectedGrants.Count > 0,
            ownerVerifier?.RequiredForEveryCommand ?? true,
            AppHomeTimeZone(), selectedGrants, capabilitiesByVin, grantsByVin);
    }

    /// <summary>
    /// Commands the provider has actually discovered for one car. Until the selected car's live
    /// profile exists there is nothing to copy to another VIN, so the entry stays empty rather
    /// than borrowing provider-wide support as a per-car capability.
    /// </summary>
    private IReadOnlySet<CommandCase> ProvenCapabilitiesFor(TripHistoryScope scope)
    {
        if (scope.Provider == PolestarProvider.ProviderName)
        {
            return polestarCommandCapabilities is { } profile
                && profile.Scope == scope
                && profile.CanUseFor(scope, DateTimeOffset.UtcNow)
                    ? profile.Profile.Supported
                        .Where(command => commandSink?.Supports(command, scope) == true)
                        .ToHashSet()
                    : NoPolestarCapabilities;
        }

        return volvoCommandCapabilities is { } volvo
            && volvo.IsCurrent(scope, DateTimeOffset.UtcNow)
                ? volvo.Commands
                    .Where(command => commandSink?.Supports(command, scope) == true)
                    .ToHashSet()
                : NoPolestarCapabilities;
    }

    /// <summary>
    /// Every command whose required credential grant is present for this provider/account. This is
    /// the same protected-storage check the command router performs, not an inferred capability.
    /// </summary>
    private IReadOnlySet<CommandCase> GrantedCommandsFor(TripHistoryScope scope)
    {
        var granted = new HashSet<CommandCase>();
        if (credentials is null || string.IsNullOrWhiteSpace(scope.AccountId))
        {
            return granted;
        }

        var write = credentials.Read(
            new CredentialScope(scope.Provider, scope.AccountId, CredentialGrant.Write)) is not null;
        var read = write || credentials.Read(
            new CredentialScope(scope.Provider, scope.AccountId, CredentialGrant.Read)) is not null;
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            if (ProviderCommandCatalog.Binding(scope.Provider, command) is not { } binding)
            {
                continue;
            }

            if (binding.Grant == CredentialGrant.Write ? write : read)
            {
                granted.Add(command);
            }
        }

        return granted;
    }

    /// <summary>The live readiness the editor uses for a rule's disabled line and run-now.</summary>
    internal AutomationRuleReadiness AutomationReadiness(AutomationRule rule)
    {
        var snapshot = AutomationSnapshot();
        return snapshot is null
            ? new AutomationRuleReadiness(false, AutomationRuleBlock.NoSelectedVehicle)
            : AutomationEngine.Readiness(rule, AutomationContext.ForSession(snapshot));
    }

    /// <summary>
    /// Evaluates persisted automation rules after a refresh. The explicit opt-in is read from
    /// preferences: with it off nothing is evaluated, and with no host or rule store nothing fires.
    /// Rules that dispatch persist their fired day so a relaunch cannot repeat them.
    /// </summary>
    private async void EvaluateStoredRules()
    {
        // This pass can outlive its refresh (calendar read, then evaluate), so a later refresh
        // must not start a second one. The catch below covers the whole body: async void has
        // nowhere else for an escaping fault to go.
        if (!automationEvaluationGate.TryAcquire())
        {
            return;
        }

        try
        {
            // A completed-window report is the more specific banner. Publish it first so the generic
            // daily summary does not spend the one summary banner on the same day.
            PublishRecurringReportsIfDue();
            PublishDailySummaryIfDue();
            if (automation is null || automationRules is null || preferences is null)
            {
                return;
            }

            // The engine is given the selected car's live capabilities and write grants, not an empty
            // context. With no opt-in or no selected scope no rule is evaluated.
            var snapshot = AutomationSnapshot();
            if (snapshot is null || !snapshot.Authorized || automationScope is not { } scope
                || session?.SelectedScope() != scope)
            {
                return;
            }

            var context = AutomationContextFor(snapshot);
            if (TryGetPreference(SettingsPreferences.CalendarPreconditioning, false))
            {
                context = context.WithCalendarEvents(
                    await WindowsCalendarEventSource.ReadAsync(DateTimeOffset.Now));
            }

            var rules = automationRules.ReadAll()
                .Where(rule => SelectedAutomationSession.TargetsSelected(rule, scope)).ToArray();
            if (rules.Length == 0)
            {
                return;
            }

            // Schedules are wall-clock times in the reader's home zone, so the engine needs local
            // time to build the day and stamp the fired occurrence.
            var at = DateTimeOffset.Now;
            var report = automation.Evaluate(rules, context, at);
            // Only a send that the shared authority actually admitted closes the day. A refused
            // or failed dispatch leaves the rule eligible for the same-day retry. A rule whose car
            // reports no capability or write grant produces no outcome, so nothing is marked.
            foreach (var outcome in report.Outcomes.Where(o => o.Sent))
            {
                automationRules.MarkFired(
                    outcome.Dispatch.RuleId,
                    outcome.Dispatch.OccurrenceDay
                    ?? DateOnly.FromDateTime(outcome.Dispatch.At.Date));
                if (outcome.Dispatch.Reason.StartsWith("price ", StringComparison.Ordinal))
                {
                    lastPriceAlertAt = at;
                    lastPriceAlertedSlotStart = new DateTimeOffset(
                        at.Ticks - at.Ticks % TimeSpan.TicksPerHour, at.Offset);
                }
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("automation-evaluate", exception);
        }
        finally
        {
            automationEvaluationGate.Release();
        }
    }

    /// <summary>
    /// One summary per local day after the configured hour, covering every unmuted visible car.
    /// The existing daily-summary switch and hour decide whether it is due; the publish policy
    /// applies quiet hours, private details and the durable once-per-day claim exactly as for every
    /// other banner. All figures come from the last reading and the history/receipt stores; an
    /// unknown value is omitted, never printed as zero.
    /// </summary>
    private void PublishDailySummaryIfDue()
    {
        if (notifications is null || preferences is null || providers?.Fleet is not { } fleet
            || lastSnapshot is not { SignedIn: true })
        {
            return;
        }

        try
        {
            var localNow = DateTimeOffset.Now;
            var homeZone = AppHomeTimeZone().Zone;
            var features = NowFeaturesOf(EnabledFeaturesOf());
            var format = AppDisplayPreferences.CreateFormatPolicy(preferences);
            var since = localNow.AddHours(-24);
            var vehicles = new List<DailySummaryVehicle>();
            foreach (var vehicle in fleet.VisibleVehicles)
            {
                var scope = vehicle.Scope;
                if (scope is null || IsNotificationMuted(scope.Vin))
                {
                    continue;
                }

                var reading = lastReadingByVin.TryGetValue(scope.Vin, out var cached)
                    ? cached
                    : refresh?.Read(scope)?.Snapshot;
                var battery = Number(
                    reading, VehicleNotificationRules.BatteryKey,
                    VolvoProvider.BatteryChargeLevelKey);
                var range = Number(reading, VolvoProvider.ElectricRangeKey);
                var warnings = reading is { } currentReading
                    ? NowWarningsOf(currentReading, features, CarDataOf(scope)?.Health).Count
                    : (int?)null;
                var service = scope == lastSnapshot?.Result.Scope
                    ? lastSnapshot?.CarDetails?.Service
                    : null;
                var serviceDue = reading is { } serviceReading
                    ? VehicleNotificationRules.IsServiceDueSoon(serviceReading, service)
                    : (bool?)null;
                var alarm = reading is not null && TraySignals.From(reading).AlarmTriggered;
                var charged = ChargedEnergySince(scope, since, out var estimated);
                vehicles.Add(new DailySummaryVehicle(
                    scope.Vin,
                    VehicleDisplayName(vehicle),
                    BatteryPercentage: battery,
                    RangeText: range is { } km ? format.FormatDistance(km, decimals: 0) : null,
                    ChargedEnergyKwh: charged,
                    ChargedEnergyIsEstimate: estimated,
                    WarningCount: warnings,
                    ServiceDueSoon: serviceDue,
                    AlarmTriggered: alarm,
                    FailedCommands: FailedCommandsSince(scope, since),
                    IsOffline: reading is null,
                    IsStale: reading is { } reported
                        && DateTimeOffset.UtcNow - reported.FetchedAt > TimeSpan.FromMinutes(10)));
            }

            var draft = DailySummaryNotice.Evaluate(
                vehicles,
                preferences.Get(SettingsPreferences.MasterNotifications),
                preferences.Get(SettingsPreferences.NotifyDailySummary),
                preferences.Get(SettingsPreferences.DailySummaryHour),
                localNow,
                homeZone,
                lastDailySummaryAttemptDay,
                localize: AppStrings.Get);
            if (draft is not { } summary)
            {
                return;
            }

            lastDailySummaryAttemptDay = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(localNow, homeZone).DateTime);
            TryRun("notification-daily-summary", () => notifications.Publish(summary));
        }
        catch (Exception exception)
        {
            StartupLog.Write("notification-daily-summary", exception);
        }
    }

    /// <summary>
    /// The production recurring-report producer. Every enabled, confirmed, opted-in report rule
    /// whose completed window has ended is read from the selected car's own trip and charging
    /// history, drafted as a banner, and passed through the same notification policy as every
    /// other notice. The fired day is persisted so a relaunch cannot post the same window twice.
    /// </summary>
    private void PublishRecurringReportsIfDue()
    {
        if (automationRules is null || notifications is null || preferences is null
            || history is null || trips is null
            || session?.SelectedScope() is not { } scope
            || !PreferenceFlag(PreferenceKeys.AutomationEnabled)
            || !PreferenceFlag(SettingsPreferences.MasterNotifications)
            || !PreferenceFlag(SettingsPreferences.NotifyDailySummary)
            || !PreferenceFlag(PreferenceKeys.RemoteControlsConsent))
        {
            return;
        }

        try
        {
            var at = DateTimeOffset.Now;
            var home = AppHomeTimeZone();
            var snapshot = new AutomationCapabilitySnapshot
            {
                Authorized = true,
                ActiveTarget = AutomationTarget.Create(scope.Provider, scope.AccountId, scope.Vin),
                ObservedAt = at,
                HomeTimeZone = home
            };
            var context = new AutomationContext
            {
                Authorized = true,
                Session = snapshot,
                HomeTimeZone = home.Zone
            };
            var rules = automationRules.List();
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, home.Zone).DateTime);
            foreach (var occurrence in RecurringReports.Due(rules, context, at))
            {
                // A quiet-hours deferral is already in the publisher's retry queue. Leave the
                // period unclaimed and skip duplicate drafts while that queue owns the retry.
                if (deferredRecurringReportOccurrences.Contains(occurrence.OccurrenceKey))
                {
                    continue;
                }

                var rule = rules.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, occurrence.RuleId, StringComparison.Ordinal));
                if (rule is null || !rule.AllowsVehicle(scope.Vin))
                {
                    continue;
                }

                var report = BuildRecurringReportInput(scope, occurrence, at);
                var draft = RecurringReportNotice.Evaluate(occurrence, report, AppStrings.Get);
                if (draft is not { } notice)
                {
                    continue;
                }

                var decision = notifications.Publish(notice);
                switch (RecurringReportNotice.DispositionOf(decision.Status))
                {
                    case RecurringReportDisposition.Queued:
                        deferredRecurringReportOccurrences.Add(occurrence.OccurrenceKey);
                        continue;
                    case RecurringReportDisposition.Suppressed:
                        continue;
                }

                automationRules.MarkFired(rule.Id, today);
                // The report is the day's summary banner; do not also spend the daily summary on it.
                lastDailySummaryAttemptDay = today;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("automation-recurring-report", exception);
        }
    }

    /// <summary>The completed window as the same report record the History page builds.</summary>
    private PeriodReportInput BuildRecurringReportInput(
        TripHistoryScope scope, RecurringReportOccurrence occurrence, DateTimeOffset at)
    {
        var home = AppHomeTimeZone().Zone;
        var start = GridTariffZones.ResolveWallTime(
            new DateTime(occurrence.WindowStart.Year, occurrence.WindowStart.Month,
                occurrence.WindowStart.Day, 0, 0, 0, DateTimeKind.Unspecified), home);
        var end = GridTariffZones.ResolveWallTime(
            new DateTime(occurrence.WindowEnd.Year, occurrence.WindowEnd.Month,
                occurrence.WindowEnd.Day, 0, 0, 0, DateTimeKind.Unspecified), home);
        var currency = CurrencyCode.Normalize(
            TryGetPreference(PreferenceKeys.ElectricityCurrencySymbol, "SEK"), "SEK");
        var reportTrips = new List<PeriodReportTrip>();
        foreach (var trip in trips?.ReadTrips(scope, limit: 10_000) ?? [])
        {
            if (trip.EndedAt < start || trip.EndedAt >= end)
            {
                continue;
            }

            reportTrips.Add(new PeriodReportTrip(
                trip.EndedAt,
                trip.DistanceKm,
                TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption)));
        }

        var charges = new List<PeriodReportCharge>();
        if (history is { } store)
        {
            foreach (var record in store.Read(
                         scope, HistoryKind.ChargingSession, start, end, limit: 2_000))
            {
                try
                {
                    using var document = JsonDocument.Parse(record.Payload);
                    var root = document.RootElement;
                    var energy = Number(root, "energyKwh", "wallboxEnergyKwh");
                    if (energy is not > 0)
                    {
                        continue;
                    }

                    var sessionCurrency = CurrencyCode.Normalize(
                        String(root, "currency") ?? String(root, "currencySymbol") ?? currency, currency);
                    var cost = CurrencyCode.Same(sessionCurrency, currency)
                        ? Number(root, "storedCost", "estimatedCost")
                        : null;
                    var startedAt = DateTimeOffset.TryParse(
                        String(root, "startedAt"),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out var parsed)
                        ? parsed
                        : record.RecordedAt;
                    charges.Add(new PeriodReportCharge(startedAt, energy.Value, cost));
                }
                catch (JsonException)
                {
                }
            }
        }

        var vehicle = providers?.Fleet.VisibleVehicles
            .FirstOrDefault(candidate => candidate.Scope == scope);
        var name = vehicle is { } found ? VehicleDisplayName(found) : "Hisingen";
        var cadence = occurrence.Cadence == Hisingen.Persistence.Automation.ReportCadence.Monthly
            ? Hisingen.Domain.ReportCadence.Monthly
            : Hisingen.Domain.ReportCadence.Weekly;
        return new PeriodReportInput(
            name,
            scope.Vin,
            new ReportPeriod(cadence, start, end),
            reportTrips,
            charges,
            [],
            null,
            null,
            null,
            null,
            currency,
            preferences is { } current
                ? AppDisplayPreferences.CreateFormatPolicy(current).DistanceUnit
                : DistanceUnit.Kilometers,
            at,
            PrivacyRedactionEnabled,
            CultureInfo.CurrentCulture,
            preferences is { } formatPreference
                ? AppDisplayPreferences.CreateFormatPolicy(formatPreference).EnergyUnit
                : EnergyUnitKind.KilowattHours);
    }

    /// <summary>Completed-session energy in the summary window, with its provenance.</summary>
    private double? ChargedEnergySince(
        TripHistoryScope scope, DateTimeOffset since, out bool estimated)
    {
        estimated = false;
        if (history is not { } store)
        {
            return null;
        }

        try
        {
            var total = 0d;
            var seen = false;
            foreach (var record in store.Read(
                         scope, HistoryKind.ChargingSession, since, limit: 200))
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                var energy = Number(root, "energyKwh", "wallboxEnergyKwh");
                if (energy is not > 0)
                {
                    continue;
                }

                total += energy.Value;
                seen = true;
                if (String(root, "energySource") is { } source
                    && !string.Equals(source, "observedPowerIntegration", StringComparison.Ordinal))
                {
                    estimated = true;
                }
            }

            return seen ? total : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("notification-daily-summary-energy", exception);
            return null;
        }
    }

    /// <summary>Terminal command failures in the summary window, never inferred from delivery.</summary>
    private int FailedCommandsSince(TripHistoryScope scope, DateTimeOffset since)
    {
        if (receipts is not { } store)
        {
            return 0;
        }

        try
        {
            return store.ReadAll(scope, since)
                .Count(record => record.State == CommandReceiptStatus.Expired
                    || record.OutcomeUncertain);
        }
        catch (Exception exception)
        {
            StartupLog.Write("notification-daily-summary-commands", exception);
            return 0;
        }
    }

    /// <summary>
    /// The live inputs a rule can consume: the latest reported position, the settled price series
    /// from the planner, the reader's rate policy and the persisted dedupe state. Missing data
    /// stays absent so a geofence or price rule cannot fire from an assumed value.
    /// </summary>
    private AutomationContext AutomationContextFor(AutomationCapabilitySnapshot snapshot)
    {
        var context = AutomationContext.ForSession(snapshot) with
        {
            GeofenceState = automationGeofenceState,
            FiredCalendarOccurrences = automationCalendarFired,
            RatePolicy = CurrentRatePolicy(),
            PriceAlertBasis = string.Equals(
                TryGetPreference(SettingsPreferences.AutomationPriceBasis, "retail"),
                "allIn", StringComparison.OrdinalIgnoreCase) ? PriceBasis.AllIn : PriceBasis.Retail,
            PriceQuietPeriod = TimeSpan.FromMinutes(
                TryGetPreference(SettingsPreferences.PriceQuietMinutes, 60)),
            LastPriceAlertAt = lastPriceAlertAt,
            LastPriceAlertedSlotStart = lastPriceAlertedSlotStart
        };

        if (lastSnapshot?.Result.Reading?.Snapshot is { } reading)
        {
            var observedAt = NowTelemetry.Number(reading, NowTelemetry.LocationReportedAt) is
                > 0 and <= 253402300799 and { } seconds
                ? DateTimeOffset.FromUnixTimeSeconds((long)seconds)
                : reading.FetchedAt;
            if (NowTelemetry.Number(reading, "latitude") is >= -90 and <= 90 and { } latitude
                && NowTelemetry.Number(reading, "longitude") is >= -180 and <= 180 and { } longitude)
            {
                context = context with
                {
                    VehiclePosition = new VehiclePosition(latitude, longitude, observedAt)
                };
            }
        }

        if (spotPrices is { Slots.Count: > 0 } prices)
        {
            context = context with
            {
                PriceSlots = prices.Slots
                    .Where(slot => double.IsFinite(slot.SekPerKwh) && slot.End > slot.Start)
                    .Select(slot => new Hisingen.Persistence.Automation.PriceSlot(
                        slot.Start, slot.End, slot.SekPerKwh))
                    .ToArray()
            };
        }

        return context;
    }

    /// <summary>The one electricity-rate policy shared by the planner, History and automation.</summary>
    private ElectricityRatePolicy CurrentRatePolicy()
    {
        var automatic = string.Equals(
            TryGetPreference(SettingsPreferences.RateMode, "fixed"),
            "automatic", StringComparison.OrdinalIgnoreCase);
        return new ElectricityRatePolicy(
            automatic ? ElectricityRateMode.Automatic : ElectricityRateMode.Fixed,
            TryGetPreference(SettingsPreferences.Markup, 0d),
            TryGetPreference(SettingsPreferences.OtherCharges, 0d),
            TryGetPreference(PreferenceKeys.ElectricityIncludesVat, false));
    }

    /// <summary>
    /// Starts charging when the planner's cheapest window opens, when the reader enabled planner
    /// auto-start. The send goes through the same authority, verification and receipt path as a
    /// manual command, and the occurrence claim stops a relaunch inside the same window from
    /// starting it a second time.
    /// </summary>
    private async Task EvaluatePlannerAutoStartAsync()
    {
        if (preferences is null || !TryGetPreference(SettingsPreferences.PlannerAutoStart, false)
            || lastSnapshot is not { } presented
            || presented.Figures?.CheapestWindowStart?.Value is not { } windowStart
            || presented.Figures.CheapestWindowEnd?.Value is not { } windowEnd
            || session?.SelectedScope() is not { } scope || presented.Result.Scope != scope
            || presented.Now.ChargingState.IsActivelyCharging()
            || automationOccurrences is null || commandRouter is null || ownerVerifier is null
            || commandSink is null)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (now < windowStart || now >= windowEnd)
        {
            return;
        }

        // Home Assistant keeps the plan through its deadline and grace window. A vehicle-side
        // auto-start would race the component, so it is skipped before any occurrence is claimed.
        if (HomeAssistantOwnsCharging(VehicleIdForCharger(scope)))
        {
            return;
        }

        var snapshot = AutomationSnapshot();
        if (snapshot is null || !snapshot.Authorized
            || !snapshot.Allows(
                new AutomationTarget(scope.Provider, scope.AccountId, scope.Vin),
                CommandCase.StartChargingOverride))
        {
            return;
        }

        var occurrence = $"planner-autostart|{scope.Provider}|{scope.AccountId}|{scope.Vin}|"
            + windowStart.UtcTicks.ToString(CultureInfo.InvariantCulture);
        if (!automationOccurrences.TryClaim(occurrence, now, safeToRepeat: false))
        {
            return;
        }

        var request = new CommandRequest(
            CommandCase.StartChargingOverride,
            scope,
            CommandParameters.DefaultsFor(CommandCase.StartChargingOverride),
            CommandAuthority.RemoteCommandsFeature,
            ProviderCommandCatalog.Binding(CommandCase.StartChargingOverride)?.Capability
                ?? CommandCase.StartChargingOverride.ToString(),
            RequiresConfirmation: true);
        try
        {
            var result = await commandRouter.DispatchAsync(
                request, ownerVerifier, commandSink).ConfigureAwait(false);
            FileNowCommand(scope, result, request);
        }
        catch (Exception exception)
        {
            // A failed start may be retried; an unclear outcome keeps the claim so the same
            // window is not sent twice.
            automationOccurrences.Release(occurrence);
            StartupLog.Write("planner-auto-start", exception);
        }
    }
}

/// <summary>
/// Plain-drop single-flight gate: exactly one holder wins <see cref="TryAcquire"/> at a time.
/// The holder releases once (in a finally); overlapping callers get false and skip their pass.
/// </summary>
internal sealed class SingleFlightGate
{
    private int held;

    public bool TryAcquire() => Interlocked.CompareExchange(ref held, 1, 0) == 0;

    public void Release() => Volatile.Write(ref held, 0);
}
