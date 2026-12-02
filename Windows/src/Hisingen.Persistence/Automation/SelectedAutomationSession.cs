using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Hisingen.Domain;

namespace Hisingen.Persistence.Automation;

public static class SelectedAutomationSession
{
    public static AutomationCapabilitySnapshot Create(TripHistoryScope selected, TripHistoryScope? observedScope,
        IReadOnlySet<CommandCase> supported, DateTimeOffset observedAt, DateTimeOffset now,
        bool automationEnabled, bool remoteConsent, bool hasGrant, bool ownerRequired,
        ResolvedHomeTimeZone? homeTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(supported);
        var fresh = selected == observedScope && observedAt != default && observedAt <= now
            && now - observedAt < TimeSpan.FromMinutes(15);
        var commands = fresh && remoteConsent && hasGrant ? supported.ToHashSet() : [];
        return new AutomationCapabilitySnapshot
        {
            Authorized = automationEnabled && remoteConsent && hasGrant && fresh,
            OwnerVerificationRequiredForEveryCommand = ownerRequired,
            ActiveTarget = AutomationTarget.Create(selected.Provider, selected.AccountId, selected.Vin),
            Capabilities = commands.Select(command => command.ToString()).ToHashSet(StringComparer.Ordinal),
            GrantedCommands = commands,
            ObservedAt = fresh ? observedAt : default,
            HomeTimeZone = homeTimeZone ?? ResolvedHomeTimeZone.Local
        };
    }

    public static bool TargetsSelected(AutomationRule rule, TripHistoryScope selected)
    {
        var target = rule.Target;
        return rule.Kind is not (AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport)
            && (target.IsEmpty || (target.IsValid
            && string.Equals(target.Provider, selected.Provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(target.AccountId, selected.AccountId, StringComparison.Ordinal)
            && string.Equals(target.Vin, selected.Vin, StringComparison.OrdinalIgnoreCase)));
    }
}
