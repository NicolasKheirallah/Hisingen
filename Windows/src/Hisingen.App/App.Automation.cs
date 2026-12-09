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
        IReadOnlySet<CommandCase> supported = profile?.Scope == scope
            ? (profile.Profile.Supported.Where(command =>
                commandSink?.Supports(command, scope) == true)).ToHashSet()
            : NoPolestarCapabilities;
        return SelectedAutomationSession.Create(scope, profile?.Scope,
            supported, profile?.ReadAt ?? default,
            DateTimeOffset.Now, PreferenceFlag(PreferenceKeys.AutomationEnabled),
            PreferenceFlag(PreferenceKeys.RemoteControlsConsent),
            scope.Provider == PolestarProvider.ProviderName && polestarProvider?.HasCommandGrant(scope.AccountId) == true,
            ownerVerifier?.RequiredForEveryCommand ?? true,
            AppHomeTimeZone());
    }

    /// <summary>
    /// Evaluates persisted automation rules after a refresh. The explicit opt-in is read from
    /// preferences: with it off nothing is evaluated, and with no host or rule store nothing fires.
    /// Rules that dispatch persist their fired day so a relaunch cannot repeat them.
    /// </summary>
    private async void EvaluateStoredRules()
    {
        PublishDailySummaryIfDue();
        if (automation is null || automationRules is null || preferences is null)
        {
            return;
        }

        try
        {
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
    }

    /// <summary>
    /// One summary per car per local day after the configured hour. The existing daily-summary
    /// switch and hour decide whether it is due; the publish policy applies quiet hours, private
    /// details, mute and the durable once-per-day claim exactly as for every other banner.
    /// </summary>
    private void PublishDailySummaryIfDue()
    {
        if (notifications is null || preferences is null || lastSnapshot is not { } snapshot
            || snapshot.Result.Scope is not { } scope)
        {
            return;
        }

        try
        {
            var localNow = DateTimeOffset.Now;
            var homeZone = AppHomeTimeZone().Zone;
            var label = snapshot.Now.ModelTitle;
            if (!string.IsNullOrWhiteSpace(label)
                && label.Contains(scope.Vin, StringComparison.OrdinalIgnoreCase))
            {
                label = null;
            }

            var draft = DailySummaryNotice.Evaluate(
                new DailySummaryInputs(
                    scope.Vin,
                    label,
                    snapshot.Now.BatteryText,
                    snapshot.Now.BatteryPercentage,
                    snapshot.Now.RangeText,
                    snapshot.Now.ChargingStateText,
                    snapshot.Now.AttentionText,
                    snapshot.Now.IsOffline,
                    snapshot.Now.IsStale),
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
