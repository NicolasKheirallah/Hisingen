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
    private void EvaluateStoredRules()
    {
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

        TryRun("automation-evaluate", () =>
        {
            var rules = automationRules.ReadAll().Where(rule => SelectedAutomationSession.TargetsSelected(rule, scope)).ToArray();
            if (rules.Length == 0)
            {
                return;
            }

            // Schedules are wall-clock times in the reader's home zone, so the engine needs local
            // time to build the day and stamp the fired occurrence.
            var report = automation.Evaluate(rules, snapshot, DateTimeOffset.Now);
            // Only a send that the shared authority actually admitted closes the day. A refused
            // or failed dispatch leaves the rule eligible for the same-day retry. A rule whose car
            // reports no capability or write grant produces no outcome, so nothing is marked.
            foreach (var outcome in report.Outcomes.Where(o => o.Sent))
            {
                automationRules.MarkFired(
                    outcome.Dispatch.RuleId,
                    outcome.Dispatch.OccurrenceDay
                    ?? DateOnly.FromDateTime(outcome.Dispatch.At.Date));
            }
        });
    }
}
